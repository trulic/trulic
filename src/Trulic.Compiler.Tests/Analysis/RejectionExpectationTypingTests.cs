using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.Tests.Analysis;

public class RejectionExpectationTypingTests
{
    public static IEnumerable<object[]> Forms() => RowRootDisclosureFixture.RejectionCases();

    internal static string[] Sources(string route, bool qualified, string form, bool distinctSlot = false, string payload = "direct", bool hidden = false) =>
        RowRootDisclosureFixture.RejectionSources(route, qualified, form, distinctSlot, payload, hidden);

    [Fact]
    public void Population_CrossesEveryRouteQualifierAndForm()
    {
        Assert.Equal(216, 3 * 2 * 3 * 2 * 3 * 2);
        Assert.Equal(132, Forms().Count());
        Assert.Equal(12, Forms().Count(c => (string)c[2] == "member"));
        Assert.Equal(24, Forms().Count(c => (string)c[4] == "direct" && (string)c[2] != "member"));
        Assert.Equal(96, Forms().Count(c => (string)c[4] != "direct"));
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public void ExpectedMember_KeepsItsDeclaredOwner(string route, bool qualified, string form, bool distinctSlot, string payload, bool hidden)
    {
        var modules = Sources(route, qualified, form, distinctSlot, payload, hidden).Select(TrulicParser.Parse).ToList();
        var full = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(full.Diagnostics);
        var module = full.Analyses!.Modules.Single(m => m.Name == "Probe.Use");
        var analysis = full.Analyses.For(module);
        var root = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Subject").VerifyBlocks.Single().Assertions[0].Expected.RejectsValue!;
        var target = root switch { CallExpr call => call.Target, ConstructExpr construct => construct.Type, _ => root };
        var member = Assert.IsType<Symbol.Variant>(analysis.Typed.SymbolOf(target));
        Assert.Equal("Take", member.Name);
        Assert.Equal("Fault", member.Owner.Type.Name);
        Assert.Equal("Probe.Use", analysis.DeclarationOf(member.Owner)!.Module.Name);
        Assert.Equal("Fault", analysis.Typed.TypeOf(root)!.Type.Name);
        Assert.IsType<Symbol.Variant>(analysis.Typed.SymbolOf(root));
        var head = qualified ? "Fault.Take" : "Take";
        var value = payload == "direct" ? distinctSlot ? "[]" : "9137"
            : payload == "ordinary" ? "Keep(" + (hidden ? "[redacted]" : "9151") + ")"
            : (hidden ? "[redacted]" : "9151") + ".Keep()";
        var text = form == "member" ? head : form == "braced" ? head + " { N: " + value + " }" : head + "(" + value + ")";
        var doc = DocSystemBuilder.Build(modules, full).System.Modules.Single(m => m.Name == "Probe.Use");
        Assert.Equal(new DocExpected.Rejects(new DocValue.Shown(text, "Fault")),
            doc.Functions.Single(f => f.Name == "Subject").Verifications.Single().Assertions[0].Expected);

    }

    [Theory]
    [InlineData("local")]
    [InlineData("imported")]
    public void PayloadSlot_ComesFromTheErrorField_NotTheCompetingParameter(string route)
    {
        var full = SemanticAnalyzer.Analyze(Sources(route, false, "positional", true).Select(TrulicParser.Parse).ToList());
        Assert.Empty(full.Diagnostics);
        var module = full.Analyses!.Modules.Single(m => m.Name == "Probe.Use");
        var analysis = full.Analyses.For(module);
        var call = Assert.IsType<CallExpr>(module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Subject").VerifyBlocks.Single().Assertions[0].Expected.RejectsValue);
        var type = analysis.Typed.TypeOf(Assert.Single(call.Arguments));
        Assert.NotNull(type);
        Assert.Equal("List<Integer>", type.Type.Format());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PayloadAlias_IsBoundWhereItsErrorIsDeclared(bool shadow, bool tagged)
    {
        var library = "module Probe.Library\ntag Secret propagates blocks [Logging]\ntype Count: Integer\nerror Fault { Take("
            + (tagged ? "@Secret " : "") + "N: Count) }\n"
            + "pure Take(pin: String): Boolean verify \"own\" { (\"x\") == true } { return true; }";
        var caller = "module Probe.Use\nimport Probe.Library { Fault, Take }\n" + (shadow ? "type Count: String\n" : "")
            + "pure Subject(x: Integer): Integer rejects Fault verify \"row\" { (0) rejects Take(9137)\n (1) == 1 }\n"
            + "{ if (x > 0) { return 1; } reject Fault.Take(9137); }";
        var parsed = new[] { library, caller }.Select(TrulicParser.Parse).ToList();
        var full = SemanticAnalyzer.Analyze(parsed);
        Assert.Empty(full.Diagnostics);
        var module = full.Analyses!.Modules.Single(m => m.Name == "Probe.Use");
        var analysis = full.Analyses.For(module);
        var call = Assert.IsType<CallExpr>(module.Declarations.OfType<FunctionDecl>().Single().VerifyBlocks.Single().Assertions[0].Expected.RejectsValue);
        var member = Assert.IsType<Symbol.Variant>(analysis.Typed.SymbolOf(call.Target));
        Assert.Equal("Probe.Library", analysis.DeclarationOf(member.Owner)!.Module.Name);
        var slot = analysis.Typed.SlotAt(Assert.Single(call.Arguments));
        Assert.NotNull(slot);
        Assert.Equal("Count", slot.Type.Name);
        Assert.Equal("Probe.Library", analysis.DeclarationOf(slot)!.Module.Name);
        var expected = DocSystemBuilder.Build(parsed, full).System.Modules.Single(m => m.Name == "Probe.Use")
            .Functions.Single().Verifications.Single().Assertions[0].Expected;
        Assert.Equal(new DocExpected.Rejects(new DocValue.Shown("Take(" + (tagged ? "[redacted]" : "9137") + ")", "Fault")), expected);

    }

    [Theory]
    [InlineData("local")]
    [InlineData("imported")]
    public void OrdinaryCalls_KeepTheirFunctionResultAndParameter(string route)
    {
        var sources = Sources(route, false, "positional");
        sources[^1] += "\npure Real(pin: String): Boolean verify \"real\" { (\"x\") == true } { return Take(pin); }";
        var full = SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList());
        Assert.Empty(full.Diagnostics);
        var module = full.Analyses!.Modules.Single(m => m.Name == "Probe.Use");
        var analysis = full.Analyses.For(module);
        var body = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Real").Body!;
        var call = Assert.IsType<CallExpr>(Assert.IsType<ReturnStatement>(Assert.Single(body.Statements)).Value);
        var function = Assert.IsType<Symbol.Declaration>(analysis.Typed.SymbolOf(call.Target));
        Assert.Equal(route == "local" ? "Probe.Use" : "Probe.Library", function.Module);
        Assert.Equal("Boolean", analysis.Typed.TypeOf(call)!.Type.Name);
        Assert.Equal("String", analysis.Typed.SlotAt(Assert.Single(call.Arguments))!.Type.Name);
    }

    [Fact]
    public void AQualifiedForeignMember_KeepsItsOwnOwner_InAFalseClaim()
    {
        var source = Sources("local", false, "positional").Single()
            .Replace("rejects Take(9137)", "rejects Other.Take(9137)", StringComparison.Ordinal)
            + "\nerror Other { Take(N: Integer) }";
        var full = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.Empty(full.Diagnostics);
        var module = Assert.Single(full.Analyses!.Modules);
        var analysis = full.Analyses.For(module);
        var call = Assert.IsType<CallExpr>(module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Subject")
            .VerifyBlocks.Single().Assertions[0].Expected.RejectsValue);
        Assert.Equal("Other", Assert.IsType<Symbol.Variant>(analysis.Typed.SymbolOf(call.Target)).Owner.Type.Name);
        Assert.Equal("Other", analysis.Typed.TypeOf(call)!.Type.Name);
    }
}
