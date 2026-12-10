using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Binding;

internal static class CapabilityReads
{
    private static readonly IReadOnlyDictionary<string, string> NoScope =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public static IEnumerable<(string Name, AstNode Site)> Under(
        AstNode? root, IReadOnlyCollection<string> capabilities, ModuleAnalysis analysis)
    {
        if (root is null || capabilities.Count == 0) yield break;
        var capSet = new HashSet<string>(capabilities, StringComparer.Ordinal);
        var sites = HirReader.After.Collect(
            root, NoScope, analysis, Array.Empty<PathGuard>(),
            node => node is IdentifierExpr or QualifiedIdentifierExpr);
        foreach (var site in sites)
        {
            var head = site.Node switch
            {
                IdentifierExpr id => id.Name,
                QualifiedIdentifierExpr { Parts.Count: > 0 } q => q.Parts[0],
                _ => null,
            };
            if (head is not null && capSet.Contains(head) && !site.Binders.Contains(head))
                yield return (head, site.Node);
        }
    }
}
