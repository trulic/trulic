using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
          verify "doubles its input" {
            (2) == 4
          }
        {
          return n * 2;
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
                "<section id=\"accepted-debt\" class=\"page\">",
                "<section id=\"extern-justifications\" class=\"page\">",
                "<section id=\"obligation-map\" class=\"page\">",
            ],
            html.Split('\n').Where(l => l.StartsWith("<section", StringComparison.Ordinal)));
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
        // Its lock file stays too, but nothing holds it any more.
        File.WriteAllText(Path.Combine(docs, ".generated-lock-0123"), "");
        Directory.CreateDirectory(Path.Combine(docs, ".generated-retired-4567"));
        File.WriteAllText(Path.Combine(docs, ".generated-retired-4567", "README.md"), "an old index");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(["generated"], Entries(docs));
    }

    [Fact]
    public void AnotherBuildsFolders_AreLeftAlone_WhileItHoldsItsLock()
    {
        // A second `trulic compile` in the same system, mid-render: its lock
        // file is held, so its staging and retired folders are not leftovers.
        var root = Workspace("{}");
        var docs = Path.Combine(root, "docs");
        Directory.CreateDirectory(Path.Combine(docs, ".generated-staging-89ab"));
        File.WriteAllText(Path.Combine(docs, ".generated-staging-89ab", "README.md"), "the other build's index");
        Directory.CreateDirectory(Path.Combine(docs, ".generated-retired-89ab"));

        int exit;
        using (new FileStream(Path.Combine(docs, ".generated-lock-89ab"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(
            [".generated-lock-89ab", ".generated-retired-89ab", ".generated-staging-89ab", "generated"],
            Entries(docs));
        Assert.Equal("the other build's index", File.ReadAllText(Path.Combine(docs, ".generated-staging-89ab", "README.md")));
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
        var previous = Trulic.Cli.Build.DocsOutput.DeleteRetired;
        Trulic.Cli.Build.DocsOutput.DeleteRetired = directory =>
        {
            retired = directory;
            throw new IOException("the folder is locked");
        };
        try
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
        finally
        {
            Trulic.Cli.Build.DocsOutput.DeleteRetired = previous;
        }
    }

    [Fact]
    public void AFailedSwap_IsAnError_AndLeavesTheOldFolderInPlace()
    {
        var root = Workspace("{}");
        var generated = Path.Combine(root, "docs", "generated");
        Directory.CreateDirectory(generated);
        File.WriteAllText(Path.Combine(generated, "README.md"), "the previous build's index");
        var previous = Trulic.Cli.Build.DocsOutput.MoveStaging;
        Trulic.Cli.Build.DocsOutput.MoveStaging = (_, _) => throw new IOException("a file in it is open");
        try
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

            Assert.Equal(1, exit);
            // A long temp path wraps at the console width; joined, the line is whole.
            Assert.Contains(
                $"Error: could not write the docs into {generated}: a file in it is open",
                output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal),
                StringComparison.Ordinal);
            Assert.DoesNotContain("Docs: ", output, StringComparison.Ordinal);
            Assert.Equal("the previous build's index", File.ReadAllText(Path.Combine(generated, "README.md")));
            Assert.Equal(["generated"], Entries(Path.Combine(root, "docs")));
        }
        finally
        {
            Trulic.Cli.Build.DocsOutput.MoveStaging = previous;
        }
    }
}
