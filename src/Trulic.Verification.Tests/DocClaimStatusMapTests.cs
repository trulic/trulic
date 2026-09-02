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

    // =========================================================================
    // #787 — BuildModuleRollup: the same rows folded to one badge per module
    // =========================================================================

    [Fact]
    public void Rollup_FoldsAModulesClaimsToItsWorstOutcome()
    {
        // A module holding one refused proof and one verified proof is not a
        // verified module. The index shows one badge per module, so the fold
        // has to dominate the same way a verify block's does across its
        // assertions — otherwise a refused claim disappears behind a row that
        // reads "verified", which is the rendering #407 exists to prevent.
        var module = TrulicParser.Parse("""
            module T
            pure F(n: Integer): Integer
              proof "refused one" forall (n) { (n) == n }
              proof "verified one" forall (n) { (n) == n }
            { return n; }
            """);
        var blocks = Fn(module).ProofBlocks.ToList();
        var rows = new[]
        {
            new VerificationResult("proof_F_refused_one", "T.trulic",
                blocks[0].Location.Line, blocks[0].Location.Column,
                VerificationState.Refused, TargetFunction: "T.F"),
            new VerificationResult("proof_F_verified_one", "T.trulic",
                blocks[1].Location.Line, blocks[1].Location.Column,
                VerificationState.Verified, TargetFunction: "T.F"),
        };

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, rows);

        Assert.Equal("refused", rollup["T"]);
    }

    [Fact]
    public void Rollup_OmitsAModuleWithNoClaims()
    {
        // Absent, not "verified": a module nobody made a claim about is a
        // different statement from a module whose claims all held, and the
        // index renders the two differently.
        var module = TrulicParser.Parse("""
            module T
            pure F(n: Integer): Integer { return n; }
            """);

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, []);

        Assert.Empty(rollup);
    }

    [Fact]
    public void Rollup_ExcludesModuleVcRows_LikeTheClaimMap()
    {
        // Both maps derive from one walk, so the module-VC exclusion must
        // hold on this side too — a failed module VC is not a claim outcome
        // and must not darken the module's badge.
        var module = TrulicParser.Parse("""
            module T
            pure F(n: Integer): Integer
              proof "identity" forall (n) { (n) == n }
            { return n; }
            """);
        var proof = Fn(module).ProofBlocks.Single();
        var rows = new[]
        {
            new VerificationResult("proof_F_identity", "T.trulic",
                proof.Location.Line, proof.Location.Column,
                VerificationState.Verified, TargetFunction: "T.F"),
            new VerificationResult("vc.reject.F.X", "T.trulic",
                proof.Location.Line, proof.Location.Column,
                VerificationState.Failed, TargetFunction: "T.F",
                Claim: ModuleVcClaim.RejectionCompleteness),
        };

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, rows);

        Assert.Equal("verified", rollup["T"]);
    }
}
