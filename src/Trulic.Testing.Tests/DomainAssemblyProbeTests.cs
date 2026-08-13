using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Trulic.Testing.Internal;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// The manifests live in a referenced domain assembly, so the framework reads
/// the whole output directory. It reads assembly metadata to decide which files
/// are worth loading: a test bin holds dozens of assemblies, and loading each
/// one to find out it carries nothing costs the adopter a slow start-up on
/// every run.
/// </summary>
public class DomainAssemblyProbeTests
{
    private static string Directory => AppContext.BaseDirectory;

    [Fact]
    public void The_Execution_Core_References_The_Runtime()
    {
        Assert.True(DomainAssemblyProbe.ReferencesRuntime(
            Path.Combine(Directory, "Trulic.Verification.Execution.dll")));
    }

    [Fact]
    public void An_Unrelated_Assembly_Does_Not_Reference_The_Runtime()
    {
        var unrelated = Path.Combine(Directory, "xunit.core.dll");
        Assert.True(File.Exists(unrelated), $"expected the xunit assembly at '{unrelated}'");

        Assert.False(DomainAssemblyProbe.ReferencesRuntime(unrelated));
    }

    [Fact]
    public void The_Runtime_Itself_Is_Not_A_Candidate()
    {
        Assert.False(DomainAssemblyProbe.ReferencesRuntime(
            Path.Combine(Directory, "Trulic.Runtime.dll")));
    }

    [Fact]
    public void Load_Returns_Only_The_Assemblies_That_Name_The_Runtime()
    {
        var problems = new List<DiscoveryProblem>();

        var loaded = DomainAssemblyProbe.Load(Directory, problems);

        Assert.NotEmpty(loaded);
        var names = loaded.Select(a => a.GetName().Name).ToList();
        Assert.Contains("Trulic.Testing.Tests", names);
        Assert.DoesNotContain("xunit.core", names);
        Assert.DoesNotContain("Trulic.Runtime", names);
    }

    /// <summary>
    /// The execution core carries the toolchain's own dogfooded rows, and it
    /// sits in every adopter's output because the framework depends on it.
    /// Reporting it would fill an adopter's test tree with toolchain policy —
    /// and would leave a project with no domain reference looking populated,
    /// which is the silent-zero run the session check exists to prevent.
    /// </summary>
    [Fact]
    public void Load_Skips_The_Assemblies_The_Framework_Brings_Itself()
    {
        Assert.True(DomainAssemblyProbe.ReferencesRuntime(
            Path.Combine(Directory, "Trulic.Verification.Execution.dll")),
            "the execution core carries a manifest, so only the own-assembly rule can hide it");

        var loaded = DomainAssemblyProbe.Load(Directory, new List<DiscoveryProblem>());

        var names = loaded.Select(a => a.GetName().Name).ToList();
        Assert.DoesNotContain("Trulic.Verification.Execution", names);
        Assert.DoesNotContain("Trulic.Testing", names);
    }

    [Fact]
    public void The_Own_Assembly_Rule_Names_The_Framework_And_Its_Dependencies()
    {
        Assert.True(DomainAssemblyProbe.IsOwnAssembly("Trulic.Testing"));
        Assert.True(DomainAssemblyProbe.IsOwnAssembly("Trulic.Verification.Execution"));
        Assert.True(DomainAssemblyProbe.IsOwnAssembly("Trulic.Runtime"));
        Assert.False(DomainAssemblyProbe.IsOwnAssembly("Contoso.Domain"));
        Assert.False(DomainAssemblyProbe.IsOwnAssembly("Trulic.Testing.Tests"));
    }

    /// <summary>
    /// Every assembly the probe opened had to earn it. The expectation reads
    /// the metadata; the subject is what <c>Load</c> returned, so the two sides
    /// cannot drift into agreement.
    /// </summary>
    [Fact]
    public void Load_Opens_Nothing_That_Fails_The_Metadata_Filter()
    {
        var onDisk = System.IO.Directory.EnumerateFiles(Directory, "*.dll").Count();

        var loaded = DomainAssemblyProbe.Load(Directory, new List<DiscoveryProblem>());

        Assert.True(loaded.Count < onDisk,
            $"the probe loaded {loaded.Count} of {onDisk} assemblies");
        foreach (var assembly in loaded)
        {
            Assert.True(DomainAssemblyProbe.ReferencesRuntime(assembly.Location),
                $"'{assembly.GetName().Name}' does not name the runtime, so the probe "
                + "must not have opened it");
        }
    }

    [Fact]
    public void A_Missing_Directory_Becomes_A_Problem()
    {
        var problems = new List<DiscoveryProblem>();

        var loaded = DomainAssemblyProbe.Load(
            Path.Combine(Directory, "no-such-directory"), problems);

        Assert.Empty(loaded);
        Assert.Single(problems);
    }

    [Fact]
    public void A_File_That_Is_Not_An_Assembly_Is_Not_A_Problem()
    {
        var stray = Path.Combine(Directory, "stray-native.dll");
        File.WriteAllText(stray, "not a portable executable");
        try
        {
            var problems = new List<DiscoveryProblem>();
            DomainAssemblyProbe.Load(Directory, problems);

            Assert.DoesNotContain(problems, problem =>
                problem.Subject.Contains("stray-native", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(stray);
        }
    }

    [Fact]
    public void The_Sweep_Reads_Every_Manifest_The_Probe_Found()
    {
        var sweep = ManifestSweepBuilder.Sweep(Directory);

        Assert.NotEmpty(sweep.Entries);
        Assert.NotEmpty(sweep.Descriptors);
        Assert.NotEmpty(sweep.Problems);
        Assert.False(sweep.IsEmpty);
    }

    [Fact]
    public void A_Sweep_Of_Nothing_Is_Empty()
    {
        var sweep = ManifestSweepBuilder.From(
            Directory, Array.Empty<Assembly>(), Array.Empty<DiscoveryProblem>());

        Assert.True(sweep.IsEmpty);
    }
}
