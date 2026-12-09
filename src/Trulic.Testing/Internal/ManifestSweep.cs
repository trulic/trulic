using System.Collections.Generic;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Testing.Internal;

internal sealed record ManifestSweep(
    string Directory,
    IReadOnlyList<VerifyEntry> Entries,
    IReadOnlyList<ClaimDescriptor> Descriptors,
    IReadOnlyList<DiscoveryProblem> Problems,
    IReadOnlyDictionary<string, string>? AssemblyNames = null)
{
    public bool IsEmpty =>
        Entries.Count == 0 && Descriptors.Count == 0 && Problems.Count == 0;

    public string AssemblyNameOf(string uid) =>
        AssemblyNames is not null && AssemblyNames.TryGetValue(uid, out var name) ? name : string.Empty;
}
