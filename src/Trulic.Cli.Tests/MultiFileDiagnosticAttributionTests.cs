using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Diagnostic <see cref="Trulic.Compiler.Ast.SourceLocation"/> carries only
/// line/column — no file. Across a multi-file project the same (line,col) is
/// therefore ambiguous, so <c>compile check</c>/<c>docs</c>/<c>verify</c> must
/// attribute each semantic diagnostic to its owning module's file. These tests
/// pin that a semantic error in one file is rendered with that file's name and
/// never a clean sibling's.
/// </summary>
[Collection("CliConsole")]
public sealed class MultiFileDiagnosticAttributionTests : IDisposable
{
    private readonly string _dir;

    public MultiFileDiagnosticAttributionTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-attr-" + Guid.NewGuid().ToString("N"));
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

    // A clean module with no diagnostics.
    private const string CleanModule = """
        module Test.Clean

        type Email: String
        """;

    // A module with an undefined-type reference (TRULIC2001), a semantic
    // diagnostic located at the field inside this file.
    private const string BadModule = """
        module Test.Bad

        shape Order {
            Status: NoSuchType
        }
        """;

    private void Write(string name, string content) =>
        File.WriteAllText(Path.Combine(_dir, name), content);

    /// <summary>The single output line carrying <paramref name="code"/>.</summary>
    private static string DiagnosticLine(string output, string code) =>
        Assert.Single(output.Split('\n'), l => l.Contains(code, StringComparison.Ordinal));

    [Fact]
    public void Check_SemanticError_IsAttributedToItsFile_NotACleanSibling()
    {
        Write("clean.trulic", CleanModule);
        Write("bad.trulic", BadModule);

        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>("check", "--input", _dir);

        Assert.Equal(1, exit);
        var line = DiagnosticLine(output, "TRULIC2001");
        Assert.Contains("bad.trulic", line, StringComparison.Ordinal);
        Assert.DoesNotContain("clean.trulic", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Docs_SemanticError_IsAttributedToItsFile_NotACleanSibling()
    {
        Write("clean.trulic", CleanModule);
        Write("bad.trulic", BadModule);

        var (exit, output) = CliCommandHarness.Run<CompileDocsCommand>(
            "docs", "--input", _dir, "--output", Path.Combine(_dir, "out"), "--no-verification-status");

        Assert.Equal(1, exit);
        var line = DiagnosticLine(output, "TRULIC2001");
        Assert.Contains("bad.trulic", line, StringComparison.Ordinal);
        Assert.DoesNotContain("clean.trulic", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_SemanticError_IsAttributedToItsFile_NotACleanSibling()
    {
        Write("clean.trulic", CleanModule);
        Write("bad.trulic", BadModule);

        var (exit, output) = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", _dir, "--no-cache");

        Assert.Equal(1, exit);
        var line = DiagnosticLine(output, "TRULIC2001");
        Assert.Contains("bad.trulic", line, StringComparison.Ordinal);
        Assert.DoesNotContain("clean.trulic", line, StringComparison.Ordinal);
    }
}
