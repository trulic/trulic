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
    [InlineData("", false, false, false, null)]
    [InlineData("ignore", true, false, false, null)]
    [InlineData("no-check", true, false, false, null)]
    [InlineData("emit", false, true, false, null)]
    // `no-verify` subtracts an `emit` block from the EXECUTED set without
    // subtracting it from the compile gate, so the two flags compose rather
    // than one implying the other.
    [InlineData("emit no-verify", false, true, true, null)]
    [InlineData("no-verify emit", false, true, true, null)]
    [InlineData("no-verify", false, false, true, null)]
    // Order-independent, and one flag never implies the other.
    [InlineData("emit ignore", true, true, false, null)]
    [InlineData("ignore emit", true, true, false, null)]
    // Flags are exact tokens: a longer word that merely contains one is not it.
    [InlineData("emitted", false, false, false, null)]
    [InlineData("ignored", false, false, false, null)]
    [InlineData("Emit", false, false, false, null)]
    [InlineData("no-verifying", false, false, false, null)]
    [InlineData("No-Verify", false, false, false, null)]
    // `fails` takes the NEXT token as the code it demonstrates, and composes
    // with the others (the conflict with `ignore` is refused by the gate, not
    // by the extractor, which reports both honestly).
    [InlineData("fails TRULIC3002", false, false, false, "TRULIC3002")]
    [InlineData("emit fails TRULIC3002", false, true, false, "TRULIC3002")]
    [InlineData("fails TRULIC3002 emit", false, true, false, "TRULIC3002")]
    [InlineData("ignore fails TRULIC3002", true, false, false, "TRULIC3002")]
    // A bare `fails` names nothing, so it demonstrates nothing — the block
    // falls back to the ordinary must-be-clean gate rather than passing
    // vacuously on the first error it happens to raise.
    [InlineData("fails", false, false, false, null)]
    [InlineData("failsTRULIC3002", false, false, false, null)]
    public void Extract_ReadsInfoStringFlags(
        string info, bool ignored, bool emit, bool skipsVerify, string? demonstrated)
    {
        // #586: `emit` opts a block IN to the emit + Roslyn-compile gate, the
        // one that catches a documented example whose generated C# does not
        // build. `ignore` opts out of checking entirely. A block carrying both
        // is contradictory — the extractor reports both honestly and
        // DocsSnippetsCompilationTests.NoBlock_IsBothIgnoredAndEmitGated
        // refuses it rather than silently picking a winner. `no-verify` (#866,
        // ADR-0017) is the same shape one level in: it reports honestly here,
        // and DocsSnippetsCompilationTests.EveryVerifyExecutionOptOut_IsEmitGated
        // refuses it where it would subtract nothing.
        var snippet = Assert.Single(
            DocSnippetExtractor.Extract("docs/x.md", $"```trulic {info}\nmodule A\n```\n"));

        Assert.Equal(info.Trim(), snippet.InfoString);
        Assert.Equal(ignored, snippet.IsIgnored);
        Assert.Equal(emit, snippet.RequiresEmit);
        Assert.Equal(skipsVerify, snippet.SkipsVerifyExecution);
        Assert.Equal(demonstrated, snippet.DemonstratedFailure);
    }

    /// <summary>
    /// One row of each kind, spelled by hand because the SPELLING is what these
    /// cases carry: the derivation guesses <c>ForallBlock</c> to <c>forall</c> and
    /// cannot say what a row of that kind looks like, so a keyword is one side
    /// and the source fragment is the other.
    /// </summary>
    private static readonly Dictionary<string, string> RowSpellings = new(StringComparer.Ordinal)
    {
        ["verify"] = "pure F(): Boolean\n{\n  return true\n\n  verify \"holds\" { () == true }\n}",
        ["forall"] = "pure F(x: Integer): Integer\n{\n  return x\n\n  verify \"identity\" forall (x) { (x) == x }\n}",
    };

    /// <summary>
    /// The census of what the docs gate does not reach has to span every row
    /// kind a <c>FunctionDecl</c> carries (#866), and the spellings above are
    /// hand-written, so this is what makes a fourth kind fail rather than go
    /// uncovered. One side is reflection (<see cref="RowBearingBlocks"/>), the
    /// other the corpus below — asking the derivation for both would compare a
    /// set with itself.
    /// </summary>
    [Fact]
    public void EveryRowKindAFunctionCarries_HasASpelledRow() =>
        Assert.Equal(
            RowBearingBlocks.Keywords.OrderBy(keyword => keyword, StringComparer.Ordinal),
            RowSpellings.Keys.OrderBy(keyword => keyword, StringComparer.Ordinal));

    public static TheoryData<string> SpelledRowKinds()
    {
        var data = new TheoryData<string>();
        foreach (var keyword in RowSpellings.Keys)
            data.Add(keyword);
        return data;
    }

    /// <summary>
    /// Each fragment reads as a row, and as a row of the kind it is filed
    /// under.
    ///
    /// <para>The second half is what the census above cannot buy.
    /// <c>DeclaresRows</c> answers "any row keyword anywhere", so it holds of a
    /// fragment spelling a DIFFERENT kind: the corpus's KEYS are bounded by the
    /// derivation, its VALUES by nothing, and every key given the same
    /// <c>verify</c> fragment passes on that assertion alone. So the kinds the
    /// fragment's token stream carries are compared as an exact set against the
    /// one its key names — the key and the fragment are two separate
    /// hand-written things, and this is what makes them agree.</para>
    /// </summary>
    [Theory]
    [MemberData(nameof(SpelledRowKinds))]
    public void DeclaresRows_SpansEveryRowKindAFunctionCarries(string keyword)
    {
        var snippet = Assert.Single(DocSnippetExtractor.Extract(
            "docs/x.md", $"```trulic ignore\n{RowSpellings[keyword]}\n```\n"));

        Assert.True(snippet.DeclaresRows, $"A `{keyword}` row is not read as a row.");

        var carried = Lexer.Tokenize(snippet.Code).Tokens
            .Select(RowBearingBlocks.RowBearingKind)
            .OfType<TokenKind>()
            .Distinct()
            .ToList();

        // A `forall` block is a `verify` block with `forall`, so it carries
        // both keywords; every other kind carries its own alone.
        var expected = keyword == "forall"
            ? new[] { TokenKind.Verify, TokenKind.Forall }
            : new[] { Token.Keywords.TryGetValue(keyword, out var k) ? k : Token.ContextualKeywords[keyword] };
        Assert.Equal(expected, carried);
    }

    [Theory]
    // Read off the lexer, which is why placement and spacing do not matter and
    // why the word in a comment or a string is not a row. The kind axis is the
    // census above; these rows vary the SPELLING at one kind.
    [InlineData("pure F(): Boolean {\n  return true\n\n  verify \"holds\" { () == true }\n}", true)]
    [InlineData("pure F(): Boolean\n{\n  return true\n\n  verify\"holds\" { () == true }\n}", true)]
    [InlineData("shape S { verifyThreshold: Integer }", false)]
    [InlineData("// verify this later\nshape S { A: Integer }", false)]
    [InlineData("shape S { Note: String = \"verify me\" }", false)]
    [InlineData("shape S { A: Integer }", false)]
    public void DeclaresRows_ReadsTheKeywordFromTheTokenStream(string code, bool declares)
    {
        var snippet = Assert.Single(
            DocSnippetExtractor.Extract("docs/x.md", $"```trulic ignore\n{code}\n```\n"));

        Assert.Equal(declares, snippet.DeclaresRows);
    }

    [Fact]
    public void Check_NoLongerForgivesAnUndemonstratedRejection()
    {
        // TRULIC3002 must not sit in the allowed set beside the rest of the
        // obligation family: there, a snippet declaring a rejection kind and
        // demonstrating none passes the docs gate while the documents say such
        // a program does not build. Unlike its siblings it cannot fire on a
        // fragment — the snippet has to have declared the contract first — so
        // carrying it is a claim, not an omission.
        const string owed = """
            module M

            error E { Bad }

            pure P(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Bad
            {
              return n

              verify "happy only" { (1) == 1 }
            }
            """;

        Assert.Contains(
            DocSnippetChecker.Check(owed),
            d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    [Fact]
    public void Diagnose_ReportsTheCodesCheck_Filters()
    {
        // The two readings of one snippet. `Check` drops the codes an
        // incomplete example may legitimately carry — a snippet need not
        // supply a full verify suite, so TRULIC3001 is forgiven. `Diagnose`
        // keeps everything, because a block claiming to DEMONSTRATE a refusal
        // must be measured against what was actually raised: read through the
        // filter, a `fails TRULIC3001` block would pass on a program the
        // toolchain had stopped refusing.
        const string noVerify = """
            module M

            pure P(n: Integer): Integer { return n + 1 }
            """;

        Assert.Empty(DocSnippetChecker.Check(noVerify));
        Assert.Contains(
            DocSnippetChecker.Diagnose(noVerify),
            d => d.Code == DiagnosticCodes.MissingHappyPathVerification
                && d.Severity == DiagnosticSeverity.Error);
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
        // Exposing the wrap as one method is what makes that structural: a
        // gate that parsed the raw block would throw an unhandled
        // ParseException on a headerless flagged block instead of producing
        // the gate's actionable failure report.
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
            "module M\n\npure P(xs: List<Integer>): Integer {\n  return xs.average()\n}\n");
        Assert.Contains(fatal, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void Check_IgnoresVerificationObligationDiagnostics()
    {
        // A function with no verify block trips TRULIC3001, which is allowed —
        // an incomplete example is not an untrue one.
        var fatal = DocSnippetChecker.Check("module M\n\npure P(n: Integer): Integer {\n  return n\n}\n");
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
