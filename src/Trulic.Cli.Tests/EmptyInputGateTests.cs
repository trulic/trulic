using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The zero-input contract for the gate commands: <c>compile check</c> and
/// <c>compile format --check</c> here, <c>compile verify</c> in
/// <see cref="CompileVerifyCommandTests"/>, <c>compile mutate</c> in
/// <see cref="CompileMutateCommandTests"/>.
/// <see cref="Trulic.Cli.CliPolicy.CliPolicyFunctions.EmptyInputVerdict"/>
/// states the rule. The in-place and <c>--stdout</c> format modes are not
/// gates and keep their notice.
/// </summary>
[Collection("CliConsole")]
public sealed class EmptyInputGateTests : IDisposable
{
    private readonly string _dir;

    public EmptyInputGateTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-empty-" + Guid.NewGuid().ToString("N"));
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
            // Best-effort cleanup: a transient CI file lock must not fail the run.
        }
    }

    private string ExpectedRefusal =>
        $"Error: no .trulic files found in {_dir}. Pass --allow-empty if an empty tree is expected.";

    private string ExpectedNotice => $"No .trulic files found in {_dir} (--allow-empty).";

    [Fact]
    public void Check_EmptyTree_ExitsOne_AndNamesTheDirectory()
    {
        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>("check", "--input", _dir);

        Assert.Equal(1, exit);
        Assert.Contains(ExpectedRefusal, output, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_EmptyTree_AllowEmpty_ExitsZero()
    {
        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>(
            "check", "--input", _dir, "--allow-empty");

        Assert.Equal(0, exit);
        Assert.Contains(ExpectedNotice, output, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatCheck_EmptyTree_ExitsOne_AndNamesTheDirectory()
    {
        var (exit, output) = CliCommandHarness.Run<CompileFormatCommand>(
            "format", "--input", _dir, "--check");

        Assert.Equal(1, exit);
        Assert.Contains(ExpectedRefusal, output, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatCheck_EmptyTree_AllowEmpty_ExitsZero()
    {
        var (exit, output) = CliCommandHarness.Run<CompileFormatCommand>(
            "format", "--input", _dir, "--check", "--allow-empty");

        Assert.Equal(0, exit);
        Assert.Contains(ExpectedNotice, output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("docs")]
    [InlineData("emit")]
    [InlineData("fix")]
    public void NonGateCommands_EmptyTree_ExitZeroWithANotice(string verb)
    {
        // Three of the four non-gates CONTEXT.md's "Gate command" entry names:
        // they produce output rather than a verdict, so an empty tree leaves
        // them with nothing to do. The fourth, `compile format` in place, has
        // its own test below. The claim is prose until something runs it.
        var (exit, output) = verb switch
        {
            "docs" => CliCommandHarness.Run<CompileDocsCommand>(
                "docs", "--input", _dir, "--output", Path.Combine(_dir, "out")),
            "emit" => CliCommandHarness.Run<CompileEmitCommand>(
                "emit", "--input", _dir, "--output", Path.Combine(_dir, "gen")),
            _ => CliCommandHarness.Run<CompileFixCommand>("fix", "--input", _dir),
        };

        Assert.Equal(0, exit);
        Assert.Contains("No .trulic files found", output, StringComparison.Ordinal);
        Assert.DoesNotContain("--allow-empty", output, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatInPlace_EmptyTree_ExitsZero()
    {
        // Rewriting nothing is not a gate result: the in-place mode keeps its
        // notice and exit 0, so the refusal above cannot be read as "format
        // refuses on an empty tree".
        var (exit, output) = CliCommandHarness.Run<CompileFormatCommand>(
            "format", "--input", _dir);

        Assert.Equal(0, exit);
        Assert.Contains("No .trulic files found", output, StringComparison.Ordinal);
        Assert.DoesNotContain("--allow-empty", output, StringComparison.Ordinal);
    }
}
