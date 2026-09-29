using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Two-segment qualified names whose head is the BUILT-IN type it spells —
/// <c>Bytes</c> in <c>Bytes.FromHex("00ff")</c>. A compile-time constructor is
/// checked (<see cref="BytesConstructorAnalyzer"/>) and lowered
/// (<c>ExpressionEmitter</c>) only at these sites, so a value or a function
/// that claims the spelling keeps its own meaning (#706, #976).
/// <para>
/// The head must positively resolve. No value may bind it at the site, unless
/// the value's declared type is that built-in: the Color Color form keeps the
/// static reading (<c>docs/language-reference.md</c> §"Qualified names"). No
/// function may claim the whole spelling: <see cref="ModuleAnalysis.CallParameterSlots"/>
/// answers that from the import owner, so an import spelled <c>Bytes</c>
/// that declares <c>FromHex</c> wins. A declaration of a built-in name is
/// refused with <c>TRULIC2003</c>, so it does not arrive here.
/// </para>
/// <para>
/// A match-arm pattern is no site of <see cref="BoundSites"/>. A path in one
/// takes the answer of the nearest enclosing site, which is the scope the
/// pattern is read in.
/// </para>
/// </summary>
internal static class BuiltInHeadedQualifiedNames
{
    internal static IReadOnlyCollection<ValueHeadedQualifiedNames.Site> Collect(
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        var sites = new HashSet<ValueHeadedQualifiedNames.Site>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            var bound = BoundSites.Collect(root, analysis, static node =>
                node is QualifiedIdentifierExpr or CallExpr or MatchExpr);
            if (bound.Count == 0) continue;

            var byNode = new Dictionary<AstNode, BoundSite>(ReferenceComparer.Instance);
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
            Walk(child, enclosing, byNode, analysis, sites);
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

    private sealed class ReferenceComparer : IEqualityComparer<AstNode>
    {
        public static readonly ReferenceComparer Instance = new();

        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);

        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
