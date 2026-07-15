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

    [Fact]
    public void Verify_ParseError_IsAttributedToItsFile()
    {
        // #481: an unparseable file has no module name, which used to leave its
        // parse diagnostics file-less in `compile verify` output. They must be
        // attributed to the offending file like semantic diagnostics are.
        Write("clean.trulic", CleanModule);
        Write("broken.trulic", "module Broken {{{ nope");

        var (exit, output) = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", _dir, "--no-cache");

        Assert.Equal(1, exit);
        var parseErrorLines = output.Split('\n')
            .Where(l => l.Contains("ERR TRULIC1", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(parseErrorLines);
        // Every parse-error line carries the owning file; none are file-less
        // and none implicate the clean sibling.
        Assert.All(parseErrorLines, l =>
        {
            Assert.Contains("broken.trulic", l, StringComparison.Ordinal);
            Assert.DoesNotContain("clean.trulic", l, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Check_NestedFilesWithSameLeafName_RenderDistinguishablePaths()
    {
        // #481: GetFileName collapses a/M.trulic and b/M.trulic to "M.trulic".
        // Paths must render relative to --input so the two stay tellable apart.
        Directory.CreateDirectory(Path.Combine(_dir, "a"));
        Directory.CreateDirectory(Path.Combine(_dir, "b"));
        Write(Path.Combine("a", "M.trulic"), CleanModule);
        Write(Path.Combine("b", "M.trulic"), BadModule);

        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>(
            "check", "--input", _dir);

        Assert.Equal(1, exit);
        var line = DiagnosticLine(output, "TRULIC2001");
        Assert.Contains(Path.Combine("b", "M.trulic"), line, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.Combine("a", "M.trulic"), line, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_NestedFilesWithSameLeafName_RenderDistinguishablePaths()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "a"));
        Directory.CreateDirectory(Path.Combine(_dir, "b"));
        Write(Path.Combine("a", "M.trulic"), CleanModule);
        Write(Path.Combine("b", "M.trulic"), BadModule);

        var (exit, output) = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", _dir, "--no-cache");

        Assert.Equal(1, exit);
        var line = DiagnosticLine(output, "TRULIC2001");
        Assert.Contains(Path.Combine("b", "M.trulic"), line, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.Combine("a", "M.trulic"), line, StringComparison.Ordinal);
    }
}
