using System.Collections.Generic;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis.Binding;

internal static class BuiltInHeadedQualifiedNames
{
    internal static IReadOnlyCollection<ValueHeadedQualifiedNames.Site> Collect(
        ParsedModule module,
        ModuleAnalysis analysis)
    {
        var sites = new HashSet<ValueHeadedQualifiedNames.Site>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var bound = HirReader.After.Collect(root, analysis, static node =>
                node is QualifiedNameExpressionSyntax or CallExpressionSyntax or MatchExpressionSyntax
                    or TableExpressionSyntax or CasePatternSyntax or CasePayloadPatternSyntax);
            if (bound.Count == 0) continue;

            var byNode = new Dictionary<SyntaxView, BoundSite>();
            foreach (var site in bound) byNode[site.Node] = site;
            Walk(bound[0].Root, bound[0], byNode, analysis, sites);
        }
        return sites;
    }

    private static void Walk(
        SyntaxView node,
        BoundSite enclosing,
        IReadOnlyDictionary<SyntaxView, BoundSite> byNode,
        ModuleAnalysis analysis,
        HashSet<ValueHeadedQualifiedNames.Site> sites)
    {
        if (byNode.TryGetValue(node, out var here)) enclosing = here;

        if (node is QualifiedNameExpressionSyntax { Parts.Count: 2 } path
            && SymbolTable.IsBuiltInTypeName(path.Parts[0])
            && HeadIsTheBuiltIn(path, enclosing, analysis))
        {
            sites.Add(new ValueHeadedQualifiedNames.Site(path.Location, path.End, path.Parts[0]));
        }
        else if (node is CasePatternSyntax { Parts.Count: 2 } casePath
            && SymbolTable.IsBuiltInTypeName(casePath.Parts[0])
            && HeadIsTheBuiltIn(casePath.Parts, enclosing, analysis))
        {
            sites.Add(new ValueHeadedQualifiedNames.Site(casePath.Location, casePath.End, casePath.Parts[0]));
        }

        foreach (var child in SyntaxWalk.Children(node))
        {
            if (node is CallExpressionSyntax { Target: QualifiedNameExpressionSyntax target } && child.Equals(target)
                && ColorColorCalls.TwoReadings(
                    target,
                    ScopeType.In(target.Parts[0], enclosing.Types, enclosing.BoundTypes),
                    analysis) != ColorColorCalls.StaticMember.None)
                continue;
            Walk(child, enclosing, byNode, analysis, sites);
        }
    }

    private static bool HeadIsTheBuiltIn(
        QualifiedNameExpressionSyntax path, BoundSite site, ModuleAnalysis analysis)
    {
        var head = path.Parts[0];
        if (site.Binders.Contains(head)
            && !(site.Scope.TryGetValue(head, out var type) && type == head))
        {
            return false;
        }
        return !ClaimedByFunction(path, analysis);
    }

    private static bool HeadIsTheBuiltIn(
        IReadOnlyList<string> parts, BoundSite site, ModuleAnalysis analysis)
    {
        var head = parts[0];
        if (site.Binders.Contains(head)
            && !(site.Scope.TryGetValue(head, out var type) && type == head))
        {
            return false;
        }
        return !analysis.HasCallParameterSlots(parts);
    }

    internal static bool ClaimedByFunction(QualifiedNameExpressionSyntax path, ModuleAnalysis analysis) =>
        analysis.CallParameterSlots(path) is not null;
}
