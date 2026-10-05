using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses arithmetic and ordering over a temporal operand that §3.1 does not
/// define (#675, #793).
///
/// <para>The table is <see cref="ExpressionTypes.ClassifyTemporalArithmetic"/>,
/// which the binder also types from. One owner, so the type a consumer reads
/// and the refusal an author sees cannot disagree. A rule of its own here would
/// be a second reading of the same question.</para>
///
/// <para>Refusing is what this rule buys, and each refused shape fails
/// differently without it. <c>Duration * Decimal</c> COMPILES. C# converts the
/// <c>decimal</c> to a <c>double</c> implicitly, and <c>TimeSpan</c> defines
/// <c>operator *(TimeSpan, double)</c>. The value survives an unstated
/// conversion. <c>Duration + Instant</c>, <c>Duration - Instant</c> and
/// <c>Duration + Integer</c> reach the author as CS0019 from generated code.
/// That names a C# type nothing in the source spells. Both are answers the
/// language never gave.</para>
/// <para>A whole count is the one scaling the language defines.
/// <c>Duration * Integer</c> lowers through <c>TimeSpan.FromTicks</c> over a
/// checked tick multiply, so no <c>double</c> is on the path (#796).</para>
///
/// <para>A CIVIL operand fails a third way, and it is the worst of the three.
/// <c>Time - Time</c> and <c>DateTime - DateTime</c> COMPILED: the host's
/// <c>TimeOnly</c> and <c>System.DateTime</c> each subtract to a
/// <c>TimeSpan</c>, so those two reached no diagnostic at all and handed back a
/// value of a type the language never named. The other civil cells reached the
/// author as CS0019 or CS0023. Ordering over two values of one civil name stays
/// defined, and <c>CivilTemporalArithmeticTests.TheSilenceCorpus</c> holds
/// every adjacent legal program green.</para>
///
/// <para>Positive determination on BOTH operands. An operand the binder cannot
/// type declines, because over-fire is the expensive failure for a
/// non-overridable error.</para>
/// </summary>
public static class TemporalArithmeticAnalyzer
{
    /// <summary>
    /// The operators this rule answers for. Equality is deliberately absent —
    /// <see cref="ScalarEqualityAnalyzer"/> owns <c>==</c> / <c>!=</c> (#789).
    /// <para>
    /// <c>%</c> is deliberate and unreachable today. No <c>%</c> lexes, which
    /// <c>LexerTests.PercentSign_DoesNotLex</c> re-measures. <c>TimeSpan</c>
    /// defines no <c>%</c> either. This row therefore refuses a temporal one
    /// the day the token lands, instead of letting it emit CS0019 first.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> Operators =
        new(System.StringComparer.Ordinal) { "+", "-", "*", "/", "%", "<", "<=", ">", ">=" };

    /// <summary>
    /// Walks every expression <see cref="ExpressionRootEnumerator"/> enumerates.
    /// That is the executable roots PLUS the <c>verify</c> / <c>proof</c> /
    /// <c>conjecture</c> rows, <c>example</c> values and <c>@Tag(…)</c>
    /// arguments. The question is "what text will be lowered".
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        var roots = ExpressionRootEnumerator.Enumerate(module).ToList();
        if (roots.Count == 0)
            return diagnostics;

        foreach (var root in roots)
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsCandidate))
            {
                switch (site.Node)
                {
                    case BinaryExpr binary:
                    {
                        var (left, right) = ExpressionTypes.ArithmeticOperands(binary, site, analysis);
                        CheckPair(binary, left, right, diagnostics);
                        break;
                    }
                    case UnaryExpr unary:
                        CheckNegation(unary, site.Scope, analysis, diagnostics);
                        break;
                    case RoundedDivisionExpr rounded:
                        CheckRoundedDivision(rounded, site.Scope, analysis, diagnostics);
                        break;
                }
            }
        }

        return diagnostics;
    }

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr binary && Operators.Contains(binary.Operator)
        || node is UnaryExpr { Operator: "-" }
        || node is RoundedDivisionExpr;

    /// <summary>
    /// One binary comparison, from this rule's table. Reachable so a row can be
    /// LOWERED to the <see cref="BinaryExpr"/> its `where` twin is and checked
    /// here, rather than a second copy of the question living beside a row
    /// (#908). <c>ComparisonOperatorAnalyzer</c> is the caller.
    /// </summary>
    internal static void CheckBinary(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        // Through the operand-pair owner, so a target-typed string literal
        // arrives as the scalar it denotes (#794). Its own String type would
        // name a mixup of two types the author never wrote.
        var (left, right) = ExpressionTypes.OperandBaseTypes(node, scope, analysis);
        CheckPair(node, left, right, diagnostics);
    }

    private static void CheckPair(
        BinaryExpr node, string? left, string? right, List<Diagnostic> diagnostics)
    {
        var fit = ExpressionTypes.ClassifyTemporalArithmetic(node.Operator, left, right);
        if (!fit.IsTemporal || fit.Result is not null)
        {
            CheckUnorderableSide(node.Operator, left, right, node.Location, diagnostics);
            return;
        }

        diagnostics.Add(Refuse(
            $"`{left} {node.Operator} {right}`", Remedy(node.Operator, left!, right!), node.Location));
    }

    /// <summary>
    /// The temporal half of <c>ScalarArithmeticAnalyzer.CheckUnorderableSide</c>:
    /// an ORDERING over a temporal name that carries none — a
    /// <c>CalendarDuration</c>, whose months are no count of ticks — is refused
    /// whatever the other side is, including a side nothing types (#908).
    /// </summary>
    private static void CheckUnorderableSide(
        string op, string? left, string? right, SourceLocation location,
        List<Diagnostic> diagnostics)
    {
        if (!ExpressionTypes.IsOrderingOperator(op)) return;
        if (left is not null && right is not null) return;

        var known = left ?? right;
        if (known is null) return;
        if (ExpressionTypes.ClassifyTemporalArithmetic(op, known, known)
            is not { IsTemporal: true, Result: null })
        {
            return;
        }

        diagnostics.Add(Refuse($"`{op}` over a `{known}`", Remedy(op, known, known), location));
    }

    private static void CheckNegation(
        UnaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var operand = BaseTypeOf(node.Operand, scope, analysis);
        if (!ExpressionTypes.IsTemporalBase(operand))
            return;

        diagnostics.Add(Refuse($"`-{operand}`", NegationRemedy(operand!), node.Location));
    }

    /// <summary>
    /// What a negated temporal value should have been. A civil name is a label
    /// rather than a quantity, so the window advice a <c>Duration</c> gets
    /// would send its author to a type the source never mentions — and so
    /// would <c>daysUntil</c>, which only a <c>Date</c> carries.
    /// </summary>
    private static string NegationRemedy(string operand) => operand switch
    {
        "Instant" =>
            "an instant has no negation. Subtract two instants for the window between them",
        "Duration" =>
            "a window is not signed here. Subtract the shorter `Duration` from the longer one",
        "Date" =>
            "a `Date` is a calendar label rather than a quantity, so it has no sign to flip. "
            + "Count days between two `Date` values with `a.daysUntil(b)`",
        _ =>
            $"a `{operand}` is a calendar label rather than a quantity, so it has no sign to "
            + "flip. Subtract two `Instant` values for the window between two points on the "
            + "timeline",
    };

    // `rounded /` carries a rounding mode. Division is refused for every
    // temporal pair, so the mode never gets to matter. It reports through the
    // same code, so an author sees one rule rather than two spellings of it.
    private static void CheckRoundedDivision(
        RoundedDivisionExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var left = BaseTypeOf(node.Left, scope, analysis);
        var right = BaseTypeOf(node.Right, scope, analysis);
        var fit = ExpressionTypes.ClassifyTemporalArithmetic("/", left, right);
        if (!fit.IsTemporal || fit.Result is not null)
            return;

        diagnostics.Add(Refuse(
            $"`{left} / {right}`", Remedy("/", left!, right!), node.Location));
    }

    private static Diagnostic Refuse(string operation, string remedy, SourceLocation location) =>
        new(
            DiagnosticCodes.UndefinedTemporalArithmetic,
            $"{operation} is not an operation this language defines. {remedy}.",
            DiagnosticSeverity.Error,
            location);

    /// <summary>
    /// What the author can write instead, naming the types the author WROTE.
    /// Where a defined row does the job the remedy names it, and following it
    /// lands on a program that compiles.
    /// <para>
    /// Every remedy names a spelling that COMPILES: shifting a calendar label
    /// by months or days is <c>a.plus(span)</c> or <c>a.plusClamping(span)</c>
    /// over a <c>CalendarDuration</c>, and the remedies name those members.
    /// <c>CivilTemporalArithmeticTests.EveryRemedyNamesASpellingThatCompiles</c>
    /// runs each named form rather than reading the sentence.
    /// </para>
    /// <para>
    /// Reaching the timeline FROM a zoneless <c>DateTime</c> is a defined row,
    /// so the remedy for shifting one names it. A <c>Date</c> and a
    /// <c>Time</c> have no way up, and their remedy says so.
    /// </para>
    /// </summary>
    private static string Remedy(string op, string left, string right) => (op, left, right) switch
    {
        ("+", "Duration", "Instant") =>
            "An instant carries the window, not the other way round — write `Instant + Duration`",
        ("-", "Duration", "Instant") =>
            "Subtracting an instant from a window denotes nothing — write `Instant - Duration` "
            + "for the earlier instant, or `Instant - Instant` for the window between two",
        ("+" or "-", "Instant", "Instant") =>
            "Two instants subtract to the `Duration` between them; they do not add",
        // The civil rows come before the general ones, so each names the
        // spelling for ITS domain rather than the list of every defined row.
        ("-", "Date", "Date") =>
            "Two calendar days count the days between them — write `a.daysUntil(b)` for the "
            + "count, which is total and exact",
        ("-", "Time", "Time") =>
            "A `Time` is a clock reading with no date, so the window between two of them is "
            + "not a fixed number of ticks. Subtract two `Instant` values for the window "
            + "between them",
        ("-", "DateTime", "DateTime") =>
            "A `DateTime` carries no zone, so the window between two of them depends on a "
            + "zone nobody wrote. Subtract two `Instant` values for the window between them",
        // A calendar span is nobody's operand. It shifts a label through a
        // MEMBER, because "31 January plus one month" is a policy and an
        // operator has room for one answer (#798). These rows come before the
        // civil ones below, so a pair carrying a span gets the span's advice
        // rather than the label's.
        ("+" or "-", "Date" or "DateTime", "CalendarDuration") =>
            ScalarSlotFit.DescribeCapitalised(left) + " shifts by " + CalendarShiftAdvice,
        ("+" or "-", "CalendarDuration", "Date" or "DateTime") =>
            "The label carries the shift, not the other way round — a `" + right + "` shifts by "
            + CalendarShiftAdvice,
        ("<" or "<=" or ">" or ">=", "CalendarDuration", "CalendarDuration") =>
            "One month and thirty days agree on no date, so two `CalendarDuration` values do "
            + "not order. No comparison of two spans holds for every label they shift",
        ("+" or "-" or "*" or "/" or "%", _, _)
            when left is "CalendarDuration" || right is "CalendarDuration" =>
            CalendarSpanRemedy(op, left, right),
        ("*" or "/" or "%", _, _) when IsCivil(left) || IsCivil(right) =>
            $"{ScalarSlotFit.DescribeCapitalised(CivilOf(left, right))} is a "
            + "position rather than a quantity, and a position does not scale. Scale a "
            + "`Duration` by a whole count instead",
        ("+" or "-", _, _) when IsCivil(left) || IsCivil(right) =>
            CivilShiftRemedy(CivilOf(left, right), OtherOf(left, right)),
        ("*", "Duration", _) or ("*", _, "Duration") =>
            "A window scales by a whole count — write `Duration * Integer`, or `Integer * "
            + "Duration`",
        ("*" or "/" or "%", "Instant", _) or ("*" or "/" or "%", _, "Instant") =>
            "An instant is a point on the timeline and it does not scale. Subtract two instants "
            + "for the window between them",
        ("/" or "%", _, _) =>
            "Dividing a window needs a rounding rule this language does not define. Multiply a "
            + "window by a whole count instead",
        ("<" or "<=" or ">" or ">=", _, _) => ComparisonRemedy(left, right),
        _ =>
            "The defined operations are `Instant + Duration`, `Instant - Duration`, "
            + "`Duration + Duration`, `Duration - Duration`, `Instant - Instant` and "
            + "`Duration * Integer`",
    };

    /// <summary>
    /// What a calendar span DOES, in the half-sentence every row that names one
    /// ends with. Both members are named, because the split between them is the
    /// decision the author has to make.
    /// </summary>
    private const string CalendarShiftAdvice =
        "a `CalendarDuration`, and it shifts through a member rather than an operator because "
        + "\"31 January plus one month\" is a policy: write `a.plus(span)` to refuse the day the "
        + "shifted month does not have, or `a.plusClamping(span)` to take it back to the last "
        + "day it does";

    /// <summary>
    /// What to write instead when one operand is a calendar span and no member
    /// takes the pair. Each arm names only what the program in front of the
    /// author actually has.
    /// </summary>
    private static string CalendarSpanRemedy(string op, string left, string right)
    {
        var other = string.Equals(left, "CalendarDuration", System.StringComparison.Ordinal)
            ? right
            : left;
        if (string.Equals(other, "Time", System.StringComparison.Ordinal))
        {
            return "A `Time` is a clock reading with no calendar, so a `CalendarDuration` does "
                + "not shift it. A `Date` and a `DateTime` carry the calendar a span moves";
        }
        if (op is "*" or "/" or "%")
        {
            return "A calendar span does not scale, because a month is not a fixed number of "
                + "days. State the span you mean with `CalendarDuration.Months(n)`, or with "
                + "`CalendarDuration.Of(years, months, days)`";
        }
        if (string.Equals(other, "CalendarDuration", System.StringComparison.Ordinal))
        {
            return "Two calendar spans do not combine: one month and thirty days agree on no "
                + "date. State the span you mean with `CalendarDuration.Of(years, months, days)`";
        }
        return $"A `CalendarDuration` is a span of calendar months and days, and "
            + $"{ScalarSlotFit.Describe(other)} is not something it combines with. A span shifts a "
            + "calendar label, through `a.plus(span)` or `a.plusClamping(span)`";
    }

    private static bool IsCivil(string baseType) =>
        baseType is "Date" or "Time" or "DateTime";

    /// <summary>The civil operand of a pair that has one, preferring the left
    /// so a civil pair names the type the author wrote first.</summary>
    private static string CivilOf(string left, string right) => IsCivil(left) ? left : right;

    private static string OtherOf(string left, string right) => IsCivil(left) ? right : left;

    /// <summary>
    /// What to write instead of shifting a calendar label, by what the OTHER
    /// operand is. One catch-all here named <c>Date</c>, <c>daysUntil</c> and
    /// <c>CalendarDuration</c> to every author, including the one who wrote
    /// <c>Time + Integer</c> — a program with no `Date` in it, over a receiver
    /// that carries no `daysUntil`, pointed at a type nothing can spell. A
    /// remedy that is false of the program it refuses is worse than none, and
    /// this code is not overridable.
    /// </summary>
    private static string CivilShiftRemedy(string civil, string other)
    {
        if (string.Equals(other, "Duration", System.StringComparison.Ordinal))
        {
            // A `DateTime` has a way up (#797) and the other two labels do not,
            // so each remedy names what its own receiver can actually write.
            return string.Equals(civil, "DateTime", System.StringComparison.Ordinal)
                ? "A `DateTime` is not on the timeline, so an exact window does not shift it. "
                    + "Convert the label with `.at(zone)` — or `.atEarlier(zone)` / "
                    + "`.atLater(zone)` — and add the `Duration` to that `Instant`. Month and "
                    + "day arithmetic is `a.plus(span)` or `a.plusClamping(span)` over a "
                    + "`CalendarDuration`"
                : string.Equals(civil, "Date", System.StringComparison.Ordinal)
                    ? "A `Date` is not on the timeline, so an exact window does not shift it. "
                        + "Add the `Duration` to an `Instant` instead — this language defines no "
                        + "conversion up from a `Date`. Month and day arithmetic is "
                        + "`a.plus(span)` or `a.plusClamping(span)` over a `CalendarDuration`"
                    : $"{ScalarSlotFit.DescribeCapitalised(civil)} is not on the timeline, so an "
                        + "exact window does not shift it. Add the `Duration` to an `Instant` "
                        + $"instead — this language defines no conversion up from a `{civil}`";
        }
        if (IsCivil(other) || string.Equals(other, "Instant", System.StringComparison.Ordinal))
        {
            return $"{ScalarSlotFit.DescribeCapitalised(civil)} and {ScalarSlotFit.Describe(other)} "
                + "are positions rather than quantities, and this language defines no arithmetic "
                + "over two of them. Subtract two `Instant` values for the window between two "
                + "points on the timeline";
        }
        if (ScalarSlotFit.IsNumeric(other))
        {
            return string.Equals(civil, "Date", System.StringComparison.Ordinal)
                ? "A `Date` does not shift by a bare number — \"31 January plus one month\" has "
                    + "no day count. Count days between two `Date` values with `a.daysUntil(b)`; "
                    + "shifting one is `a.plus(span)` or `a.plusClamping(span)` over a "
                    + "`CalendarDuration`"
                : $"{ScalarSlotFit.DescribeCapitalised(civil)} does not shift by a bare number, "
                    + "and this language defines no operation over the two";
        }
        return $"{ScalarSlotFit.DescribeCapitalised(civil)} is a calendar label and "
            + $"{ScalarSlotFit.Describe(other)} is not a quantity it shifts by. This language defines "
            + "no operation over the two";
    }

    /// <summary>
    /// What to compare instead, naming the types the author WROTE. A zoneless
    /// <c>DateTime</c> reaches this table against a <c>Duration</c>, and no
    /// instant is written there. So the remedy must not name one.
    /// <para>
    /// The named type is always a temporal operand, which is why the advice
    /// LANDS. Every name <see cref="ExpressionTypes.IsTemporalBase"/> holds
    /// orders against itself as a defined row. Naming the other operand could
    /// advise a comparison the host refuses, such as two <c>Uuid</c> values.
    /// </para>
    /// </summary>
    private static string ComparisonRemedy(string left, string right)
    {
        var leftTemporal = ExpressionTypes.IsTemporalBase(left);
        if (leftTemporal && ExpressionTypes.IsTemporalBase(right))
        {
            return $"{ScalarSlotFit.DescribeCapitalised(left)} and {ScalarSlotFit.Describe(right)} are "
                + $"not on one scale. Compare two `{left}` values, or two `{right}` values";
        }
        var temporal = leftTemporal ? left : right;
        var other = leftTemporal ? right : left;
        return $"{ScalarSlotFit.DescribeCapitalised(temporal)} and {ScalarSlotFit.Describe(other)} "
            + $"are not on one scale. Compare two `{temporal}` values";
    }


    private static string? BaseTypeOf(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var declared = ExpressionTypes.ResolveDeclaredType(node, scope, analysis);
        return declared is null ? null : analysis.ResolveBaseTypeName(declared);
    }
}
