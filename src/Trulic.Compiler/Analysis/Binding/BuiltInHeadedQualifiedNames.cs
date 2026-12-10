using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Binding;

internal static class BuiltInHeadedQualifiedNames
{
    internal static IReadOnlyCollection<ValueHeadedQualifiedNames.Site> Collect(
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        var sites = new HashSet<ValueHeadedQualifiedNames.Site>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var bound = HirReader.After.Collect(root, analysis, static node =>
                node is QualifiedIdentifierExpr or CallExpr or MatchExpr);
            if (bound.Count == 0) continue;

            var byNode = new Dictionary<AstNode, BoundSite>(RejectionSites.ReferenceComparer<AstNode>.Instance);
            foreach (var site in bound) byNode[site.Node] = site;
            Walk(bound[0].Root, bound[0], byNode, analysis, sites);
        }
        return sites;
    }

    private static void Walk(
        AstNode node,
        BoundSite enclosing,
        IReadOnlyDictionary<AstNode, BoundSite> byNode,
        ModuleAnalysis analysis,
        HashSet<ValueHeadedQualifiedNames.Site> sites)
    {
        if (byNode.TryGetValue(node, out var here)) enclosing = here;

        if (node is QualifiedIdentifierExpr { Parts.Count: 2 } path
            && SymbolTable.IsBuiltInTypeName(path.Parts[0])
            && HeadIsTheBuiltIn(path, enclosing, analysis))
        {
            sites.Add(new ValueHeadedQualifiedNames.Site(path.Location, path.End, path.Parts[0]));
        }

        foreach (var child in AstWalk.Children(node))
        {
            if (node is CallExpr { Target: QualifiedIdentifierExpr target } && ReferenceEquals(child, target)
                && ColorColorCalls.TwoReadings(
                    target,
                    enclosing.Types.TryGetValue(target.Parts[0], out var headType) ? headType : null,
                    analysis) != ColorColorCalls.StaticMember.None)
                continue;
            Walk(child, enclosing, byNode, analysis, sites);
        }
    }

    private static bool HeadIsTheBuiltIn(
        QualifiedIdentifierExpr path, BoundSite site, ModuleAnalysis analysis)
    {
        var head = path.Parts[0];
        if (site.Binders.Contains(head)
            && !(site.Scope.TryGetValue(head, out var type) && type == head))
        {
            return false;
        }
        return !ClaimedByFunction(path, analysis);
    }

    internal static bool ClaimedByFunction(QualifiedIdentifierExpr path, ModuleAnalysis analysis) =>
        analysis.CallParameterSlots(path) is not null;
}
