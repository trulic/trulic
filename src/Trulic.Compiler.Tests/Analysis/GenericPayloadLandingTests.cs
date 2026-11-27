using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class GenericPayloadLandingTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void IssueForms_AndIndependentShapeControls(bool checkedAlias, bool holder)
    {
        var target = checkedAlias ? "Prices" : "Map<String, Integer>";
        var source = $$"""
            module Test.IssuePayload
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type Count: Integer
            type Prices: Map<String, BA>
              check value.Length > 1 rejects E.Bad
            union Box<T> { Full(V: T) }
            shape Holder<T> { V: T }
            pure F(m: {{(checkedAlias ? "Map<String, B>" : "Map<String, Count>")}}): {{(holder ? "Holder" : "Box")}}<{{target}}>
              verify "v" { (Map {}) == {{(holder ? $"Holder<{target}> {{ V: Map {{}} }}" : "Box.Full(Map {})")}} }
            { return {{(holder ? $"Holder<{target}> {{ V: m }}" : checkedAlias ? "Box<Prices>.Full(m)" : "Box.Full(m)")}}; }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(d =>
            $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}")));
    }

    [Theory]
    [InlineData("Map<String, Count>", "Map<String, Other>", "TRULIC2147")]
    [InlineData("Map<Integer, Integer>", "Map<String, Integer>", "TRULIC2146")]
    [InlineData("Map<String, String>", "Map<String, Integer>", "TRULIC2146")]
    [InlineData("List<Integer>", "List<Decimal>", "TRULIC2146")]
    [InlineData("Map<String, Integer>", "Map<String, Decimal>", "TRULIC2146")]
    [InlineData("Set<Integer>", "Set<Decimal>", "TRULIC2146")]
    [InlineData("Inner<Count>", "Inner<Integer>", "TRULIC2146")]
    [InlineData("Different", "Inner<Integer>", "TRULIC2147")]
    public void ExistingRefusalsRemain(string source, string target, string code)
    {
        foreach (var braces in new[] { false, true })
        {
            var construction = braces ? "Box.Full { V: m }" : "Box.Full(m)";
            var input = source.StartsWith("Map", System.StringComparison.Ordinal) ? "Map {}"
                : source.StartsWith("List", System.StringComparison.Ordinal) ? "[]"
                : source.StartsWith("Set", System.StringComparison.Ordinal) ? "Set {}"
                : source == "Different" ? "Different { V: 1 }" : "Inner<Count> { V: 1 }";
            var text = $$"""
                module Test.PayloadRefusal
                type Count: Integer
                type Other: Integer
                shape Inner<T> { V: T }
                shape Different { V: Integer }
                union Box<T> { Full(V: T) }
                pure F(m: {{source}}): Integer
                  verify "v" { ({{input}}) == 0 }
                { let b: Box<{{target}}> = {{construction}}; return 0; }
                """;
            var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(text)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.Equal(source.StartsWith("Set", System.StringComparison.Ordinal) ? new[] { "TRULIC2001", "TRULIC2001", "TRULIC2001" } : new[] { code }, errors.Select(d => d.Code));
            Assert.All(errors, error => Assert.Contains(source.StartsWith("Set", System.StringComparison.Ordinal) ? "Set" : target, error.Message, System.StringComparison.Ordinal));
            Assert.True(errors[0].Location.Line > 0 && errors[0].Location.Column > 0);
        }
    }

    [Theory]
    [InlineData("Box.Full(n, m)")]
    [InlineData("Box.Full { Seed: n, V: m }")]
    public void InferredInstance_RecordsLaterStoredPayloadSlot(string construction)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Recheck
            error E { Bad }
            type Count: Integer
              check value > 0 rejects E.Bad
            union Box<T> { Full(Seed: T, V: Map<String, T>) }
            pure F(n: Count, m: Map<String, Integer>): Integer
            { let b = {{construction}}; return 0; }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var constructed = ((LetStatement)function.Body!.Statements[0]).Value;
        var value = constructed is CallExpr call ? call.Arguments[1] : ((ConstructExpr)constructed).Assignments[1].Value;
        Assert.Equal("Map<String, Integer>", analysis.Typed.TypeOf(value)!.Type.Format());
        var slot = analysis.Typed.SlotAt(value) ?? analysis.Typed.MisfitSlotAt(value);
        Assert.NotNull(slot);
        Assert.Equal("Map<String, Count>", slot.Type.Format());
        Assert.Empty(LandingSites.ConversionLandingsAt(value, analysis));
        Assert.Equal(new[] { "Count" }, LandingSites.StoredContainerLandingsAt(value, analysis).Select(l => l.Alias.Name));
    }
}
