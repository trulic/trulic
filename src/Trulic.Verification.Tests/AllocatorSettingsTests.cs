using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The run settings set the glibc allocator variables that bound this suite's
/// memory, and the project applies the file with <c>RunSettingsFilePath</c>.
/// <c>CONTRIBUTING.md</c> § "The verification suite carries its own memory
/// settings" states the mechanism; #926 carries the measurement.
///
/// <para>Both halves of the wiring fail silently, which is why they are pinned
/// here: the settings run on every platform, so this pin does too. It reaches
/// the wiring and not the effect. glibc makes an arena per thread on demand, so
/// a host that ran few threads is under any limit whether or not the limit is
/// set, and an assertion over the arena count stays green with the wiring
/// deleted.</para>
/// </summary>
public class AllocatorSettingsTests
{
    /// <summary>
    /// The settings the measurement chose, held apart from the file so an edit
    /// to a value is red.
    /// <see cref="EveryVariableTheRunSettingsDeclares_ReachesTheTestHost"/>
    /// takes its axis from the file, so it agrees with whatever the file says.
    /// </summary>
    private static readonly (string Name, string Value)[] MeasuredSettings =
    {
        ("MALLOC_ARENA_MAX", "2"),
        ("MALLOC_TRIM_THRESHOLD_", "131072"),
        ("MALLOC_MMAP_THRESHOLD_", "131072"),
        ("MALLOC_TOP_PAD_", "0"),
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
                + "Trulic.Verification.Tests.csproj, and check whether the command line "
                + "overrode it with --settings:\n"
                + string.Join("\n", wrong));
    }

    [Fact]
    public void TheRunSettings_DeclareEveryMeasuredSetting()
    {
        var declared = DeclaredVariables();

        var missing = MeasuredSettings
            .Where(s => !declared.Contains(s))
            .Select(s => $"{s.Name}={s.Value}")
            .ToArray();

        Assert.True(
            missing.Length == 0,
            "these settings left " + RunSettingsPath() + ": " + string.Join(", ", missing)
                + "\nthe file declares: "
                + string.Join(", ", declared.Select(d => $"{d.Name}={d.Value}")));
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
            RecordedProjectMetadata.RepositoryRoot,
            "src",
            "Trulic.Verification.Tests",
            "Trulic.Verification.Tests.runsettings");

    private static string Show(string? value) => value is null ? "no value" : $"'{value}'";
}
