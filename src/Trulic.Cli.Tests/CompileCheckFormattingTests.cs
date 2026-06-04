using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// <c>compile check</c> emits exactly one <c>TRULIC9001</c> per unformatted
/// file (#217), at Warning by default and Error when <c>trulic.json</c>
/// overrides it.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileCheckFormattingTests : IDisposable
{
    private readonly string _dir;

    public CompileCheckFormattingTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-chk-" + Guid.NewGuid().ToString("N"));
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

    private void Write(string name, string content) =>
        File.WriteAllText(Path.Combine(_dir, name), content);

    private (int ExitCode, string Output) RunCheck(params string[] args) =>
        CliCommandHarness.Run<CompileCheckCommand>("check", args);

    private const string Unformatted = "module M\n\n\n\ntrait A { X: Integer }\n";
    private const string Formatted = "module M\n\ntrait A {\n    X: Integer\n}\n";

    [Fact]
    public void Check_UnformattedFile_EmitsTrulic9001Warning_ExitsZero()
    {
        Write("a.trulic", Unformatted);
        var (exit, output) = RunCheck("--input", _dir);

        Assert.Contains("TRULIC9001", output);
        Assert.Equal(0, exit); // warning does not fail the check
    }

    [Fact]
    public void Check_FormattedFile_EmitsNoFormattingDiagnostic()
    {
        Write("a.trulic", Formatted);
        var (exit, output) = RunCheck("--input", _dir);

        Assert.DoesNotContain("TRULIC9001", output);
        Assert.Equal(0, exit);
    }

    [Fact]
    public void Check_WithErrorOverride_UnformattedFile_ExitsOne()
    {
        Write("a.trulic", Unformatted);
        Write("trulic.json", "{ \"diagnostics\": { \"TRULIC9001\": \"error\" } }");
        var (exit, output) = RunCheck("--input", _dir);

        Assert.Contains("TRULIC9001", output);
        Assert.Equal(1, exit);
    }

    [Fact]
    public void Check_WithNoneOverride_SuppressesFormattingDiagnostic()
    {
        Write("a.trulic", Unformatted);
        Write("trulic.json", "{ \"diagnostics\": { \"TRULIC9001\": \"none\" } }");
        var (exit, output) = RunCheck("--input", _dir);

        Assert.DoesNotContain("TRULIC9001", output);
        Assert.Equal(0, exit);
    }
}
