using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Unit coverage for <see cref="DocClaimStatusMap"/> (#407): the claim→status
/// map the doc emitters consume. Verifies block-location keying for proofs,
/// per-assertion folding for verify blocks, and exclusion of module-VC rows.
/// </summary>
public class DocClaimStatusMapTests
{
    private static FunctionDecl Fn(ModuleDecl m) =>
        m.Declarations.OfType<FunctionDecl>().Single();

    [Fact]
    public void Proof_KeysAtBlockLocation_WithItsStatus()
    {
        var module = TrulicParser.Parse("""
            module T
            pure F(n: Integer): Integer
              proof "identity" forall (n) { (n) == n }
            { return n; }
            """);
        var proof = Fn(module).ProofBlocks.Single();
        var row = new VerificationResult(
            "proof_F_identity", "T.trulic", proof.Location.Line, proof.Location.Column,
            VerificationState.Refused, TargetFunction: "T.F");

        var map = DocClaimStatusMap.Build(new[] { module }, new[] { row });

        var key = DocVerificationStatus.KeyFor("T.F", DocVerificationStatus.Proof,
            proof.Location.Line, proof.Location.Column);
        Assert.Equal("refused", map[key]);
    }

    [Fact]
    public void ModuleVcRow_IsExcluded()
    {
        var module = TrulicParser.Parse("""
            module T
            pure F(n: Integer): Integer
              proof "identity" forall (n) { (n) == n }
            { return n; }
            """);
        var proof = Fn(module).ProofBlocks.Single();
        // A module-VC row sits at the same coordinates but is not a claim row.
        var row = new VerificationResult(
            "vc.reject.F.X", "T.trulic", proof.Location.Line, proof.Location.Column,
            VerificationState.Failed, TargetFunction: "T.F",
            Claim: ModuleVcClaim.RejectionCompleteness);

        var map = DocClaimStatusMap.Build(new[] { module }, new[] { row });

        Assert.Empty(map);
    }

    [Fact]
    public void Verify_FoldsPerAssertionRows_ToWorstOutcome()
    {
        var module = TrulicParser.Parse("""
            module T
            pure F(n: Integer): Integer
              verify "cases" {
                (1) == 1
                (2) == 2
              }
            { return n; }
            """);
        var block = Fn(module).VerifyBlocks.Single();
        var a0 = block.Assertions[0].Location;
        var a1 = block.Assertions[1].Location;

        // One assertion verified, the other failed → the block badge is failed.
        var rows = new[]
        {
            new VerificationResult("F/cases", "T.trulic", a0.Line, a0.Column,
                VerificationState.Verified, TargetFunction: "T.F"),
            new VerificationResult("F/cases", "T.trulic", a1.Line, a1.Column,
                VerificationState.Failed, TargetFunction: "T.F"),
        };

        var map = DocClaimStatusMap.Build(new[] { module }, rows);

        var key = DocVerificationStatus.KeyFor("T.F", DocVerificationStatus.Verify,
            block.Location.Line, block.Location.Column);
        Assert.Equal("failed", map[key]);
    }
}
