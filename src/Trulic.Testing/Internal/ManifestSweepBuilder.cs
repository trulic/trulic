using System;
using System.Collections.Generic;
using System.Reflection;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification;

namespace Trulic.Testing.Internal;

internal static class ManifestSweepBuilder
{
    public static ManifestSweep Sweep(string directory)
    {
        var problems = new List<DiscoveryProblem>();
        var assemblies = DomainAssemblyProbe.Load(directory, problems);
        return From(directory, assemblies, problems);
    }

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
        var assemblyNames = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var assembly in assemblies)
        {
            var assemblyName = assembly.GetName().Name ?? string.Empty;
            var discovery = ManifestLoader.Discover(assembly);
            foreach (var entry in discovery.Entries)
            {
                entries.Add(entry);
                var uid = VerificationNodes.Uid(entry.TargetFunction, entry.Name);
                if (!assemblyNames.ContainsKey(uid))
                    assemblyNames[uid] = assemblyName;
            }
            foreach (var descriptor in discovery.Descriptors)
            {
                descriptors.Add(descriptor);
                var uid = VerificationNodes.Uid(descriptor.TargetFunction, descriptor.Name);
                if (!assemblyNames.ContainsKey(uid))
                    assemblyNames[uid] = assemblyName;
            }
            foreach (var problem in discovery.Problems)
                problems.Add(new DiscoveryProblem(problem.ManifestType, problem.Message));
        }

        return new ManifestSweep(directory, entries, descriptors, problems, assemblyNames);
    }
}
