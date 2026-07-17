using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The source-based codegen path (ADR-0018): <c>compile emit</c> writes the
/// same files the source generator would add at build time, replacing any
/// stale <c>*.g.cs</c> so a renamed module cannot leave old code behind.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileEmitCommandTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-emit-").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private const string Module = """
        module Test.Emit

        pure Double(n: Integer): Integer
          verify "concrete case" {
            (3) == 6
          }
        {
          return n * 2;
        }
        """;

    [Fact]
    public void Emit_WritesGeneratedFiles_AndReplacesStaleOnes()
    {
        var input = Path.Combine(_dir, "src");
        var output = Path.Combine(_dir, "gen");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), Module);
        File.WriteAllText(Path.Combine(input, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(output, "Stale.g.cs"), "// leftover from a renamed module");

        var (exit, outputText) = CliCommandHarness.Run<CompileEmitCommand>(
            "emit", "--input", input, "--output", output);

        Assert.Equal(0, exit);
        Assert.Contains("Emitted", outputText);
        Assert.True(File.Exists(Path.Combine(output, "EmitFunctions.g.cs")));
        Assert.True(File.Exists(Path.Combine(output, "Test.Emit.__TrulicVerificationManifest.g.cs")));
        Assert.False(File.Exists(Path.Combine(output, "Stale.g.cs")));

        var functions = File.ReadAllText(Path.Combine(output, "EmitFunctions.g.cs"));
        Assert.Contains("public static long Double(long n)", functions, StringComparison.Ordinal);
        Assert.Contains("[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]", functions, StringComparison.Ordinal);
    }

    [Fact]
    public void Emit_StampsSourceFile_RelativeToWorkingDirectory_WithForwardSlashes()
    {
        // The manifest's SourceFile must not leak the machine's checkout
        // location or OS separator, or regenerated snapshots would churn
        // across machines (ADR-0018).
        var input = Path.Combine(_dir, "src");
        var output = Path.Combine(_dir, "gen");
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), Module);
        File.WriteAllText(Path.Combine(input, "trulic.json"), "{}");

        var previousCwd = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_dir);
        try
        {
            var (exit, _) = CliCommandHarness.Run<CompileEmitCommand>(
                "emit", "--input", "src", "--output", "gen");
            Assert.Equal(0, exit);
        }
        finally
        {
            Directory.SetCurrentDirectory(previousCwd);
        }

        var manifest = File.ReadAllText(Path.Combine(output, "Test.Emit.__TrulicVerificationManifest.g.cs"));
        Assert.Contains("\"src/Module.trulic\"", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain(_dir, manifest, StringComparison.Ordinal);
        Assert.DoesNotContain('\\', manifest);
    }

    [Fact]
    public void Emit_ReproducesBootstrapSnapshot_ByteForByte()
    {
        // The whole-output pin for the CLI regeneration path (ADR-0018):
        // `trulic compile emit`, run from the repo root, must write files
        // byte-identical to the checked-in stage-0 snapshot — including its
        // newline normalization and stamped SourceFile convention, which
        // BootstrapSnapshotTests exercises only through CodeGenPipeline.
        var repoRoot = AppContext.BaseDirectory;
        while (repoRoot is not null && !Directory.Exists(Path.Combine(repoRoot, "src", "Trulic.Compiler", "Generated")))
            repoRoot = Path.GetDirectoryName(repoRoot);
        Assert.NotNull(repoRoot);

        var output = Path.Combine(_dir, "snapshot-regen");
        var previousCwd = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(repoRoot!);
        try
        {
            var (exit, _) = CliCommandHarness.Run<CompileEmitCommand>(
                "emit", "--input", Path.Combine("src", "Trulic.Compiler"), "--output", output);
            Assert.Equal(0, exit);
        }
        finally
        {
            Directory.SetCurrentDirectory(previousCwd);
        }

        var snapshotDir = Path.Combine(repoRoot!, "src", "Trulic.Compiler", "Generated");
        var expected = Directory.GetFiles(snapshotDir, "*.g.cs").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var actual = Directory.GetFiles(output, "*.g.cs").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(expected, actual);
        foreach (var name in expected)
        {
            Assert.Equal(
                File.ReadAllText(Path.Combine(snapshotDir, name!)),
                File.ReadAllText(Path.Combine(output, name!)));
        }
    }

    [Fact]
    public void Emit_WithInvalidConfig_ExitsOne_WritesNothing()
    {
        // Config error-diagnostics gate the exit code (#479), same as every
        // other compile command: a snapshot emitted under default settings
        // would silently differ from the project's.
        var input = Path.Combine(_dir, "cfg");
        var output = Path.Combine(_dir, "cfg-gen");
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), Module);
        File.WriteAllText(Path.Combine(input, "trulic.json"), "{ not valid json !");

        var (exit, outputText) = CliCommandHarness.Run<CompileEmitCommand>(
            "emit", "--input", input, "--output", output);

        Assert.Equal(1, exit);
        Assert.Contains("invalid trulic.json; aborting emit", outputText);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Emit_WithParseError_ExitsOne_WritesNothing()
    {
        var input = Path.Combine(_dir, "bad");
        var output = Path.Combine(_dir, "bad-gen");
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "Broken.trulic"), "module Broken\n\npure X(: Integer\n");
        File.WriteAllText(Path.Combine(input, "trulic.json"), "{}");

        var (exit, outputText) = CliCommandHarness.Run<CompileEmitCommand>(
            "emit", "--input", input, "--output", output);

        Assert.Equal(1, exit);
        Assert.Contains("Emit aborted", outputText);
        Assert.False(Directory.Exists(output));
    }
}
