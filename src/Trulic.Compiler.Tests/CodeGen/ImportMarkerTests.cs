using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class ImportMarkerTests
{
    [Theory]
    [InlineData("tag", false)]
    [InlineData("tag", true)]
    [InlineData("row", false)]
    [InlineData("row", true)]
    [InlineData("alias", false)]
    [InlineData("alias", true)]
    [InlineData("record", false)]
    [InlineData("record", true)]
    [InlineData("guard", false)]
    [InlineData("guard", true)]
    [InlineData("unused", false)]
    [InlineData("unused", true)]
    public void Imports_DoNotClaimUsageFromTheDeclarationGraph(string route, bool htmlRoute)
    {
        var library = route == "tag" ? "tag Audited" :
            "pure Double(n: Integer): Integer verify \"double\" { (1) == 2 } { return n * 2; }";
        var use = route switch
        {
            "tag" => "shape Entry { @Audited V: Integer }",
            "row" => "pure Inc(x: Integer): Integer verify \"inc\" { (x: Double(1)) == 3 } { return x + 1; }",
            "alias" => "type Positive: Integer check Double(value) > 0 rejects \"bad\" verify \"positive\" { (1) == 1\n (0) rejects \"bad\" }",
            "record" => "shape Entry { V: Integer\n check Double(V) > 0 rejects \"bad\"\n }",
            "guard" => "error Fault { Bad }\n union State { Off\n On\n transitions { init Off\n Start(n: Integer) { Off => On when Double(n) > 0\n otherwise rejects Fault.Bad }\n verify \"start\" { Start(Off, 1) == On\n Start(Off, 0) rejects Bad } } }",
            _ => "shape Entry { V: Integer }",
        };
        var modules = new[] { "module Gov.Lib\n" + library, "module Gov.Use\nimport Gov.Lib\n" + use }
            .Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics);
        var model = DocSystemBuilder.Build(modules, analysis).System;
        var module = model.Modules.Single(m => m.Name == "Gov.Use");
        var markdown = DocumentationMarkdownEmitter.Emit(model, module);
        var html = DocumentationHtmlEmitter.Emit(model, model.Modules.Select(m => new HtmlDocPage("m-" + m.Name, m.Name,
            DocumentationMarkdownEmitter.Emit(model, m), m.Name)).ToList(), "");
        if (htmlRoute)
            Assert.Equal("<p><strong>Imports:</strong> <a href=\"#m-Gov.Lib\">Gov.Lib</a></p>",
                System.Text.RegularExpressions.Regex.Match(html, "<p><strong>Imports:</strong>.*?</p>").Value);
        else
            Assert.Equal("**Imports:** [Gov.Lib](Gov.Lib.md)", markdown.Split('\n').Single(l => l.StartsWith("**Imports:**")));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(model, DocJson.Options));
        var import = json.RootElement.GetProperty("modules")[1].GetProperty("imports")[0];
        Assert.Equal(new[] { "module" }, import.EnumerateObject().Select(p => p.Name));
    }
}
