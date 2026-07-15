using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Config error-diagnostics gate the exit code in <c>check</c>/<c>verify</c>/
/// <c>docs</c> (#479). Before this, an unreadable or malformed
/// <c>trulic.json</c> was rendered and then ignored — `--config ./typo.json`
/// printed <c>ERR TRULIC4001</c> followed by "Check passed", exit 0, so CI ran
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
        Directory.CreateDirectory(_dir);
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

    private string MissingConfigPath() => Path.Combine(_dir, "typo.json");

    private string MalformedConfigPath()
    {
        var path = Path.Combine(_dir, "trulic.json");
        File.WriteAllText(path, "{ not json !");
        return path;
    }

    // ---------------------------------------------------------------------
    // Explicit --config pointing at a nonexistent file: TRULIC4001, exit 1
    // ---------------------------------------------------------------------

    [Fact]
    public void Check_MissingExplicitConfig_ExitsOne()
    {
        WriteModule();
        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>(
            "check", "--input", _dir, "--config", MissingConfigPath());

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4001", output);
        Assert.DoesNotContain("Check passed", output);
    }

    [Fact]
    public void Verify_MissingExplicitConfig_ExitsOne()
    {
        WriteModule();
        var (exit, output) = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", _dir, "--no-cache", "--config", MissingConfigPath());

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4001", output);
        Assert.DoesNotContain("All verifications passed", output);
    }

    [Fact]
    public void Docs_MissingExplicitConfig_ExitsOne()
    {
        WriteModule();
        var outDir = Path.Combine(_dir, "docs-out");
        var (exit, output) = CliCommandHarness.Run<CompileDocsCommand>(
            "docs", "--input", _dir, "--output", outDir, "--no-verification-status",
            "--config", MissingConfigPath());

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4001", output);
        Assert.DoesNotContain("Documentation complete", output);
        // Aborting means no artifacts: docs must not be generated under a
        // config the project asked for but that never loaded.
        Assert.False(Directory.Exists(outDir));
    }

    // ---------------------------------------------------------------------
    // Discovered trulic.json that fails to parse: same rule, exit 1
    // ---------------------------------------------------------------------

    [Fact]
    public void Check_MalformedDiscoveredConfig_ExitsOne()
    {
        WriteModule();
        MalformedConfigPath();
        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>(
            "check", "--input", _dir);

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4001", output);
        Assert.DoesNotContain("Check passed", output);
    }

    [Fact]
    public void Verify_MalformedDiscoveredConfig_ExitsOne()
    {
        WriteModule();
        MalformedConfigPath();
        var (exit, output) = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", _dir, "--no-cache");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4001", output);
    }

    [Fact]
    public void Docs_MalformedDiscoveredConfig_ExitsOne()
    {
        WriteModule();
        MalformedConfigPath();
        var (exit, output) = CliCommandHarness.Run<CompileDocsCommand>(
            "docs", "--input", _dir, "--output", Path.Combine(_dir, "docs-out"),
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
        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>(
            "check", "--input", _dir);

        Assert.Equal(0, exit);
        // The warning is surfaced but does not gate: only error-severity config
        // diagnostics flip the exit code.
        Assert.Contains("TRULIC4002", output);
        Assert.Contains("Check passed", output);
    }
}
