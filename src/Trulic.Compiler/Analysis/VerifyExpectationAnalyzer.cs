using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Enforces ADR-0012's <c>is { … }</c> expectation surface: an assertion about a
/// single field uses the colon binder (<c>Total: &gt; 30.00</c>), and only a
/// whole-subject predicate stays a bare Boolean expression
/// (<c>Items.contains(x)</c>). A colon-less field comparison
/// (<c>Total &gt; 30.00</c>) — a top-level comparison whose left operand is a
/// bare field path — is flagged as
/// <see cref="DiagnosticCodes.ColonlessFieldComparison"/> (TRULIC2068);
/// <see cref="CollectColonlessSites"/> feeds the same locations to
/// <c>compile fix</c>, which inserts the colon.
/// </summary>
public static class VerifyExpectationAnalyzer
{
    /// <summary>A colon-less field comparison: <see cref="Item"/> is the offending
    /// pattern item and <see cref="FieldPath"/> the comparison's left operand,
    /// whose end position is where <c>compile fix</c> inserts the colon.</summary>
    public sealed record Site(VerifyPatternItem Item, AstNode FieldPath);

    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module)
    {
        foreach (var site in CollectColonlessSites(module))
        {
            var path = PathText(site.FieldPath);
            yield return new Diagnostic(
                DiagnosticCodes.ColonlessFieldComparison,
                $"Field expectation '{path}' uses a colon-less comparison; bind it with a colon: "
                + $"'{path}: {ComparisonText(site.Item.Predicate!)}'. The colon is the single field binder; "
                + "only a whole-subject predicate stays bare (ADR-0012).",
                DiagnosticSeverity.Error,
                site.Item.Location);
        }
    }

    /// <summary>Every colon-less field comparison in the module's verify blocks,
    /// in declaration order. Shared by <see cref="Analyze"/> and the
    /// <c>compile fix</c> colon-insertion rewrite.</summary>
    public static IReadOnlyList<Site> CollectColonlessSites(ModuleDecl module)
    {
        var sites = new List<Site>();
        foreach (var item in PatternItems(module))
        {
            if (item.ColonBound || item.Predicate is null)
                continue;
            if (item.Predicate is BinaryExpr cmp && IsComparison(cmp.Operator) && IsFieldPath(cmp.Left))
                sites.Add(new Site(item, cmp.Left));
        }
        return sites;
    }

    private static IEnumerable<VerifyPatternItem> PatternItems(ModuleDecl module)
    {
        foreach (var block in AllVerifyBlocks(module))
            foreach (var assertion in block.Assertions)
                if (assertion.Expected.PatternItems is { } items)
                    foreach (var item in items)
                        yield return item;
    }

    private static IEnumerable<VerifyBlock> AllVerifyBlocks(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                    foreach (var b in fn.VerifyBlocks) yield return b;
                    break;
                case TypeAliasDecl a:
                    foreach (var b in a.VerifyBlocks) yield return b;
                    break;
                case ShapeDecl s when s.Transitions is not null:
                    foreach (var b in s.Transitions.VerifyBlocks) yield return b;
                    break;
                case EntityDecl e when e.Transitions is not null:
                    foreach (var b in e.Transitions.VerifyBlocks) yield return b;
                    break;
                case UnionDecl u when u.Transitions is not null:
                    foreach (var b in u.Transitions.VerifyBlocks) yield return b;
                    break;
                case ProjectionDecl p:
                    foreach (var b in p.VerifyBlocks) yield return b;
                    break;
            }
        }
    }

    private static bool IsComparison(string op) =>
        op is "<" or ">" or "<=" or ">=" or "==" or "!=";

    /// <summary>A bare field path — an identifier or a dotted name with no calls,
    /// indices, or operators. This is what distinguishes a single-field
    /// comparison (<c>Total &gt; 30</c>, migrated) from a whole-subject predicate
    /// (<c>Items.contains(x)</c>, left bare).</summary>
    private static bool IsFieldPath(AstNode node) => node switch
    {
        IdentifierExpr id => id.Name != "_",
        QualifiedIdentifierExpr => true,
        _ => false,
    };

    private static string PathText(AstNode node) => node switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        _ => "<field>",
    };

    private static string ComparisonText(AstNode predicate) =>
        predicate is BinaryExpr cmp
            ? $"{cmp.Operator} {CodeGen.TrulicExpressionFormatter.Format(cmp.Right)}"
            : "…";
}
