using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// #500 — name-heuristic projections encoded as uninterpreted functions must
/// carry their domain axioms. <c>Content.Length</c> with no field-type
/// resolution is a free integer; without <c>Length &gt;= 0</c> the solver
/// satisfies <c>== -1</c> and the check-satisfiability VC reports an
/// uninhabited type as inhabited (<c>Verified</c>) — precisely what the VC
/// exists to catch. Sizes (<c>count</c>, <c>size</c>) get the same axiom.
/// </summary>
public class ProjectionDomainAxiomTests
{
    public static IEnumerable<object[]> HostLengthCells =>
        from receiver in new[] { "builtin", "declared-shadow", "declared-other" }
        from alias in new[] { false, true }
        select new object[] { receiver, alias };

    [Theory]
    [MemberData(nameof(HostLengthCells))]
    public void CheckSatisfiability_LengthBeyondTheHostIntegerWidth_IsTyped(string receiver, bool alias)
    {
        var declaration = receiver switch
        {
            "builtin" => "",
            "declared-shadow" => "shape String { Length: Integer }",
            _ => "shape Packet { Length: Integer }",
        };
        var type = receiver == "declared-other" ? "Packet" : "String";
        var source = alias ? "Source" : type;
        var module = TrulicParser.Parse($$"""
            module HostLengthEvidence
            {{declaration}}
            {{(alias ? "type Source: " + type : "")}}
            type Restricted: {{source}} check value.Length == 2147483648 rejects OutOfRange("too long")
            """);
        var diagnostics = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics;
        if (receiver == "declared-shadow")
        {
            var error = Assert.Single(diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
            Assert.Equal("TRULIC2003", error.Code);
            return;
        }
        Assert.DoesNotContain(diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Assert.Single(ModuleVcGenerator.Run([module], ["length.trulic"]).Results,
            row => row.EntryName == "vc.check.Restricted");
        Assert.Equal(receiver == "builtin" ? VerificationState.Failed : VerificationState.Verified, result.State);
    }

    private static ModuleVcGenerator.Output Run(string source)
    {
        var module = TrulicParser.Parse(source);
        return ModuleVcGenerator.Run(new[] { module }, new[] { "test.trulic" });
    }

    // ----------------------------------------------------------------------
    // The exact #500 failure scenario: a negative-length check.
    // ----------------------------------------------------------------------

    [Fact]
    public void CheckSatisfiability_NegativeLengthCheck_FailsAsUninhabited()
    {
        // No String has length -1, so the shape is uninhabited.
        var output = Run(@"
module Test.Header

shape Header {
  Content: String

  check Content.Length == 0 - 1 rejects BadHeader(""impossible"")
}
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Failed, checkVc.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, checkVc.Reason);
    }

    [Fact]
    public void CheckSatisfiability_RelationalLengthChain_FailsAsUninhabited()
    {
        // The realistic trigger from the issue: Head.Length == 0 forces
        // Body.Length == -1 through the relational chain.
        var output = Run(@"
module Test.Chain

shape Message {
  Head: String
  Body: String

  check Head.Length == 0 rejects BadMessage(""head"")
  check Body.Length == Head.Length - 1 rejects BadMessage(""body"")
}
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Failed, checkVc.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, checkVc.Reason);
    }

    [Fact]
    public void CheckSatisfiability_NegativeLengthOnRefinedAlias_FailsAsUninhabited()
    {
        // Same axiom through the type-alias path (`value.Length`).
        var output = Run(@"
module Test.Alias

type BadSku: String check value.Length < 0 rejects InvalidSku(""negative"")
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Failed, checkVc.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, checkVc.Reason);
    }

    [Fact]
    public void CheckSatisfiability_ZeroLengthCheck_StaysVerified()
    {
        // Control: length == 0 is satisfied by the empty string; the axiom
        // must not over-constrain the satisfiable direction.
        var output = Run(@"
module Test.Empty

shape Blank {
  Content: String

  check Content.Length == 0 rejects NotBlank(""content"")
}
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    [Fact]
    public void CheckSatisfiability_NegativeCountCheck_FailsAsUninhabited()
    {
        // Collection sizes carry the same non-negativity axiom.
        var output = Run(@"
module Test.Counts

shape Batch {
  Items: List<Integer>

  check Items.count < 0 rejects BadBatch(""count"")
}
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Failed, checkVc.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, checkVc.Reason);
    }

    // ----------------------------------------------------------------------
    // A declared field named like a size keeps its declared-type semantics:
    // the axiom applies only on the heuristic-fallback path.
    // ----------------------------------------------------------------------

    [Fact]
    public void CheckSatisfiability_DeclaredCountField_MayBeNegative()
    {
        // `Count` here is a user-declared Integer field on a known shape — the
        // member-type resolver resolves it, so no axiom applies and a negative
        // Count is a legitimate witness.
        var output = Run(@"
module Test.Declared

shape Ledger {
  Count: Integer
}

shape Wrapper {
  Inner: Ledger

  check Inner.Count < 0 rejects BadWrapper(""count"")
}
");
        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction.EndsWith("Wrapper"));
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    // ----------------------------------------------------------------------
    // Proof tier shares the axiom through the same encoder substrate.
    // ----------------------------------------------------------------------

    [Fact]
    public void Proof_LengthProjection_NonNegativityAssumed()
    {
        // `s.Length >= 0` holds for every String by the domain axiom; without
        // it the free integer admits a negative witness and the proof fails.
        var module = TrulicParser.Parse(@"
module T

pure LenFloor(s: String): Integer
  verify ""length is never negative"" forall (s) {
    (s) >= 0
  }
{
  return s.Length;
}
");
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        var r = ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }
}
