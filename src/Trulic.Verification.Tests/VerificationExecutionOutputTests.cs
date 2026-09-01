using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The property ADR-0023 exists for: <c>Trulic.Verification.Execution</c>
/// carries neither the SMT solver nor Roslyn. One <c>using</c>, or one
/// <c>ProjectReference</c> that forgets <c>ReferenceOutputAssembly=false</c>,
/// restores the whole native solver for every adopter — 152 MiB over six
/// runtime identifiers, the figure <c>Z3PackageAcquisitionTests</c> asserts —
/// and no review catches that reliably.
/// <para>
/// The subject is the project's OWN build output, read through the path the
/// test project records at build time — not the test bin, which collects
/// every referenced assembly including Z3. Both halves of that output are
/// checked: the files on disk, and the dependency graph in
/// <c>.deps.json</c>, because a managed package assembly reaches an adopter
/// through the graph without ever being copied into a library's bin.
/// </para>
/// </summary>
public class VerificationExecutionOutputTests
{
    /// <summary>
    /// Assembly-name fragments no adopter of the execution package may
    /// restore. <c>libz3</c> is the native solver, the 68 MB that motivated
    /// the split.
    /// </summary>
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
            var recorded = typeof(VerificationExecutionOutputTests).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "VerificationExecutionOutputDirectory")
                ?.Value;
            Assert.False(string.IsNullOrEmpty(recorded),
                "the test project must record VerificationExecutionOutputDirectory");
            return Path.GetFullPath(recorded!);
        }
    }

    [Fact]
    public void Output_Directory_Holds_No_Solver_Or_Roslyn_Assembly()
    {
        var directory = OutputDirectory;
        Assert.True(Directory.Exists(directory),
            $"expected the execution core's build output at '{directory}'");

        var offenders = Directory
            .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Where(name => Forbidden.Any(f => name!.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.True(offenders.Count == 0,
            "the execution core's output directory carries " +
            $"{offenders.Count} forbidden file(s): {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Dependency_Graph_Names_No_Solver_Or_Roslyn_Library()
    {
        var depsPath = Path.Combine(
            OutputDirectory, "Trulic.Verification.Execution.deps.json");
        Assert.True(File.Exists(depsPath), $"expected a dependency manifest at '{depsPath}'");

        var libraries = LibraryNames(File.ReadAllText(depsPath)).ToList();
        Assert.NotEmpty(libraries);

        var offenders = libraries
            .Where(name => Forbidden.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.True(offenders.Count == 0,
            "the execution core's dependency graph names " +
            $"{offenders.Count} forbidden library/libraries: {string.Join(", ", offenders)}");
    }

    private static IEnumerable<string> LibraryNames(string depsJson)
    {
        using var document = JsonDocument.Parse(depsJson);
        if (!document.RootElement.TryGetProperty("libraries", out var libraries))
            yield break;

        foreach (var library in libraries.EnumerateObject())
            yield return library.Name;
    }
}
