using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Cli.Build;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The build owns <c>docs/generated</c> (#922): each build replaces the folder
/// whole with what it renders, in the formats <c>docs.formats</c> names.
/// </summary>
[Collection("CliConsole")]
public sealed class DocsFolderTests : IDisposable
{
    private readonly List<string> _roots = [];

    public void Dispose()
    {
        foreach (var root in _roots)
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private const string Module = """
        module Test.Docs.Page

        pure Twice(n: Integer): Integer
        {
          return n * 2

          verify "doubles its input" {
            (3) == 6
          }
        }
        """;

    private string Workspace(string config)
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-docs-" + Guid.NewGuid().ToString("N"));
        _roots.Add(root);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "trulic.json"), config);
        File.WriteAllText(Path.Combine(root, "M.trulic"), Module);
        return root;
    }

    private static string[] Entries(string directory) =>
        Directory.GetFileSystemEntries(directory)
            .Select(p => Path.GetFileName(p)!)
            .Order(StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public void ABuild_ReplacesTheFolder_SoNoStalePageOrHandMadeFileSurvives()
    {
        var root = Workspace("{}");
        var generated = Path.Combine(root, "docs", "generated");
        Directory.CreateDirectory(Path.Combine(generated, "notes"));
        File.WriteAllText(Path.Combine(generated, "Removed.Module.md"), "a page from an earlier build");
        File.WriteAllText(Path.Combine(generated, "HANDWRITTEN.md"), "a file nobody generated");
        File.WriteAllText(Path.Combine(generated, "notes", "todo.txt"), "nested");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(["README.md", "Test.Docs.Page.md"], Entries(generated));
        // The staging and retired folders are siblings of the output; neither
        // outlives the build.
        Assert.Equal(["generated"], Entries(Path.Combine(root, "docs")));
    }

    [Fact]
    public void TheDefaultFormat_IsMarkdown_AndWritesNoArtifact()
    {
        var root = Workspace("{}");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(["README.md", "Test.Docs.Page.md"], Entries(Path.Combine(root, "docs", "generated")));
        Assert.DoesNotContain("TRULIC4012", output, StringComparison.Ordinal);
    }

    [Fact]
    public void JsonAlone_WritesOnlyTheArtifact_AndWarnsTrulic4012()
    {
        var root = Workspace("""{ "docs": { "formats": ["json"] } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        // A warning: the build still succeeds.
        Assert.Equal(0, exit);
        Assert.Equal(["docs.json"], Entries(Path.Combine(root, "docs", "generated")));
        Assert.Contains("WRN TRULIC4012", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinksIdentifyTheLocalSourceAndOnlyTheRequestedArtifact(bool json)
    {
        var root = Workspace(json
            ? """{ "docs": { "formats": ["markdown", "html", "json"] } }"""
            : """{ "docs": { "formats": ["markdown", "html"] } }""");
        const string relative = "Fees 50%/Å (#1).trulic";
        const string url = "../../Fees%2050%25/%C3%85%20%28%231%29.trulic";
        Directory.CreateDirectory(Path.Combine(root, "Fees 50%"));
        File.Move(Path.Combine(root, "M.trulic"), Path.Combine(root, relative));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.True(exit == 0, output);
        var folder = Path.Combine(root, "docs", "generated");
        string Read(string name) => File.ReadAllText(Path.Combine(folder, name));
        var html = Read("index.html");
        Assert.Equal($"[Source file]({url})", Read("Test.Docs.Page.md").Split('\n').Single(line => line.StartsWith("[Source file]", StringComparison.Ordinal)));
        Assert.Contains($"<a href=\"{url}\">Source file</a>", html);
        Assert.Equal(json, html.Contains("href=\"docs.json\"", StringComparison.Ordinal));
        Assert.Equal(json, Read("README.md").Contains("[docs.json](docs.json)", StringComparison.Ordinal));
        if (json)
        {
            using var model = System.Text.Json.JsonDocument.Parse(Read("docs.json"));
            Assert.Equal(relative, model.RootElement.GetProperty("modules")[0].GetProperty("sourceFile").GetString());
        }
    }

    [Fact]
    public void MarkdownAndJson_WriteBoth()
    {
        var root = Workspace("""{ "docs": { "formats": ["json", "markdown"] } }""");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(
            ["README.md", "Test.Docs.Page.md", "docs.json"],
            Entries(Path.Combine(root, "docs", "generated")));
    }

    [Fact]
    public void HtmlAlone_WritesOnlyTheOnePage_WithThePinnedMermaid()
    {
        var root = Workspace("""{ "docs": { "formats": ["html"] } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(["index.html"], Entries(Path.Combine(root, "docs", "generated")));
        Assert.DoesNotContain("TRULIC4012", output, StringComparison.Ordinal);
        var html = File.ReadAllText(Path.Combine(root, "docs", "generated", "index.html"));
        // The index, the module page and the whole-system sections, in sidebar order.
        Assert.Equal(
            [
                "<section id=\"index\" class=\"page\">",
                "<section id=\"m-Test.Docs.Page\" class=\"page module\">",
                "<section id=\"trust-report\" class=\"page\">",
                "<section id=\"unresolved-comparisons\" class=\"page\">",
                "<section id=\"extern-justifications\" class=\"page\">",
                "<section id=\"obligation-map\" class=\"page\">",
            ],
            html.Split('\n').Where(l => l.StartsWith("<section id=", StringComparison.Ordinal)));
        Assert.Contains("\n<script>\n" + Docs.MermaidScript.Text.Replace("</script", "<\\/script", StringComparison.Ordinal), html, StringComparison.Ordinal);
    }

    [Fact]
    public void AllThreeFormats_WriteThePages_TheArtifact_AndThePage()
    {
        var root = Workspace("""{ "docs": { "formats": ["markdown", "json", "html"] } }""");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(
            ["README.md", "Test.Docs.Page.md", "docs.json", "index.html"],
            Entries(Path.Combine(root, "docs", "generated")));

        var onlyMarkdown = Workspace("""{ "docs": { "formats": ["markdown"] } }""");
        Assert.Equal(0, CliCommandHarness.RunIn<CompileCommand>(onlyMarkdown, "compile").Item1);
        byte[] Page(string directory) => File.ReadAllBytes(Path.Combine(directory, "docs", "generated", "Test.Docs.Page.md"));
        Assert.Equal(Page(onlyMarkdown), Page(root));
    }

    [Fact]
    public void AnUnknownFormat_StopsTheBuild_AndLeavesTheFolderAlone()
    {
        var root = Workspace("""{ "docs": { "formats": ["markdown", "xml"] } }""");
        var generated = Path.Combine(root, "docs", "generated");
        Directory.CreateDirectory(generated);
        File.WriteAllText(Path.Combine(generated, "README.md"), "the previous build's index");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC", output, StringComparison.Ordinal);
        Assert.Equal(["README.md"], Entries(generated));
        Assert.Equal("the previous build's index", File.ReadAllText(Path.Combine(generated, "README.md")));
    }

    [Fact]
    public void FoldersALostBuildLeftBehind_AreSweptByTheNextBuild()
    {
        // A build that crashed between staging and swap, or lost a race,
        // leaves its staging or retired folder beside the output.
        var root = Workspace("{}");
        var docs = Path.Combine(root, "docs");
        Directory.CreateDirectory(Path.Combine(docs, ".generated-staging-0123", "nested"));
        Directory.CreateDirectory(Path.Combine(docs, ".generated-retired-4567"));
        File.WriteAllText(Path.Combine(docs, ".generated-retired-4567", "README.md"), "an old index");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(["generated"], Entries(docs));
    }

    [Fact]
    public async Task ASecondBuild_WaitsForTheDocsLock_ThenWritesItsDocs()
    {
        // Another `trulic compile` of the same system holds the docs lock
        // while it sweeps, renders and swaps. This build must not touch the
        // folders until the lock is free.
        var root = Workspace("{}");
        var docs = Path.Combine(root, "docs");
        Directory.CreateDirectory(Path.Combine(docs, ".generated-staging-89ab"));
        Directory.CreateDirectory(Path.Combine(root, ".trulic"));
        using var waiting = new ManualResetEventSlim();
        using var _ = DocsOutput.Override(new DocsOutputHooks(LockWaiting: waiting.Set));
        Task<(int ExitCode, string Output)> build;
        using (new FileStream(
            Path.Combine(root, ".trulic", "docs.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            build = Task.Run(() => CliCommandHarness.RunIn<CompileCommand>(root, "compile"));
            Assert.True(waiting.Wait(TimeSpan.FromSeconds(60)), "the build did not wait for the docs lock");
            Assert.False(build.IsCompleted);
            Assert.Equal([".generated-staging-89ab"], Entries(docs));
        }

        var (exit, output) = await build.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(0, exit);
        Assert.Single(
            output.Split('\n'),
            l => l.TrimEnd('\r') == "Waiting for another build of this system to finish writing its docs.");
        Assert.Equal(["generated"], Entries(docs));
    }

    [Fact]
    public void AHeldDocsLock_TimesOutWithAnActionableError()
    {
        var root = Workspace("{}");
        Directory.CreateDirectory(Path.Combine(root, ".trulic"));
        using var _ = DocsOutput.Override(new DocsOutputHooks(LockTimeout: TimeSpan.FromMilliseconds(150)));
        using var held = new FileStream(
            Path.Combine(root, ".trulic", "docs.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(1, exit);
        var joined = output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);
        Assert.Contains("Error: could not write the docs", joined, StringComparison.Ordinal);
        Assert.Contains("timed out", joined, StringComparison.Ordinal);
        Assert.DoesNotContain("Docs: ", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ADocsPathThatIsAFile_IsACleanError_WithNoDocsLine()
    {
        var root = Workspace("{}");
        File.WriteAllText(Path.Combine(root, "docs"), "not a folder");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(1, exit);
        Assert.Single(output.Split('\n'), l => l.StartsWith("Error: could not write the docs", StringComparison.Ordinal));
        // A long temp path wraps at the console width; joined, the line is whole.
        Assert.Contains(
            $"Error: could not write the docs into {Path.Combine(root, "docs", "generated")}: ",
            output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.DoesNotContain("Docs: ", output, StringComparison.Ordinal);
        Assert.Equal("not a folder", File.ReadAllText(Path.Combine(root, "docs")));
    }

    [Fact]
    public void AnOldFolderThatCannotBeDeleted_Warns_AndTheBuildStillPasses()
    {
        var root = Workspace("{}");
        var docs = Path.Combine(root, "docs");
        Directory.CreateDirectory(Path.Combine(docs, "generated"));
        string? retired = null;
        using (DocsOutput.Override(new DocsOutputHooks(DeleteRetired: directory =>
        {
            retired = directory;
            throw new IOException("the folder is locked");
        })))
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

            Assert.Equal(0, exit);
            Assert.NotNull(retired);
            // The 200-column test console wraps the line; joined, it is whole.
            Assert.Contains(
                $"Warning: the previous docs folder {retired} could not be deleted: the folder is locked. "
                + "The next build removes it.",
                output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal),
                StringComparison.Ordinal);
            Assert.DoesNotContain("Could not replace", output, StringComparison.Ordinal);
            Assert.Contains(
                $"Docs: 2 file(s) written to {Path.Combine(root, "docs", "generated")}.",
                output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal),
                StringComparison.Ordinal);
            Assert.Equal(["README.md", "Test.Docs.Page.md"], Entries(Path.Combine(docs, "generated")));
        }
    }

    [Fact]
    public void AFailedSwap_IsAnError_AndLeavesTheOldFolderInPlace()
    {
        var root = Workspace("{}");
        var generated = Path.Combine(root, "docs", "generated");
        Directory.CreateDirectory(generated);
        File.WriteAllText(Path.Combine(generated, "README.md"), "the previous build's index");
        using (DocsOutput.Override(new DocsOutputHooks(MoveStaging: (_, _) => throw new IOException("a file in it is open"))))
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

            Assert.Equal(1, exit);
            // A long temp path wraps at the console width; collapse line breaks before matching prose.
            var joined = System.Text.RegularExpressions.Regex.Replace(output, @"\s+", " ");
            Assert.Contains(
                $"Error: could not write the docs into {generated}: a file in it is open. "
                + "The previous docs in this folder were not replaced and are stale.",
                joined,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Docs: ", output, StringComparison.Ordinal);
            Assert.Equal("the previous build's index", File.ReadAllText(Path.Combine(generated, "README.md")));
            Assert.Equal(["generated"], Entries(Path.Combine(root, "docs")));
        }
    }
}
