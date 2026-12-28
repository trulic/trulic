using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class BusinessDecisionTests
{
    [Fact]
    public void MetadataKeepsLogicHashesAndDoesNotRequireAnImport()
    {
        const string plain = """
            module Orders
            pure Fee(n: Integer): Integer {
                return n
                verify "normal" { (1) == 1 }
            }
            """;
        var annotated = TrulicParser.Parse(plain.Replace("return n", "return n [#Policy.Rate]", StringComparison.Ordinal)
            .Replace("== 1", "== 1 [#Policy.Rate]", StringComparison.Ordinal));
        var policy = TrulicParser.Parse("""
            module Policy
            [#Rate]: "Fee?" {
                date "2024-02-29"
                decision "Keep it."
                because "Contract"
                reference [#Rate]
            }
            """);
        var result = SemanticAnalyzer.Analyze([annotated, policy]);
        Assert.Empty(result.Diagnostics);
        var decision = Assert.Single(result.Decisions.Entries);
        Assert.True(decision.Settled);
        Assert.Equal(2, decision.Targets.Count);
        Assert.Equal(LogicHasher.ComputeTargetHashes([TrulicParser.Parse(plain)]).ToArray(),
            LogicHasher.ComputeTargetHashes([annotated, policy]).ToArray());
    }

    [Theory]
    [InlineData("date \"2023-02-29\" decision \"Answer\" because \"Reason\"", "TRULIC2233")]
    [InlineData("decision \"Answer\"", "TRULIC2233")]
    [InlineData("reference [#Missing]", "TRULIC2234")]
    [InlineData("reference \"ftp://example.com\"", "TRULIC2234")]
    [InlineData("reference \"missing.pdf\"", "TRULIC2234")]
    [InlineData("reference \"**/a.pdf\"", "TRULIC2234")]
    [InlineData("reference \".\"", "TRULIC2234")]
    [InlineData("context \"a\" context \"b\"", "TRULIC2233")]
    public void InvalidDecisionFields(string fields, string code)
    {
        var module = TrulicParser.Parse($"module Orders [#1]\n[#1]: \"Fee?\" {{ {fields} }}");
        var result = SemanticAnalyzer.Analyze([module], configDirectory: Path.GetTempPath());
        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal((code, 2), (error.Code, error.Location.Line));
    }

    [Fact]
    public void AFileAndATrackerCanSupportAnOpenQuestion()
    {
        var file = Path.GetTempFileName();
        try
        {
            var module = TrulicParser.Parse($$"""
                module Orders [#1]
                [#1]: "Fee?" {
                    alternative "No" because "Wrong"
                    reference "{{Path.GetFileName(file)}}"
                    reference "https://example.com/policy"
                    reference "ORDER-2"
                }
                """);
            var result = SemanticAnalyzer.Analyze([module], configDirectory: Path.GetDirectoryName(file));
            Assert.Equal([("TRULIC4007", DiagnosticSeverity.Warning), ("TRULIC4026", DiagnosticSeverity.Info)],
                result.Diagnostics.Select(d => (d.Code, d.Severity)));
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("[#1]\n[#1]: \"Q?\"\n[#1]: \"Other?\"", "TRULIC2233")]
    [InlineData("[#1]\nconst N: Integer = 1 [#1]\n[#1]: \"Q?\"", "TRULIC2233")]
    [InlineData("[#1]", "TRULIC2234")]
    [InlineData("\n[#1]: \"Q?\" { reference [#1] }", "TRULIC2233")]
    [InlineData("[#Policy, #Orders.Policy]\n[#Policy]: \"Q?\"", "TRULIC2233")]
    public void MarkerCardinality(string body, string code)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("module Orders " + body)]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(code, error.Code);
    }
}
