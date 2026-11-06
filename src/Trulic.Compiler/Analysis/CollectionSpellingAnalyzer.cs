using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Suggests the Trulic spelling of two collection shapes a LINQ author writes
/// (#745): the first match taken by index (<see cref="DiagnosticCodes.FirstMatchByIndex"/>)
/// and a count taken as the length of a filtered list
/// (<see cref="DiagnosticCodes.CountByFilteredLength"/>). Both are valid code,
/// so both are band-6 suggestions at <c>Info</c>.
/// <para>
/// The analyzer determines positively or declines. It walks the code roots
/// only (<see cref="CodeRootEnumerator"/>), never a <c>verify</c> or
/// <c>forall</c> row, where the suggestion would put an <c>Option</c> where
/// the row compares an element. It reads the inner call through the shared
/// binder and <see cref="IntrinsicOperations.Resolve"/>, over the tree the
/// binder bound (<see cref="BoundSite.Root"/>), and fires only when
/// that call is the <c>filter</c> intrinsic on a receiver the policy accepts
/// for it (<c>ListOrMapReceiver</c>: a <c>List</c> or a <c>Map</c>, through
/// any alias). On both, <c>filter</c> gives a <c>List</c>, so <c>.Head</c>
/// takes the element <c>[0]</c> does, and <c>count</c> (a
/// <c>SequenceReceiver</c> operation) counts the elements <c>filter</c>
/// keeps. A <c>String</c>, a <c>Bytes</c> or an unresolved receiver is
/// another rule's mistake, and gets no suggestion. The match is over one
/// expression's shape: a filtered list named by a <c>let</c>, or passed
/// through another member first, is not followed.
/// </para>
/// <para>
/// The message names no part of the author's expression, so it is exact for
/// every receiver and predicate, including ones the expression printer
/// cannot spell.
/// </para>
/// </summary>
internal static class CollectionSpellingAnalyzer
{
    internal const string FirstMatchByIndexMessage =
        "`[0]` throws if the filtered list is empty; `.Head` returns an `Option` that a `match` handles.";
    internal const string FirstMatchByIndexHelp =
        "use `.Head` in place of `[0]` and match its `Some` and `None`";
    internal const string CountByFilteredLengthMessage =
        "`.filter(p).Length` builds a list only to count it; `.count(p)` counts the matches.";
    internal const string CountByFilteredLengthHelp =
        "write `.count(p)` in place of `.filter(p).Length`";

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var sites = BoundSites.CollectMemberOperations(root, analysis, IsFilterCall);
            var filters = new HashSet<AstNode>(
                sites.Where(site => IsListOrMapFilter(site, analysis)).Select(site => site.Node),
                ByReference.Instance);
            if (filters.Count == 0) continue;
            // The sites are nodes of the tree the binder bound, which is not
            // root.Node when the root reads the host as `self`: the binder
            // normalizes such a root into a new tree first. Every site of one
            // collection carries that tree as its Root.
            Visit(sites[0].Root, filters, diagnostics);
        }
        return diagnostics;
    }

    private static bool IsFilterCall(AstNode node) => node is CallExpr
    {
        Target: MemberAccessExpr { MemberName: "filter" }
            or QualifiedIdentifierExpr { Parts: [.., "filter"], Parts.Count: >= 2 },
        Arguments.Count: 1,
    };

    private static bool IsListOrMapFilter(BoundSite site, ModuleAnalysis analysis) =>
        IntrinsicOperations.Resolve(site, analysis) is
        {
            Called: true,
            CollectionContract.Name: "filter",
            ResolvedCollectionReceiver: not null,
        };

    private static void Visit(AstNode node, HashSet<AstNode> filters, List<Diagnostic> diagnostics)
    {
        switch (node)
        {
            case IndexExpr { Index: LiteralExpr { Kind: LiteralKind.Integer, RawValue: "0" } } index
                when filters.Contains(index.Collection):
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.FirstMatchByIndex, FirstMatchByIndexMessage,
                    DiagnosticSeverity.Info, index.Location) { Help = FirstMatchByIndexHelp });
                break;
            case MemberAccessExpr { MemberName: "Length" } length
                when filters.Contains(length.Object):
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CountByFilteredLength, CountByFilteredLengthMessage,
                    DiagnosticSeverity.Info, length.Location) { Help = CountByFilteredLengthHelp });
                break;
        }
        foreach (var child in AstWalk.EvaluatedChildren(node))
            Visit(child, filters, diagnostics);
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);

        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
