using Trulic.Compiler.Docs;
using Trulic.Verification.DiscoveryPolicy;

namespace Trulic.Verification;

/// <summary>The confirmed limits of a run, as the docs show them.</summary>
internal static class DocDiscoveryEntries
{
    internal static IReadOnlyDictionary<string, IReadOnlyList<DocDiscoveredLimit>> From(VerifyRun run) => run.Discovery.Confirmed
        .GroupBy(limit => limit.Candidate.Target, StringComparer.Ordinal)
        .ToDictionary(rule => rule.Key, rule => (IReadOnlyList<DocDiscoveredLimit>)[.. rule.Select(limit => new DocDiscoveredLimit(
            limit.Candidate.Side switch
            {
                Side.AtMost => DocLimitSide.AtMost,
                Side.AtLeast => DocLimitSide.AtLeast,
                _ => throw new ArgumentOutOfRangeException(nameof(run), limit.Candidate.Side, "not a side"),
            },
            limit.Candidate.Shown,
            limit.Candidate.Constant,
            [.. limit.Candidate.Function.Parameters.Select(p => new DocBinding(p.Name, p.Type.Spelling))],
            new ClaimResult.Proven(null),
            limit.Cases))], StringComparer.Ordinal);
}
