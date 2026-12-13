using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Hir;

/// <summary>The scope at each node of a module's expression roots, as the binder's typing walk last saw it. Decorating
/// clauses are that module's own nodes, so the walk reached them.</summary>
internal sealed class BoundScopes
{
    private readonly Dictionary<AstNode, BoundScope> _byNode = new(ByReference.Instance);
    private readonly Dictionary<(Type Kind, SourceLocation Location, SourceLocation? End), BoundScope> _bySite = new();

    private BoundScopes() { }

    public static BoundScopes Of(BoundFacts facts, ModuleAnalysis analysis)
    {
        var scopes = new BoundScopes();
        foreach (var root in ExpressionRootEnumerator.Enumerate(analysis.Module, analysis.BuiltOver))
            foreach (var site in facts.ScopesOf(root.Node))
            {
                var scope = new BoundScope(site.Types, site.BoundTypes, site.Binders);
                if (!scopes._byNode.ContainsKey(site.Node))
                    scopes._byNode[site.Node] = scope;
                var key = (site.Node.GetType(), site.Node.Location, site.Node.End);
                if (!scopes._bySite.ContainsKey(key))
                    scopes._bySite[key] = scope;
            }
        return scopes;
    }

    public BoundScope? At(AstNode node) =>
        _byNode.TryGetValue(node, out var scope) ? scope
        : _bySite.TryGetValue((node.GetType(), node.Location, node.End), out scope) ? scope
        : null;

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
