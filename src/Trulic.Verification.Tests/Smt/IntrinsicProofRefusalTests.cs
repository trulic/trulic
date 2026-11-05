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
              verify "startsWith refusal" forall (value) { (value) == true }
            { return value.startsWith("t"); }

            pure Ends(value: String): Boolean
              verify "ends" { ("trulic") == false }
              verify "endsWith refusal" forall (value) { (value) == true }
            { return value.endsWith("t"); }

            pure Window(value: String): String
              verify "window" { ("trulic") == "t" }
              verify "slice refusal" forall (value) { (value) == value }
            { return value.slice(0, 1); }

            pure Trimmed(value: String): String
              verify "trimmed" { (" t ") == "t" }
              verify "trim refusal" forall (value) { (value) == value }
            { return value.Trim; }

            pure Replaced(value: String): String
              verify "replaced" { ("trulic") == "Trulic" }
              verify "replace refusal" forall (value) { (value) == value }
            { return value.replace("t", "T"); }

            pure Glued(values: List<String>): String
              verify "glued" { (["a", "b"]) == "a,b" }
              verify "join refusal" forall (values) { (values) == "" }
            { return values.join(","); }

            pure Same(value: String): Boolean
              verify "same" { ("TRULIC") == true }
              verify "equalsIgnoringCase refusal" forall (value) { (value) == true }
            { return value.equalsIgnoringCase("trulic"); }

            pure Final(values: List<Integer>): Option<Integer>
              verify "final" { ([1, 2]) == Some(2) }
              verify "last refusal" forall (values) { (values) == None }
            { return values.Last; }

            pure Unique(values: List<Integer>): List<Integer>
              verify "unique" { ([1, 1]) == [1] }
              verify "distinct refusal" forall (values) { (values) == values }
            { return values.Distinct; }

            pure Joined(values: List<List<Integer>>): List<Integer>
              verify "joined" { ([[1], [2]]) == [1, 2] }
              verify "flatten refusal" forall (values) { (values) == [] }
            { return values.Flatten; }

            pure Without(values: Map<String, Integer>): Map<String, Integer>
              verify "removed" {
                (Map<String, Integer> { "x": 1 }) == Map<String, Integer> { }
              }
              verify "remove refusal" forall (values) { (values) == values }
            { return values.remove("x"); }
            """;
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(errors);

        var expected = new[]
        {
            (Function: "Starts", Member: "startsWith", Reason: "`startsWith` inspects `String` code points, but `String` encodes as an uninterpreted sort with no sequence structure (ADR-0028)"),
            (Function: "Ends", Member: "endsWith", Reason: "`endsWith` inspects `String` code points, but `String` encodes as an uninterpreted sort with no sequence structure (ADR-0028)"),
            (Function: "Window", Member: "slice", Reason: "`slice` selects `String` code points, but `String` encodes as an uninterpreted sort with no sequence structure (ADR-0028)"),
            (Function: "Trimmed", Member: "Trim", Reason: "`Trim` removes `String` code points, but `String` encodes as an uninterpreted sort with no sequence structure (ADR-0028)"),
            (Function: "Replaced", Member: "replace", Reason: "`replace` rewrites `String` code points, but `String` encodes as an uninterpreted sort with no sequence structure (ADR-0028)"),
            (Function: "Glued", Member: "join", Reason: "`join` concatenates `String` code points, but `String` encodes as an uninterpreted sort with no sequence structure (ADR-0028)"),
            (Function: "Same", Member: "equalsIgnoringCase", Reason: "`String` is an uninterpreted sort and no case-mapping axioms exist, so the encoder could only relate two mappings when their inputs are already equal — which refuses the very merge the member exists for (ADR-0028)"),
            (Function: "Final", Member: "Last", Reason: "`Last` returns an `Option` from a `List`, and the encoder has no term that relates that option to the final sequence element (ADR-0028)"),
            (Function: "Unique", Member: "Distinct", Reason: "`Distinct` applies Trulic declared equality while it traverses a `List`, which the sequence encoding cannot express (ADR-0028)"),
            (Function: "Joined", Member: "Flatten", Reason: "`Flatten` concatenates a nested `List`, but the encoder does not retain nested sequence structure (ADR-0028)"),
            (Function: "Without", Member: "remove", Reason: "`remove` changes a `Map`, but a `Map` encodes as an uninterpreted sort with no key or value structure (ADR-0028)"),
        };
        Assert.Equal(11, expected.Length);
        foreach (var row in expected)
        {
            var function = module.Declarations.OfType<FunctionDecl>()
                .Single(candidate => candidate.Name == row.Function);
            var proof = Assert.Single(function.ForallBlocks);
            var result = ProofDischargeEngine.Discharge(proof, function, module);

            Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
            Assert.Equal($"`{row.Member}` is refused: {row.Reason}", result.Detail);
        }
    }
}
