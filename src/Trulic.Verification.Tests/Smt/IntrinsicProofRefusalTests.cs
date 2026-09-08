using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class IntrinsicProofRefusalTests
{
    [Fact]
    public void EveryNewIntrinsic_RefusesWithItsNamedReason()
    {
        const string source = """
            module Test.IntrinsicRefusals

            pure Starts(value: String): Boolean
              verify "starts" { ("trulic") == true }
              proof "startsWith refusal" forall (value) { (value) == true }
            { return value.startsWith("t"); }

            pure Ends(value: String): Boolean
              verify "ends" { ("trulic") == false }
              proof "endsWith refusal" forall (value) { (value) == true }
            { return value.endsWith("t"); }

            pure Window(value: String): String
              verify "window" { ("trulic") == "t" }
              proof "slice refusal" forall (value) { (value) == value }
            { return value.slice(0, 1); }

            pure Final(values: List<Integer>): Option<Integer>
              verify "final" { ([1, 2]) == Some(2) }
              proof "last refusal" forall (values) { (values) == None }
            { return values.last; }

            pure Unique(values: List<Integer>): List<Integer>
              verify "unique" { ([1, 1]) == [1] }
              proof "distinct refusal" forall (values) { (values) == values }
            { return values.distinct(); }

            pure Joined(values: List<List<Integer>>): List<Integer>
              verify "joined" { ([[1], [2]]) == [1, 2] }
              proof "flatten refusal" forall (values) { (values) == [] }
            { return values.flatten; }

            pure Without(values: Map<String, Integer>): Map<String, Integer>
              verify "removed" {
                (Map<String, Integer> { "x": 1 }) == Map<String, Integer> { }
              }
              proof "remove refusal" forall (values) { (values) == values }
            { return values.remove("x"); }
            """;
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(errors);

        var expected = new[]
        {
            (Function: "Starts", Member: "startsWith"),
            (Function: "Ends", Member: "endsWith"),
            (Function: "Window", Member: "slice"),
            (Function: "Final", Member: "last"),
            (Function: "Unique", Member: "distinct"),
            (Function: "Joined", Member: "flatten"),
            (Function: "Without", Member: "remove"),
        };
        Assert.Equal(7, expected.Length);
        foreach (var row in expected)
        {
            var function = module.Declarations.OfType<FunctionDecl>()
                .Single(candidate => candidate.Name == row.Function);
            var proof = Assert.Single(function.ProofBlocks);
            var result = ProofDischargeEngine.Discharge(proof, function, module);

            Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
            Assert.Contains($"`{row.Member}`", result.Detail, System.StringComparison.Ordinal);
        }
    }
}
