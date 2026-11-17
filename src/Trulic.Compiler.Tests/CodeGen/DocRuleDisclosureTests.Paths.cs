using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public partial class DocRuleDisclosureTests
{
    public static TheoryData<bool, string, string, Form> PathCells()
    {
        var cells = new TheoryData<bool, string, string, Form>();
        foreach (var dotted in new[] { false, true })
        foreach (var tag in new[] { "", "Secret", "PII" })
        foreach (var use in new[] { "literal", "guard", "result" })
        foreach (var form in Enum.GetValues<Form>())
            cells.Add(dotted, tag, use, form);
        return cells;
    }

    [Fact]
    public void PathCells_CrossSpellingProtectionBindingUseAndEveryRuleForm() => Assert.Equal(72, PathCells().Count);

    private static string PathPattern(bool dotted, string value) => dotted
        ? $"Box {{ In.Pin: {value}, In.N: 2718 }}"
        : $"Box {{ In: {{ Pin: {value}, N: 2718 }} }}";

    private static string PathSource(bool dotted, string tag, string use, Form form)
    {
        var pattern = PathPattern(dotted, use == "literal" ? "9137" : "m");
        var guard = use == "guard" ? " when m == 9137" : "";
        var result = use == "result" ? "m == 9137" : "true";
        var match = $"match b {{\n    {pattern}{guard} => {result}\n    _ => false\n}}";
        var body = form switch
        {
            Form.Formula => $"return ({match}) && true;",
            Form.Table => $"return table () {{\n    () => {match.Replace("\n", "\n    ", StringComparison.Ordinal)}\n}};",
            Form.Cases => $"return {match};",
            _ => $"let r = {match};\nreturn r;",
        };
        return $$"""
            module Probe.Paths
            tag Secret propagates blocks [Logging]
            tag PII propagates
            shape Leaf {
              {{(tag.Length == 0 ? "" : "@" + tag + " ")}}Pin: Integer
              N: Integer
            }
            shape Box { In: Leaf }
            pure Rule(b: Box): Boolean
              verify "branches" {
                (Box { In: Leaf { Pin: 9137, N: 2718 } }) == true
                (Box { In: Leaf { Pin: 0, N: 0 } }) == false
                {{(use == "literal" ? "" : "(Box { In: Leaf { Pin: 0, N: 2718 } }) == false")}}
              }
            {
            {{body}}
            }
            """.ReplaceLineEndings("\n");
    }

    private static DocRule PathRule(bool dotted, string tag, string use, Form form, string source)
    {
        DocValue Show(string text) => new DocValue.Shown(text, null);
        var hidden = tag == "Secret";
        var pattern = PathPattern(dotted && !hidden, hidden ? "[redacted]" : use == "literal" ? "9137" : "m");
        var guard = use == "guard" ? " when m == 9137" : "";
        var result = use == "result" ? "m == 9137" : "true";
        var match = $"match b {{\n    {pattern}{guard} => {result}\n    _ => false\n}}";
        DocOutcomeId At(string spelling, BranchSiteKind kind, int ordinal)
        {
            var offset = source.IndexOf(spelling, StringComparison.Ordinal);
            Assert.True(offset >= 0);
            var before = source[..offset];
            return new("Probe.Paths.Rule", before.Count(c => c == '\n') + 1, offset - before.LastIndexOf('\n'), kind, ordinal);
        }
        DocValue Text(string text) => hidden && use != "literal" ? new DocValue.Redacted() : Show(text);
        return form switch
        {
            Form.Formula => new DocRule.Formula(Text($"({match}) && true")),
            Form.Table => new DocRule.Table([], [new([], Text(match), At("table ()", BranchSiteKind.Table, 0))]),
            Form.Cases => new DocRule.Cases(Show("b"),
            [
                new(Show(pattern), use == "guard" ? Text("m == 9137") : null,
                    use == "result" ? Text(result) : Show(result), At("match b", BranchSiteKind.Match, 0)),
                new(Show("_"), null, Show("false"), At("match b", BranchSiteKind.Match, 1)),
            ]),
            _ => new DocRule.Source(Text($"{{\n    let r = {match.Replace("\n", "\n    ", StringComparison.Ordinal)};\n    return r;\n}}")),
        };
    }

    [Theory]
    [MemberData(nameof(PathCells))]
    public void ARecordPatternPath_UsesItsSanitizedSemanticFields(bool dotted, string tag, string use, Form form)
    {
        var source = PathSource(dotted, tag, use, form);
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics);
        var system = DocSystemBuilder.Build([module], analysis).System;
        var function = Assert.Single(system.Modules[0].Functions);
        var expectedRule = PathRule(dotted, tag, use, form, source);
        Assert.Equal(JsonSerializer.Serialize(expectedRule, DocJson.Options), JsonSerializer.Serialize(function.Rule, DocJson.Options));
        var rows = Assert.Single(function.Verifications).Assertions;
        Assert.Equal(use == "literal" ? 2 : 3, rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var value = i == 0 ? "9137" : "0";
            Assert.Equal(new DocValue.Shown($"Box {{ In: Leaf {{ Pin: {(tag == "Secret" ? "[redacted]" : value)}, N: {(i == 1 ? "0" : "2718")} }} }}", "Box"), Assert.Single(rows[i].Inputs).Value);
        }
        var expected = system with { Modules = [system.Modules[0] with { Functions = [function with { Rule = expectedRule }] }] };
        var markdown = DocumentationMarkdownEmitter.Emit(system, system.Modules[0]);
        var expectedMarkdown = DocumentationMarkdownEmitter.Emit(expected, expected.Modules[0]);
        string Html(DocSystem model, string page) => DocumentationHtmlEmitter.Emit(model,
            [new HtmlDocPage("m-Probe.Paths", "Probe.Paths", page, "Probe.Paths")], "");
        Assert.Equal(DocumentationJsonEmitter.Emit(expected), DocumentationJsonEmitter.Emit(system));
        Assert.Equal(expectedMarkdown, markdown);
        Assert.Equal(Html(expected, expectedMarkdown), Html(system, markdown));
        foreach (var output in new[] { DocumentationJsonEmitter.Emit(system), markdown, Html(system, markdown) })
        {
            Assert.Equal(tag != "Secret", output.Contains("9137", StringComparison.Ordinal));
            Assert.Contains("2718", output, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void BothExpressionPrinters_KeepOnlyUnchangedWrittenPaths(bool dotted, bool hidden, bool sourceFormatter)
    {
        var source = PathSource(dotted, hidden ? "Secret" : "", "literal", Form.Cases);
        var module = TrulicParser.Parse(source);
        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics);
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var match = Assert.IsType<MatchExpr>(Assert.IsType<ReturnStatement>(function.Body!.Statements.Single()).Value);
        var pattern = Assert.IsType<ConstructExpr>(match.Arms[0].Pattern);
        var fields = DocTaggedFields.Of([module], ["Secret"]);
        var disclosed = fields.Redact(pattern, _ => null);
        var expected = PathPattern(dotted && !hidden, hidden ? "[redacted]" : "9137");
        string Format(AstNode node) => sourceFormatter ? Formatter.FormatExpression(node) : TrulicExpressionFormatter.Format(node);
        Assert.Equal(expected, Format(disclosed));
        Assert.Equal(PathPattern(dotted, "9137"), Format(pattern));
        if (!hidden) Assert.Same(pattern, disclosed);
    }
}
