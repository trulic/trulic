using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The single docs page (#922): the filter's data on each declaration, the
/// whole-system sections, and the one script block.
/// </summary>
public class DocumentationHtmlEmitterTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void EmbeddedAssets_UseLf_AndPreserveTheSuppliedMermaidBytes(string newline)
    {
        var mermaid = "// mermaid\nvar marker = 1;\n".ReplaceLineEndings(newline);
        var html = Emit(mermaid);
        var scriptStart = html.IndexOf("<script>\n", StringComparison.Ordinal) + "<script>\n".Length;
        Assert.True(scriptStart >= "<script>\n".Length);
        Assert.DoesNotContain('\r', html[..scriptStart]);
        Assert.Equal(mermaid, html.Substring(scriptStart, mermaid.Length));
        Assert.DoesNotContain('\r', html[(scriptStart + mermaid.Length)..]);
    }

    private const string Host = """
        extern module Test.Host impl "Host.impl.cs"

        public extern Stamp(text: String): String
          because "the host <appends> a suffix"

        extern Raw(text: String): String
        """;

    private const string Domain = """
        module Test.Domain

        import Test.Host

        tag Secret redacts

        shape Account {
          @Secret
          Token: String
        }

        error SizeError {
          TooSmall
          TooLarge
        }

        pure Signed(text: String): String
          rejects ExternFault
          fulfills("REQ-1")
        {
          return Stamp(text)

          verify "signs" {
            ("a") == "a!"
          }
        }

        pure Check(n: Integer): Integer
          rejects SizeError
        {
          if (n < 1) {
            reject SizeError.TooSmall
          }
          return n

          verify "rows" {
            (5) == 5
          }
        }
        """;

    private static readonly IReadOnlyList<ModuleTrustEntry> BuildEntries =
    [
        new("Test.Domain", new TrustEntry(TrustKind.UnresolvedComparison, "Check", "Relational < → <= #1", "the boundary is not observable")),
    ];

    private static string Emit(string script = "/* mermaid */")
    {
        List<ParsedModule> modules = [TrulicParser.Parse(Host), TrulicParser.Parse(Domain)];
        var pages = modules.Select(m => new HtmlDocPage(
            "m-" + m.Name,
            m.Name,
            DocRender.Markdown(m, config: null, out _, allModules: modules, buildTrust: BuildEntries),
            m.Name)).ToList();
        return DocRender.Html(modules, pages, BuildEntries, script);
    }

    private static string Between(string html, string start, string end)
    {
        var from = html.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"no {start}");
        var to = html.IndexOf(end, from, StringComparison.Ordinal);
        return html[from..(to + end.Length)];
    }

    [Fact]
    public void CanonicalDeclarationAnchors_BelongToTheirOwnFilterBlocks()
    {
        var source = TrulicParser.Parse("module Links.Blocks\npure First(n: Integer): Integer {\n  return n\n\n  verify \"one\" { (1) == 1 }\n}\npure Second(n: Integer): Integer {\n  return First(n)\n\n  verify \"one\" { (1) == 1 }\n}");
        var analysis = SemanticAnalyzer.Analyze([source]);
        Assert.Empty(analysis.Diagnostics);
        var model = Trulic.Compiler.Docs.DocSystemBuilder.Build([source], analysis).System;
        var markdown = DocumentationMarkdownEmitter.Emit(model, model.Modules.Single());
        var html = DocumentationHtmlEmitter.Emit(model, [new HtmlDocPage("m-Links.Blocks", "Blocks", markdown, source.Name)], "");
        var blocks = System.Text.RegularExpressions.Regex.Matches(html, "<div class=\"decl\"[^>]*>[\\s\\S]*?</div>");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(html, "<div class=\"decl\""));
        foreach (var (name, anchor) in new[] { ("first", "4669727374"), ("second", "5365636f6e64") })
        {
            var block = Assert.Single(blocks.Cast<System.Text.RegularExpressions.Match>(), b => b.Value.Contains($"data-name=\"{name}\"", StringComparison.Ordinal));
            Assert.Equal(["m-Links.Blocks/declarations/function/" + anchor],
                System.Text.RegularExpressions.Regex.Matches(block.Value, "<a id=\"([^\"]*/declarations/[^\"]+)\"").Select(m => m.Groups[1].Value));
        }
    }

    [Fact]
    public void EachDeclaration_CarriesWhatTheFilterMatches()
    {
        var html = Emit();

        Assert.Equal(
            [
                "<div class=\"decl\" id=\"d-Test.Host.Stamp\" data-name=\"stamp\">",
                "<div class=\"decl\" id=\"d-Test.Host.Raw\" data-name=\"raw\">",
                "<div class=\"decl\" id=\"d-Test.Domain.Signed\" data-name=\"signed\" data-reqs=\"req-1\" data-trust=\"externreached\">",
                "<div class=\"decl\" id=\"d-Test.Domain.Check\" data-name=\"check\" data-trust=\"unresolvedcomparison\" data-missing=\"obligations toosmall\">",
                "<div class=\"decl\" id=\"d-Test.Domain.SizeError\" data-name=\"sizeerror\">",
                "<div class=\"decl\" id=\"d-Test.Domain.Account\" data-name=\"account\" data-tags=\"secret\">",
            ],
            html.Split('\n').Where(l => l.StartsWith("<div class=\"decl\"", StringComparison.Ordinal)));
    }

    [Fact]
    public void ATypeAndAFunctionOfTheSameName_EachCarryOnlyTheirOwnFilterFacts()
    {
        // A type alias and a function share a name in one module. The
        // alias's verify block links REQ-2 and a claim of that name was
        // refused; the function links REQ-3, tags a parameter, has a
        // sampled forall claim, a unresolved mutation comparison and no rows.
        // Each heading carries only its own declaration's facts, and the
        // trust report links each row to its own declaration's heading.
        List<ParsedModule> modules = [TrulicParser.Parse("""
            module Test.Same

            tag Secret redacts

            error ItemError { NotPositive }

            type Item: Integer
              check value > 0 rejects ItemError.NotPositive
              verify "bounds" fulfills("REQ-2") {
                (0) rejects ItemError.NotPositive
                (1) == 1
              }

            pure Item(n: @Secret Integer): Integer
              fulfills("REQ-3")
            {
              return n

              verify "identity" forall (n) {
                (n) == n
              }
            }
            """)];
        IReadOnlyList<ModuleTrustEntry> trust =
        [
            new("Test.Same", new TrustEntry(TrustKind.Refused, "Item", "never negative", "Z3 refused")),
            new("Test.Same", new TrustEntry(TrustKind.Sampled, "Item", "identity", "held on 200 sampled case(s)")),
            new("Test.Same", new TrustEntry(TrustKind.UnresolvedComparison, "Item", "Relational < → <= #1", "not observable")),
        ];
        var pages = modules.Select(m => new HtmlDocPage(
            "m-" + m.Name, m.Name, DocRender.Markdown(m, config: null, out _, buildTrust: trust), m.Name)).ToList();

        var html = DocRender.Html(modules, pages, trust, "/* mermaid */");

        Assert.Equal(
            """
            <div class="decl" id="d-Test.Same.Item-function" data-name="item" data-tags="secret" data-reqs="req-3" data-trust="sampled unresolvedcomparison" data-missing="obligations">
            <div class="decl" id="d-Test.Same.Item" data-name="item" data-reqs="req-2" data-trust="refused">
            <div class="decl" id="d-Test.Same.ItemError" data-name="itemerror">
            """.ReplaceLineEndings("\n"),
            string.Join("\n", html.Split('\n').Where(l => l.StartsWith("<div class=\"decl\"", StringComparison.Ordinal))));
        var report = Between(html, "<section id=\"trust-report\"", "</section>");
        Assert.Contains("<td><span class=\"chip refused\">refused</span></td><td><a href=\"#d-Test.Same.Item\">", report);
        Assert.Contains("<td><span class=\"chip sampled\">sampled</span></td><td><a href=\"#d-Test.Same.Item-function\">", report);
    }

    [Fact]
    public void TheWholeSystemSections_ListTrust_Debt_Externs_AndObligations()
    {
        var html = Emit();

        Assert.Equal(
            """
            <section id="trust-report" class="page">
            <h1>Trust report</h1>
            <p>What the system's claims rest on, module by module: the externs reached, the claims refused or only sampled, the rows that observe a canonical capability default, and the unresolved mutation comparisons.</p>
            <table>
            <thead>
            <tr><th>Module</th><th>Kind</th><th>Declaration</th><th>Rests on</th><th>Reason</th></tr>
            </thead>
            <tbody>
            <tr><td>Test.Domain</td><td><span class="chip externreached">extern reached</span></td><td><a href="#d-Test.Domain.Signed"><code>Signed</code></a></td><td><code>Test.Host.Stamp</code></td><td>the host &lt;appends&gt; a suffix</td></tr>
            <tr><td>Test.Domain</td><td><span class="chip unresolvedcomparison">unresolved comparison</span></td><td><a href="#d-Test.Domain.Check"><code>Check</code></a></td><td><code>Relational &lt; → &lt;= #1</code></td><td>the boundary is not observable</td></tr>
            </tbody>
            </table>
            </section>
            <section id="unresolved-comparisons" class="page">
            <h1>Unresolved mutation comparisons</h1>
            <p>Each comparison leaves a survivor. The report shows how many inputs the sampler could check.</p>
            <table>
            <thead>
            <tr><th>Module</th><th>Declaration</th><th>Edit</th><th>Reason</th></tr>
            </thead>
            <tbody>
            <tr><td>Test.Domain</td><td><a href="#d-Test.Domain.Check"><code>Check</code></a></td><td><code>Relational &lt; → &lt;= #1</code></td><td>the boundary is not observable</td></tr>
            </tbody>
            </table>
            </section>
            <section id="extern-justifications" class="page">
            <h1>Extern justifications</h1>
            <p>Every <code>extern</code>, where trust enters the system, and the <code>because</code> that states what the domain relies on in its host implementation.</p>
            <table>
            <thead>
            <tr><th>Module</th><th>Extern</th><th>Visibility</th><th>Because</th></tr>
            </thead>
            <tbody>
            <tr><td>Test.Host</td><td><a href="#d-Test.Host.Stamp"><code>Stamp</code></a></td><td>public</td><td>the host &lt;appends&gt; a suffix</td></tr>
            <tr><td>Test.Host</td><td><a href="#d-Test.Host.Raw"><code>Raw</code></a></td><td>internal</td><td><em>none stated</em></td></tr>
            </tbody>
            </table>
            </section>
            <section id="obligation-map" class="page">
            <h1>Obligation map</h1>
            <p>Missing happy-path rows of a function's own, and the rejection kinds it can produce against those a row demonstrates.</p>
            <table>
            <thead>
            <tr><th>Module</th><th>Function</th><th>Obligations</th></tr>
            </thead>
            <tbody>
            <tr class="unmet"><td>Test.Domain</td><td><a href="#d-Test.Domain.Check"><code>Check</code></a></td><td>Rejections 0/1 (missing: TooSmall)</td></tr>
            </tbody>
            </table>
            </section>

            """.ReplaceLineEndings("\n"),
            html[html.IndexOf("<section id=\"trust-report\"", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)]);
    }

    [Fact]
    public void AnEmptySystem_SaysItHasNoTrustEntries()
    {
        List<ParsedModule> modules = [TrulicParser.Parse("module Test.Empty")];

        var html = DocRender.Html(modules, [], buildTrust: null, "");

        Assert.Contains(
            "<section id=\"trust-report\" class=\"page\">\n<h1>Trust report</h1>\n"
                + "<p>What the system's claims rest on, module by module: the externs reached, the claims refused or only sampled, the rows that observe a canonical capability default, and the unresolved mutation comparisons.</p>\n"
                + "<p>No trust entries.</p>\n</section>\n",
            html,
            StringComparison.Ordinal);
    }

    [Fact]
    public void TheScriptBlock_IsTheSameBytes_ForEverySystem_AndCannotCloseEarly()
    {
        var script = Between(Emit("var s = \"</script>\";\n"), "<script>", "</script>\n</body>");
        var other = Between(
            DocRender.Html([TrulicParser.Parse("module Test.Empty")], [], null, "var s = \"</script>\";\n"),
            "<script>",
            "</script>\n</body>");

        Assert.Equal(script, other);
        Assert.StartsWith("<script>\nvar s = \"<\\/script>\";\nmermaid.initialize({\n  startOnLoad: true,\n  securityLevel: \"strict\",\n", script, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Emit("var s = \"</script>\";\n"), "<script"));
    }

    [Fact]
    public void ALinkToACheckAnchor_LandsOnTheAnchor_OnItsModulesSection()
    {
        List<ParsedModule> modules = [TrulicParser.Parse("module Test.Empty")];
        var pages = new List<HtmlDocPage>
        {
            new("index", "Index", "[check](Test.Empty.md#/types/Q/check/positive) [module](Test.Empty.md#functions) [gone](Gone.md)\n", null),
            new("m-Test.Empty", "Test.Empty", "# Module: Test.Empty\n", "Test.Empty"),
        };

        var html = DocRender.Html(modules, pages, buildTrust: null, "");

        Assert.Contains(
            "<section id=\"index\" class=\"page\">\n"
                + "<p><a href=\"#m-Test.Empty/types/Q/check/positive\">check</a> <a href=\"#m-Test.Empty\">module</a> gone</p>\n"
                + "</section>\n",
            html,
            StringComparison.Ordinal);
    }

    [Fact]
    public void EachClaimResultAndModuleBadge_HasItsOwnBadgeClass()
    {
        (ClaimResult Result, string Class)[] results =
        [
            (new ClaimResult.NotRun(), "not-run"),
            (new ClaimResult.NoResult(), "no-result"),
            (new ClaimResult.Verified(), "verified"),
            (new ClaimResult.Proven(null), "proven"),
            (new ClaimResult.Sampled(40), "sampled"),
            (new ClaimResult.Refused(), "refused"),
            (new ClaimResult.Unverified(), "unverified"),
            (new ClaimResult.Failed(), "failed"),
            (new ClaimResult.Skipped(), "skipped"),
        ];
        Assert.Equal(
            typeof(ClaimResult).GetNestedTypes().Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal),
            results.Select(r => r.Result.GetType().Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(results.Length, results.Select(r => r.Class).Distinct().Count());
        foreach (var (result, css) in results)
            Assert.Equal($"<p><span class=\"badge {css}\">{result.Label()}</span></p>", Recorded(result.Label()));

        (DocModuleBadge Badge, string Html)[] badges =
        [
            (DocModuleBadge.NoClaims, "<span class=\"badge no-claims\">no claims</span>"),
            (DocModuleBadge.NoResult, "<span class=\"badge no-result\">no result</span>"),
            (DocModuleBadge.Verified, "<span class=\"badge verified\">verified</span>"),
            (DocModuleBadge.Refused, "<span class=\"badge refused\">refused</span>"),
            (DocModuleBadge.Unverified, "<span class=\"badge unverified\">unverified</span>"),
            (DocModuleBadge.Failed, "<span class=\"badge failed\">failed</span>"),
        ];
        Assert.Equal(Enum.GetValues<DocModuleBadge>(), badges.Select(b => b.Badge));
        foreach (var (badge, html) in badges)
            Assert.Equal($"<p>{html}</p>", Recorded(DocumentationMarkdownEmitter.BadgeText(badge)));
    }

    [Theory]
    // An author's prose holds the text of a result, without the mark of the build.
    [InlineData("_[proven]_", "<em>[proven]</em>")]
    [InlineData("_[verified]_ and _[MARKverified]_", "<em>[verified]</em> and <span class=\"badge verified\">verified</span>")]
    // Marked text that is no result keeps its text and loses the mark.
    [InlineData("_[MARKsampled(many)]_", "<em>[sampled(many)]</em>")]
    [InlineData("`_[MARKverified]_`", "<code>_[verified]_</code>")]
    public void OnlyAResultTheBuildMarked_IsABadge(string markdown, string expected)
    {
        Assert.Equal($"<p>{expected}</p>", Page(markdown.Replace("MARK", Mark)));
    }

    [Fact]
    public void WithoutAMark_NoTextIsABadge()
    {
        var html = DocRender.Html([TrulicParser.Parse("module Test.Empty")], [new("index", "Index", "_[verified]_\n", null)], buildTrust: null, "");

        Assert.Equal("<p><em>[verified]</em></p>", html.Split('\n').Single(l => l.StartsWith("<p>", StringComparison.Ordinal) && l.Contains("verified", StringComparison.Ordinal)));
    }

    private const string Mark = "3f2a";

    private static string Recorded(string label) => Page($"_[{Mark}{label}]_");

    /// <summary>The one paragraph of an index page that holds <paramref name="markdown"/>.</summary>
    private static string Page(string markdown)
    {
        var model = DocSystemBuilder.Build([TrulicParser.Parse("module Test.Empty")]).System;
        var html = DocumentationHtmlEmitter.Emit(model, [new HtmlDocPage("index", "Index", markdown + "\n", null)], "", Mark);
        var section = Between(html, "<section id=\"index\"", "</section>");
        return section.Split('\n')[1];
    }

    [Theory]
    [InlineData("`public extern Stamp(text: String): String`", "Stamp")]
    [InlineData("`contextual IsLate(deadline: Instant): Boolean`", "IsLate")]
    [InlineData("`Order`", "Order")]
    [InlineData("`SizeError` (error)", "SizeError")]
    [InlineData("Verified behaviors", null)]
    public void TheDeclarationName_IsReadFromTheHeadingsCodeSpan(string heading, string? expected)
    {
        Assert.Equal(expected, DocumentationHtmlEmitter.DeclarationName(heading));
    }
}
