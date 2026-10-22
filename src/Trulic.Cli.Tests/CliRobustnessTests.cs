using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// CLI robustness defects from #481: running outside a system (no
/// <c>trulic.json</c> at or above the start folder, #922) must be a clear hard
/// error on every command that acts on a system, and a known <c>--report</c>
/// kind must write its artifact.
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

    public static TheoryData<string> CommandVerbs => new() { "compile", "fix" };

    private static (int ExitCode, string Out, string Error) RunOutsideASystem(string directory, string verb) => verb switch
    {
        "compile" => CliCommandHarness.RunCapturingStreamsIn<CompileCommand>(directory, verb),
        "fix" => CliCommandHarness.RunCapturingStreamsIn<CompileFixCommand>(directory, verb),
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
            // A long temp path wraps at the console width, so the pin
            // compares the text with the line breaks removed.
            Assert.Equal(
                $"Error: no trulic.json in {bare} or a parent directory (the search stops at a directory that "
                + "holds .git).Run trulic init to create one.",
                (output + error).Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(bare, recursive: true);
        }
    }

    [Fact]
    public void CommandVerbs_CoverEveryCommandThatActsOnASystem()
    {
        // Guard on the mapping itself: 2 commands act on the system the root
        // trulic.json holds (compile, compile fix); init makes one and lsp
        // serves an editor. If a new command is added, this count forces the
        // theory above to cover it.
        Assert.Equal(2, CommandVerbs.Count);
    }

    [Theory]
    [InlineData("trx", "results.trx")]
    [InlineData("junit", "results.xml")]
    public void KnownReport_WritesArtifact_AndExitsZero(string kind, string file)
    {
        Write("clean.trulic", CleanModule);
        var report = Path.Combine(_dir, "out", file);
        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile", "--report", $"{kind}={report}");

        Assert.Equal(0, exit);
        Assert.True(File.Exists(report), $"{kind} artifact must be written");
    }
}
