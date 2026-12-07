using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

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
