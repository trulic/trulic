using System.Collections.Generic;
using Trulic.Runtime.Verification;

namespace Trulic.Testing.Internal;

internal sealed record ManifestSweep(
    string Directory,
    IReadOnlyList<VerifyEntry> Entries,
    IReadOnlyList<ClaimDescriptor> Descriptors,
    IReadOnlyList<DiscoveryProblem> Problems)
{
    public bool IsEmpty =>
        Entries.Count == 0 && Descriptors.Count == 0 && Problems.Count == 0;
}
