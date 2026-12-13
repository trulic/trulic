using System.Globalization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

internal static class CheckAnchor
{
    public static string Fragment(string anchorBase, string? label, int index)
    {
        var leaf = label ?? index.ToString(CultureInfo.InvariantCulture);
        return $"#{anchorBase}/check/{leaf}";
    }

    internal static string TransitionScope(
        BoundTransitions block, BoundTransitionEntry entry, BoundTransitionArrow arrow, string source, string target,
        TransitionTargets.EnteredCases entered)
    {
        var route = $"transitions/{entry.Name}/{source}-{target}";
        var chainSource = source == TransitionGraph.Entry ? TransitionChains.Init : source;
        var peers = block.Entries.Where(candidate => candidate.Name == entry.Name)
            .SelectMany(candidate => candidate.Chain(chainSource))
            .Where(candidate => (entered.Of(candidate) ?? candidate.TargetState ?? source) == target)
            .ToList();
        return peers.Count < 2 ? route
            : route + "/arrow/" + (peers.FindIndex(candidate => ReferenceEquals(candidate, arrow)) + 1).ToString(CultureInfo.InvariantCulture);
    }
}
