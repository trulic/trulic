using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// The property ADR-0025 inherits from ADR-0023: <c>Trulic.Testing</c> depends
/// on the execution core alone, so it carries neither the SMT solver nor
/// Roslyn. One <c>using</c>, or one <c>ProjectReference</c> that forgets
/// <c>ReferenceOutputAssembly=false</c>, puts the whole native solver in every
/// adopter's test bin — 152 MiB over six runtime identifiers, the figure
/// <c>Z3PackageAcquisitionTests</c> asserts — and no review catches that
/// reliably.
/// <para>
/// The subject is the package's OWN build output, read through the path this
/// project records at build time — not the test bin, which collects every
/// referenced assembly. Both halves are checked: the files on disk, and the
/// dependency graph in <c>.deps.json</c>, because a managed package assembly
/// reaches an adopter through the graph without being copied into a library's
/// bin.
/// </para>
/// </summary>
public class TestingOutputTests
{
    private static readonly string[] Forbidden =
    {
        "Microsoft.Z3",
        "libz3",
        "Microsoft.CodeAnalysis",
    };

    private static string OutputDirectory
    {
        get
        {
            var recorded = typeof(TestingOutputTests).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "TrulicTestingOutputDirectory")
                ?.Value;
            Assert.False(string.IsNullOrEmpty(recorded),
                "the test project must record TrulicTestingOutputDirectory");
            return Path.GetFullPath(recorded!);
        }
    }

    [Fact]
    public void Output_Directory_Holds_No_Solver_Or_Roslyn_Assembly()
    {
        var directory = OutputDirectory;
        Assert.True(Directory.Exists(directory),
            $"expected the framework's build output at '{directory}'");

        var offenders = Directory
            .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Where(name => Forbidden.Any(f => name!.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.True(offenders.Count == 0,
            "the framework's output directory carries "
            + $"{offenders.Count} forbidden file(s): {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Dependency_Graph_Names_No_Solver_Or_Roslyn_Library()
    {
        var libraries = LibraryNames().ToList();
        Assert.NotEmpty(libraries);

        var offenders = libraries
            .Where(name => Forbidden.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.True(offenders.Count == 0,
            "the framework's dependency graph names "
            + $"{offenders.Count} forbidden library/libraries: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Dependency_Graph_Names_The_Execution_Core_And_The_Platform()
    {
        var libraries = LibraryNames().ToList();

        Assert.Contains(libraries, name =>
            name.StartsWith("Trulic.Verification.Execution", StringComparison.Ordinal));
        Assert.Contains(libraries, name =>
            name.StartsWith("Microsoft.Testing.Platform", StringComparison.Ordinal));
        Assert.DoesNotContain(libraries, name =>
            name.StartsWith("Trulic.Verification/", StringComparison.Ordinal));
    }

    private static IEnumerable<string> LibraryNames()
    {
        var depsPath = Path.Combine(OutputDirectory, "Trulic.Testing.deps.json");
        Assert.True(File.Exists(depsPath), $"expected a dependency manifest at '{depsPath}'");

        using var document = JsonDocument.Parse(File.ReadAllText(depsPath));
        if (!document.RootElement.TryGetProperty("libraries", out var libraries))
            yield break;

        foreach (var library in libraries.EnumerateObject())
            yield return library.Name;
    }
}
