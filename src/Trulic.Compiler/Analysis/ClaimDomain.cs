using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public sealed record ClaimDomainCall(string Target, int Row, int Line, int Column);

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

            if (!row.IsLaw && !row.Expectation.NeverRejects && row.Expectation.Rejects is null)
            {
                if (function?.EffectiveRejects is not null) Add(owner, row);
                else if (row.CalledTransition is { } command) Add($"{owner}.{command}", row);
            }

            var nodes = HirWalk.EvaluatedDescendantsAndSelf(row).ToList();
            var handled = new HashSet<BoundExpr>(nodes.OfType<BoundMatch>().Where(m => m.Handled is not null)
                .Select(m => HirBinder.Unwrap(m.Subject)), SameSyntax.Instance);
            foreach (var call in nodes.OfType<BoundCall>())
            {
                if (handled.Contains(call)) continue;
                if (HirBinder.Unwrap(call.Callee) is BoundIt && function?.EffectiveRejects is not null)
                    Add(owner, call);
                else if (call.Target is BoundDeclarationSymbol target
                    && module.Analysis.FunctionIn(target.Module, target.Name) is { } callee
                    && ExternContracts.GetEffectiveRejects(callee.Declaration) is not null)
                    Add($"{target.Module}.{target.Name}", call);
            }
        }
        return calls;
    }
}
