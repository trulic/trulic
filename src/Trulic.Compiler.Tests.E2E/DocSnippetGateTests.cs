using Trulic.Compiler.Diagnostics;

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

    [Fact]
    public void Extract_SkipsBackticksInsideOtherLanguageBlocks()
    {
        // A ```json block that happens to mention trulic must not be extracted.
        const string md = "```json\n{ \"lang\": \"trulic\" }\n```\n";
        Assert.Empty(DocSnippetExtractor.Extract("docs/x.md", md));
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
}
