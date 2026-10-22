using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Golden-file snapshot tests for the documentation emitters. A single
/// curated fixture (<c>Fixtures/full-coverage.trulic</c>) exercises every
/// language construct the emitters know how to serialize; the committed
/// <c>.doc.json</c> and <c>.doc.md</c> goldens pin the exact output so any
/// structural or spacing change in the pipeline shows up as a reviewable
/// diff.
/// <para>
/// To refresh the goldens after an intentional output change, set the
/// <c>UPDATE_GOLDENS</c> environment variable to a truthy value and run
/// the tests once. The test overwrites the committed files in place (they
/// live under <c>CopyToOutputDirectory="PreserveNewest"</c> in the test
/// project, which also copies the refreshed files back on the next
/// build).
/// </para>
/// </summary>
public class DocArtifactGoldenTests
{
    // Fixtures are copied as Content items preserving their relative path
    // under the project — i.e. `CodeGen/Fixtures/…` rather than a flat
    // `Fixtures/…`. Read from that location so the test doesn't depend on
    // MSBuild `Link` semantics.
    private static readonly string FixturesDir =
        Path.Combine(AppContext.BaseDirectory, "CodeGen", "Fixtures");

    // Project-relative path from the repo root to the checked-in
    // fixtures. Hoisted to a constant so a future rename of the test
    // project surfaces as a single-line diff instead of a silent regen
    // failure.
    private const string ProjectRelativeFixturesPath =
        "src/Trulic.Compiler.Tests/CodeGen/Fixtures";

    // When UPDATE_GOLDENS=1 is set we write back to the source-controlled
    // Fixtures directory so the developer sees the diff. AppContext.BaseDirectory
    // points to the test bin directory, which receives copies — not suitable
    // for updating the check-in.
    private static readonly string SourceFixturesDir =
        LocateSourceFixturesDir();

    private static string LocateSourceFixturesDir()
    {
        // Walk up from the test binary directory to the repo root, then
        // resolve the checked-in Fixtures folder. The search uses the
        // presence of a `src` directory next to a `docs` directory as the
        // repo-root signal so it's not coupled to any one developer's
        // checkout layout.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var src = Path.Combine(dir.FullName, "src");
            var docs = Path.Combine(dir.FullName, "docs");
            if (Directory.Exists(src) && Directory.Exists(docs))
            {
                return Path.Combine(
                    dir.FullName,
                    ProjectRelativeFixturesPath
                        .Replace('/', Path.DirectorySeparatorChar));
            }
            dir = dir.Parent;
        }
        // Fall back to the bin-copy; regen mode will write there, which
        // the developer can copy back manually.
        return FixturesDir;
    }

    private static bool UpdateGoldens =>
        Environment.GetEnvironmentVariable("UPDATE_GOLDENS") is { } v
        && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase));

    private static (string json, string markdown) EmitFromFixture(string fixtureFileName)
    {
        var source = File.ReadAllText(Path.Combine(FixturesDir, fixtureFileName));
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result);
        var markdown = DocumentationMarkdownEmitter.Emit(module);
        return (json, markdown);
    }

    private static void CompareOrUpdate(string actual, string relativeGoldenFile)
    {
        // Normalize CRLF → LF on the emitted text. On Windows the doc
        // emitters can produce platform line endings; the goldens are
        // committed with LF, so normalize both sides (the read side is
        // normalized below) to keep the comparison — and any UPDATE_GOLDENS
        // write-back — platform-agnostic.
        actual = actual.ReplaceLineEndings("\n");

        var binGolden = Path.Combine(FixturesDir, relativeGoldenFile);
        var sourceGolden = Path.Combine(SourceFixturesDir, relativeGoldenFile);

        if (UpdateGoldens)
        {
            // Write to both the source-controlled location (so the diff is
            // visible to the developer) and the bin copy (so subsequent
            // test runs in this process see the new value without a
            // rebuild).
            Directory.CreateDirectory(Path.GetDirectoryName(sourceGolden)!);
            File.WriteAllText(sourceGolden, actual);
            if (!string.Equals(Path.GetFullPath(sourceGolden),
                               Path.GetFullPath(binGolden),
                               StringComparison.Ordinal))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(binGolden)!);
                File.WriteAllText(binGolden, actual);
            }
            return;
        }

        Assert.True(File.Exists(binGolden),
            $"Golden file missing: {binGolden}. " +
            "Run the tests with UPDATE_GOLDENS=1 to create it.");

        // Normalize CRLF → LF on read. Git checkouts on Windows with
        // core.autocrlf=true expand committed LF to CRLF; the emitters
        // always produce LF, so the raw bytes on disk would diverge
        // from what `actual` contains despite the content being
        // logically identical. Normalize on read to keep the assertion
        // platform-agnostic.
        var expected = File.ReadAllText(binGolden).ReplaceLineEndings("\n");
        if (expected != actual)
        {
            Assert.Fail(
                $"Golden file drift in {relativeGoldenFile}. " +
                "Re-run tests with UPDATE_GOLDENS=1 to accept the new output, " +
                "then review the diff in the committed fixture. Expected " +
                $"length: {expected.Length}, actual length: {actual.Length}.");
        }
    }

    [Fact]
    public void JsonGolden_MatchesCommittedArtifact()
    {
        var (json, _) = EmitFromFixture("full-coverage.trulic");
        CompareOrUpdate(json, "full-coverage.doc.json");
    }

    [Fact]
    public void MarkdownGolden_MatchesCommittedArtifact()
    {
        var (_, md) = EmitFromFixture("full-coverage.trulic");
        CompareOrUpdate(md, "full-coverage.doc.md");
    }

    [Fact]
    public void HtmlGolden_MatchesCommittedArtifact()
    {
        // The pinned Mermaid is stood in for: its bytes are the CLI's, pinned
        // by their own hash test, and would bury the page in the diff.
        var (_, md) = EmitFromFixture("full-coverage.trulic");
        var module = TrulicParser.Parse(File.ReadAllText(Path.Combine(FixturesDir, "full-coverage.trulic")));
        var html = DocumentationHtmlEmitter.Emit(
            [module],
            [new HtmlDocPage("m-" + module.Name, module.Name, md, module.Name)],
            buildTrust: null,
            mermaidScript: "/* mermaid.min.js */");
        CompareOrUpdate(html, "full-coverage.doc.html");
    }

    [Fact]
    public void Degenerate_JsonGolden_MatchesCommittedArtifact()
    {
        var (json, _) = EmitFromFixture("degenerate.trulic");
        CompareOrUpdate(json, "degenerate.doc.json");
    }

    [Fact]
    public void Degenerate_MarkdownGolden_MatchesCommittedArtifact()
    {
        var (_, md) = EmitFromFixture("degenerate.trulic");
        CompareOrUpdate(md, "degenerate.doc.md");
    }
}
