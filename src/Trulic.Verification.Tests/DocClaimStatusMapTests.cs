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

    [Theory]
    [InlineData(VerificationState.Refused, VerificationState.Verified)]
    [InlineData(VerificationState.Verified, VerificationState.Refused)]
    public void Rollup_FoldsAModulesClaimsToItsWorstOutcome(
        VerificationState firstDeclared, VerificationState secondDeclared)
    {
        // A module holding one refused proof and one verified proof is not a
        // verified module. The index shows one badge per module, so the fold
        // has to dominate the same way a verify block's does across its
        // assertions — otherwise a refused claim disappears behind a row that
        // reads "verified", which is the rendering #407 exists to prevent.
        //
        // Both declaration orders, because with the worst claim declared first
        // a fold that keeps whatever it saw first agrees with a fold that
        // keeps the worst, and the surface never goes red.
        var module = TrulicParser.Parse("""
            module T
            pure F(n: Integer): Integer
              proof "one" forall (n) { (n) == n }
              proof "two" forall (n) { (n) == n }
            { return n; }
            """);
        var blocks = Fn(module).ProofBlocks.ToList();
        var rows = new[]
        {
            new VerificationResult("proof_F_one", "T.trulic",
                blocks[0].Location.Line, blocks[0].Location.Column,
                firstDeclared, TargetFunction: "T.F"),
            new VerificationResult("proof_F_two", "T.trulic",
                blocks[1].Location.Line, blocks[1].Location.Column,
                secondDeclared, TargetFunction: "T.F"),
        };

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, rows);

        Assert.Equal("refused", rollup["T"]);
    }

    [Theory]
    [InlineData(VerificationState.Failed, VerificationState.Verified)]
    [InlineData(VerificationState.Verified, VerificationState.Failed)]
    public void Rollup_FoldsAcrossFunctions_NotOnlyWithinOne(
        VerificationState firstDeclared, VerificationState secondDeclared)
    {
        // The fold spans the whole module. Keyed per function it would keep
        // one function's badge and drop the other's, which no within-function
        // fixture can tell apart from folding correctly.
        var module = TrulicParser.Parse("""
            module T
            pure F(n: Integer): Integer
              proof "f" forall (n) { (n) == n }
            { return n; }
            pure G(n: Integer): Integer
              proof "g" forall (n) { (n) == n }
            { return n; }
            """);
        var fns = module.Declarations.OfType<FunctionDecl>().ToList();
        var f = fns.Single(x => x.Name == "F").ProofBlocks.Single();
        var g = fns.Single(x => x.Name == "G").ProofBlocks.Single();
        var rows = new[]
        {
            new VerificationResult("proof_F_f", "T.trulic", f.Location.Line, f.Location.Column,
                firstDeclared, TargetFunction: "T.F"),
            new VerificationResult("proof_G_g", "T.trulic", g.Location.Line, g.Location.Column,
                secondDeclared, TargetFunction: "T.G"),
        };

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, rows);

        Assert.Equal("failed", rollup["T"]);
    }

    [Theory]
    [InlineData("shape")]
    [InlineData("entity")]
    public void Rollup_IncludesTransitionClaims_WhoseOwnerIsTheDeclaration(string declKind)
    {
        // IncrementalDriver emits a transition verify row under the declaring
        // shape / entity (TargetFunction = Module.Doc), never under a
        // function. A walk that reads functions alone drops the row, and the
        // module then reports the badge of whatever else it holds — here, a
        // verified proof standing in for a failed transition.
        var module = TrulicParser.Parse($$"""
            module T

            union DocStatus {
              Draft
              Done
            }

            {{declKind}} Doc {
              State: DocStatus

              transitions on State {
                Finish() {
                  Draft => Done
                }

                verify "lifecycle" {
                  Finish(Doc.Start) is { State: DocStatus.Done }
                }
              }

              example Start {
                State: DocStatus.Draft
              }
            }

            pure Id(n: Integer): Integer
              proof "identity" forall (n) { (n) == n }
            { return n; }
            """);
        var transition = TransitionVerify(module);
        var proof = module.Declarations.OfType<FunctionDecl>().Single().ProofBlocks.Single();
        var rows = new[]
        {
            new VerificationResult("verify_Doc_lifecycle", "T.trulic",
                transition.Assertions[0].Location.Line, transition.Assertions[0].Location.Column,
                VerificationState.Failed, TargetFunction: "T.Doc"),
            new VerificationResult("proof_Id_identity", "T.trulic",
                proof.Location.Line, proof.Location.Column,
                VerificationState.Verified, TargetFunction: "T.Id"),
        };

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, rows);

        Assert.Equal("failed", rollup["T"]);
    }

    [Fact]
    public void Rollup_IncludesProjectionClaims_WhoseOwnerIsTheProjection()
    {
        // The third owner the driver emits rows for, same shape as the
        // transition case: TargetFunction is the projection, not a function.
        var module = TrulicParser.Parse("""
            module T

            union Ev {
              Added(Amount: Integer)
            }

            projection Counter handles Ev {
              init {
                Total: 0,
              }

              when Added(evt) {
                return state with { Total: state.Total + evt.Amount };
              }

              verify "counts" {
                [
                  Ev.Added { Amount: 1 },
                ] is { Total: 1 }
              }
            }
            """);
        var block = module.Declarations.OfType<ProjectionDecl>().Single().VerifyBlocks.Single();
        var row = new VerificationResult("verify_Counter_counts", "T.trulic",
            block.Assertions[0].Location.Line, block.Assertions[0].Location.Column,
            VerificationState.Failed, TargetFunction: "T.Counter");

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, new[] { row });

        Assert.Equal("failed", rollup["T"]);
    }

    private static VerifyBlock TransitionVerify(ModuleDecl module) =>
        module.Declarations
            .Select(d => d switch
            {
                ShapeDecl s => s.Transitions,
                EntityDecl e => e.Transitions,
                _ => null,
            })
            .Single(t => t is not null)!
            .VerifyBlocks.Single();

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
