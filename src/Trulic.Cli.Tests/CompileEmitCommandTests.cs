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

        var (exit, outputText) = CliCommandHarness.RunIn<CompileEmitCommand>(
            input, "emit", "--output", output);

        Assert.Equal(0, exit);
        Assert.Contains("Emitted", outputText);
        Assert.True(File.Exists(Path.Combine(output, "EmitFunctions.g.cs")));
        Assert.True(File.Exists(Path.Combine(output, "Test.Emit.__TrulicVerificationManifest.g.cs")));
        Assert.False(File.Exists(Path.Combine(output, "Stale.g.cs")));

        var functions = File.ReadAllText(Path.Combine(output, "EmitFunctions.g.cs"));
        Assert.Contains("public static long Double(long n)", functions, StringComparison.Ordinal);
        Assert.Contains("[global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]", functions, StringComparison.Ordinal);
    }

    [Fact]
    public void Emit_StampsSourceFile_RelativeToTheRoot_WithForwardSlashes()
    {
        // The manifest's SourceFile must not leak the machine's checkout
        // location or OS separator, or regenerated snapshots would churn
        // across machines (ADR-0018). The command starts in src/ and walks up
        // to the trulic.json above it, so the path is relative to that root.
        var input = Path.Combine(_dir, "src");
        var output = Path.Combine(_dir, "gen");
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), Module);
        File.WriteAllText(Path.Combine(_dir, "trulic.json"), "{}");

        var (exit, _) = CliCommandHarness.RunIn<CompileEmitCommand>(input, "emit", "--output", output);
        Assert.Equal(0, exit);

        var manifest = File.ReadAllText(Path.Combine(output, "Test.Emit.__TrulicVerificationManifest.g.cs"));
        Assert.Contains("\"src/Module.trulic\"", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain(_dir, manifest, StringComparison.Ordinal);
        Assert.DoesNotContain('\\', manifest);
    }

    [Fact]
    public void Emit_ReproducesBootstrapSnapshot_ByteForByte()
    {
        // Git can convert the snapshot to CRLF at checkout; emitted output
        // must still match the complete snapshot with canonical LF newlines.
        // emit acts on a whole system, so the compiler's own modules are
        // copied into a system of their own at the same root-relative paths.
        var repoRoot = AppContext.BaseDirectory;
        while (repoRoot is not null && !Directory.Exists(Path.Combine(repoRoot, "src", "Trulic.Compiler", "Generated")))
            repoRoot = Path.GetDirectoryName(repoRoot);
        Assert.NotNull(repoRoot);

        var system = Path.Combine(_dir, "system");
        var compiler = Path.Combine(repoRoot!, "src", "Trulic.Compiler");
        foreach (var source in Directory.GetFiles(compiler, "*.trulic", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(repoRoot!, source);
            if (relative.Split(Path.DirectorySeparatorChar).Any(segment => segment is "bin" or "obj"))
                continue;
            var copy = Path.Combine(system, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(source, copy);
        }
        var config = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(repoRoot!, "trulic.json")))!.AsObject();
        config.Remove("exclude");
        File.WriteAllText(Path.Combine(system, "trulic.json"), config.ToJsonString());

        var output = Path.Combine(_dir, "snapshot-regen");
        var (exit, _) = CliCommandHarness.RunIn<CompileEmitCommand>(system, "emit", "--output", output);
        Assert.Equal(0, exit);

        var snapshotDir = Path.Combine(repoRoot!, "src", "Trulic.Compiler", "Generated");
        var expected = Directory.GetFiles(snapshotDir, "*.g.cs").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var actual = Directory.GetFiles(output, "*.g.cs").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(expected, actual);
        foreach (var name in expected)
        {
            Assert.Equal(
                File.ReadAllText(Path.Combine(snapshotDir, name!)).ReplaceLineEndings("\n"),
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

        var (exit, outputText) = CliCommandHarness.RunIn<CompileEmitCommand>(
            input, "emit", "--output", output);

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

        var (exit, outputText) = CliCommandHarness.RunIn<CompileEmitCommand>(
            input, "emit", "--output", output);

        Assert.Equal(1, exit);
        Assert.Contains("Emit aborted", outputText);
        Assert.False(Directory.Exists(output));
    }
}
