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
}
