using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The results a value gives at a slot, each typed in its own scope. A value
/// that branches gives each of its results (<see cref="ResultFlow.Leaves"/>);
/// a <c>Some</c> at an <c>Option</c> gives its payload at the payload, a
/// list builder at a <c>List</c> (<see cref="ListBuilders"/>) gives each
/// element at the element, and a <c>map</c> at a <c>List</c> gives its
/// callback's results at the element, wherever a branch lies below them. Each result is
/// read in the scope the binder gives it (<see cref="BoundSites"/>), so a
/// match-arm payload binder, a table-row binder or a lambda parameter types
/// as the result sees it and never as the outer name it shadows. A value with
/// no branch below it is its own result at the slot. One shared walk, so the
/// slot owner's <c>fold</c> step, <c>Some</c> payload and list-element checks
/// judge the same results (#1214).
/// </summary>
internal static class ResultSites
{
    /// <summary>A result, its type in its own scope (null where it does not
    /// type), the slot it fills, and its scope.</summary>
    internal sealed record ResultSite(
        AstNode Node,
        BoundType? Type,
        BoundType Slot,
        IReadOnlyDictionary<string, string> Scope);

    /// <summary>
    /// The results of <paramref name="value"/> at <paramref name="slot"/>,
    /// with <paramref name="value"/> read in <paramref name="scope"/>,
    /// <paramref name="types"/> and <paramref name="boundTypes"/>. A name
    /// the walk does not rebind keeps its entry bound type, so a value the
    /// caller typed (a <c>fold</c> accumulator) is not rebound by name. Empty
    /// where the walk cannot place a result in the binder's tree.
    /// </summary>
    public static IReadOnlyList<ResultSite> At(
        AstNode value,
        BoundType slot,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var slots = new Dictionary<AstNode, BoundType>(ByReference.Instance);
        Gather(value, slot, analysis, slots);
        if (slots.Count == 0) return [];
        var results = new List<ResultSite>();
        foreach (var site in BoundSites.CollectUnder(value, scope, types, boundTypes, analysis, slots.ContainsKey))
        {
            results.Add(new ResultSite(
                site.Node,
                ExpressionTypes.ResolveBoundType(
                    site.Node is ExprStatement { Expression: var inner } ? inner : site.Node,
                    site.Scope, site.Types, site.BoundTypes, analysis, site.Binders),
                slots[site.Node],
                site.Scope));
        }
        return results;
    }

    /// <summary>A result of a value no slot types, its type in its own
    /// scope, and the containers it sits in, outermost first
    /// (<c>Option/List/</c>), so two results compare at one depth. A result
    /// reached through a branch also names the outermost branch it is one
    /// of, and the containers it sits in below that branch.</summary>
    internal sealed record OwnResult(AstNode Node, BoundType Type, string Containers, AstNode? Branch = null, string Within = "")
    {
        /// <summary>The result's type inside the containers it sits in, from
        /// the root (<see cref="Containers"/>), so two results at different
        /// depths compare as the values they are: <c>a</c> inside a
        /// <c>Some</c> is an <c>Option&lt;A&gt;</c> beside an
        /// <c>Option&lt;B&gt;</c> variable.</summary>
        public BoundType Whole(ModuleAnalysis analysis) => Wrap(Type, Containers, analysis);

        /// <summary>The result's type inside the containers it sits in below
        /// its branch (<see cref="Within"/>).</summary>
        public BoundType InBranch(ModuleAnalysis analysis) => Wrap(Type, Within, analysis);
    }

    private static readonly char[] Separator = ['/'];

    private static BoundType Wrap(BoundType type, string containers, ModuleAnalysis analysis)
    {
        var layers = containers.Split(Separator, System.StringSplitOptions.RemoveEmptyEntries);
        for (var i = layers.Length - 1; i >= 0; i--)
            type = analysis.BuiltInType(layers[i], [type], type.Type.Location);
        return type;
    }

    /// <summary>
    /// The results of <paramref name="value"/> as <see cref="At"/> gives them,
    /// without a slot: through each branch, and through a <c>Some</c>, a list
    /// builder or a <c>map</c> callback by their syntax, wherever a branch
    /// lies below. Only the results that type are given. For two operands of
    /// <c>==</c> that both branch, where neither types as a whole. With
    /// <paramref name="typeSomeByPayload"/>, a <c>Some</c> that types as
    /// nothing on its own, as <c>Some(1)</c>, is an option of its payload's
    /// type when that types.
    /// </summary>
    public static IReadOnlyList<OwnResult> Of(
        AstNode value,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        bool typeSomeByPayload = false)
    {
        var paths = new Dictionary<AstNode, (string Containers, AstNode? Branch, string Within)>(ByReference.Instance);
        GatherOwn(value, "", null, "", paths);
        if (paths.Count == 0) return [];
        var results = new List<OwnResult>();
        foreach (var site in BoundSites.CollectUnder(value, scope, types, boundTypes, analysis, paths.ContainsKey))
        {
            var node = site.Node is ExprStatement { Expression: var inner } ? inner : site.Node;
            var type = ExpressionTypes.ResolveBoundType(node, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
            if (type is null && typeSomeByPayload && node is SomeExpr { Value: var payload }
                && ExpressionTypes.ResolveBoundType(payload, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is { } held)
            {
                type = analysis.BuiltInType("Option", [held], held.Type.Location);
            }
            if (type is not null)
            {
                var (containers, branch, within) = paths[site.Node];
                results.Add(new OwnResult(site.Node, type, containers, branch, within));
            }
        }
        return results;
    }

    private static void GatherOwn(
        AstNode value, string containers, AstNode? branch, string within,
        Dictionary<AstNode, (string, AstNode?, string)> into)
    {
        if (ResultFlow.Branches(value))
        {
            var outermost = branch ?? (value is ExprStatement { Expression: var branching } ? branching : value);
            foreach (var leaf in ResultFlow.Leaves(value))
                GatherOwn(leaf, containers, outermost, branch is null ? "" : within, into);
            return;
        }
        var node = value is ExprStatement { Expression: var expression } ? expression : value;
        if (BranchesBelow(node))
        {
            if (node is SomeExpr some)
            {
                GatherOwn(some.Value, containers + "Option/", branch, within + "Option/", into);
                return;
            }
            if (node is ListExpr literal)
            {
                foreach (var element in literal.Elements)
                    GatherOwn(element, containers + "List/", branch, within + "List/", into);
                return;
            }
            // An added item is the receiver's element, which types it,
            // unless the receiver itself branches below.
            if (ListBuilders.AddedTo(node) is var (receiver, added))
            {
                GatherOwn(receiver, containers, branch, within, into);
                if (BranchesBelow(receiver))
                    GatherOwn(added, containers + "List/", branch, within + "List/", into);
                return;
            }
            if (node is CallExpr { Arguments: [var repeated, _] } && ListBuilders.IsRepeat(node))
            {
                GatherOwn(repeated, containers + "List/", branch, within + "List/", into);
                return;
            }
            if (ElementCallbackBody(node) is { } body)
            {
                GatherOwn(body, containers + "List/", branch, within + "List/", into);
                return;
            }
        }
        into[node] = (containers, branch, within);
    }

    private static void Gather(AstNode value, BoundType slot, ModuleAnalysis analysis, Dictionary<AstNode, BoundType> into)
    {
        if (ResultFlow.Branches(value))
        {
            foreach (var leaf in ResultFlow.Leaves(value))
                Gather(leaf, slot, analysis, into);
            return;
        }
        var node = value is ExprStatement { Expression: var expression } ? expression : value;
        if (BranchesBelow(node) && analysis.ResolveBaseType(slot)?.Base is
                { Identity: BoundTypeIdentity.BuiltIn { Name: var container }, TypeArguments: [var argument] })
        {
            if (container == "Option" && node is SomeExpr some)
            {
                Gather(some.Value, argument, analysis, into);
                return;
            }
            if (container == "List" && ListBuilders.Builds(node))
            {
                foreach (var (part, partSlot) in ListParts(node, slot, argument))
                    Gather(part, partSlot, analysis, into);
                return;
            }
            if (container == "List" && ElementCallbackBody(node) is { } body)
            {
                Gather(body, argument, analysis, into);
                return;
            }
        }
        into[node] = slot;
    }

    /// <summary>The parts a list builder holds, each with the slot it
    /// fills: an element at the element, an <c>add</c> receiver at the list,
    /// a <c>List.Repeat</c> item at the element.</summary>
    private static IEnumerable<(AstNode Part, BoundType Slot)> ListParts(AstNode builder, BoundType list, BoundType element)
    {
        if (builder is ListExpr literal)
            return literal.Elements.Select(item => (item, element));
        if (ListBuilders.AddedTo(builder) is var (receiver, added))
            return [(receiver, list), (added, element)];
        return builder is CallExpr { Arguments: [var repeated, _] } ? [(repeated, element)] : [];
    }

    /// <summary>Whether a result of the value branches beneath a <c>Some</c>
    /// or a list builder, where the value as a whole types as nothing.</summary>
    private static bool BranchesBelow(AstNode node) => node switch
    {
        ExprStatement statement => BranchesBelow(statement.Expression),
        _ when ResultFlow.Branches(node) => true,
        SomeExpr some => BranchesBelow(some.Value),
        ListExpr list => list.Elements.Any(BranchesBelow),
        _ when ListBuilders.AddedTo(node) is var (receiver, item) => BranchesBelow(receiver) || BranchesBelow(item),
        CallExpr { Arguments: [var repeated, _] } when ListBuilders.IsRepeat(node) => BranchesBelow(repeated),
        _ when ElementCallbackBody(node) is { } body => BranchesBelow(body),
        _ => false,
    };

    /// <summary>The body of the callback that gives every element of the
    /// list a call returns, as the intrinsic contract states it
    /// (<see cref="CollectionResultKind.LambdaList"/>: <c>map</c>), so the
    /// emitter lands each of its results at the element; else null.</summary>
    private static AstNode? ElementCallbackBody(AstNode node)
    {
        var member = node is CallExpr { Target: var target }
            ? target switch
            {
                MemberAccessExpr access => access.MemberName,
                QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[path.Parts.Count - 1],
                _ => null,
            }
            : null;
        return member is not null
            && IntrinsicMemberCalls.IsReserved(member)
            && IntrinsicCallSignatures.CollectionOperation(member) is
                { ResultKind: CollectionResultKind.LambdaList, ResultArgumentIndex: var index }
            && node is CallExpr call
            && index >= 0 && index < call.Arguments.Count
            && call.Arguments[index] is LambdaExpr { Body: var body }
                ? body
                : null;
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
