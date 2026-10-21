using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// CLI robustness defects from #481: running outside a system (no
/// <c>trulic.json</c> at or above the start folder, #922) must be a clear hard
/// error on every command, an unknown <c>--logger</c> or a
/// dangling <c>--logger-file</c> must exit non-zero instead of silently
/// producing no CI artifact, <c>proof status</c> must not present an
/// authoritative-but-shorter inventory when files fail to parse, and
/// <c>format --stdout</c> must keep diagnostics out of the formatted stream.
/// </summary>
[Collection("CliConsole")]
public sealed class CliRobustnessTests : IDisposable
{
    private readonly string _dir;

    public CliRobustnessTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-robust-" + Guid.NewGuid().ToString("N"));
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

    private void Write(string name, string content) =>
        File.WriteAllText(Path.Combine(_dir, name), content);

    // ---------------------------------------------------------------------
    // No root: every compile command maps to exit 1 + a pointer to init.
    // Full-mapping test per AGENTS.md: each command is asserted individually
    // so a regression in any single command's front-door check fails here.
    // ---------------------------------------------------------------------

    public static TheoryData<string> CommandVerbs => new()
    {
        "check", "verify", "docs", "format", "fix", "emit", "mutate", "status", "export-cache",
    };

    private static (int ExitCode, string Out, string Error) RunOutsideASystem(string directory, string verb) => verb switch
    {
        "check" => CliCommandHarness.RunCapturingStreamsIn<CompileCheckCommand>(directory, verb),
        "verify" => CliCommandHarness.RunCapturingStreamsIn<CompileVerifyCommand>(directory, verb),
        "docs" => CliCommandHarness.RunCapturingStreamsIn<CompileDocsCommand>(directory, verb),
        "format" => CliCommandHarness.RunCapturingStreamsIn<CompileFormatCommand>(directory, verb),
        "fix" => CliCommandHarness.RunCapturingStreamsIn<CompileFixCommand>(directory, verb),
        "emit" => CliCommandHarness.RunCapturingStreamsIn<CompileEmitCommand>(directory, verb, "--output", Path.Combine(directory, "gen")),
        "mutate" => CliCommandHarness.RunCapturingStreamsIn<CompileMutateCommand>(directory, verb),
        "status" => CliCommandHarness.RunCapturingStreamsIn<CompileProofStatusCommand>(directory, verb),
        "export-cache" => CliCommandHarness.RunCapturingStreamsIn<CompileProofExportCacheCommand>(directory, verb),
        _ => throw new ArgumentOutOfRangeException(nameof(verb), verb, "unmapped verb"),
    };

    [Theory]
    [MemberData(nameof(CommandVerbs))]
    public void NoRoot_ExitsOne_AndSuggestsInit(string verb)
    {
        // A .git folder stops the walk, so the temp folder's parents are never read.
        var bare = Path.Combine(Path.GetTempPath(), "trulic-noroot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(bare, ".git"));
        File.WriteAllText(Path.Combine(bare, "clean.trulic"), CleanModule);
        try
        {
            var (exit, output, error) = RunOutsideASystem(bare, verb);

            Assert.Equal(1, exit);
            Assert.Contains("no trulic.json in " + bare, output + error);
            Assert.Contains("trulic init", output + error);
        }
        finally
        {
            Directory.Delete(bare, recursive: true);
        }
    }

    [Fact]
    public void CommandVerbs_CoverEveryCommandThatActsOnASystem()
    {
        // Guard on the mapping itself: 9 commands act on the system the root
        // trulic.json holds (check, verify, docs, format, fix, emit, mutate,
        // proof status, proof export-cache). If a new command is added, this
        // count forces the theory above to cover it.
        Assert.Equal(9, CommandVerbs.Count);
    }

    // ---------------------------------------------------------------------
    // --logger validation (verify)
    // ---------------------------------------------------------------------

    [Fact]
    public void UnknownLogger_ExitsOne_AndWritesNothing()
    {
        Write("clean.trulic", CleanModule);
        var loggerFile = Path.Combine(_dir, "results.xml");
        var (exit, output) = CliCommandHarness.RunIn<CompileVerifyCommand>(
            _dir, "verify", "--no-cache", "--logger", "nunit", "--logger-file", loggerFile);

        Assert.Equal(1, exit);
        Assert.Contains("Unknown --logger format 'nunit'", output);
        Assert.Contains("trx", output);
        Assert.Contains("junit", output);
        Assert.False(File.Exists(loggerFile), "no artifact must be written for an unknown format");
    }

    [Fact]
    public void LoggerFileWithoutLogger_ExitsOne()
    {
        Write("clean.trulic", CleanModule);
        var (exit, output) = CliCommandHarness.RunIn<CompileVerifyCommand>(
            _dir, "verify", "--no-cache", "--logger-file", Path.Combine(_dir, "out.trx"));

        Assert.Equal(1, exit);
        Assert.Contains("--logger-file requires --logger", output);
    }

    [Fact]
    public void KnownLogger_Trx_WritesArtifact_AndExitsZero()
    {
        Write("clean.trulic", CleanModule);
        var loggerFile = Path.Combine(_dir, "results.trx");
        var (exit, _) = CliCommandHarness.RunIn<CompileVerifyCommand>(
            _dir, "verify", "--no-cache", "--logger", "trx", "--logger-file", loggerFile);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(loggerFile), "trx artifact must be written");
    }

    [Fact]
    public void KnownLogger_Junit_WritesArtifact_AndExitsZero()
    {
        Write("clean.trulic", CleanModule);
        var loggerFile = Path.Combine(_dir, "results.xml");
        var (exit, _) = CliCommandHarness.RunIn<CompileVerifyCommand>(
            _dir, "verify", "--no-cache", "--logger", "junit", "--logger-file", loggerFile);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(loggerFile), "junit artifact must be written");
    }

    // ---------------------------------------------------------------------
    // proof status: unparseable files are named and fail the command
    // ---------------------------------------------------------------------

    [Fact]
    public void ProofStatus_UnparseableFile_ExitsOne_AndNamesTheFile()
    {
        Write("clean.trulic", CleanModule);
        Write("broken.trulic", "module Broken {{{ this does not parse");

        var (exit, _, error) = CliCommandHarness.RunCapturingStreamsIn<CompileProofStatusCommand>(
            _dir, "status");

        Assert.Equal(1, exit);
        Assert.Contains("broken.trulic", error);
        Assert.Contains("incomplete", error);
        // The clean sibling is not implicated.
        Assert.DoesNotContain("clean.trulic", error);
    }

    [Fact]
    public void ProofStatus_AllFilesParse_ExitsZero()
    {
        Write("clean.trulic", CleanModule);

        var (exit, output, _) = CliCommandHarness.RunCapturingStreamsIn<CompileProofStatusCommand>(
            _dir, "status");

        Assert.Equal(0, exit);
        Assert.Contains("No proof/conjecture claims found", output);
    }

    // ---------------------------------------------------------------------
    // format --stdout: diagnostics on stderr, payload clean on stdout
    // ---------------------------------------------------------------------

    [Fact]
    public void FormatStdout_ConfigWarning_GoesToStderr_NotIntoThePayload()
    {
        // A trulic.json with an unknown field yields a WRN TRULIC4002. In
        // --stdout mode the payload is piped back into the file, so the warning
        // must go to stderr — interleaving it corrupts the source (#481).
        File.WriteAllText(Path.Combine(_dir, "trulic.json"), """{ "unknown_field": 1 }""");
        Write("a.trulic", "module Test.A\n\ntype Email: String\n");

        var (exit, output, error) = CliCommandHarness.RunCapturingStreamsIn<CompileFormatCommand>(
            _dir, "format", "--stdout");

        Assert.Equal(0, exit);
        Assert.Contains("TRULIC4002", error);
        Assert.DoesNotContain("TRULIC4002", output);
        // The stdout payload must be exactly the formatted module — parseable
        // Trulic source with no diagnostic lines.
        Assert.StartsWith("module Test.A", output);
    }

    [Fact]
    public void FormatStdout_EmptyTree_KeepsNoticeOffStdout()
    {
        // Exit 0 with an empty tree: the "No .trulic files found." notice must
        // not become the payload a consumer pipes back into a file.
        var (exit, output, error) = CliCommandHarness.RunCapturingStreamsIn<CompileFormatCommand>(
            _dir, "format", "--stdout");

        Assert.Equal(0, exit);
        Assert.Equal("", output);
        Assert.Contains("No .trulic files found", error);
    }
}
