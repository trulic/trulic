using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The sampler's interpreter reads a <c>match</c> (#897). Each case drives one
/// pattern form through the whole sampler, and each fixture is built so the
/// form is LOAD-BEARING: a guard the interpreter dropped, or a binding it left
/// unbound, changes the outcome rather than passing quietly.
/// <para>
/// The forms this tier does not read are here too, with the outcome each one
/// produces — a union binding stops before the interpreter, and an unread
/// pattern stops inside it. Both are `Unverified`/`Refused`, never a
/// counter-example: a form the interpreter cannot evaluate says nothing about
/// the author's claim.
/// </para>
/// </summary>
public class ConjectureSamplerMatchTests
{
    /// <summary>
    /// Sample one fixture, GATED. Every fixture below carries a happy-path
    /// `verify` row so `SemanticAnalyzer` admits it, and the analysis runs
    /// before the sample: a fixture the compiler would refuse cannot reach the
    /// sampler and report an outcome about a program that does not exist. This
    /// is the gate `docs/testing/harness-altitude-audit.md` records
    /// `ConjectureSamplerTests` as lacking.
    /// </summary>
    private static ConjectureSampler.Result Sample(string source, ulong seed = 0xC0FFEE)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            "A sampler fixture must be a program the compiler admits; got: "
            + string.Join("; ", errors));

        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ConjectureBlocks.Count > 0);
        return ConjectureSampler.Sample(fn.ConjectureBlocks[0], fn, module, seed, caseCount: 50);
    }

    [Fact]
    public void LiteralAndWildcardArms_Sample()
    {
        // The claim restates the match as an `if`, a form the interpreter
        // already read. So the case measures the MATCH: before this change the
        // row was Unverified naming `MatchExpr`.
        var r = Sample("""
            module Test.ScalarMatchConjecture

            pure Bucket(n: Integer): Integer
              verify "the zero bucket" { (0) == 10 }
              conjecture "the match agrees with the conditional" forall (n) {
                (n) == if (n == 0) { 10 } else { 20 }
              }
            {
              return match n {
                0 => 10
                _ => 20
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.Equal(50, r.CasesRun);
        Assert.Null(r.Declined);
    }

    [Fact]
    public void AFalseClaimOverAMatch_ReportsTheCounterExample()
    {
        // The literal arm is the counter-example, and case 0 is the all-zero
        // smoke case, so the sampler reaches it deterministically.
        var r = Sample("""
            module Test.FalseMatchConjecture

            pure Bucket(n: Integer): Integer
              verify "the zero bucket" { (0) == 10 }
              conjecture "every input buckets to twenty" forall (n) where n > -10 && n < 10 {
                (n) == 20
              }
            {
              return match n {
                0 => 10
                _ => 20
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("n = 0", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AGuardedArm_IsTakenOnlyWhereItsGuardHolds()
    {
        // The guard is load-bearing: an interpreter that took the first arm
        // whenever its PATTERN matched would answer 1 for every input, and the
        // claim is false at every n <= 0.
        var r = Sample("""
            module Test.GuardedArmConjecture

            pure Sign(n: Integer): Integer
              verify "a positive input" { (1) == 1 }
              conjecture "the guard selects the arm" forall (n) where n > -100 && n < 100 {
                (n) == if (n > 0) { 1 } else { 0 }
              }
            {
              return match n {
                m when m > 0 => 1
                _ => 0
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        // The `where` filter admits 9 of the 50 drawn cases; the rest are the
        // boundary extremes it excludes. Pinned from the run.
        Assert.Equal(9, r.CasesRun);
    }

    [Fact]
    public void ABindingArm_BindsTheSubjectForItsBody()
    {
        // `m` is read in the arm's BODY, so an unbound binding would raise
        // `unbound \`m\`` and report Unverified rather than Verified.
        var r = Sample("""
            module Test.BindingArmConjecture

            pure Step(n: Integer): Integer
              verify "the bound arm" { (3) == 4 }
              conjecture "the binding is the subject" forall (n) where n > -100 && n < 100 {
                (n) == if (n == 0) { 100 } else { n + 1 }
              }
            {
              return match n {
                0 => 100
                m => m + 1
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        // The `where` filter admits 9 of the 50 drawn cases; the rest are the
        // boundary extremes it excludes. Pinned from the run.
        Assert.Equal(9, r.CasesRun);
    }

    [Fact]
    public void ABlockBodiedArm_EvaluatesThroughTheBlock()
    {
        // A block-bodied arm exists only in a STATEMENT-shaped match: the
        // analyzer rejects one in an expression-position match
        // (ExpressionPositionMatchAnalyzerTests.BlockBodiedArm_InExpressionPosition_IsRejected).
        // So this case also drives the statement-position match itself.
        var r = Sample("""
            module Test.BlockArmConjecture

            pure Route(n: Integer): Integer
              verify "the literal arm" { (1) == 10 }
              conjecture "the block arms agree with the conditional" forall (n) where n > -100 && n < 100 {
                (n) == if (n == 1) { 10 } else { 20 }
              }
            {
              match n {
                1 => { return 10; }
                _ => { return 20; }
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        // The `where` filter admits 9 of the 50 drawn cases; the rest are the
        // boundary extremes it excludes. Pinned from the run.
        Assert.Equal(9, r.CasesRun);
    }

    [Fact]
    public void AUnionBinding_IsRefusedBeforeTheInterpreterRuns()
    {
        // The sampler draws Integer, Int32, Int64, Decimal and Boolean. A union
        // is none of those, so the row is refused at the BINDING with the
        // generator named — the interpreter never runs and the match is never
        // reached. This is the disagreement with the symbolic tier that item 11
        // does not close, and it is closed by writing a generator.
        var r = Sample("""
            module Test.UnionMatchConjecture

            union Colour {
              Red
              Green
            }

            pure Rank(c: Colour): Integer
              verify "red" { (Colour.Red) == 1 }
              conjecture "a union subject" forall (c) {
                (c) == 1
              }
            {
              return match c {
                Red => 1
                Green => 2
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Equal(ConjectureSampler.Decline.BindingDomain, r.Declined);
        Assert.Contains("`Colour`", r.Detail, StringComparison.Ordinal);
        Assert.Equal(0, r.CasesRun);
    }

    [Fact]
    public void APatternFormThisTierDoesNotRead_NamesTheForm()
    {
        // A NEGATIVE literal pattern parses as a `UnaryExpr`, not a
        // `LiteralExpr`, so neither tier reads it: the symbolic tier's
        // `SmtExprEncoder.PatternPredicate` accepts a `LiteralExpr` and this
        // one does the same. The row is Unverified with the form named, never a
        // counter-example, and never a silent match.
        //
        // This is the reachable stand-in for a nested pattern. A nested pattern
        // needs a union payload, and no union value can exist in this
        // interpreter (see AUnionBinding_IsRefusedBeforeTheInterpreterRuns), so
        // the sampler cannot be driven to one.
        var r = Sample("""
            module Test.UnreadPatternConjecture

            pure Bucket(n: Integer): Integer
              verify "the wildcard arm" { (0) == 7 }
              conjecture "a negative literal pattern" forall (n) where n > -10 && n < 10 {
                (n) == if (n == 0) { 5 } else { 7 }
              }
            {
              return match n {
                -1 => 5
                _ => 7
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Unverified, r.Outcome);
        Assert.Contains("match arm pattern `UnaryExpr`", r.Detail, StringComparison.Ordinal);
        Assert.Null(r.Declined);
    }
}
