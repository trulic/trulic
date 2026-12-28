using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.Tests.Analysis;

public class BusinessDecisionTests
{
    [Fact]
    public void OnlyADecisionMarkerRequiresProjectAnalysisAfterABodyEdit()
    {
        static ParsedModule Fee(string body) => TrulicParser.Parse($$"""
            module Orders
            // See [#Policy] in the issue tracker.
            pure Fee(n: Integer): Integer {
                return {{body}}
                verify "see [#Policy]" { (0) == 0 }
            }
            """);

        var baseline = IncrementalAnalysis.Of([Fee("n")], null, null, null);
        var edited = Fee("n * 2");
        var result = baseline.Analyze(0, edited, out var reason);
        Assert.True(result is not null, reason);
        Assert.Empty(result.Diagnostics);

        var marked = Fee("n * 2 [\n        #Policy\n    ]");
        Assert.Null(baseline.Analyze(0, marked, out _));
        Assert.Equal(DiagnosticCodes.InvalidDecisionReference, Assert.Single(SemanticAnalyzer.Analyze([marked]).Diagnostics).Code);
    }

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
    public void WithoutAProjectRootTheCompilerCannotValidateFiles()
    {
        var module = TrulicParser.Parse("""
            module Orders [#1]
            [#1]: "Fee?" { reference "../other.txt" reference "missing.txt" }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Equal(2, analysis.Diagnostics.Count(d => d.Code == DiagnosticCodes.InvalidDecisionReference));
    }

    [Fact]
    public void RestrictedDiagnosticsLocateTheDefinitionOnlyForTheAuthor()
    {
        var module = TrulicParser.Parse("""
            module Policy [#Terms]
            @Secret
            [#Terms]: "Confidential" {
                reference [#Missing]
                reference "missing.txt"
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var errors = result.ModuleDiagnostics.Where(d => d.Diagnostic.Code == DiagnosticCodes.InvalidDecisionReference).ToArray();
        Assert.Equal([("Policy", 4), ("Policy", 5)], errors.Select(e => (e.ModuleName, e.Diagnostic.Location.Line)));
        var redaction = new DocDiagnosticRedaction([module]);
        Assert.All(errors, e => Assert.Equal(
            new DocBuildDiagnostic(DiagnosticCodes.InvalidDecisionReference, DocDiagnosticSeverity.Error,
                "Restricted decision", null, null, null, null, null),
            redaction.ToDocDiagnostic(e.Diagnostic, e.ModuleName, "Policy.trulic")));
    }

    [Fact]
    public void DuplicatesRetainProtectionFromEveryDefinitionAndTarget()
    {
        var module = TrulicParser.Parse("""
            module Policy
            tag Secret redacts
            shape Quote {
                Rate: Integer [#Rate, #Rate, #Terms, #1]
                @Secret Pin: Integer [#Rate, #1]
            }
            [#Rate]: "Confidential"
            [#1]: "Local"
            [#Terms]: "Terms"
            @Secret
            [#Terms]: "Private"
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var errors = result.Diagnostics.Where(d => d.Code == DiagnosticCodes.InvalidDecision);
        Assert.Equal([(4, true), (5, true), (11, true)],
            errors.OrderBy(d => d.Location.Line).Select(d => (d.Location.Line, d.RestrictedDecision)));
        Assert.Equal([true, true, true], result.Decisions.Entries.Select(e => e.Restricted));
        Assert.Equal([7], result.Diagnostics.Where(d => d.Code == DiagnosticCodes.RestrictedDecision)
            .Select(d => d.Location.Line));
    }

    [Fact]
    public void ProtectionFollowsTheMarkedField()
    {
        var module = TrulicParser.Parse("""
            module Prices
            tag Secret redacts
            shape Quote {
                @Secret Pin: Integer [#Terms]
                Rate: Integer [#Terms, #"Public rate?"]
            }
            [#Terms]: "Confidential"
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Equal([true, false], analysis.Decisions.Entries.Select(e => e.Restricted));
        Assert.Single(analysis.Diagnostics, d => d.Code == DiagnosticCodes.RestrictedDecision);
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
