using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Config error-diagnostics gate the exit code in <c>check</c>/<c>verify</c>/
/// <c>docs</c> (#479). Before this, an unreadable or malformed
/// <c>trulic.json</c> was rendered and then ignored: the run printed
/// <c>ERR TRULIC4001</c> followed by "Check passed", exit 0, so CI ran
/// without the project's severity overrides. <c>format</c>/<c>fix</c> already
/// hard-failed; these tests pin the three remaining commands to the same rule.
/// </summary>
[Collection("CliConsole")]
public sealed class ConfigErrorExitCodeTests : IDisposable
{
    private readonly string _dir;

    public ConfigErrorExitCodeTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-cfgexit-" + Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private const string CleanModule = """
        module Test.Clean

        type Email: String
        """;

    private void WriteModule() =>
        File.WriteAllText(Path.Combine(_dir, "clean.trulic"), CleanModule);

    private string MalformedConfigPath()
    {
        var path = Path.Combine(_dir, "trulic.json");
        File.WriteAllText(path, "{ not json !");
        return path;
    }

    // ---------------------------------------------------------------------
    // Discovered trulic.json that fails to parse: same rule, exit 1
    // ---------------------------------------------------------------------

    [Fact]
    public void Check_MalformedDiscoveredConfig_ExitsOne()
    {
        WriteModule();
        MalformedConfigPath();
        var (exit, output) = CliCommandHarness.RunIn<CompileCheckCommand>(
            _dir, "check");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4001", output);
        Assert.DoesNotContain("Check passed", output);
    }

    [Fact]
    public void Verify_MalformedDiscoveredConfig_ExitsOne()
    {
        WriteModule();
        MalformedConfigPath();
        var (exit, output) = CliCommandHarness.RunIn<CompileVerifyCommand>(
            _dir, "verify", "--no-cache");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4001", output);
    }

    [Fact]
    public void Docs_MalformedDiscoveredConfig_ExitsOne()
    {
        WriteModule();
        MalformedConfigPath();
        var (exit, output) = CliCommandHarness.RunIn<CompileDocsCommand>(
            _dir, "docs", "--output", Path.Combine(_dir, "docs-out"),
            "--no-verification-status");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4001", output);
    }

    // ---------------------------------------------------------------------
    // Config warnings (unknown field) stay warnings: exit 0, still rendered
    // ---------------------------------------------------------------------

    [Fact]
    public void Check_ConfigWarningOnly_StillPasses()
    {
        WriteModule();
        File.WriteAllText(Path.Combine(_dir, "trulic.json"), """{ "unknown_field": 1 }""");
        var (exit, output) = CliCommandHarness.RunIn<CompileCheckCommand>(
            _dir, "check");

        Assert.Equal(0, exit);
        // The warning is surfaced but does not gate: only error-severity config
        // diagnostics flip the exit code.
        Assert.Contains("TRULIC4002", output);
        Assert.Contains("Check passed", output);
    }
}
