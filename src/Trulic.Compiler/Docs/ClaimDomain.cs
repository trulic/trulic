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
            var blocks = decl switch
            {
                BoundFunctionDecl fn => fn.Forall,
                BoundUnionDecl { Transitions: { } t } => t.Forall,
                BoundRecordDecl { Transitions: { } t } => t.Forall,
                _ => [],
            };
            foreach (var block in blocks)
            {
                var owner = $"{module.Name}.{decl.Name}";
                index[(owner, block.Location.Line, block.Location.Column)] =
                    NarrowedBy(module, block, owner, decl as BoundFunctionDecl);
            }
        }
        return index;
    }

    // Describe the calls that must return for a value comparison, even when a filter proves they always do.
    internal static IReadOnlyList<ClaimDomainCall> NarrowedBy(
        BoundModule module, BoundForall block, string owner, BoundFunctionDecl? function)
    {
        var calls = new List<ClaimDomainCall>();
        for (var index = 0; index < block.Rows.Length; index++)
        {
            var row = block.Rows[index];
            void Add(string target, BoundNode node) =>
                calls.Add(new(target, index + 1, node.Location.Line, node.Location.Column));

            if (!row.IsLaw && !row.Expectation.ObservesRejection)
            {
                if (function?.EffectiveRejects is not null) Add(owner, row);
                else if (row.CalledTransition is { } command) Add($"{owner}.{command}", row);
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
                    Add(owner, node);
                else if (node is BoundCall { Target: BoundDeclarationSymbol target } call
                    && module.Analysis.FunctionIn(target.Module, target.Name) is { } callee
                    && ExternContracts.GetEffectiveRejects(callee.Declaration) is not null)
                    Add($"{target.Module}.{target.Name}", call);
            }
        }
        return calls;
    }
}
