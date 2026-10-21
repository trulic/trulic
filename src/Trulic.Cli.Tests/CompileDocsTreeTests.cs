using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// A bare <c>trulic compile</c> (#922): every run in the
/// <c>docs</c> section of <c>trulic.json</c>, then the tree's own
/// <c>README.md</c>. The page's text is pinned by
/// <c>DocumentationTreeIndexTests</c>; these tests measure what only a real
/// run can show: that each run writes what its single-run spelling writes,
/// that the page links what the runs produced, and that a failure leaves no
/// page describing output that is not there.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileDocsTreeTests : IDisposable
{
    private readonly string _root;

    public CompileDocsTreeTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "trulic-tree-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private const string AlphaModule = """
        module Tree.Alpha

        pure Twice(n: Integer): Integer
          verify "doubles its input" {
            (2) == 4
          }
        {
          return n * 2;
        }
        """;

    private const string BetaModule = """
        module Tree.Beta

        type Email: String
        """;

    private const string GammaModule = """
        module Tree.Gamma

        type Name: String
        """;

    private const string TwoRuns = """
        {
          "docs": {
            "root": "out",
            "runs": [
              { "input": "lib", "output": "lib" },
              { "input": "app", "output": "nested/app" }
            ]
          }
        }
        """;

    private string Config(string json)
    {
        var path = Path.Combine(_root, "trulic.json");
        File.WriteAllText(path, json);
        return path;
    }

    private void Source(string dir, string name, string content)
    {
        var path = Path.Combine(_root, dir);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, name), content);
    }

    private void TwoSourceTrees()
    {
        Source("lib", "Alpha.trulic", AlphaModule);
        Source("app", "Beta.trulic", BetaModule);
        Source("app", "Gamma.trulic", GammaModule);
    }

    // A bare `trulic compile` builds the tree; `compile docs --input` is one run.
    private static (int Exit, string Output) Build(params string[] args) =>
        CliCommandHarness.Run<CompileCommand>("compile", args);

    private static (int Exit, string Output) Docs(params string[] args) =>
        CliCommandHarness.Run<CompileDocsCommand>("docs", args);

    private static Dictionary<string, string> Tree(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(dir, f), File.ReadAllText, StringComparer.Ordinal);

    [Fact]
    public void EachRun_WritesExactlyWhatItsSingleRunWrites()
    {
        // The tree mode is a loop over the single run, not a second
        // implementation of it, and this is what holds it to that: the same
        // bytes, manifest included, for both spellings of each run. Neither
        // spelling names a config, and `app` carries its own, so a tree run
        // that handed every run the root config would differ in docs.json's
        // emit namespace.
        TwoSourceTrees();
        Config(TwoRuns);
        File.WriteAllText(Path.Combine(_root, "app", "trulic.json"), """{ "namespace_prefix": "Nested" }""");

        var previousCwd = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_root);
        try
        {
            var (exit, output) = Build("--deterministic");
            Assert.True(exit == 0, output);

            foreach (var (input, outDir) in new[] { ("lib", "lib"), ("app", "nested/app") })
            {
                var singleOut = Path.Combine(_root, "single", outDir);
                var (singleExit, singleOutput) = Docs(
                    "--input", Path.Combine(_root, input), "--output", singleOut, "--deterministic");
                Assert.True(singleExit == 0, singleOutput);
                Assert.Equal(Tree(singleOut), Tree(Path.Combine(_root, "out", outDir)));
            }
        }
        finally
        {
            Directory.SetCurrentDirectory(previousCwd);
        }

        Assert.Contains("Nested.Tree.Beta", File.ReadAllText(Path.Combine(_root, "out", "nested", "app", "docs.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void TheTreeIndex_LinksEveryRun_AndEveryLinkResolves()
    {
        TwoSourceTrees();
        var (exit, output) = Build("--config", Config(TwoRuns), "--deterministic");
        Assert.True(exit == 0, output);

        var outRoot = Path.Combine(_root, "out");
        var page = File.ReadAllText(Path.Combine(outRoot, "README.md"));
        var targets = Regex.Matches(page, @"\]\(([^)]+)\)").Select(m => m.Groups[1].Value).ToList();

        // Two-sided: every link reaches a page a run wrote, and every run's
        // own index is linked. The second direction catches a run left off
        // the page, which the first cannot see.
        foreach (var target in targets)
            Assert.True(File.Exists(Path.Combine(outRoot, target)), $"The tree index links '{target}', which no file matches.");

        var runIndexes = Directory.GetFiles(outRoot, "README.md", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(outRoot, f).Replace('\\', '/'))
            .Where(f => f != "README.md")
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(["lib/README.md", "nested/app/README.md"], runIndexes);
        Assert.Equal(runIndexes, targets.OrderBy(t => t, StringComparer.Ordinal).ToList());

        // Module counts come from the runs, in configured order.
        Assert.Contains("| [`lib/`](lib/README.md) | `lib/` | 1 |\n| [`nested/app/`](nested/app/README.md) | `app/` | 2 |", page, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRegenerationCommand_CarriesTheOutputFlags_AndNoOperatorPath()
    {
        TwoSourceTrees();
        var scratch = Path.Combine(_root, "scratch");
        var (exit, output) = Build("--config", Config(TwoRuns), "--output", scratch, "--deterministic", "--include-mermaid");
        Assert.True(exit == 0, output);

        var page = File.ReadAllText(Path.Combine(scratch, "README.md"));
        Assert.Contains("```bash\ntrulic compile --deterministic --include-mermaid\n```\n", page, StringComparison.Ordinal);
        Assert.DoesNotContain(_root, page, StringComparison.Ordinal);
    }

    [Fact]
    public void OutputFlag_ReplacesTheRoot()
    {
        // CI regenerates into a scratch copy and diffs it against the
        // committed tree, so --output must move the whole tree and leave the
        // configured root untouched.
        TwoSourceTrees();
        var scratch = Path.Combine(_root, "scratch");
        var (exit, output) = Build("--config", Config(TwoRuns), "--output", scratch, "--deterministic");
        Assert.True(exit == 0, output);

        Assert.True(File.Exists(Path.Combine(scratch, "README.md")));
        Assert.True(File.Exists(Path.Combine(scratch, "lib", "README.md")));
        Assert.True(File.Exists(Path.Combine(scratch, "nested", "app", "README.md")));
        Assert.False(Directory.Exists(Path.Combine(_root, "out")));
    }

    [Fact]
    public void AFailingRun_ExitsOne_AndLeavesNoTreeIndex()
    {
        Source("lib", "Alpha.trulic", AlphaModule);
        Source("app", "Broken.trulic", "module Tree.Broken\n\ntype Email String\n");
        var (exit, output) = Build("--config", Config(TwoRuns), "--deterministic");

        Assert.Equal(1, exit);
        Assert.Contains("Documentation aborted due to parse errors", output, StringComparison.Ordinal);
        // The run before the failure wrote its directory; the page that would
        // claim the second one exists is not written.
        Assert.True(File.Exists(Path.Combine(_root, "out", "lib", "README.md")));
        Assert.False(File.Exists(Path.Combine(_root, "out", "README.md")));
    }

    [Fact]
    public void AFailingRun_RemovesTheTreeIndexAPreviousPassWrote()
    {
        // The earlier runs have rewritten their directories by the time a
        // later one fails, so the previous page would describe a tree that
        // is no longer there.
        TwoSourceTrees();
        var config = Config(TwoRuns);
        Assert.Equal(0, Build("--config", config, "--deterministic").Exit);
        Assert.True(File.Exists(Path.Combine(_root, "out", "README.md")));

        Source("app", "Broken.trulic", "module Tree.Broken\n\ntype Email String\n");
        Assert.Equal(1, Build("--config", config, "--deterministic").Exit);
        Assert.False(File.Exists(Path.Combine(_root, "out", "README.md")));
    }

    [Fact]
    public void AJsonOnlyPass_RemovesTheTreeIndexAMarkdownPassWrote()
    {
        // The JSON-only runs delete their own README.md through their
        // manifests, so the tree index would link pages that are gone.
        TwoSourceTrees();
        var config = Config(TwoRuns);
        Assert.Equal(0, Build("--config", config, "--deterministic").Exit);

        var (exit, output) = Build("--config", config, "--deterministic", "--format", "json");
        Assert.True(exit == 0, output);
        Assert.False(File.Exists(Path.Combine(_root, "out", "lib", "README.md")));
        Assert.False(File.Exists(Path.Combine(_root, "out", "README.md")));
    }

    [Fact]
    public void ARunOverAnEmptySourceTree_ExitsOne_AndLeavesNoTreeIndex()
    {
        // A single run over an empty tree exits 0 and writes nothing. Listed
        // in the tree, the same run would get a row linking a page that does
        // not exist.
        Source("lib", "Alpha.trulic", AlphaModule);
        Directory.CreateDirectory(Path.Combine(_root, "app"));
        var (exit, output) = Build("--config", Config(TwoRuns), "--deterministic");

        Assert.Equal(1, exit);
        Assert.Contains("found no .trulic files", output, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "out", "README.md")));
    }

    [Fact]
    public void WithoutConfig_TheRunFindsTrulicJsonFromTheWorkingDirectory()
    {
        // The command a contributor types and the CI step both rely on this
        // walk; every other test here names the file with --config.
        TwoSourceTrees();
        Config(TwoRuns);
        Directory.CreateDirectory(Path.Combine(_root, "lib", "deeper"));

        var previousCwd = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(Path.Combine(_root, "lib", "deeper"));
        int exit;
        string output;
        try
        {
            (exit, output) = Build("--deterministic");
        }
        finally
        {
            Directory.SetCurrentDirectory(previousCwd);
        }

        Assert.True(exit == 0, output);
        Assert.True(File.Exists(Path.Combine(_root, "out", "README.md")));
        Assert.True(File.Exists(Path.Combine(_root, "out", "nested", "app", "README.md")));
    }

    [Fact]
    public void JsonOnly_WritesNoTreeIndex()
    {
        // README.md is Markdown at both levels: a JSON-only pass writes no
        // run index, so a tree index there would be a page of dead links.
        TwoSourceTrees();
        var (exit, output) = Build("--config", Config(TwoRuns), "--deterministic", "--format", "json");
        Assert.True(exit == 0, output);

        Assert.True(File.Exists(Path.Combine(_root, "out", "lib", "docs.json")));
        Assert.False(File.Exists(Path.Combine(_root, "out", "README.md")));
    }

    [Fact]
    public void AConfigWithoutADocsSection_HasNothingToBuild()
    {
        var (exit, output) = Build("--config", Config("{}"));

        Assert.Equal(1, exit);
        Assert.Contains("has no 'docs' section", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInvalidDocsSection_ExitsOne_WithTRULIC4010()
    {
        var config = Config("""{ "docs": { "root": "out", "runs": [ { "input": "lib", "output": "../lib" } ] } }""");
        var (exit, output) = Build("--config", config);

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4010", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_root, "out")));
    }
}
