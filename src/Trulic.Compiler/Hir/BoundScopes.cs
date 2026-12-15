using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

/// <summary>The scope at each node of a module's expression roots, as the binder's typing walk last saw it. Decorating
/// clauses are that module's own nodes, so the walk reached them.</summary>
internal sealed class BoundScopes
{
    private readonly Dictionary<SyntaxNode, BoundScope> _byNode = new(ByReference.Instance);
    private readonly Dictionary<(SyntaxKind Kind, SourceLocation Location, SourceLocation? End), BoundScope> _bySite = new();

    private BoundScopes() { }

    public static BoundScopes Of(BoundFacts facts, ModuleAnalysis analysis)
    {
        var scopes = new BoundScopes();
        foreach (var root in ExpressionRootEnumerator.Enumerate(analysis.Module, analysis.BuiltOver))
            foreach (var site in facts.ScopesOf(root.Node.Node))
            {
                var scope = new BoundScope(site.Types, site.BoundTypes, site.Binders);
                var syntax = site.Node.Node;
                if (!scopes._byNode.ContainsKey(syntax))
                    scopes._byNode[syntax] = scope;
                var key = (syntax.Kind, site.Node.Location, site.Node.End);
                if (!scopes._bySite.ContainsKey(key))
                    scopes._bySite[key] = scope;
            }
        return scopes;
    }

    public BoundScope? At(SyntaxNode node)
    {
        if (_byNode.TryGetValue(node, out var scope))
            return scope;
        var view = SyntaxView.Of(node);
        return _bySite.TryGetValue((node.Kind, view?.Location ?? node.Location, view?.End ?? node.EndLocation), out scope)
            ? scope
            : null;
    }

    public BoundScope? At(SyntaxView view) => At(view.Node);

    private sealed class ByReference : IEqualityComparer<SyntaxNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(SyntaxNode? x, SyntaxNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(SyntaxNode obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
