using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.Config;

/// <summary>
/// The <c>docs</c> section of <c>trulic.json</c> (#922). The loader is the only
/// place its paths are checked, so a run reaches the filesystem with a path
/// that stays inside its anchor and an output no other run shares.
/// </summary>
public class DocsConfigTests
{
    [Fact]
    public void Docs_Parses_AndNormalizesSeparators()
    {
        var (config, diagnostics) = TrulicProjectConfigLoader.Parse(
            """
            {
              "docs": {
                "root": "./docs/generated/",
                "runs": [
                  { "input": "examples", "output": "examples" },
                  { "input": "src\\Trulic.Cli", "output": "toolchain\\cli" },
                  { "input": ".", "output": "all" }
                ]
              }
            }
            """,
            "trulic.json");

        Assert.Empty(diagnostics);
        var docs = Assert.IsType<DocsConfig>(config.Docs);
        Assert.Equal("docs/generated", docs.Root);
        Assert.Equal(
            [new DocsRun("examples", "examples"), new DocsRun("src/Trulic.Cli", "toolchain/cli"), new DocsRun("", "all")],
            docs.Runs);
    }

    [Fact]
    public void NoDocsSection_LeavesDocsNull()
    {
        var (config, diagnostics) = TrulicProjectConfigLoader.Parse("{}", "trulic.json");

        Assert.Empty(diagnostics);
        Assert.Null(config.Docs);
    }

    [Theory]
    // Shape.
    [InlineData("""{ "docs": [] }""")]
    [InlineData("""{ "docs": { "runs": [ { "input": "a", "output": "a" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d" } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": {} } }""")]
    [InlineData("""{ "docs": { "root": 7, "runs": [ { "input": "a", "output": "a" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ "a" ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "output": "a" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "a", "format": "json" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "a" } ], "extra": 1 } }""")]
    // Paths that leave their anchor, or print one machine's layout.
    [InlineData("""{ "docs": { "root": "/abs", "runs": [ { "input": "a", "output": "a" } ] } }""")]
    [InlineData("""{ "docs": { "root": "C:/docs", "runs": [ { "input": "a", "output": "a" } ] } }""")]
    [InlineData("""{ "docs": { "root": "../up", "runs": [ { "input": "a", "output": "a" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a/../../b", "output": "a" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "../a" } ] } }""")]
    // The config directory as the root would overwrite the project's README.md.
    [InlineData("""{ "docs": { "root": ".", "runs": [ { "input": "a", "output": "a" } ] } }""")]
    [InlineData("""{ "docs": { "root": "", "runs": [ { "input": "a", "output": "a" } ] } }""")]
    // A leading separator is rooted on Windows only; refused on every OS.
    [InlineData("""{ "docs": { "root": "\\docs", "runs": [ { "input": "a", "output": "a" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "/a", "output": "a" } ] } }""")]
    // Characters the index cannot print in a code span inside a table.
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a`b", "output": "a" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "a|b" } ] } }""")]
    // An output named like the index collides with the file.
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "readme.md/x" } ] } }""")]
    // The root itself holds the index, so no run may write there.
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "./" } ] } }""")]
    // Two runs owning one directory, or one inside the other.
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "x" }, { "input": "b", "output": "x/" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "x" }, { "input": "b", "output": "X" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "x" }, { "input": "b", "output": "x/y" } ] } }""")]
    [InlineData("""{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "x/y" }, { "input": "b", "output": "x" } ] } }""")]
    public void InvalidDocs_ReportsTRULIC4010_AndYieldsNoSection(string json)
    {
        var (config, diagnostics) = TrulicProjectConfigLoader.Parse(json, "trulic.json");

        var error = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.ConfigInvalidDocs, error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Null(config.Docs);
    }

    [Fact]
    public void SiblingsSharingANamePrefix_DoNotNest()
    {
        // `x` and `xy` share three characters but no directory; a prefix test
        // on the raw strings would refuse them.
        var (config, diagnostics) = TrulicProjectConfigLoader.Parse(
            """{ "docs": { "root": "d", "runs": [ { "input": "a", "output": "x" }, { "input": "b", "output": "xy" } ] } }""",
            "trulic.json");

        Assert.Empty(diagnostics);
        Assert.Equal(2, config.Docs!.Runs.Count);
    }
}
