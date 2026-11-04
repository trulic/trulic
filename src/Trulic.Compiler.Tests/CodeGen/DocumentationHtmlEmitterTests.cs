using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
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

        tag Secret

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
          verify "signs" {
            ("a") == "a!"
          }
        {
          return Stamp(text);
        }

        pure Check(n: Integer): Integer
          rejects SizeError
          verify "rows" {
            (5) == 5
          }
        {
          if (n < 1) {
            reject SizeError.TooSmall;
          }
          return n;
        }
        """;

    private static readonly IReadOnlyList<ModuleTrustEntry> BuildEntries =
    [
        new("Test.Domain", new TrustEntry(TrustKind.AcceptedSurvivor, "Check", "Relational < → <= #1", "the boundary is not observable")),
    ];

    private static string Emit(string script = "/* mermaid */")
    {
        List<ModuleDecl> modules = [TrulicParser.Parse(Host), TrulicParser.Parse(Domain)];
        var taint = ExternTaintAnalyzer.Analyze(modules);
        var pages = modules.Select(m => new HtmlDocPage(
            "m-" + m.Name,
            m.Name,
            DocumentationMarkdownEmitter.Emit(m, config: null, taint, out _, allModules: modules, buildTrust: BuildEntries),
            m.Name)).ToList();
        return DocumentationHtmlEmitter.Emit(modules, pages, BuildEntries, script);
    }

    private static string Between(string html, string start, string end)
    {
        var from = html.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"no {start}");
        var to = html.IndexOf(end, from, StringComparison.Ordinal);
        return html[from..(to + end.Length)];
    }

    [Fact]
    public void EachDeclaration_CarriesWhatTheFilterMatches()
    {
        var html = Emit();

        Assert.Equal(
            [
                "<div class=\"decl\" id=\"d-Test.Host.Stamp\" data-name=\"stamp\">",
                "<div class=\"decl\" id=\"d-Test.Host.Raw\" data-name=\"raw\">",
                "<div class=\"decl\" id=\"d-Test.Domain.SizeError\" data-name=\"sizeerror\">",
                "<div class=\"decl\" id=\"d-Test.Domain.Account\" data-name=\"account\" data-tags=\"secret\">",
                "<div class=\"decl\" id=\"d-Test.Domain.Signed\" data-name=\"signed\" data-reqs=\"req-1\" data-trust=\"externreached\">",
                "<div class=\"decl\" id=\"d-Test.Domain.Check\" data-name=\"check\" data-trust=\"acceptedsurvivor\" data-missing=\"obligations toosmall\">",
            ],
            html.Split('\n').Where(l => l.StartsWith("<div class=\"decl\"", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheWholeSystemSections_ListTrust_Debt_Externs_AndObligations()
    {
        var html = Emit();

        Assert.Equal(
            """
            <section id="trust-report" class="page">
            <h1>Trust report</h1>
            <p>What the system's claims rest on, module by module: the externs reached, the claims refused or only sampled, the rows that observe a canonical capability default, and the accepted mutation survivors.</p>
            <table>
            <thead>
            <tr><th>Module</th><th>Kind</th><th>Declaration</th><th>Rests on</th><th>Reason</th></tr>
            </thead>
            <tbody>
            <tr><td>Test.Domain</td><td>extern reached</td><td><a href="#d-Test.Domain.Signed"><code>Signed</code></a></td><td><code>Test.Host.Stamp</code></td><td>the host &lt;appends&gt; a suffix</td></tr>
            <tr><td>Test.Domain</td><td>accepted survivor</td><td><a href="#d-Test.Domain.Check"><code>Check</code></a></td><td><code>Relational &lt; → &lt;= #1</code></td><td>the boundary is not observable</td></tr>
            </tbody>
            </table>
            </section>
            <section id="accepted-debt" class="page">
            <h1>Accepted mutation debt</h1>
            <p>The mutation survivors <code>mutation-baseline.json</code> accepts, each with the reason it may stand. A change to the declaration or to the rows that judge it voids the acceptance.</p>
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
        List<ModuleDecl> modules = [TrulicParser.Parse("module Test.Empty")];

        var html = DocumentationHtmlEmitter.Emit(modules, [], buildTrust: null, "");

        Assert.Contains(
            "<section id=\"trust-report\" class=\"page\">\n<h1>Trust report</h1>\n"
                + "<p>What the system's claims rest on, module by module: the externs reached, the claims refused or only sampled, the rows that observe a canonical capability default, and the accepted mutation survivors.</p>\n"
                + "<p>No trust entries.</p>\n</section>\n",
            html,
            StringComparison.Ordinal);
    }

    [Fact]
    public void TheScriptBlock_IsTheSameBytes_ForEverySystem_AndCannotCloseEarly()
    {
        var script = Between(Emit("var s = \"</script>\";\n"), "<script>", "</script>\n</body>");
        var other = Between(
            DocumentationHtmlEmitter.Emit([TrulicParser.Parse("module Test.Empty")], [], null, "var s = \"</script>\";\n"),
            "<script>",
            "</script>\n</body>");

        Assert.Equal(script, other);
        Assert.StartsWith("<script>\nvar s = \"<\\/script>\";\nmermaid.initialize({ startOnLoad: true, securityLevel: \"strict\" });\n", script, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Emit("var s = \"</script>\";\n"), "<script"));
    }

    [Fact]
    public void ALinkToACheckAnchor_LandsOnTheAnchor_OnItsModulesSection()
    {
        List<ModuleDecl> modules = [TrulicParser.Parse("module Test.Empty")];
        var pages = new List<HtmlDocPage>
        {
            new("index", "Index", "[check](Test.Empty.md#/types/Q/check/positive) [module](Test.Empty.md#functions) [gone](Gone.md)\n", null),
            new("m-Test.Empty", "Test.Empty", "# Module: Test.Empty\n", "Test.Empty"),
        };

        var html = DocumentationHtmlEmitter.Emit(modules, pages, buildTrust: null, "");

        Assert.Contains(
            "<section id=\"index\" class=\"page\">\n"
                + "<p><a href=\"#m-Test.Empty/types/Q/check/positive\">check</a> <a href=\"#m-Test.Empty\">module</a> gone</p>\n"
                + "</section>\n",
            html,
            StringComparison.Ordinal);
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
