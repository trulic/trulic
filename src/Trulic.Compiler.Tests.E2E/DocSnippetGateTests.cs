using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Unit tests pinning the extractor and checker that back the docs-snippets CI
/// gate (ADR-0017): every fenced <c>```trulic</c> block in <c>docs/**</c> parses
/// and passes semantic analysis, so nothing is documented as shipped unless it
/// is implemented.
/// </summary>
public class DocSnippetGateTests
{
    [Fact]
    public void Extract_ReturnsOnlyTrulicBlocks_WithPositions()
    {
        const string md =
            "intro\n\n" +
            "```trulic\nmodule A\n```\n\n" +
            "```csharp\nvar x = 1;\n```\n\n" +
            "```trulic ignore\nforeach x in xs { }\n```\n";

        var snippets = DocSnippetExtractor.Extract("docs/x.md", md);

        Assert.Equal(2, snippets.Count);
        Assert.Equal(0, snippets[0].BlockIndex);
        Assert.Equal(3, snippets[0].StartLine);
        Assert.Equal("module A\n", snippets[0].Code);
        Assert.False(snippets[0].IsIgnored);

        Assert.Equal(1, snippets[1].BlockIndex);
        Assert.Equal("ignore", snippets[1].InfoString);
        Assert.True(snippets[1].IsIgnored);
    }

    [Theory]
    // Every flag combination the info string can carry, and what each means.
    [InlineData("", false, false)]
    [InlineData("ignore", true, false)]
    [InlineData("no-check", true, false)]
    [InlineData("emit", false, true)]
    // Order-independent, and one flag never implies the other.
    [InlineData("emit ignore", true, true)]
    [InlineData("ignore emit", true, true)]
    // Flags are exact tokens: a longer word that merely contains one is not it.
    [InlineData("emitted", false, false)]
    [InlineData("ignored", false, false)]
    [InlineData("Emit", false, false)]
    public void Extract_ReadsInfoStringFlags(string info, bool ignored, bool emit)
    {
        // #586: `emit` opts a block IN to the emit + Roslyn-compile gate, the
        // one that catches a documented example whose generated C# does not
        // build. `ignore` opts out of checking entirely. A block carrying both
        // is contradictory — the extractor reports both honestly and
        // DocsSnippetsCompilationTests.NoBlock_IsBothIgnoredAndEmitGated
        // refuses it rather than silently picking a winner.
        var snippet = Assert.Single(
            DocSnippetExtractor.Extract("docs/x.md", $"```trulic {info}\nmodule A\n```\n"));

        Assert.Equal(info.Trim(), snippet.InfoString);
        Assert.Equal(ignored, snippet.IsIgnored);
        Assert.Equal(emit, snippet.RequiresEmit);
    }

    [Fact]
    public void Extract_SkipsBackticksInsideOtherLanguageBlocks()
    {
        // A ```json block that happens to mention trulic must not be extracted.
        const string md = "```json\n{ \"lang\": \"trulic\" }\n```\n";
        Assert.Empty(DocSnippetExtractor.Extract("docs/x.md", md));
    }

    [Fact]
    public void Prepare_WrapsHeaderlessSnippet_AndLeavesAHeadedOneAlone()
    {
        // The emit gate must compile the SAME source the checker validated.
        // Exposing the wrap as one method is what makes that structural: the
        // gate previously parsed the raw block, so a headerless flagged block
        // would have thrown an unhandled ParseException instead of producing
        // the gate's actionable failure report (#586).
        const string headerless = "type WeightKg: Decimal\n";
        Assert.Equal("module Docs.Snippet\n\n" + headerless, DocSnippetChecker.Prepare(headerless));

        const string headed = "module M\n\ntype WeightKg: Decimal\n";
        Assert.Equal(headed, DocSnippetChecker.Prepare(headed));
    }

    [Fact]
    public void Prepare_Output_IsWhatCheck_Validated()
    {
        // Cross-check the seam: whatever Prepare returns must parse cleanly for
        // a snippet Check reports as clean, so the gate can hand Prepare's
        // output to the emitter without re-deciding anything.
        const string headerless = "union PaymentMethod {\n  Cash\n  Card(Info: String)\n}\n";
        Assert.Empty(DocSnippetChecker.Check(headerless));

        var (module, diagnostics) = TrulicParser.TryParse(DocSnippetChecker.Prepare(headerless));
        Assert.NotNull(module);
        Assert.Equal("Docs.Snippet", module!.Name);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Check_AcceptsConstrainedAliasModule()
    {
        var fatal = DocSnippetChecker.Check(
            "module M\n\n" +
            "type WeightKg: Decimal\n  check value > 0.0 rejects InvalidWeight(\"must be positive\")\n");
        Assert.Empty(fatal);
    }

    [Fact]
    public void Check_WrapsHeaderlessDeclarationBlocks()
    {
        // No `module` line — the checker supplies a synthetic header so a bare
        // declaration example still type-checks.
        var fatal = DocSnippetChecker.Check("union PaymentMethod {\n  Cash\n  Card(Info: String)\n}\n");
        Assert.Empty(fatal);
    }

    [Fact]
    public void Check_RejectsUnshippedForeach()
    {
        var fatal = DocSnippetChecker.Check(
            "module M\n\npure P(xs: List<Integer>): Integer {\n  foreach x in xs { }\n  return 0;\n}\n");
        Assert.Contains(fatal, d => d.Code == DiagnosticCodes.UnexpectedToken);
    }

    [Fact]
    public void Check_RejectsUnknownIntrinsic()
    {
        var fatal = DocSnippetChecker.Check(
            "module M\n\npure P(xs: List<Integer>): Integer {\n  return xs.sum();\n}\n");
        Assert.Contains(fatal, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void Check_IgnoresVerificationObligationDiagnostics()
    {
        // A function with no verify block trips TRULIC3001, which is allowed —
        // an incomplete example is not an untrue one.
        var fatal = DocSnippetChecker.Check("module M\n\npure P(n: Integer): Integer {\n  return n;\n}\n");
        Assert.Empty(fatal);
    }

    [Fact]
    public void Check_AcceptsBlockCommentBeforeModuleHeader()
    {
        // #540: a snippet may open with a block comment before its `module`
        // header. The header must still be detected so the snippet is parsed as
        // written, not wrapped in a synthetic `module Docs.Snippet` header (which
        // would put two module headers in the source and fail to parse).
        var fatal = DocSnippetChecker.Check(
            "/* Weight is validated on construction. */\n" +
            "module M\n\n" +
            "type WeightKg: Decimal\n  check value > 0.0 rejects InvalidWeight(\"must be positive\")\n");
        Assert.Empty(fatal);
    }

    [Fact]
    public void Check_MultiLineBlockCommentContainingModuleWord_StillWrapsHeaderlessSnippet()
    {
        // #540: a multi-line block comment whose interior line begins with the
        // word `module` must not be mistaken for a header. The snippet below is
        // headerless (its first real declaration is `type`), so the checker must
        // still supply a synthetic header and the example must validate.
        var fatal = DocSnippetChecker.Check(
            "/*\n" +
            "module WeightKg is the running example.\n" +
            "*/\n" +
            "type WeightKg: Decimal\n  check value > 0.0 rejects InvalidWeight(\"must be positive\")\n");
        Assert.Empty(fatal);
    }

    [Fact]
    public void Check_RealDeclarationBeforeAnyModuleLine_TreatedAsHeaderless()
    {
        // #540: the module header must be the first declaration. A `module`-word
        // line appearing only after a real declaration (here, inside a trailing
        // block comment) does not make the snippet "headed" — it is headerless
        // and must be wrapped.
        var fatal = DocSnippetChecker.Check(
            "type WeightKg: Decimal\n  check value > 0.0 rejects InvalidWeight(\"must be positive\")\n" +
            "/*\n" +
            "module WeightKg note\n" +
            "*/\n");
        Assert.Empty(fatal);
    }

    [Fact]
    public void Check_ReportsRecoveredParseError()
    {
        // #540: a snippet whose module header is present but whose body carries a
        // parse error must still be reported — the parse diagnostics are surfaced
        // alongside (not in place of) semantic analysis, so a recovered parse
        // error cannot slip through the gate.
        var fatal = DocSnippetChecker.Check(
            "module M\n\ntype A: Integer\n\ntype B: @@@\n");
        Assert.Contains(fatal, d => d.Code == DiagnosticCodes.UnexpectedToken);
    }
}
