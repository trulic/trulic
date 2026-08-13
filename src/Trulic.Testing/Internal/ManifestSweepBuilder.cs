using System;
using System.Collections.Generic;
using System.Reflection;
using Trulic.Runtime.Verification;
using Trulic.Verification;

namespace Trulic.Testing.Internal;

/// <summary>
/// Aggregates <see cref="ManifestLoader.Discover"/> over every domain assembly
/// beside the test assembly.
/// </summary>
internal static class ManifestSweepBuilder
{
    /// <summary>Probes <paramref name="directory"/> and reads every manifest it finds.</summary>
    public static ManifestSweep Sweep(string directory)
    {
        var problems = new List<DiscoveryProblem>();
        var assemblies = DomainAssemblyProbe.Load(directory, problems);
        return From(directory, assemblies, problems);
    }

    /// <summary>
    /// Reads the manifests of <paramref name="assemblies"/>, keeping the
    /// problems the probe already recorded.
    /// </summary>
    public static ManifestSweep From(
        string directory,
        IReadOnlyList<Assembly> assemblies,
        IReadOnlyList<DiscoveryProblem> probeProblems)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        ArgumentNullException.ThrowIfNull(probeProblems);

        var entries = new List<VerifyEntry>();
        var descriptors = new List<ClaimDescriptor>();
        var problems = new List<DiscoveryProblem>(probeProblems);

        foreach (var assembly in assemblies)
        {
            var discovery = ManifestLoader.Discover(assembly);
            entries.AddRange(discovery.Entries);
            descriptors.AddRange(discovery.Descriptors);
            foreach (var problem in discovery.Problems)
                problems.Add(new DiscoveryProblem(problem.ManifestType, problem.Message));
        }

        return new ManifestSweep(directory, entries, descriptors, problems);
    }
}
