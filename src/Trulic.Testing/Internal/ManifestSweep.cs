using System.Collections.Generic;
using Trulic.Runtime.Verification;

namespace Trulic.Testing.Internal;

/// <summary>
/// Everything one probe of a directory yielded: the executable <c>verify</c>
/// rows, the <c>proof</c> / <c>conjecture</c> descriptors the manifest cannot
/// discharge (ADR-0024), and the problems that stopped a manifest being read.
/// </summary>
internal sealed record ManifestSweep(
    string Directory,
    IReadOnlyList<VerifyEntry> Entries,
    IReadOnlyList<ClaimDescriptor> Descriptors,
    IReadOnlyList<DiscoveryProblem> Problems)
{
    /// <summary>
    /// True when the probe found nothing at all — no row, no descriptor, and
    /// no problem to report. The session must then fail: a run with nothing in
    /// it must never be reported as a passing run (ADR-0025).
    /// </summary>
    public bool IsEmpty =>
        Entries.Count == 0 && Descriptors.Count == 0 && Problems.Count == 0;
}
