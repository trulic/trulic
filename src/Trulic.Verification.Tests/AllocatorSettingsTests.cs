using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The suite's peak memory sits in glibc malloc arenas, so
/// <c>Trulic.Verification.Tests.runsettings</c> sets four <c>MALLOC_*</c>
/// variables, and the project wires that file in with
/// <c>RunSettingsFilePath</c>. Both halves fail silently: a dropped wiring
/// leaves the suite green on an idle machine and killed on a busy one, which
/// is the shape #926 reports.
///
/// <para>The pin is a plumbing check, and it runs on every platform, because
/// the run settings set the variables on every platform. It does not measure
/// the arena count. glibc makes an arena per thread on demand, so a host that
/// ran few threads is under any limit whether or not the limit is set, and an
/// assertion over that count stays green with the wiring deleted. The arena
/// figures are in the pull request that adds this file.</para>
/// </summary>
public class AllocatorSettingsTests
{
    /// <summary>
    /// The variables the run settings must declare.
    /// <see cref="EveryVariableTheRunSettingsDeclares_ReachesTheTestHost"/>
    /// takes its axis from the file, so it says nothing when a variable leaves
    /// the file. This list is what makes that removal red.
    /// </summary>
    private static readonly string[] GlibcAllocatorVariables =
    {
        "MALLOC_ARENA_MAX",
        "MALLOC_TRIM_THRESHOLD_",
        "MALLOC_MMAP_THRESHOLD_",
        "MALLOC_TOP_PAD_",
    };

    [Fact]
    public void EveryVariableTheRunSettingsDeclares_ReachesTheTestHost()
    {
        var declared = DeclaredVariables();

        // A file that declares nothing satisfies the rule below.
        Assert.NotEmpty(declared);

        var wrong = declared
            .Select(v => (v.Name, v.Value, Actual: Environment.GetEnvironmentVariable(v.Name)))
            .Where(v => !string.Equals(v.Value, v.Actual, StringComparison.Ordinal))
            .Select(v => $"{v.Name}: the run settings say '{v.Value}', the host has {Show(v.Actual)}")
            .ToArray();

        Assert.True(
            wrong.Length == 0,
            "the run settings did not reach the test host. Read RunSettingsFilePath in "
                + "Trulic.Verification.Tests.csproj:\n"
                + string.Join("\n", wrong));
    }

    [Fact]
    public void TheRunSettings_DeclareEveryGlibcAllocatorVariable()
    {
        var declared = DeclaredVariables().Select(v => v.Name).ToArray();

        var missing = GlibcAllocatorVariables.Except(declared, StringComparer.Ordinal).ToArray();

        Assert.True(
            missing.Length == 0,
            "these variables left " + RunSettingsPath() + ": " + string.Join(", ", missing));
    }

    private static (string Name, string Value)[] DeclaredVariables() =>
        XDocument.Load(RunSettingsPath())
            .Root!
            .Elements("RunConfiguration")
            .Elements("EnvironmentVariables")
            .Elements()
            .Select(e => (e.Name.LocalName, e.Value))
            .ToArray();

    /// <summary>
    /// The file the test runner reads, not a copy of it in the output
    /// directory: a stale copy reports a wiring that no longer holds.
    /// </summary>
    private static string RunSettingsPath() =>
        Path.Combine(
            RepositoryRoot(),
            "src",
            "Trulic.Verification.Tests",
            "Trulic.Verification.Tests.runsettings");

    private static string RepositoryRoot()
    {
        var value = typeof(AllocatorSettingsTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "TrulicRepositoryRoot")
            ?.Value;
        Assert.False(string.IsNullOrEmpty(value), "the test project must record TrulicRepositoryRoot");
        return Path.GetFullPath(value!);
    }

    private static string Show(string? value) => value is null ? "no value" : $"'{value}'";
}
