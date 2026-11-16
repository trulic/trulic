using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.Tests.Analysis;

public class ExpectedFormOwnerTests
{
    public static IEnumerable<object[]> Cells() => RowRootDisclosureFixture.OwnerCases();

    [Fact]
    public void Population_ExcludesOnlyMemberPayloadAndDuplicateLiteralTags()
    {
        Assert.Equal(1296, 4 * 3 * 2 * 3 * 3 * 3 * 2);
        Assert.Equal(792, Cells().Count());
        Assert.Equal(72, Cells().Count(c => (string)c[4] == "member"));
        Assert.Equal(144, Cells().Count(c => (string)c[5] == "literal" && (string)c[4] != "member"));
        Assert.Equal(576, Cells().Count(c => (string)c[5] != "literal"));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EachForm_UsesTheMemberOwnerAndPayloadSlot(string host, string route, bool qualified, string discriminator, string form, string payload, bool hidden)
    {
        var parsed = RowRootDisclosureFixture.OwnerSources(host, route, qualified, discriminator, form, payload, hidden).Select(TrulicParser.Parse).ToList();
        var full = SemanticAnalyzer.Analyze(parsed);
        var module = full.Analyses!.Modules.Single(m => m.Name == "Probe.Use");
        var analysis = full.Analyses.For(module);
        var row = host == "function" ? module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Subject").VerifyBlocks.Single().Assertions[0]
            : TransitionRejections.BlocksOf(module).Single().VerifyBlocks.Single().Assertions[0];
        var root = row.Expected.RejectsValue!;
        var target = root switch { CallExpr c => c.Target, ConstructExpr c => c.Type, _ => root };
        var symbol = Assert.IsType<Symbol.Variant>(analysis.Typed.SymbolOf(target));
        Assert.Equal("Bad", symbol.Name);
        Assert.Equal("Fault", symbol.Owner.Type.Name);
        Assert.Equal("Probe.Use", analysis.DeclarationOf(symbol.Owner)!.Module.Name);
        Assert.Equal("Fault", analysis.Typed.TypeOf(root)!.Type.Name);
        Assert.IsType<Symbol.Variant>(analysis.Typed.SymbolOf(root));
        var value = root switch { CallExpr c => c.Arguments.Single(), ConstructExpr c => c.Assignments.Single().Value, _ => null };
        if (value is not null) Assert.Equal("Integer", analysis.Typed.TypeOf(value)!.Type.Name);
        Assert.Empty(full.Diagnostics);
        Assert.Empty(CallArityAnalyzer.Analyze(module, analysis));
        var doc = DocSystemBuilder.Build(parsed, full).System.Modules.Single(m => m.Name == "Probe.Use");
        var graph = host == "union" ? doc.Unions.Single().TransitionGraph : host == "shape" ? doc.Shapes.Single().TransitionGraph : host == "entity" ? doc.Entities.Single().TransitionGraph : host == "fact" ? doc.Shapes.Single().TransitionGraph : null;
        var shown = host == "function" ? doc.Functions.Single(f => f.Name == "Subject").Verifications.Single().Assertions[0] : graph!.Verifications.Single().Assertions[0];
        var head = qualified ? "Fault.Bad" : "Bad";
        var nested = payload == "literal" ? "0" : payload == "ordinary" ? "Keep(" + (hidden ? "[redacted]" : "9151") + ")" : (hidden ? "[redacted]" : "9151") + ".Keep()";
        var text = form == "member" ? head : form == "braced" ? head + " { N: " + nested + " }" : head + "(" + nested + ")";
        Assert.Equal(new DocExpected.Rejects(new DocValue.Shown(text, "Fault")), shown.Expected);
        if (!qualified && form == "positional" && !hidden)
            Assert.Equal("Fault", shown.Inferred!.Single(v => v.Value == text).Type);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RealCalls_KeepTheirOwnArity(bool nested)
    {
        var sources = RowRootDisclosureFixture.OwnerSources("union", "local", false, "result", payload: "ordinary");
        sources[^1] = nested ? sources[^1].Replace("Keep(9151)", "Keep(9151, 1)", StringComparison.Ordinal)
            : sources[^1] + "\npure Wrong(): Boolean verify \"own\" { () == true } { return Bad(0, 1); }";
        var full = SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList());
        var error = Assert.Single(full.Diagnostics);
        Assert.Equal("TRULIC2128", error.Code);
        Assert.Contains(nested ? "'Keep' takes 1 argument" : "'Bad' takes 1 argument", error.Message, StringComparison.Ordinal);
        var line = sources[^1].Split('\n').Single(l => l.Contains(nested ? "Keep(9151, 1)" : "return Bad(0, 1)", StringComparison.Ordinal));
        Assert.Equal(Array.IndexOf(sources[^1].Split('\n'), line) + 1, error.Location.Line);
        Assert.Equal(line.IndexOf(nested ? "Keep(9151, 1)" : "Bad(0, 1)", StringComparison.Ordinal) + 1, error.Location.Column);
    }
    public static IEnumerable<object[]> FactCells()
    {
        foreach (var route in new[] { "absent", "local", "imported" })
        foreach (var qualified in new[] { false, true })
        foreach (var discriminator in new[] { "result", "slot", "arity" })
            yield return [route, qualified, discriminator];
    }

    [Fact]
    public void FactPopulation_IsTheCompleteCompetingNameCore() => Assert.Equal(18, FactCells().Count());

    [Theory]
    [MemberData(nameof(FactCells))]
    public void FactSequence_KeepsItsOwnChannel(string route, bool qualified, string discriminator) =>
        EachForm_UsesTheMemberOwnerAndPayloadSlot("fact", route, qualified, discriminator, "positional", "literal", false);

    [Fact]
    public void TransitionPage_RetainsTheCompleteDeclaredRejection()
    {
        var parsed = RowRootDisclosureFixture.OwnerSources("union", "local", false, "result").Select(TrulicParser.Parse).ToList();
        var full = SemanticAnalyzer.Analyze(parsed);
        Assert.Empty(full.Diagnostics);
        var docs = DocSystemBuilder.Build(parsed, full).System;
        var module = docs.Modules.Single();
        var row = module.Unions.Single().TransitionGraph!.Verifications.Single().Assertions[0];
        Assert.Equal(new DocExpected.Rejects(new DocValue.Shown("Bad(0)", "Fault")), row.Expected);
        Assert.Equal(new[] { new DocInferredValue("Close(Door.Open, 0)", "Door"), new DocInferredValue("Bad(0)", "Fault") }, row.Inferred);
        var folder = Path.Combine(GoldenFile.RepoRoot(), "src/Trulic.Compiler.Tests/CodeGen/Fixtures");
        var page = Trulic.Compiler.CodeGen.DocumentationMarkdownEmitter.Emit(docs, module);
        GoldenFile.AssertMatches(Path.Combine(folder, "transition-rejection.md"), page, "The whole page retains the declared rejection owner.");
        GoldenFile.AssertMatches(Path.Combine(folder, "transition-rejection.html"), Trulic.Compiler.CodeGen.MarkdownHtml.Render(page, new(_ => null)), "The whole HTML page retains the declared rejection owner.");
    }
    public static IEnumerable<object[]> AliasCells()
    {
        foreach (var host in new[] { "union", "shape", "entity" })
        foreach (var shadow in new[] { false, true })
        foreach (var tagged in new[] { false, true }) yield return [host, shadow, tagged];
    }

    [Fact]
    public void AliasPopulation_CrossesTransitionHostShadowAndTag() => Assert.Equal(12, AliasCells().Count());

    [Theory]
    [MemberData(nameof(AliasCells))]
    public void TransitionPayloadAlias_KeepsItsDeclaringModule(string host, bool shadow, bool tagged)
    {
        var library = "module Probe.Errors\ntag Secret propagates blocks [Logging]\ntype Count: Integer\nerror Fault { Bad(" + (tagged ? "@Secret " : "") + "N: Count) }";
        var caller = RowRootDisclosureFixture.OwnerSources(host, "local", false, "slot").Single()
            .Replace("module Probe.Use\n", "module Probe.Use\nimport Probe.Errors { Fault }\n" + (shadow ? "type Count: String\n" : ""), StringComparison.Ordinal)
            .Replace("error Fault { Bad(N: Integer) }\n", "", StringComparison.Ordinal);
        var parsed = new[] { library, caller }.Select(TrulicParser.Parse).ToList();
        var full = SemanticAnalyzer.Analyze(parsed);
        Assert.Empty(full.Diagnostics);
        var module = full.Analyses!.Modules.Single(m => m.Name == "Probe.Use");
        var analysis = full.Analyses.For(module);
        var call = Assert.IsType<CallExpr>(TransitionRejections.BlocksOf(module).Single().VerifyBlocks.Single().Assertions[0].Expected.RejectsValue);
        var member = Assert.IsType<Symbol.Variant>(analysis.Typed.SymbolOf(call.Target));
        Assert.Equal("Probe.Errors", analysis.DeclarationOf(member.Owner)!.Module.Name);
        Assert.Equal("Fault", analysis.Typed.TypeOf(call)!.Type.Name);
        var slot = analysis.Typed.SlotAt(call.Arguments.Single());
        Assert.NotNull(slot);
        Assert.Equal("Count", slot.Type.Name);
        Assert.Equal("Probe.Errors", analysis.DeclarationOf(slot)!.Module.Name);
        var doc = DocSystemBuilder.Build(parsed, full).System.Modules.Single(m => m.Name == "Probe.Use");
        var graph = host == "union" ? doc.Unions.Single().TransitionGraph : host == "shape" ? doc.Shapes.Single().TransitionGraph : doc.Entities.Single().TransitionGraph;
        Assert.Equal(new DocExpected.Rejects(new DocValue.Shown("Bad(" + (tagged ? "[redacted]" : "0") + ")", "Fault")), graph!.Verifications.Single().Assertions[0].Expected);
    }
}
