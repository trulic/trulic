using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The zero-input contract for the three gate commands: <c>compile check</c>
/// and <c>compile format --check</c> here, <c>compile verify</c> in
/// <see cref="CompileVerifyCommandTests"/>. A gate that passes on an empty
/// directory reports a green build for a renamed or emptied domain tree, so
/// each command refuses and names the directory it looked in;
/// <c>--allow-empty</c> is the explicit opt-in for a tree that may hold no
/// modules. The in-place and <c>--stdout</c> format modes are not gates and
/// keep their notice.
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
