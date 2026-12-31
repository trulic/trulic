using System.ComponentModel;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

[Description("A call that must return a value for the assertion to apply.")]
public sealed record ClaimDomainCall(
    [property: Description("The qualified name of the function or command.")]
    string Target,
    [property: DocRange(1), Description("The assertion number within the block, from one.")]
    int Row,
    [property: DocRange(1), Description("The source line of the call, from one.")]
    int Line,
    [property: DocRange(1), Description("The source column of the call, from one.")]
    int Column);

internal static class ClaimDomain
{
    internal static Dictionary<(string Owner, int Line, int Column), IReadOnlyList<ClaimDomainCall>> Index(AnalysisResult analysis)
    {
        var index = new Dictionary<(string, int, int), IReadOnlyList<ClaimDomainCall>>();
        foreach (var module in analysis.Hir)
        foreach (var decl in module.Declarations)
        {
            foreach (var block in decl.Claims)
            {
                var owner = $"{module.Name}.{decl.Name}";
                index[(owner, block.Location.Line, block.Location.Column)] =
                    NarrowedBy(module, block, owner, decl as BoundFunctionDecl);
            }
        }
        return index;
    }

    internal static IReadOnlyList<ClaimDomainCall> NarrowedBy(
        BoundModule module, BoundForall block, string owner, BoundFunctionDecl? function) =>
        [.. block.Rows.SelectMany((row, index) => Narrowing(module, row, owner, function).Select(call =>
            new ClaimDomainCall(call.Target, index + 1, call.Node.Location.Line, call.Node.Location.Column)))];

    /// <summary>The calls that must return for the comparison in <paramref name="row"/>, even when a filter proves they
    /// always do. The row itself stands for its application of the owner.</summary>
    internal static IEnumerable<(string Target, BoundNode Node)> Narrowing(
        BoundModule module, BoundVerifyRow row, string owner, BoundFunctionDecl? function)
    {
        if (!row.IsLaw && !row.Expectation.ObservesRejection)
        {
            if (function?.EffectiveRejects is not null) yield return (owner, row);
            else if (row.CalledTransition is { } command) yield return ($"{owner}.{command}", row);
        }

        var nodes = HirWalk.EvaluatedDescendantsAndSelf(row).ToList();
        var handled = new HashSet<BoundExpr>(nodes.OfType<BoundMatch>().Where(m => m.Handled is not null)
            .Select(m => HirBinder.Unwrap(m.Subject)), SameSyntax.Instance);
        foreach (var node in nodes.OfType<BoundExpr>())
        {
            if (node is BoundCall application && HirBinder.Unwrap(application.Callee) is BoundIt subject)
                handled.Add(subject);
            if (handled.Contains(node)) continue;
            if ((node is BoundIt || node is BoundCall { Callee: var head } && HirBinder.Unwrap(head) is BoundIt)
                && function?.EffectiveRejects is not null)
                yield return (owner, node);
            else if (node is BoundCall { Target: BoundDeclarationSymbol target } call
                && module.Analysis.FunctionIn(target.Module, target.Name) is { } callee
                && ExternContracts.GetEffectiveRejects(callee.Declaration) is not null)
                yield return ($"{target.Module}.{target.Name}", call);
        }
    }
}
