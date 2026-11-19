using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public sealed class DocumentationObligationPresentationTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (var surface in new[] { "markdown", "json", "html" })
        foreach (var happy in new[] { false, true })
        foreach (var rejection in new[] { "none", "missing", "demonstrated" })
        {
            var summary = (happy, rejection) switch
            {
                (true, "none") => "",
                (false, "none") => "Happy paths 0/1",
                (true, "missing") => "Rejections 0/1 (missing: No)",
                (false, "missing") => "Happy paths 0/1 · Rejections 0/1 (missing: No)",
                (true, "demonstrated") => "Rejections 1/1",
                (false, "demonstrated") => "Happy paths 0/1 · Rejections 1/1",
                _ => throw new InvalidOperationException(),
            };
            yield return [surface, happy, rejection, summary];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Documentation_HidesSatisfiedHappyPaths_AndPreservesMissingOwnEvidence(
        string surface, bool happy, string rejection, string summary)
    {
        var rejects = rejection != "none";
        var rows = (happy ? "(1) == 1\n" : "")
            + (rejection == "demonstrated" ? "(-1) rejects E.No\n" : "");
        var source = "module Test.Presentation\nerror E { No }\n"
            + "pure F(n: Integer): Integer\n"
            + (rejects ? "rejects E\n" : "")
            + (rows.Length > 0 ? "verify \"own\" {\n" + rows + "}\n" : "")
            + "{ " + (rejects ? "if (n < 0) { reject E.No; } " : "") + "return n; }\n"
            + "pure Caller(n: Integer): Integer verify \"caller\" { (1) == 1 } { "
            + (rejects ? "return n; }" : "return F(n); }");
        List<ModuleDecl> modules = [TrulicParser.Parse(source)];
        var module = modules[0];
        if (surface == "markdown")
        {
            var markdown = DocRender.Markdown(module);
            var start = markdown.IndexOf("<a id=\"/declarations/function/46\"></a>", StringComparison.Ordinal);
            var end = markdown.IndexOf("<a id=\"/declarations/function/43616c6c6572\"></a>", start, StringComparison.Ordinal);
            var expected = "<a id=\"/declarations/function/46\"></a>\n\n### `pure F`(n: `Integer`): `Integer`\n\n"
                + (rejects ? "**Rejects:** [E](Test.Presentation.md#/declarations/error/45)\n\n" : "")
                // #1384: the rule, above the rows.
                + (rejects
                    ? "**Rule:**\n\n<details><summary>Source</summary>\n\n```trulic\n{\n    if (n < 0) {\n        reject E.No;\n    }\n    return n;\n}\n```\n\n</details>\n\n"
                    : "**Rule:** `n`\n\n")
                + (!rejects ? "**Called by Trulic functions:** [Test.Presentation.Caller](Test.Presentation.md#/declarations/function/43616c6c6572)\n\n" : "")
                + (rows.Length > 0 ? "**Verified behaviors:**\n\n- **own** _[not run]_\n"
                    + (happy ? "  - `1` == 1\n" : "")
                    + (rejection == "demonstrated" ? "  - `-1` rejects E.No\n" : "") + "\n" : "");
            Assert.Equal(expected, markdown[start..end]);
        }
        else if (surface == "json")
        {
            using var doc = JsonDocument.Parse(DocRender.Json(modules, SemanticAnalyzer.Analyze(modules)));
            var actual = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].GetProperty("obligations");
            var expected = new
            {
                summary,
                happyPaths = happy ? 1 : 0,
                requiredHappyPaths = 1,
                rejections = rejects ? new[] { "No" } : [],
                missing = rejection == "missing" ? new[] { "No" } : [],
            };
            Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
        }
        else
        {
            var html = DocRender.Html(modules, [], null, "");
            var start = html.IndexOf("<section id=\"obligation-map\"", StringComparison.Ordinal);
            var end = html.IndexOf("</section>\n", start, StringComparison.Ordinal) + "</section>\n".Length;
            var expected = "<section id=\"obligation-map\" class=\"page\">\n<h1>Obligation map</h1>\n"
                + "<p>Missing happy-path rows of a function's own, and the rejection kinds it can produce against those a row demonstrates.</p>\n"
                + (summary.Length == 0 ? "<p>No missing happy paths or rejection obligations.</p>\n"
                    : "<table>\n<thead>\n<tr><th>Module</th><th>Function</th><th>Obligations</th></tr>\n</thead>\n<tbody>\n"
                    + "<tr" + (!happy || rejection == "missing" ? " class=\"unmet\"" : "")
                    + "><td>Test.Presentation</td><td><a href=\"#d-Test.Presentation.F\"><code>F</code></a></td><td>"
                    + summary + "</td></tr>\n</tbody>\n</table>\n") + "</section>\n";
            Assert.Equal(expected, html[start..end]);
        }
    }
}
