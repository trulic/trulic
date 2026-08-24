using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses arithmetic and ordering over <c>Instant</c> and <c>Duration</c>
/// that §3.1 does not define (#675).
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
/// <para>Positive determination on BOTH operands. An operand the binder cannot
/// type declines, because over-fire is the expensive failure for a
/// non-overridable error.</para>
/// </summary>
public static class TemporalArithmeticAnalyzer
{
    /// <summary>
    /// The operators this rule answers for. Equality is deliberately absent.
    /// <c>==</c> lowers through <c>TrulicEquality.AreEqual</c>, one mechanism
    /// for every type. A temporal operand raises no question there.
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
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        var diagnostics = new List<Diagnostic>();
        var roots = ExpressionRootEnumerator.Enumerate(module).ToList();
        if (roots.Count == 0)
            return diagnostics;

        var analysis = ModuleAnalysis.Build(module, allModules);
        foreach (var root in roots)
        {
            foreach (var site in BoundSites.Collect(
                root.Node, root.Scope, analysis, [], IsCandidate))
            {
                switch (site.Node)
                {
                    case BinaryExpr binary:
                        CheckBinary(binary, site.Scope, analysis, diagnostics);
                        break;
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

    private static void CheckBinary(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        // Through the operand-pair owner, so a target-typed string literal
        // arrives as the scalar it denotes (#794). Its own String type would
        // name a mixup of two types the author never wrote.
        var (left, right) = ExpressionTypes.OperandBaseTypes(node, scope, analysis);
        var fit = ExpressionTypes.ClassifyTemporalArithmetic(node.Operator, left, right);
        if (!fit.IsTemporal || fit.Result is not null)
            return;

        diagnostics.Add(Refuse(
            $"`{left} {node.Operator} {right}`", Remedy(node.Operator, left!, right!), node.Location));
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

        diagnostics.Add(Refuse(
            $"`-{operand}`",
            operand == "Instant"
                ? "an instant has no negation. Subtract two instants for the window between them"
                : "a window is not signed here. Subtract the shorter `Duration` from the longer one",
            node.Location));
    }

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
    /// What the author can write instead. Each remedy is a defined row of the
    /// same table, so following it lands on a program that compiles.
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
    /// What to compare instead, naming the types the author WROTE. A zoneless
    /// <c>DateTime</c> reaches this table against a <c>Duration</c>, and no
    /// instant is written there. So the remedy must not name one.
    /// <para>
    /// The named type is always a temporal operand, which is why the advice
    /// LANDS. <c>Instant</c> and <c>Duration</c> each order against themselves
    /// as a defined row. Naming the other operand could advise a comparison the
    /// host refuses, such as two <c>Uuid</c> values.
    /// </para>
    /// </summary>
    private static string ComparisonRemedy(string left, string right)
    {
        var leftTemporal = ExpressionTypes.IsTemporalBase(left);
        if (leftTemporal && ExpressionTypes.IsTemporalBase(right))
        {
            return $"{Article(left, capital: true)} `{left}` and {Article(right)} `{right}` are "
                + $"not on one scale. Compare two `{left}` values, or two `{right}` values";
        }
        var temporal = leftTemporal ? left : right;
        var other = leftTemporal ? right : left;
        return $"{Article(temporal, capital: true)} `{temporal}` and {Article(other)} `{other}` "
            + $"are not on one scale. Compare two `{temporal}` values";
    }

    private static string Article(string typeName, bool capital = false)
    {
        var vowel = typeName.Length > 0 && "AEIOU".IndexOf(typeName[0]) >= 0;
        return capital ? (vowel ? "An" : "A") : (vowel ? "an" : "a");
    }

    private static string? BaseTypeOf(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var declared = ExpressionTypes.ResolveDeclaredType(node, scope, analysis);
        return declared is null ? null : analysis.ResolveBaseTypeName(declared);
    }
}
