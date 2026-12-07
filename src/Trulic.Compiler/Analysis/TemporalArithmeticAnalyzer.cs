using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class TemporalArithmeticAnalyzer
{
    private static readonly HashSet<string> Operators =
        new(System.StringComparer.Ordinal) { "+", "-", "*", "/", "%", "<", "<=", ">", ">=" };

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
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
                    case RoundedExpr rounded:
                        CheckRounded(rounded, site.Scope, analysis, diagnostics);
                        break;
                }
            }
        }

        return diagnostics;
    }

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr binary && Operators.Contains(binary.Operator)
        || node is UnaryExpr { Operator: "-" }
        || node is RoundedExpr;

    internal static void CheckBinary(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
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
            TypeProse.Operation(node.Operator, left!, right!), Remedy(node.Operator, left!, right!), node.Location));
    }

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

        diagnostics.Add(Refuse(
            $"`{op}` over {MapEntry.DescribeName(known) ?? $"a `{known}`"}", Remedy(op, known, known), location));
    }

    private static void CheckNegation(
        UnaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var operand = ExpressionTypes.BaseTypeOf(node.Operand, scope, analysis);
        if (!ExpressionTypes.IsTemporalBase(operand))
            return;

        diagnostics.Add(Refuse($"`-{operand}`", NegationRemedy(operand!), node.Location));
    }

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

    private static void CheckRounded(
        RoundedExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var operand = ExpressionTypes.BaseTypeOf(node.Operand, scope, analysis);
        if (!ExpressionTypes.IsTemporalBase(operand))
            return;

        diagnostics.Add(Refuse(
            $"`{Rounding.Suffix(node)}` over a `{operand}`",
            $"a `{operand}` is not a number, so it has no decimal places to round",
            node.Location));
    }

    private static Diagnostic Refuse(string operation, string remedy, SourceLocation location) =>
        new(
            DiagnosticCodes.UndefinedTemporalArithmetic,
            $"{operation} is not an operation this language defines. {TypeProse.Capitalised(remedy)}.",
            DiagnosticSeverity.Error,
            location);

    private static string Remedy(string op, string left, string right) => (op, left, right) switch
    {
        ("+", "Duration", "Instant") =>
            "An instant carries the window, not the other way round — write `Instant + Duration`",
        ("-", "Duration", "Instant") =>
            "Subtracting an instant from a window denotes nothing — write `Instant - Duration` "
            + "for the earlier instant, or `Instant - Instant` for the window between two",
        ("+" or "-", "Instant", "Instant") =>
            "Two instants subtract to the `Duration` between them; they do not add",
        ("-", "Date", "Date") =>
            "Two calendar days count the days between them — write `a.daysUntil(b)` for the "
            + "count, which is total and exact",
        ("-", "Time", "Time") =>
            "A `Time` is a clock reading with no date, so the window between two of them is "
            + "not a fixed number of ticks. Subtract two `Instant` values for the window "
            + "between them",
        ("-", "LocalDateTime", "LocalDateTime") =>
            "A `LocalDateTime` carries no zone, so the window between two of them depends on a "
            + "zone nobody wrote. Subtract two `Instant` values for the window between them",
        ("+" or "-", "Date" or "LocalDateTime", "CalendarDuration") =>
            TypeProse.DescribeCapitalised(left) + " shifts by " + CalendarShiftAdvice,
        ("+" or "-", "CalendarDuration", "Date" or "LocalDateTime") =>
            "The label carries the shift, not the other way round — a `" + right + "` shifts by "
            + CalendarShiftAdvice,
        ("<" or "<=" or ">" or ">=", "CalendarDuration", "CalendarDuration") =>
            "One month and thirty days agree on no date, so two `CalendarDuration` values do "
            + "not order. No comparison of two spans holds for every label they shift",
        ("+" or "-" or "*" or "/" or "%", _, _)
            when left is "CalendarDuration" || right is "CalendarDuration" =>
            CalendarSpanRemedy(op, left, right),
        ("*" or "/" or "%", _, _) when IsCivil(left) || IsCivil(right) =>
            $"{TypeProse.DescribeCapitalised(CivilOf(left, right))} is a "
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

    private const string CalendarShiftAdvice =
        "a `CalendarDuration`, and it shifts through a member rather than an operator because "
        + "\"31 January plus one month\" is a policy: write `a.plus(span)` to refuse the day the "
        + "shifted month does not have, or `a.plusClamping(span)` to take it back to the last "
        + "day it does";

    private static string CalendarSpanRemedy(string op, string left, string right)
    {
        var other = string.Equals(left, "CalendarDuration", System.StringComparison.Ordinal)
            ? right
            : left;
        if (string.Equals(other, "Time", System.StringComparison.Ordinal))
        {
            return "A `Time` is a clock reading with no calendar, so a `CalendarDuration` does "
                + "not shift it. A `Date` and a `LocalDateTime` carry the calendar a span moves";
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
            + $"{TypeProse.Describe(other)} is not something it combines with. A span shifts a "
            + "calendar label, through `a.plus(span)` or `a.plusClamping(span)`";
    }

    private static bool IsCivil(string baseType) =>
        baseType is "Date" or "Time" or "LocalDateTime";

    private static string CivilOf(string left, string right) => IsCivil(left) ? left : right;

    private static string OtherOf(string left, string right) => IsCivil(left) ? right : left;

    private static string CivilShiftRemedy(string civil, string other)
    {
        if (string.Equals(other, "Duration", System.StringComparison.Ordinal))
        {
            return string.Equals(civil, "LocalDateTime", System.StringComparison.Ordinal)
                ? "A `LocalDateTime` is not on the timeline, so an exact window does not shift it. "
                    + "Convert the label with `.at(zone)` — or `.atEarlier(zone)` / "
                    + "`.atLater(zone)` — and add the `Duration` to that `Instant`. Month and "
                    + "day arithmetic is `a.plus(span)` or `a.plusClamping(span)` over a "
                    + "`CalendarDuration`"
                : string.Equals(civil, "Date", System.StringComparison.Ordinal)
                    ? "A `Date` is not on the timeline, so an exact window does not shift it. "
                        + "Add the `Duration` to an `Instant` instead — this language defines no "
                        + "conversion up from a `Date`. Month and day arithmetic is "
                        + "`a.plus(span)` or `a.plusClamping(span)` over a `CalendarDuration`"
                    : $"{TypeProse.DescribeCapitalised(civil)} is not on the timeline, so an "
                        + "exact window does not shift it. Add the `Duration` to an `Instant` "
                        + $"instead — this language defines no conversion up from a `{civil}`";
        }
        if (IsCivil(other) || string.Equals(other, "Instant", System.StringComparison.Ordinal))
        {
            return $"{TypeProse.DescribeCapitalised(civil)} and {TypeProse.Describe(other)} "
                + "are positions rather than quantities, and this language defines no arithmetic "
                + "over two of them. Subtract two `Instant` values for the window between two "
                + "points on the timeline";
        }
        if (ConversionLattice.IsNumeric(other))
        {
            return string.Equals(civil, "Date", System.StringComparison.Ordinal)
                ? "A `Date` does not shift by a bare number — \"31 January plus one month\" has "
                    + "no day count. Count days between two `Date` values with `a.daysUntil(b)`; "
                    + "shifting one is `a.plus(span)` or `a.plusClamping(span)` over a "
                    + "`CalendarDuration`"
                : $"{TypeProse.DescribeCapitalised(civil)} does not shift by a bare number, "
                    + "and this language defines no operation over the two";
        }
        return $"{TypeProse.DescribeCapitalised(civil)} is a calendar label and "
            + $"{TypeProse.Describe(other)} is not a quantity it shifts by. This language defines "
            + "no operation over the two";
    }

    private static string ComparisonRemedy(string left, string right)
    {
        var leftTemporal = ExpressionTypes.IsTemporalBase(left);
        if (leftTemporal && ExpressionTypes.IsTemporalBase(right))
        {
            return $"{TypeProse.DescribeCapitalised(left)} and {TypeProse.Describe(right)} are "
                + $"not on one scale. Compare two `{left}` values, or two `{right}` values";
        }
        var temporal = leftTemporal ? left : right;
        var other = leftTemporal ? right : left;
        return $"{TypeProse.DescribeCapitalised(temporal)} and {TypeProse.Describe(other)} "
            + $"are not on one scale. Compare two `{temporal}` values";
    }

}
