using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The reads of a capability under a root. A read is the HEAD of a reference:
/// <c>Moment</c> alone, <c>Moment.in(zone)</c> over an identifier, and
/// <c>CauseId.text</c>, which the parser spells as one dotted name. A head
/// counts only where the binder's scope at that site does not bind the name
/// (<see cref="BoundSite.Binders"/>), so an arm, row, lambda or <c>let</c>
/// binder spelled like the capability shadows it.
/// </summary>
internal static class CapabilityReads
{
    private static readonly IReadOnlyDictionary<string, string> NoScope =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public static IEnumerable<(string Name, AstNode Site)> Under(
        AstNode? root, IReadOnlyCollection<string> capabilities, ModuleAnalysis analysis)
    {
        if (root is null || capabilities.Count == 0) yield break;
        var capSet = new HashSet<string>(capabilities, StringComparer.Ordinal);
        var sites = BoundSites.Collect(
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
