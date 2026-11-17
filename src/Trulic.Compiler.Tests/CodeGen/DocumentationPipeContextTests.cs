using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocumentationPipeContextTests
{
    public static IEnumerable<object[]> Contexts()
    {
        foreach (var slashes in new[] { 0, 1, 2, 3 })
        foreach (var wrapper in new[] { "{0}", "**{0}**", "_{0}_", "[{0}](#target)" })
            yield return new object[] { slashes, wrapper };
    }

    [Theory]
    [MemberData(nameof(Contexts))]
    public void Code_PreservesLiteralText_AndConsumesOnlyTheTableLayer(int slashes, string wrapper)
    {
        var text = "left" + new string('\\', slashes) + "||right<>&";
        var paragraph = string.Format(System.Globalization.CultureInfo.InvariantCulture, wrapper, "`" + text + "`");
        var table = string.Format(System.Globalization.CultureInfo.InvariantCulture, wrapper, "`" + text.Replace("|", "\\|") + "`");
        var code = "<code>" + text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;") + "</code>";
        var expected = wrapper switch
        {
            "**{0}**" => "<strong>" + code + "</strong>",
            "_{0}_" => "<em>" + code + "</em>",
            "[{0}](#target)" => "<a href=\"#target\">" + code + "</a>",
            _ => code,
        };
        var md = paragraph + "\n\n- " + paragraph + "\n\n| " + table + " | neighbor |\n|---|---|\n| " + table + " | plain |\n";
        Assert.Equal("<p>" + expected + "</p>\n<ul>\n<li>" + expected + "</li>\n</ul>\n<table>\n<thead>\n<tr><th>" + expected + "</th><th>neighbor</th></tr>\n</thead>\n<tbody>\n<tr><td>" + expected + "</td><td>plain</td></tr>\n</tbody>\n</table>\n", MarkdownHtml.Render(md, new(_ => null)));
    }

    [Fact]
    public void ParagraphConsumers_KeepCodeLiteral_InTheWholePage()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "CodeGen/Fixtures/pipe-context.trulic"));
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics);
        var build = DocSystemBuilder.Build([module], analysis);
        var docs = build.System;
        var json = DocumentationJsonEmitter.Emit(docs);
        var md = DocumentationMarkdownEmitter.Emit(docs, docs.Modules.Single());
        var html = MarkdownHtml.Render(md, new(_ => null));
        Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "CodeGen/Fixtures/pipe-context.md")).ReplaceLineEndings("\n"), md);
        Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "CodeGen/Fixtures/pipe-context.html")).ReplaceLineEndings("\n"), html);
        Assert.DoesNotContain('\r', md);
        Assert.Equal(json, DocumentationJsonEmitter.Emit(docs));
        Assert.Equal(md, DocumentationMarkdownEmitter.Emit(docs, docs.Modules.Single()));
        Assert.Equal(html, MarkdownHtml.Render(md, new(_ => null)));
    }

    [Fact]
    public void SupplementalConsumers_RenderTheCompleteFrozenModel()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "CodeGen/Fixtures");
        var docs = ConsumerModel();
        var json = DocumentationJsonEmitter.Emit(docs);
        var md = DocumentationMarkdownEmitter.Emit(docs, docs.Modules.Single());
        Assert.Equal(File.ReadAllText(Path.Combine(folder, "pipe-consumers.md")).ReplaceLineEndings("\n"), md);
        Assert.Equal(File.ReadAllText(Path.Combine(folder, "pipe-consumers.html")).ReplaceLineEndings("\n"), MarkdownHtml.Render(md, new(_ => null)));
        Assert.DoesNotContain('\r', md);
        Assert.Equal(json, DocumentationJsonEmitter.Emit(docs));
    }

    internal static DocSystem ConsumerModel()
    {
        var docs = DocSystemBuilder.Build([TrulicParser.Parse("module Probe.Pipes\npure F(a: Boolean): Boolean { return a; }")]).System;
        var module = docs.Modules.Single();
        var function = module.Functions.Single();
        var row = new DocAssertion([new(null, new DocValue.Shown("true || false", null))], null, ["Boolean"],
            new DocExpected.Compares(DocComparison.Equal, new DocValue.Shown("true", null), false, null, null),
            [new("true || false", "Boolean")], null, null);
        function = function with
        {
            Checks = [new(null, "#check", "a || !a", "\"a\\|b\"", null, null, null)],
            Callers = new("credited", ["F(true || false) from Host.row"]),
            Verifications = [new("values", null, new ClaimResult.NotRun(), [row, row with { NotAllowed = new("Send", null, "Box { Text: \"a|b\" }") }], [])],
            ForallClaims = [new("all", new ClaimResult.NotRun(), [new("a", "Boolean")], "a || !a", [row], [])],
        };
        var shapeModule = TrulicParser.Parse("module Shape\nshape Box { Text: String\n transitions { init { Text: \"a|b\" } } }");
        var shape = DocSystemBuilder.Build([shapeModule]).System.Modules.Single().Shapes.Single();
        return docs with { Modules = [module with { Functions = [function], Shapes = [shape] }] };
    }
}
