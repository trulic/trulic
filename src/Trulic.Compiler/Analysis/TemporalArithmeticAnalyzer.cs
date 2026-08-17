using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses arithmetic and ordering over <c>DateTime</c> and <c>Duration</c>
/// that §3.1 does not define (#675).
///
/// <para>The table is <see cref="ExpressionTypes.ClassifyTemporalArithmetic"/>,
/// which the binder also types from. One owner, so the type a consumer reads
/// and the refusal an author sees cannot disagree. A rule of its own here would
/// be a second reading of the same question.</para>
///
/// <para>Refusing is what this rule buys, and each refused shape fails
/// differently without it. <c>Duration * Integer</c> COMPILES. C# converts the
/// <c>long</c> to a <c>double</c> implicitly, and <c>TimeSpan</c> defines
/// <c>operator *(TimeSpan, double)</c>. The value survives an unstated
/// conversion. <c>Duration + DateTime</c>, <c>Duration - DateTime</c> and
/// <c>Duration + Integer</c> reach the author as CS0019 from generated code.
/// That names a C# type nothing in the source spells. Both are answers the
/// language never gave.</para>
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
        var left = BaseTypeOf(node.Left, scope, analysis);
        var right = BaseTypeOf(node.Right, scope, analysis);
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
            operand == "DateTime"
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
        ("+", "Duration", "DateTime") =>
            "An instant carries the window, not the other way round — write `DateTime + Duration`",
        ("-", "Duration", "DateTime") =>
            "Subtracting an instant from a window denotes nothing — write `DateTime - Duration` "
            + "for the earlier instant, or `DateTime - DateTime` for the window between two",
        ("+" or "-", "DateTime", "DateTime") =>
            "Two instants subtract to the `Duration` between them; they do not add",
        ("*" or "/" or "%", _, _) =>
            "Scaling a window needs a unit rule this language does not define (#675). "
            + "Add or subtract `Duration` values instead",
        ("<" or "<=" or ">" or ">=", _, _) =>
            "An instant and a window are not on one scale. Compare two `DateTime` values, "
            + "or two `Duration` values",
        _ =>
            "The defined operations are `DateTime + Duration`, `DateTime - Duration`, "
            + "`Duration + Duration`, `Duration - Duration` and `DateTime - DateTime`",
    };

    private static string? BaseTypeOf(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var declared = ExpressionTypes.ResolveDeclaredType(node, scope, analysis);
        return declared is null ? null : analysis.ResolveBaseTypeName(declared);
    }
}
