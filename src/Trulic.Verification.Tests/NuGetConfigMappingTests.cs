using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Package source mapping is inherited and <c>clear</c> does not reset it, so a
/// mapping added to the repository root silently takes every source a nested
/// <c>nuget.config</c> adds out of consideration. The solver feed of ADR-0031
/// introduced the first mapping here, and the probe of ADR-0023 stopped
/// restoring the moment it did (NU1101).
///
/// <para>The rule is therefore stated over every <c>nuget.config</c> git
/// tracks, not over the two that exist today: a third one added without a
/// mapping is the same defect again, and it would restore from nuget.org
/// instead of failing.</para>
/// </summary>
public class NuGetConfigMappingTests
{
    [Fact]
    public void EveryNuGetConfig_MapsEverySourceItAdds()
    {
        var configs = TrackedNuGetConfigs();

        // The rule below is silent over an empty population, and the population
        // is what a move or a rename changes.
        Assert.NotEmpty(configs);

        var unmapped = configs
            .Select(path => (Path: path, Document: XDocument.Load(path)))
            .Where(c => Added(c.Document).Length > 0)
            .Select(c => (c.Path, Missing: Added(c.Document).Except(Mapped(c.Document)).ToArray()))
            .Where(c => c.Missing.Length > 0)
            .Select(c => $"{c.Path}: {string.Join(", ", c.Missing)}")
            .ToArray();

        Assert.True(
            unmapped.Length == 0,
            "these sources are declared and never mapped:\n" + string.Join("\n", unmapped));
    }

    private static string[] Added(XDocument config) =>
        config.Root!.Elements("packageSources")
            .Elements("add")
            .Select(e => (string?)e.Attribute("key") ?? "")
            .ToArray();

    private static string[] Mapped(XDocument config) =>
        config.Root!.Elements("packageSourceMapping")
            .Elements("packageSource")
            .Select(e => (string?)e.Attribute("key") ?? "")
            .ToArray();

    /// <summary>
    /// The population comes from git rather than from a directory scan, so a
    /// build output directory cannot add to it and a file this test forgot to
    /// look for cannot go missing from it.
    ///
    /// <para>The pathspecs are case-insensitive because NuGet's own lookup is:
    /// a file named <c>NuGet.Config</c>, the spelling NuGet's documentation
    /// uses, is read by NuGet and matched by no case-sensitive glob. It would
    /// otherwise leave the population short while the guard above still
    /// passes on the files that were found.</para>
    /// </summary>
    private static string[] TrackedNuGetConfigs()
    {
        var root = Path.GetFullPath(RecordedRepositoryRoot());
        var info = new ProcessStartInfo(
            "git", "ls-files -z -- \":(icase)**/nuget.config\" \":(icase)nuget.config\"")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("could not start git");
        var listing = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);

        return listing
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(relative => Path.Combine(root, relative))
            .ToArray();
    }

    private static string RecordedRepositoryRoot()
    {
        var value = typeof(NuGetConfigMappingTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "TrulicRepositoryRoot")
            ?.Value;
        Assert.False(string.IsNullOrEmpty(value), "the test project must record TrulicRepositoryRoot");
        return value!;
    }
}
