using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Unit coverage for <see cref="DocClaimStatusMap"/> (#407, #1392): the typed
/// claim→result map the doc model reads. Verifies block-location keying for proofs,
/// per-assertion folding for verify blocks, and exclusion of module-VC rows.
/// </summary>
public class DocClaimStatusMapTests
{
    private static FunctionDecl Fn(ModuleDecl m) =>
        m.Declarations.OfType<FunctionDecl>().Single();

    /// <summary>
    /// A verified row for the happy-path <c>verify</c> block a legal function
    /// must carry. Analysis refuses a function that declares only a proof, so
    /// every fixture here has one; leaving it unanswered would make each test
    /// measure the mixed answered/unanswered case instead of the fold it
    /// names.
    /// </summary>
    private static VerificationResult HappyRow(FunctionDecl fn, string module)
    {
        var assertion = fn.VerifyBlocks.Single().Assertions[0];
        return new VerificationResult(
            fn.Name + "_happy", "T.trulic",
            assertion.Location.Line, assertion.Location.Column,
            VerificationState.Verified, TargetFunction: module + "." + fn.Name);
    }

    /// <summary>
    /// Parse a fixture and assert semantic analysis accepts it. Production
    /// aborts before any verify phase runs when analysis reports an error
    /// (<c>VerifyRunner</c>), so a parse-only fixture can be a program the
    /// pipeline would never reach — and a rollup measured on one certifies
    /// behaviour on an unreachable module.
    /// </summary>
    private static ModuleDecl ParseAnalyzed(string source)
    {
        var analysis = SemanticAnalyzer.Analyze(new[] { TrulicParser.Parse(source) });
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Analysis rejected a fixture that must stay legal:\n"
            + string.Join(Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        // The analysed module, not the parsed one: CompileDocsCommand feeds
        // `result.Modules` to this map, so folder mode's name rewrite
        // (ADR-0014) reaches production and would not reach a fixture that
        // kept the parser's output.
        return analysis.Modules[0];
    }

    [Fact]
    public void Proof_KeysAtBlockLocation_WithItsStatus()
    {
        var module = ParseAnalyzed("""
            module T
            pure F(n: Integer): Integer
              verify "happy" { (1) == 1 }
              verify "identity" forall (n) { (n) == n }
            { return n; }
            """);
        var proof = Fn(module).ForallBlocks.Single();
        var row = new VerificationResult(
            "forall_F_identity", "T.trulic", proof.Location.Line, proof.Location.Column,
            VerificationState.Refused, TargetFunction: "T.F");

        var map = DocClaimStatusMap.Build(new[] { module }, new[] { row });

        var key = DocVerificationStatus.KeyFor("T.F", DocVerificationStatus.Forall,
            proof.Location.Line, proof.Location.Column);
        Assert.Equal(new ClaimResult.Refused(), map.Results[key]);
    }

    /// <summary>
    /// A forall claim's badge reads its state AND whether the sampler answered
    /// it (#922): a Verified row with a case count is <c>sampled(N)</c>, one
    /// without is <c>proven</c>, and a case count changes no other badge.
    /// </summary>
    [Theory]
    [InlineData(VerificationState.Verified, null, "proven")]
    [InlineData(VerificationState.Verified, 37, "sampled 37")]
    [InlineData(VerificationState.Verified, 0, "sampled 0")]
    [InlineData(VerificationState.Failed, 12, "failed")]
    [InlineData(VerificationState.Refused, 200, "refused")]
    [InlineData(VerificationState.Unverified, 5, "unverified")]
    public void Forall_Badge_NamesTheSampleCount_OnlyWhenTheSamplerHeld(
        VerificationState state, int? sampledCases, string expected)
    {
        var module = ParseAnalyzed("""
            module T
            pure F(n: Integer): Integer
              verify "happy" { (1) == 1 }
              verify "identity" forall (n) { (n) == n }
            { return n; }
            """);
        var claim = Fn(module).ForallBlocks.Single();
        var row = new VerificationResult(
            "forall_F_identity", "T.trulic", claim.Location.Line, claim.Location.Column,
            state, TargetFunction: "T.F", SampledCases: sampledCases);

        var map = DocClaimStatusMap.Build(new[] { module }, new[] { row });

        var key = DocVerificationStatus.KeyFor("T.F", DocVerificationStatus.Forall,
            claim.Location.Line, claim.Location.Column);
        ClaimResult want = expected switch
        {
            "proven" => new ClaimResult.Proven(null),
            "sampled 37" => new ClaimResult.Sampled(37),
            "sampled 0" => new ClaimResult.Sampled(0),
            "failed" => new ClaimResult.Failed(),
            "refused" => new ClaimResult.Refused(),
            "unverified" => new ClaimResult.Unverified(),
            _ => throw new ArgumentOutOfRangeException(nameof(expected)),
        };
        Assert.Equal(want, map.Results[key]);
        Assert.Single(map.Results);
    }

    [Fact]
    public void SkippedForallClaim_KeysAtBlockLocation_AsSkipped()
    {
        // Q48: a forall claim skipped because its function's rows failed has no
        // result row; the skip list alone gives it a badge.
        var module = ParseAnalyzed("""
            module T
            pure F(n: Integer): Integer
              verify "happy" { (1) == 1 }
              verify "identity" forall (n) { (n) == n }
            { return n; }
            """);
        var claim = Fn(module).ForallBlocks.Single();
        var skipped = new SkippedClaim(
            "forall_F_identity", "T.F", Trulic.Runtime.Internal.Verification.ClaimKind.Forall,
            "T.trulic", claim.Location.Line, claim.Location.Column);

        var map = DocClaimStatusMap.Build(new[] { module }, Array.Empty<VerificationResult>(), new[] { skipped });

        var key = DocVerificationStatus.KeyFor("T.F", DocVerificationStatus.Forall,
            claim.Location.Line, claim.Location.Column);
        Assert.Equal(new ClaimResult.Skipped(), map.Results[key]);
        Assert.Single(map.Results);
    }

    [Fact]
    public void ModuleVcRow_IsExcluded()
    {
        var module = ParseAnalyzed("""
            module T
            pure F(n: Integer): Integer
              verify "happy" { (1) == 1 }
              verify "identity" forall (n) { (n) == n }
            { return n; }
            """);
        var proof = Fn(module).ForallBlocks.Single();
        // A module-VC row sits at the same coordinates but is not a claim row.
        var row = new VerificationResult(
            "vc.reject.F.X", "T.trulic", proof.Location.Line, proof.Location.Column,
            VerificationState.Failed, TargetFunction: "T.F",
            Claim: ModuleVcClaim.RejectionCompleteness);

        var map = DocClaimStatusMap.Build(new[] { module }, new[] { row });

        Assert.Empty(map.Results);
        Assert.Empty(map.UncertifiedArrows);
    }

    [Fact]
    public void Verify_FoldsPerAssertionRows_ToWorstOutcome()
    {
        var module = ParseAnalyzed("""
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
        Assert.Equal(new ClaimResult.Failed(), map.Results[key]);
    }

    [Fact]
    public void Verify_IncludesAliasOwnedBlocks()
    {
        var module = ParseAnalyzed("""
            module T
            error Bad { Invalid }
            type Pick: Integer
              check value > 0 rejects Bad.Invalid
              verify "boundary" { (1) == 1 }
            """);
        var alias = module.Declarations.OfType<TypeAliasDecl>().Single();
        var block = alias.VerifyBlocks.Single();
        var assertion = block.Assertions.Single();
        var rows = new[]
        {
            new VerificationResult("type_Pick_boundary", "T.trulic",
                assertion.Location.Line, assertion.Location.Column,
                VerificationState.Verified, TargetFunction: "check:T.Pick"),
        };

        var map = DocClaimStatusMap.Build(new[] { module }, rows);

        var key = DocVerificationStatus.KeyFor("check:T.Pick", DocVerificationStatus.Verify,
            block.Location.Line, block.Location.Column);
        Assert.Equal(new ClaimResult.Verified(), map.Results[key]);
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
        var module = ParseAnalyzed("""
            module T
            pure F(n: Integer): Integer
              verify "happy" { (1) == 1 }
              verify "one" forall (n) { (n) == n }
              verify "two" forall (n) { (n) == n }
            { return n; }
            """);
        var blocks = Fn(module).ForallBlocks.ToList();
        var rows = new[]
        {
            new VerificationResult("forall_F_one", "T.trulic",
                blocks[0].Location.Line, blocks[0].Location.Column,
                firstDeclared, TargetFunction: "T.F"),
            new VerificationResult("forall_F_two", "T.trulic",
                blocks[1].Location.Line, blocks[1].Location.Column,
                secondDeclared, TargetFunction: "T.F"),
            HappyRow(Fn(module), "T"),
        };

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, rows);

        Assert.Equal(DocModuleBadge.Refused, rollup["T"]);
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
        var module = ParseAnalyzed("""
            module T
            pure F(n: Integer): Integer
              verify "happy f" { (1) == 1 }
              verify "f" forall (n) { (n) == n }
            { return n; }
            pure G(n: Integer): Integer
              verify "happy g" { (1) == 1 }
              verify "g" forall (n) { (n) == n }
            { return n; }
            """);
        var fns = module.Declarations.OfType<FunctionDecl>().ToList();
        var f = fns.Single(x => x.Name == "F").ForallBlocks.Single();
        var g = fns.Single(x => x.Name == "G").ForallBlocks.Single();
        var rows = new[]
        {
            new VerificationResult("forall_F_f", "T.trulic", f.Location.Line, f.Location.Column,
                firstDeclared, TargetFunction: "T.F"),
            new VerificationResult("forall_G_g", "T.trulic", g.Location.Line, g.Location.Column,
                secondDeclared, TargetFunction: "T.G"),
            HappyRow(fns.Single(x => x.Name == "F"), "T"),
            HappyRow(fns.Single(x => x.Name == "G"), "T"),
        };

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, rows);

        Assert.Equal(DocModuleBadge.Failed, rollup["T"]);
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
        var module = ParseAnalyzed($$"""
            module T

            union DocStatus {
              Draft
              Done
            }

            {{declKind}} Doc {
              Id: Uuid
              State: DocStatus

              transitions on State {
                Finish {
                  Draft => Done
                }

                verify "lifecycle" {
                  Finish(Doc.Start) is { State: DocStatus.Done }
                }
              }

              example Start {
                Id: "11111111-1111-1111-1111-111111111111"
                State: DocStatus.Draft
              }
            }

            pure Id(n: Integer): Integer
              verify "happy" { (1) == 1 }
              verify "identity" forall (n) { (n) == n }
            { return n; }
            """);
        var transition = TransitionVerify(module);
        var proof = module.Declarations.OfType<FunctionDecl>().Single().ForallBlocks.Single();
        var rows = new[]
        {
            new VerificationResult("verify_Doc_lifecycle", "T.trulic",
                transition.Assertions[0].Location.Line, transition.Assertions[0].Location.Column,
                VerificationState.Failed, TargetFunction: "T.Doc"),
            new VerificationResult("forall_Id_identity", "T.trulic",
                proof.Location.Line, proof.Location.Column,
                VerificationState.Verified, TargetFunction: "T.Id"),
            HappyRow(module.Declarations.OfType<FunctionDecl>().Single(), "T"),
        };

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, rows);

        Assert.Equal(DocModuleBadge.Failed, rollup["T"]);
    }

    [Fact]
    public void Rollup_IncludesFactRowClaims_WhoseOwnerIsTheReadModel()
    {
        // A row of facts, re-expressed from a projection's row (#744, D5):
        // same shape as the transition case, TargetFunction is the read
        // model's record, not a function.
        var module = ParseAnalyzed("""
            module T

            union Ev {
              Added(Amount: Integer)
            }

            shape Counter {
              Total: Integer

              transitions {
                init { Total: 0 }

                Ev {
                  Added evt: _ => with { Total: Total + evt.Amount }
                }

                verify "counts" {
                  [
                    Ev.Added { Amount: 1 },
                  ] is { Total: 1 }
                }
              }
            }
            """);
        var block = TransitionVerify(module);
        var row = new VerificationResult("verify_Counter_counts", "T.trulic",
            block.Assertions[0].Location.Line, block.Assertions[0].Location.Column,
            VerificationState.Failed, TargetFunction: "T.Counter");

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, new[] { row });

        Assert.Equal(DocModuleBadge.Failed, rollup["T"]);
    }

    [Fact]
    public void ParseAnalyzed_GoesRedOnAFixtureAnalysisRefuses()
    {
        // The gate every fixture above runs through is only worth having if
        // it can fail. A function carrying only a proof has no happy-path
        // verification, which is the shape that refused three fixtures on the
        // day the gate went in. Analysis reads the parsed module, and the
        // parsed module is what the assertions then use — AGENTS.md notes
        // that AnalysisResult.Modules hands back the original ASTs anyway, so
        // the analysis step buys the gate rather than a different AST.
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ParseAnalyzed("""
            module T
            pure F(n: Integer): Integer
              verify "identity" forall (n) { (n) == n }
            { return n; }
            """));
    }

    [Theory]
    [InlineData(VerificationState.Verified, DocModuleBadge.Unverified)]
    [InlineData(VerificationState.Failed, DocModuleBadge.Failed)]
    // Refused separates the total fold from a special case over Verified
    // alone: that hack reads `refused` here, asserting a deliberate decline
    // as the module's whole story while a claim went unanswered.
    [InlineData(VerificationState.Refused, DocModuleBadge.Unverified)]
    public void Rollup_AnUnansweredClaimBesideAnAnsweredOne_KeepsTheBadgeOffVerified(
        VerificationState answeredState, DocModuleBadge expected)
    {
        // The fold is total over declared claims. A claim with no outcome is
        // an obligation that exists and was not established, so it takes part
        // rather than being skipped: it keeps the module off `verified`, and
        // a Failed still outranks it, because an absent answer must not hide
        // a definite one. Folding only the answered subset and presenting the
        // result as a statement about the whole module is the defect this
        // pair exists to catch.
        var module = ParseAnalyzed("""
            module T
            pure F(n: Integer): Integer
              verify "answered" { (1) == 1 }
              verify "never answered" forall (n) { (n) == n }
            { return n; }
            """);
        var assertion = Fn(module).VerifyBlocks.Single().Assertions[0];
        var row = new VerificationResult("F_answered", "T.trulic",
            assertion.Location.Line, assertion.Location.Column,
            answeredState, TargetFunction: "T.F");

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, new[] { row });

        Assert.Equal(expected, rollup["T"]);
    }

    [Fact]
    public void Rollup_ModuleDeclaringAClaimWithNoResultRow_IsPresentWithNoOutcome()
    {
        // Verification can produce no rows at all for a legal module — the
        // emit step fails, say. Absent from the map would tell the index the
        // module claims nothing, which is false about the source. It is
        // present with no outcome instead, and the index spells the two
        // differently.
        var module = ParseAnalyzed("""
            module T
            pure F(n: Integer): Integer
              verify "happy" { (1) == 1 }
            { return n; }
            """);

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, []);

        Assert.Equal(DocModuleBadge.NoResult, Assert.Single(rollup, e => e.Key == "T").Value);
    }

    [Fact]
    public void EveryAstNodeCarryingVerifyBlocks_IsAnOwnerThisWalkReads()
    {
        // Derived from the AST, not listed against it: a fifth claim owner
        // added there grows this set and fails here, instead of having its
        // rows silently dropped and a module read `verified` while one of its
        // claims failed. The walk covers FunctionDecl, TypeAliasDecl, the
        // TransitionsBlock reached through ShapeDecl / EntityDecl. ProjectionDecl
        // still carries verify blocks, but only so TRULIC2160 can name it and
        // `compile fix` can merge it (#744 D5): analysis drops it, so no row
        // is emitted under it.
        var carriers = typeof(ModuleDecl).Assembly.GetTypes()
            .Where(t => typeof(AstNode).IsAssignableFrom(t))
            .Where(t => t.GetProperties().Any(pr =>
                pr.PropertyType == typeof(IReadOnlyList<VerifyBlock>)))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            new[] { "FunctionDecl", "ProjectionDecl", "TransitionsBlock", "TypeAliasDecl" },
            carriers);
    }

    [Fact]
    public void EveryAstNodeCarryingATransitionsBlock_IsReachedByThisWalk()
    {
        var carriers = typeof(ModuleDecl).Assembly.GetTypes()
            .Where(t => typeof(AstNode).IsAssignableFrom(t))
            .Where(t => t.GetProperties().Any(pr => pr.PropertyType == typeof(TransitionsBlock)))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(new[] { "EntityDecl", "ShapeDecl", "UnionDecl" }, carriers);
    }

    [Fact]
    public void EveryAstNodeCarryingForallBlocks_IsAnOwnerThisWalkReads()
    {
        // The third carrier axis. The two gates above derive verify-block and
        // transitions carriers; a forall-carrying owner added anywhere but
        // FunctionDecl would be dropped in silence, with no gate firing. A
        // transitions block carries its claims about a transition (#744), and
        // the walk reads them through ForallClaimsFrom.
        var carriers = typeof(ModuleDecl).Assembly.GetTypes()
            .Where(t => t.GetProperties().Any(pr =>
                pr.PropertyType == typeof(IReadOnlyList<ForallBlock>)))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(new[] { "FunctionDecl", "TransitionsBlock" }, carriers);
    }

    [Theory]
    [InlineData("pure forall_check(n: Integer): Integer\n  verify \"c\" { (1) == 1 }\n{ return n; }")]
    [InlineData("shape forall_doc {\n  Value: Integer\n}")]
    [InlineData("entity forall_thing {\n  Id: Uuid\n}")]
    [InlineData("projection forall_counter handles Ev {\n  init {\n    Total: 0,\n  }\n}")]
    public void NoClaimOwnerCanCarryTheForallPrefix_WhichIsWhatMakesKindMatchingSafe(string decl)
    {
        // The row-kind test reads a lowercase `forall_` prefix
        // on the entry name, and a verify entry is spelled `{Owner}_{block}`.
        // That is only safe because no claim owner can be named in lowercase,
        // so a verify entry can never begin with those prefixes. The guarantor
        // is the parser, one assembly away, so it is asserted here rather than
        // assumed: if declaration names ever accept lowercase, this fails
        // instead of verify rows being silently classified as forall claims.
        var (module, diagnostics) = TrulicParser.TryParse("module T\n" + decl + "\n");

        Assert.True(
            module is null || diagnostics.Any(d =>
                d.Severity == DiagnosticSeverity.Error && d.Code == "TRULIC1001"),
            "A claim owner parsed with a lowercase `forall_` name; DocClaimStatusMap's "
            + "entry-name kind test can now misread a verify row as a forall claim.");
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
        var module = ParseAnalyzed("""
            module T
            shape S {
              Value: Integer
            }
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
        var module = ParseAnalyzed("""
            module T
            pure F(n: Integer): Integer
              verify "happy" { (1) == 1 }
              verify "identity" forall (n) { (n) == n }
            { return n; }
            """);
        var proof = Fn(module).ForallBlocks.Single();
        var rows = new[]
        {
            new VerificationResult("forall_F_identity", "T.trulic",
                proof.Location.Line, proof.Location.Column,
                VerificationState.Verified, TargetFunction: "T.F"),
            new VerificationResult("vc.reject.F.X", "T.trulic",
                proof.Location.Line, proof.Location.Column,
                VerificationState.Failed, TargetFunction: "T.F",
                Claim: ModuleVcClaim.RejectionCompleteness),
            HappyRow(Fn(module), "T"),
        };

        var rollup = DocClaimStatusMap.BuildModuleRollup(new[] { module }, rows);

        Assert.Equal(DocModuleBadge.Verified, rollup["T"]);
    }

    [Theory]
    [InlineData(VerificationState.Verified, false, VerificationState.Verified)]
    [InlineData(VerificationState.Refused, false, VerificationState.Refused)]
    [InlineData(VerificationState.Unverified, false, VerificationState.Unverified)]
    [InlineData(VerificationState.Failed, false, VerificationState.Failed)]
    [InlineData(VerificationState.Verified, true, VerificationState.Unverified)]
    [InlineData(VerificationState.Refused, true, VerificationState.Unverified)]
    [InlineData(VerificationState.Unverified, true, VerificationState.Unverified)]
    [InlineData(VerificationState.Failed, true, VerificationState.Failed)]
    public void FoldWithUnanswered_MatchesTheFourStatePrecedence(
        VerificationState answered, bool hasUnanswered, VerificationState expected)
    {
        var actual = VerificationStatePolicy.FromPolicy(
            Trulic.Verification.VerificationPolicy.VerificationPolicyFunctions.FoldWithUnanswered(
                answered.ToPolicy(), hasUnanswered));
        Assert.Equal(expected, actual);
    }
}
