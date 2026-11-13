using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocOutcomeOwnerPopulationTests
{
    [Theory]
    [InlineData("pure", false)]
    [InlineData("pure", true)]
    [InlineData("contextual", false)]
    [InlineData("contextual", true)]
    [InlineData("extern", false)]
    [InlineData("extern", true)]
    public void BodyOrDeclaredChecks_DefinesTheWholeOwnerPopulation(string kind, bool checks)
    {
        Assert.Equal(new[] { "Contextual", "Extern", "Pure" }, Enum.GetNames<FunctionKind>().OrderBy(name => name, StringComparer.Ordinal));
        var check = checks ? "check n >= 1 rejects Fault.Bad" : "";
        var body = kind == "extern" ? "" : "{ return if (n > 0) { n } else { 0 }; }";
        var header = kind == "extern" ? "extern module Probe.Owners impl \"Host.impl.cs\"" : "module Probe.Owners";
        var alias = kind == "extern" ? "" : "type Pick: Integer check value >= 1 rejects Fault.Bad verify \"alias\" { (1) == 1 }";
        var result = kind == "extern" ? "Result<Integer, Fault>" : "Integer";
        var rejects = kind != "extern" && checks ? "rejects Fault" : "";
        var rejectionRow = checks ? "\n (0) rejects Fault.Bad" : "";
        var module = TrulicParser.Parse($$"""
            {{header}}
            error Fault { Bad }
            {{alias}}
            {{kind}} Pick(n: Integer): {{result}}
              {{rejects}}
              {{check}}
              verify "one" { (1) == 1 {{rejectionRow}} }
              {{body}}
            """);
        var config = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Complexity = new Trulic.Compiler.Config.ComplexityConfig(1),
        };
        var analysis = SemanticAnalyzer.Analyze([module], config);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(kind == "extern" ? 0 : 2, analysis.Diagnostics.Count(d => d.Code == DiagnosticCodes.ComplexityCeilingExceeded));
        var expected = new List<DocOutcomeOwner>();
        if (kind != "extern") expected.Add(new("check:Probe.Owners.Pick", "Probe.Owners.Pick", "check", 2, module.Declarations.OfType<TypeAliasDecl>().Single().Location));
        if (kind != "extern" || checks)
            expected.Add(new("Probe.Owners.Pick", "Probe.Owners.Pick", "function", kind == "extern" ? 1 : 2 + (checks ? 1 : 0), module.Declarations.OfType<FunctionDecl>().Single().Location));
        Assert.Equal(expected, DocOutcomeOwners.Of(module, ModuleAnalysis.Build(module)));
        using var json = System.Text.Json.JsonDocument.Parse(DocRender.Json([module], analysis));
        var projected = json.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners").EnumerateArray().ToArray();
        // The doc model keeps the analysis owner's declaration; a function or a check has no label (#1382).
        Assert.Equal(expected.Select(o => (o.Target, o.Kind, o.Declaration, false, o.Cc)), projected.Select(o =>
            (o.GetProperty("target").GetString()!, o.GetProperty("kind").GetString()!, o.GetProperty("declaration").GetString()!,
                o.TryGetProperty("name", out _), o.GetProperty("cc").GetInt32())));
    }
}
