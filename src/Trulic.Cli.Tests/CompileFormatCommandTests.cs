using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Tests for <c>compile format</c> (#217): <c>--check</c> reports without
/// writing, the default rewrites in place, <c>--stdout</c> streams without
/// touching files, and a parse error bails.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileFormatCommandTests : IDisposable
{
    private readonly string _dir;

    public CompileFormatCommandTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-fmt-" + Guid.NewGuid().ToString("N"));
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

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private (int ExitCode, string Output) RunFormat(params string[] args) =>
        CliCommandHarness.Run<CompileFormatCommand>("format", args);

    // An unformatted but valid source: extra blank lines and tight braces.
    private const string Unformatted = "module M\n\n\n\ntrait A { X: Integer }\n";
    private const string Formatted = "module M\n\ntrait A {\n    X: Integer\n}\n";

    [Fact]
    public void Check_OnUnformattedDir_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", Unformatted);
        var (exit, output) = RunFormat("--input", _dir, "--check");

        Assert.Equal(1, exit);
        Assert.Contains("would reformat", output);
        Assert.Equal(Unformatted, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void Check_OnFormattedDir_ExitsZero()
    {
        Write("a.trulic", Formatted);
        var (exit, _) = RunFormat("--input", _dir, "--check");

        Assert.Equal(0, exit);
    }

    [Fact]
    public void Default_RewritesInPlace_AndIsIdempotent()
    {
        var path = Write("a.trulic", Unformatted);
        var (exit, _) = RunFormat("--input", _dir);

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Equal(Formatted, written);

        var (exit2, _) = RunFormat("--input", _dir);
        Assert.Equal(0, exit2);
        Assert.Equal(written, File.ReadAllText(path));
    }

    [Fact]
    public void Stdout_WritesFormattedOutput_WithoutTouchingFile()
    {
        var path = Write("a.trulic", Unformatted);
        var (exit, output) = RunFormat("--input", _dir, "--stdout");

        Assert.Equal(0, exit);
        Assert.Contains("trait A {", output);
        Assert.Equal(Unformatted, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void ParseError_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("bad.trulic", "module M\ntrait {{{ broken");
        var (exit, _) = RunFormat("--input", _dir);

        Assert.Equal(1, exit);
        Assert.Equal("module M\ntrait {{{ broken", File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void EmptyDir_ExitsZero()
    {
        var (exit, _) = RunFormat("--input", _dir);
        Assert.Equal(0, exit);
    }

    [Fact]
    public void CheckAndStdout_Together_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", Unformatted);
        var (exit, output) = RunFormat("--input", _dir, "--check", "--stdout");

        Assert.Equal(1, exit);
        Assert.Contains("mutually exclusive", output);
        Assert.Equal(Unformatted, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void Stdout_OnMultipleFiles_ExitsOne_AndDoesNotWrite()
    {
        var a = Write("a.trulic", Unformatted);
        var b = Write("b.trulic", Unformatted);
        var (exit, output) = RunFormat("--input", _dir, "--stdout");

        Assert.Equal(1, exit);
        Assert.Contains("single .trulic file", output);
        Assert.Equal(Unformatted, File.ReadAllText(a)); // untouched
        Assert.Equal(Unformatted, File.ReadAllText(b));
    }

    [Fact]
    public void InvalidConfig_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", Unformatted);
        Write("trulic.json", "{ \"formatting\": { \"indentStyle\": \"Spaces3\" } }");
        var (exit, output) = RunFormat("--input", _dir);

        Assert.Equal(1, exit);
        Assert.Contains("indentStyle", output);
        Assert.Equal(Unformatted, File.ReadAllText(path)); // untouched
    }
}
