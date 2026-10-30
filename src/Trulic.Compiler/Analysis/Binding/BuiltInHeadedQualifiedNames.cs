using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Two-segment paths whose head is the built-in type it spells. No value binds
/// the head at the site unless the value's type is that built-in (Color Color),
/// and no function claims the spelling (#706, #976).
/// <para>
/// A match-arm pattern is no <see cref="BoundSites"/> site, so a path in one
/// takes the enclosing site's answer. A call target that
/// <see cref="ColorColorCalls.TwoReadings"/> answers is not a site: a
/// function that takes the value first answers it too, and
/// <c>TRULIC2130</c> refuses it (#1088).
/// </para>
/// </summary>
internal static class BuiltInHeadedQualifiedNames
{
    internal static IReadOnlyCollection<ValueHeadedQualifiedNames.Site> Collect(
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        var sites = new HashSet<ValueHeadedQualifiedNames.Site>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var bound = BoundSites.Collect(root, analysis, static node =>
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

    /// <summary>Whether a function the module can name answers the whole
    /// spelling, as <c>Zone.Named</c> does under <c>import Lib as Zone</c>
    /// when <c>Lib</c> declares <c>Named</c>. The head is then an import
    /// qualifier, not the built-in.</summary>
    internal static bool ClaimedByFunction(QualifiedIdentifierExpr path, ModuleAnalysis analysis) =>
        analysis.CallParameterSlots(path) is not null;
}
