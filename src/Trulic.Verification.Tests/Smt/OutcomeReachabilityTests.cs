using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;
using Trulic.Verification.Smt;
using Xunit;
using Trulic.Compiler.Lowering;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The per-outcome satisfiability questions behind proof credit and the
/// dead-outcome rule (#1276), asked of single functions. Every assertion pins
/// the whole answer: the outcome keys, their parents and the facts Z3 used.
/// </summary>
public class OutcomeReachabilityTests
{
    [Fact]
    public void NamedReorderedRetypedRow_CreditsOutcomesFromTheMappedParameterInputs()
    {
        var (module, fn, analysis) = Parse("""
            module Test.NamedRetypedOutcome

            error E { NotPositive }

            type Positive: Integer
              check value > 0 rejects E.NotPositive

            pure Pick(q: Positive, x: Integer): Integer
              verify "concrete" { (q: 1, x: 1) == 1 }
              verify "named reordered" forall (q: Integer) {
                (x: q, q: 1) >= 0
              }
            {
              if (x > 0) { return 1; }
              return 0;
            }
            """);

        Assert.Equal(
            [new OutcomeKey(14, 3, BranchSiteKind.If, 0),
             new OutcomeKey(14, 3, BranchSiteKind.If, 1)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    [Fact]
    public void LandingFacts_DoNotShiftFunctionCheckGuards()
    {
        var (module, fn, analysis) = Parse("""
            module Test.LandingCheckIndexes
            error E { Bad }
            type Positive: Integer check value > 0 rejects E.Bad
            type SmallPositive: Positive check value < 100 rejects E.Bad
            pure Pick(q: SmallPositive): Integer
              rejects E
              check q < Positive(100) rejects E.Bad
              check q != Positive(50) rejects E.Bad
              verify "concrete" {
                (SmallPositive(1)) == 1
                (SmallPositive(100)) rejects E.Bad
                (SmallPositive(50)) rejects E.Bad
              }
              verify "claim" forall (q: Integer) { (q) == 1 }
            { return 1; }
            """);

        Assert.Equal(
            [new OutcomeKey(7, 9, BranchSiteKind.Check, 1),
             new OutcomeKey(8, 9, BranchSiteKind.Check, 1)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    [Fact]
    public void ConstructedNestedRecordLanding_CreditsNoRejectedBranch()
    {
        var (module, fn, analysis) = Parse("""
            module Test.NestedLanding
            error E { Bad }
            shape Bag {
              Count: Integer
              check Count >= 0 rejects E.Bad
            }
            shape Box { Inner: Bag }
            pure Size(q: Box): Integer
              verify "claim" forall (n: Integer) { (Box { Inner: Bag { Count: n } }) == 1 }
            {
              if (q.Inner.Count < 0) { return 0; }
              return 1;
            }
            """);

        Assert.Equal(
            [new OutcomeKey(11, 3, BranchSiteKind.If, 0)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    private static (ModuleDecl Module, FunctionDecl Fn, ModuleAnalysis Analysis) Parse(string source, int deadMembers = 0)
    {
        var module = TrulicParser.Parse(source);
        // The gate production applies: a fixture analysis refuses is a
        // program no build asks these questions of. Most fixtures state a
        // claim and no example row. Some fixtures declare a channel solely
        // so a call in the where clause can be compared with its total form.
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code);
        Assert.Equal(Enumerable.Repeat(Trulic.Compiler.Diagnostics.DiagnosticCodes.DeadContractMember, deadMembers), errors);
        var analysis = ModuleAnalysis.Build(module);
        return (module, module.Declarations.OfType<FunctionDecl>().First(), analysis);
    }

    private static IReadOnlyList<OutcomeReachability.DeadOutcome> Dead(string source)
    {
        var (module, fn, analysis) = Parse(source);
        return OutcomeReachability.DeadIn(fn, module, analysis, externTaint: null, new HashSet<OutcomeKey>());
    }

    private const string AbsSource = """
        module Test.Reach

        pure Abs(n: Integer): Integer
          verify "non-negative input passes through" forall (n: Integer) where n >= 0 {
            (n) == n
          }
        {
          if (n < 0) {
            return 0 - n;
          } else {
            return n;
          }
        }
        """;

    [Fact]
    public void ProvenClaim_ReachesExactlyTheOutcomesItsWhereAdmits()
    {
        var (module, fn, analysis) = Parse(AbsSource);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.Equal([new OutcomeKey(8, 3, BranchSiteKind.If, 0)], reached);
    }

    [Fact]
    public void RetypedClaim_CreditsOnlyOutcomesItsParameterSlotAdmits()
    {
        var (module, fn, analysis) = Parse("""
            module Test.RetypedLandingCredit

            error E { NotPositive }

            type Positive: Integer
              check value > 0 rejects E.NotPositive
              verify "boundary" {
                (0) rejects E.NotPositive
                (1) == 1
              }

            pure Inv(q: Positive): Integer
              verify "concrete" {
                (1) == 1
              }
              verify "positive branch" forall (q: Integer) {
                (q) == 1
              }
            {
              if (q > 0) {
                return 1;
              }
              return 0;
            }
            """);

        Assert.Equal(
            [new OutcomeKey(20, 3, BranchSiteKind.If, 1)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    [Fact]
    public void RecordCheckTheWitnessEncoderCannotRead_CreditsNoOutcome()
    {
        var (module, fn, analysis) = Parse("""
            module Test.UnreadRecordCheck

            error E { Negative }

            shape Bag {
              Count: Integer

              check [Count, 0][0] >= 0 rejects E.Negative
            }

            pure Size(q: Bag): Integer
              verify "non-negative" forall (q: Bag) {
                (q) >= 0
              }
            {
              if (q.Count < 0) {
                return 0;
              }
              return 1;
            }
            """);

        Assert.Null(OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    [Fact]
    public void RetypedRecordRowWhoseSlotCheckCannotEncode_CreditsNoOutcome()
    {
        var (module, fn, analysis) = Parse("""
            module Test.UnreadRetypedRecordCheck

            error E { Negative }

            shape Bag {
              Count: Integer

              check [Count, 0][0] >= 0 rejects E.Negative
            }

            pure Size(q: Bag): Integer
              verify "concrete" {
                (Bag { Count: 1 }) == 1
              }
              verify "non-negative" forall (q: Integer) {
                (Bag { Count: q }) >= 0
              }
            {
              if (q.Count < 0) {
                return 0;
              }
              return 1;
            }
            """);

        Assert.Null(OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    [Fact]
    public void ClaimWhoseWhereExcludesEveryInput_ReachesNothing()
    {
        var (module, fn, analysis) = Parse(AbsSource.Replace("where n >= 0", "where n > n"));
        Assert.Null(OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    [Fact]
    public void ReachableOutcomes_AreNotDead()
    {
        Assert.Empty(Dead(AbsSource));
    }

    [Fact]
    public void ElseTheConditionsExclude_IsDead_WithTheConditionLines()
    {
        var dead = Dead("""
            module Test.Reach

            pure Sign(n: Integer): Integer {
              if (n < 0) {
                return 0 - 1;
              } else {
                if (n >= 0) {
                  return 1;
                } else {
                  return 0;
                }
              }
            }
            """);

        var outcome = Assert.Single(dead);
        Assert.Equal(new OutcomeKey(7, 5, BranchSiteKind.If, 0), outcome.Key);
        Assert.Equal(new OutcomeKey(4, 3, BranchSiteKind.If, 0), outcome.Parent);
        Assert.Equal([4, 7], outcome.ConditionLines);
        Assert.Empty(outcome.CheckLines);
        Assert.Empty(outcome.AliasTypes);
    }

    [Fact]
    public void ArmTheEarlierArmsCover_IsDead_AndSoIsTheFalseSideOfTheGuardTheyImply()
    {
        var dead = Dead("""
            module Test.Reach

            pure Size(n: Integer): Integer {
              return match n {
                x when x >= 0 => 1
                x when x < 0 => 2
                _ => 3
              };
            }
            """);

        // Past the first arm `x < 0` always holds, so the second guard's false
        // side is dead as well as the catch-all.
        Assert.Equal(2, dead.Count);
        Assert.Equal(new OutcomeKey(6, 12, BranchSiteKind.Guard, 0), dead[0].Key);
        Assert.Null(dead[0].Parent);
        Assert.Equal([5, 6], dead[0].ConditionLines);
        Assert.Equal(new OutcomeKey(4, 10, BranchSiteKind.Match, 2), dead[1].Key);
        Assert.Null(dead[1].Parent);
        Assert.Equal([5, 6], dead[1].ConditionLines); // the catch-all on line 7 states no condition
    }

    [Fact]
    public void BranchACheckExcludes_IsDead_AndNamesTheCheck()
    {
        var dead = Dead("""
            module Test.Reach

            error E { Negative }

            pure Clamp(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
              verify "clamps" {
                (1) == 1
                (-1) rejects E.Negative
              }
            {
              if (n < 0) {
                return 0;
              }
              return n;
            }
            """);

        var outcome = Assert.Single(dead);
        Assert.Equal(new OutcomeKey(13, 3, BranchSiteKind.If, 1), outcome.Key);
        Assert.Equal([13], outcome.ConditionLines);
        Assert.Equal([7], outcome.CheckLines);
        Assert.Empty(outcome.AliasTypes);
    }

    [Fact]
    public void BranchAnAliasExcludes_IsDead_AndNamesTheAlias()
    {
        var dead = Dead("""
            module Test.Reach

            error E { NotPositive }

            type Quantity: Integer
              check value > 0 rejects E.NotPositive

            pure Label(q: Quantity): Integer {
              if (q.Value <= 0) {
                return 0;
              }
              return 1;
            }
            """);

        var outcome = Assert.Single(dead);
        Assert.Equal(new OutcomeKey(9, 3, BranchSiteKind.If, 1), outcome.Key);
        Assert.Equal([9], outcome.ConditionLines);
        Assert.Equal(["Quantity"], outcome.AliasTypes);
    }

    [Fact]
    public void GuardLeafTheEarlierLeafImplies_HasADeadFalseSide()
    {
        var dead = Dead("""
            module Test.Reach

            pure Band(n: Integer): Integer {
              return match n {
                x when x > 5 && x > 3 => 1
                _ => 0
              };
            }
            """);

        var outcome = Assert.Single(dead);
        Assert.Equal(new OutcomeKey(5, 12, BranchSiteKind.Guard, 2), outcome.Key);
        Assert.Equal([5], outcome.ConditionLines);
    }

    // Line numbers are load-bearing. No `Integer` is above its maximum.
    private const string AboveTheMaximumSource = """
        module Test.Reach

        pure Cap(n: Integer): Integer
          verify "a non-negative input passes through" forall (n: Integer) where n >= 0 {
            (n) == n
          }
        {
          if (n > 9223372036854775807) {
            return 0;
          }
          return n;
        }
        """;

    [Fact]
    public void BranchNoIntegerTakes_IsDead()
    {
        var outcome = Assert.Single(Dead(AboveTheMaximumSource));
        Assert.Equal(
            (new OutcomeKey(8, 3, BranchSiteKind.If, 1), (OutcomeKey?)null, "8", "", ""),
            (outcome.Key, outcome.Parent, string.Join(",", outcome.ConditionLines), string.Join(",", outcome.CheckLines), string.Join(",", outcome.AliasTypes)));
    }

    [Fact]
    public void ProvenClaim_IsNotCreditedWithABranchNoIntegerTakes()
    {
        var (module, fn, analysis) = Parse(AboveTheMaximumSource);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.Equal([new OutcomeKey(8, 3, BranchSiteKind.If, 0)], reached);
    }

    [Fact]
    public void BranchTheLargestIntegerTakes_IsReached()
    {
        // The bound is the type's, not tighter: the maximum itself passes.
        var source = AboveTheMaximumSource.Replace("n > 9223372036854775807", "n >= 9223372036854775807", System.StringComparison.Ordinal);
        Assert.Empty(Dead(source));
        var (module, fn, analysis) = Parse(source);

        Assert.Equal(
            [new OutcomeKey(8, 3, BranchSiteKind.If, 0), new OutcomeKey(8, 3, BranchSiteKind.If, 1)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    // Line numbers are load-bearing. `Id` rejects a negative input, so the
    // claim's `where` admits only n >= 0, as its proof assumes.
    private const string WhereThroughACheckedCallSource = """
        module Test.Reach

        error E { Negative }

        pure Keep(n: Integer): Integer
          rejects E
          verify "an input Id passes is kept" forall (n: Integer) where Id(n) == n {
            (n) == n
          }
        {
          if (n < 0) {
            return 0;
          }
          return n;
        }

        pure Id(n: Integer): Integer
          rejects E
          check n >= 0 rejects E.Negative
          verify "id" {
            (1) == 1
            (-1) rejects E.Negative
          }
        {
          return n;
        }
        """;

    [Fact]
    public void ClaimWhoseWhereCallsACheckedFunction_IsCreditedOnlyWithWhatTheCheckAdmits()
    {
        var (module, fn, analysis) = Parse(WhereThroughACheckedCallSource, deadMembers: 1);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.Equal([new OutcomeKey(11, 3, BranchSiteKind.If, 0)], reached);
    }

    [Fact]
    public void ClaimWhoseWhereCallsAFunctionWithNoCheck_IsCreditedWithBothSides()
    {
        var source = WhereThroughACheckedCallSource.ReplaceLineEndings("\n")
            .Replace("  check n >= 0 rejects E.Negative\n", "", System.StringComparison.Ordinal)
            .Replace("    (-1) rejects E.Negative\n", "    (-1) == -1\n", System.StringComparison.Ordinal);
        var (module, fn, analysis) = Parse(source, deadMembers: 2);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.Equal(
            [new OutcomeKey(11, 3, BranchSiteKind.If, 0), new OutcomeKey(11, 3, BranchSiteKind.If, 1)],
            reached);
    }

    // Line numbers are load-bearing. `n * 2` throws above half the maximum,
    // so the claim's domain stops there, as its proof assumes.
    private const string WhereThatOverflowsSource = """
        module Test.Reach

        pure Cap(n: Integer): Integer
          verify "a positive input passes through" forall (n: Integer) where n * 2 > 0 {
            (n) == n
          }
        {
          if (n > 4611686018427387903) {
            return 0;
          }
          return n;
        }
        """;

    [Fact]
    public void ClaimWhoseWhereOverflows_IsNotCreditedWithWhatOnlyTheOverflowReaches()
    {
        var (module, fn, analysis) = Parse(WhereThatOverflowsSource);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.Equal([new OutcomeKey(8, 3, BranchSiteKind.If, 0)], reached);
    }

    [Fact]
    public void ClaimWhoseWhereStaysInRange_IsCreditedWithBothSides()
    {
        var (module, fn, analysis) = Parse(WhereThatOverflowsSource.Replace("n > 4611686018427387903", "n > 4611686018427387902", System.StringComparison.Ordinal));
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.Equal(
            [new OutcomeKey(8, 3, BranchSiteKind.If, 0), new OutcomeKey(8, 3, BranchSiteKind.If, 1)],
            reached);
    }

    [Fact]
    public void BranchOnlyAnOverflowingAliasCheckAdmits_IsDead()
    {
        var dead = Dead("""
            module Test.Reach

            error E { NotPositive }

            type Half: Integer
              check value * 2 > 0 rejects E.NotPositive

            pure Label(h: Half): Integer {
              if (h.Value > 4611686018427387903) {
                return 0;
              }
              return 1;
            }
            """);

        var outcome = Assert.Single(dead);
        Assert.Equal(
            (new OutcomeKey(9, 3, BranchSiteKind.If, 1), (OutcomeKey?)null, "9", "", "Half"),
            (outcome.Key, outcome.Parent, string.Join(",", outcome.ConditionLines), string.Join(",", outcome.CheckLines), string.Join(",", outcome.AliasTypes)));
    }

    [Fact]
    public void ProvenClaim_ReachesOneSideOfAnIfExpression_NumberedAsTheEmittedTableNumbersIt()
    {
        // The emitted body records an if-expression's then side as 1 and its
        // else side as 0; `where n >= 0` reaches only the else side.
        var (module, fn, analysis) = Parse("""
            module Test.Reach

            pure Abs(n: Integer): Integer
              verify "non-negative input passes through" forall (n: Integer) where n >= 0 {
                (n) == n
              }
            {
              return if (n < 0) { 0 - n } else { n };
            }
            """);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.Equal([new OutcomeKey(8, 10, BranchSiteKind.If, 0)], reached);
    }

    private const string RoundedSumSource = """
        module Test.Reach

        pure Pick(a: Decimal, b: Decimal): Rational
          verify "a positive a takes the sum" forall (a: Decimal, b: Decimal) where a > 0.0 {
            (a, b) == it(a, b)
          }
        {
          if (a > 0.0) {
            return a + b;
          } else {
            return b;
          }
        }
        """;

    [Fact]
    public void ClaimOverARoundedSum_ReachesTheOutcomeItsWhereAdmits()
    {
        // The branch reads `a`, not the rounded `a + b`: the question is asked
        // without the rounding's axioms, and answers the same.
        var (module, fn, analysis) = Parse(RoundedSumSource);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.Equal([new OutcomeKey(8, 3, BranchSiteKind.If, 1)], reached);
    }

    // No `Decimal` lies strictly between 0 and 1e-28, the smallest step one
    // holds; a real does (5e-29).
    private const string UnderTheSmallestDecimalStepSource = """
        module Test.Reach

        pure Tiny(d: Decimal): Integer
          verify "a positive value under the smallest step" forall (d: Decimal) where d > 0.0 && d < 0.0000000000000000000000000001 {
            (d) == 1
          }
        {
          if (d > 0.0) {
            return 1;
          }
          return 0;
        }
        """;

    [Fact]
    public void ClaimWhoseWhereNoDecimalHolds_IsCreditedWithNothing()
    {
        // Copilot r4439292420: the domain reads a `Decimal` as a real bounded
        // in magnitude only, so Z3's model held 5e-29 and the vacuous claim
        // was credited with the then side, an input no run can make.
        var (module, fn, analysis) = Parse(UnderTheSmallestDecimalStepSource);

        Assert.Null(OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    [Fact]
    public void ClaimWhoseWhereADecimalHolds_IsCreditedWithWhatItReaches()
    {
        var (module, fn, analysis) = Parse(UnderTheSmallestDecimalStepSource
            .Replace(" && d < 0.0000000000000000000000000001", "", System.StringComparison.Ordinal));

        Assert.Equal(
            [new OutcomeKey(8, 3, BranchSiteKind.If, 1)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    [Fact]
    public void ClaimOverDecimals_IsNotCreditedWithAnOutcomeOnlyANonDecimalReaches()
    {
        // Pass-9 review N24: the body is reached over `Decimal`s, so the
        // body check passes, and the search over the outcomes meets a model
        // whose `d` lies under the smallest `Decimal` step for the then side.
        // That model is no input: the then side is not credited, the else
        // (fall-through) side is.
        var (module, fn, analysis) = Parse("""
            module Test.Reach

            pure Tiny(d: Decimal): Integer
              verify "a positive value" forall (d: Decimal) where d > 0.0 {
                (d) >= 1
              }
            {
              if (d < 0.0000000000000000000000000001) {
                return 1;
              }
              return 2;
            }
            """);

        Assert.Equal(
            [new OutcomeKey(8, 3, BranchSiteKind.If, 0)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    [Fact]
    public void ExactDecimalDomain_ProvesEveryImpossibleOutcomeDead()
    {
        // The first then side is dead over `Decimal`s, but Z3 reaches it with
        // a real no `Decimal` holds: it is left undecided, not credited, and
        // the second then side, which no real takes, is still proved dead.
        // (A model that is no input ends no question: the rest go on.)
        var outcomes = Dead("""
            module Test.Reach

            pure Tiny(d: Decimal): Integer
              verify "zero" {
                (0.0) == 0
              }
            {
              if (d > 0.0 && d < 0.0000000000000000000000000001) {
                return 1;
              }
              if (d > d) {
                return 2;
              }
              return 0;
            }
            """);
        Assert.Equal(3, outcomes.Count);
        Assert.Equal(new[] { new OutcomeKey(8, 3, BranchSiteKind.If, 1),
            new OutcomeKey(8, 7, BranchSiteKind.Condition, 3), new OutcomeKey(11, 3, BranchSiteKind.If, 1) },
            outcomes.Select(outcome => outcome.Key).OrderBy(key => key.Line).ThenBy(key => key.Column).ToArray());
    }

    [Fact]
    public void ClaimOverABodyWithNoDecision_ReachesTheBodyAndNoOutcome()
    {
        var (module, fn, analysis) = Parse("""
            module Test.Reach

            pure Sum(a: Decimal, b: Decimal): Rational
              verify "addition commutes" forall (a: Decimal, b: Decimal) {
                (a, b) == it(b, a)
              }
            {
              return a + b;
            }
            """);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.NotNull(reached);
        Assert.Empty(reached);
    }

    [Fact]
    public void ClaimOverADecisionTheEncoderDoesNotRead_CreditsNoOutcomeOfIt()
    {
        // The table stops the encoder before the `if` after it: Z3 cannot
        // say which outcomes the claim reaches, so it credits none of them.
        var (module, fn, analysis) = Parse("""
            module Test.Reach

            pure Pick(n: Integer): Integer
              verify "non-negative" forall (n: Integer) where n >= 0 {
                (n) >= 0
              }
            {
              let k = table (n) {
                (>= 0) => 1
                (< 0) => 2
              };
              if (n >= 0) {
                return k;
              }
              return 0;
            }
            """);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.NotNull(reached);
        Assert.Empty(reached);
    }

    // Line numbers are load-bearing. Every `Bag` passed its check when it was
    // built (§3.6), so no input of `Size` takes the then side.
    private const string ShapeCheckSource = """
        module Test.Reach

        error E {
          Bad
        }

        shape Bag {
          Quantity: Integer

          check Quantity >= 0 rejects E.Bad
        }

        pure Size(b: Bag): Integer
          verify "at least minus one" forall (b: Bag) {
            (b) >= -1
          }
        {
          if (b.Quantity < 0) {
            return -1;
          }
          return b.Quantity;
        }
        """;

    [Fact]
    public void ProvenClaim_IsNotCreditedWithABranchNoValueOfTheShapeTakes()
    {
        var (module, fn, analysis) = Parse(ShapeCheckSource);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.Equal([new OutcomeKey(18, 3, BranchSiteKind.If, 0)], reached);
    }

    [Fact]
    public void BranchNoValueOfTheShapeTakes_IsDead_NamingTheShapesChecks()
    {
        Assert.Equal(
            [(new OutcomeKey(18, 3, BranchSiteKind.If, 1), (OutcomeKey?)null, "18", "", "Bag")],
            Dead(ShapeCheckSource).Select(d => (d.Key, d.Parent,
                string.Join(" ", d.ConditionLines), string.Join(" ", d.CheckLines), string.Join(" ", d.AliasTypes))));
    }

    [Fact]
    public void BranchAValueOfTheShapeTakes_IsReached_AndNotDead()
    {
        var source = ShapeCheckSource.Replace("if (b.Quantity < 0)", "if (b.Quantity > 5)", System.StringComparison.Ordinal);
        var (module, fn, analysis) = Parse(source);

        Assert.Equal(
            [new OutcomeKey(18, 3, BranchSiteKind.If, 0), new OutcomeKey(18, 3, BranchSiteKind.If, 1)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Empty(Dead(source));
    }

    // Review P8b: a value of an alias over a shape is a value of the shape,
    // so it passed the shape's checks too. The two inserted lines move the
    // `if` to line 20.
    private static readonly string AliasOverAShapeSource = ShapeCheckSource
        .Replace("pure Size(b: Bag): Integer", "type Stock: Bag\n\npure Size(b: Stock): Integer", System.StringComparison.Ordinal)
        .Replace("forall (b: Bag)", "forall (b: Stock)", System.StringComparison.Ordinal);

    [Fact]
    public void ProvenClaim_IsNotCreditedWithABranchNoValueOfAnAliasOverTheShapeTakes()
    {
        var (module, fn, analysis) = Parse(AliasOverAShapeSource);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.Equal([new OutcomeKey(20, 3, BranchSiteKind.If, 0)], reached);
    }

    [Fact]
    public void BranchNoValueOfAnAliasOverTheShapeTakes_IsDead_NamingTheShapesChecks()
    {
        Assert.Equal(
            [(new OutcomeKey(20, 3, BranchSiteKind.If, 1), (OutcomeKey?)null, "20", "", "Bag")],
            Dead(AliasOverAShapeSource).Select(d => (d.Key, d.Parent,
                string.Join(" ", d.ConditionLines), string.Join(" ", d.CheckLines), string.Join(" ", d.AliasTypes))));
    }

    [Fact]
    public void BranchAValueOfAnAliasOverTheShapeTakes_IsReached_AndNotDead()
    {
        var source = AliasOverAShapeSource.Replace("if (b.Quantity < 0)", "if (b.Quantity > 5)", System.StringComparison.Ordinal);
        var (module, fn, analysis) = Parse(source);

        Assert.Equal(
            [new OutcomeKey(20, 3, BranchSiteKind.If, 0), new OutcomeKey(20, 3, BranchSiteKind.If, 1)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Empty(Dead(source));
    }

    // Review P9: the same through a field whose type is the alias.
    private const string FieldOfAnAliasOverAShapeSource = """
        module Test.Reach

        error E {
          Bad
        }

        shape Bag {
          Quantity: Integer

          check Quantity >= 0 rejects E.Bad
        }

        type Stock: Bag

        shape Box {
          Inner: Stock
        }

        pure Size(x: Box): Integer
          verify "at least minus one" forall (x: Box) {
            (x) >= -1
          }
        {
          if (x.Inner.Quantity < 0) {
            return -1;
          }
          return x.Inner.Quantity;
        }
        """;

    [Fact]
    public void ProvenClaim_IsNotCreditedWithABranchNoValueOfAFieldsAliasOverAShapeTakes()
    {
        var (module, fn, analysis) = Parse(FieldOfAnAliasOverAShapeSource);
        var reached = OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis);

        Assert.Equal([new OutcomeKey(24, 3, BranchSiteKind.If, 0)], reached);
    }

    [Fact]
    public void BranchNoValueOfAFieldsAliasOverAShapeTakes_IsDead_NamingTheShapesChecks()
    {
        Assert.Equal(
            [(new OutcomeKey(24, 3, BranchSiteKind.If, 1), "24", "Bag")],
            Dead(FieldOfAnAliasOverAShapeSource)
                .Select(d => (d.Key, string.Join(" ", d.ConditionLines), string.Join(" ", d.AliasTypes))));
    }

    // A record is resolved where it is declared, under nominal typing
    // (§3.6, language-reference "a slot declared in another module is judged
    // against the declaration it names there"): a field's type is read in
    // the module that declares the field, and a name this module gives
    // another declaration changes nothing. Review B8 and N12.

    /// <summary>The last of <paramref name="sources"/>, and its function with a
    /// claim, as the module and the function the
    /// questions are asked in, with every module in the system, under the
    /// same gate as <see cref="Parse"/>.</summary>
    private static (ModuleDecl Module, FunctionDecl Fn, ModuleAnalysis Analysis) ParseSystem(params string[] sources)
    {
        List<ModuleDecl> system = [.. sources.Select(TrulicParser.Parse)];
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(system).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification);
        var module = system[^1];
        return (module, module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0),
            ModuleAnalysis.Build(module, system));
    }

    private static IEnumerable<(OutcomeKey, string, string)> DeadInSystem(ModuleDecl module, FunctionDecl fn, ModuleAnalysis analysis) =>
        OutcomeReachability.DeadIn(fn, module, analysis, externTaint: null, new HashSet<OutcomeKey>())
            .Select(d => (d.Key, string.Join(" ", d.ConditionLines), string.Join(" ", d.AliasTypes)));

    private const string LibraryBagSource = """
        module Test.Lib

        error E {
          Bad
        }

        shape Bag {
          Quantity: Integer

          check Quantity >= 0 rejects E.Bad
        }

        shape Box {
          Inner: Bag
        }
        """;

    [Fact]
    public void ClaimOverARecordNestingOneThisModuleDoesNotImport_HoldsThatRecordsChecks()
    {
        // `App` imports `Box` and not the `Bag` inside it; the field is still
        // the library's `Bag`, and every one passed its check.
        var (module, fn, analysis) = ParseSystem(LibraryBagSource, """
            module Test.App

            import Test.Lib { Box }

            pure Size(x: Box): Integer
              verify "at least minus one" forall (x: Box) {
                (x) >= -1
              }
            {
              if (x.Inner.Quantity < 0) {
                return -1;
              }
              return x.Inner.Quantity;
            }
            """);

        Assert.Equal(
            [new OutcomeKey(10, 3, BranchSiteKind.If, 0)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Equal([(new OutcomeKey(10, 3, BranchSiteKind.If, 1), "10", "Bag")], DeadInSystem(module, fn, analysis));
    }

    [Fact]
    public void FieldOfARecordAStricterLocalRecordIsNamedLike_HoldsTheLibrarysChecks_SoALiveBranchIsNotDead()
    {
        // Review Q2b: `App`'s own `Bag` requires 100, the library's 0. A `Box`
        // holds the library's, so `Quantity < 100` is a branch a run takes.
        var (module, fn, analysis) = ParseSystem(LibraryBagSource, """
            module Test.App

            import Test.Lib { Box }

            error F {
              Small
            }

            shape Bag {
              Quantity: Integer

              check Quantity >= 100 rejects F.Small
            }

            pure Level(x: Box): Integer
              verify "at least minus one" forall (x: Box) {
                (x) >= -1
              }
            {
              if (x.Inner.Quantity < 100) {
                return -1;
              }
              return 0;
            }
            """);

        Assert.Equal(
            [new OutcomeKey(20, 3, BranchSiteKind.If, 0), new OutcomeKey(20, 3, BranchSiteKind.If, 1)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Empty(DeadInSystem(module, fn, analysis));
    }

    [Fact]
    public void FieldOfARecordALooserLocalRecordIsNamedLike_HoldsTheLibrarysChecks_SoADeadBranchIsNotCredited()
    {
        // Review Q3: `App`'s own `Bag` has no check, the library's does.
        var (module, fn, analysis) = ParseSystem(LibraryBagSource, """
            module Test.App

            import Test.Lib { Box }

            shape Bag {
              Quantity: Integer
            }

            pure Level(x: Box): Integer
              verify "at least minus one" forall (x: Box) {
                (x) >= -1
              }
            {
              if (x.Inner.Quantity < 0) {
                return -1;
              }
              return x.Inner.Quantity;
            }
            """);

        Assert.Equal(
            [new OutcomeKey(14, 3, BranchSiteKind.If, 0)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Equal([(new OutcomeKey(14, 3, BranchSiteKind.If, 1), "14", "Bag")], DeadInSystem(module, fn, analysis));
    }

    [Fact]
    public void RecordOfAnotherModuleWhoseCheckCallsAFunction_CreditsNothing_AndReportsNothingDead()
    {
        // The library's `Bag` checks against its own `Least`; read here, the
        // call would bind `App`'s `Least`, so the checks are not stated.
        var (module, fn, analysis) = ParseSystem("""
            module Test.Lib

            error E {
              Bad
            }

            pure Least(n: Integer): Integer
              verify "zero" {
                (1) == 0
              }
            {
              return 0;
            }

            shape Bag {
              Quantity: Integer

              check Quantity >= Least(0) rejects E.Bad
            }

            shape Box {
              Inner: Bag
            }
            """, """
            module Test.App

            import Test.Lib { Box }

            pure Least(n: Integer): Integer
              verify "hundred" {
                (1) == 100
              }
            {
              return 100;
            }

            pure Level(x: Box): Integer
              verify "at least minus one" forall (x: Box) {
                (x) >= -1
              }
            {
              if (x.Inner.Quantity < 100) {
                return -1;
              }
              return 0;
            }
            """);

        Assert.Null(OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Empty(DeadInSystem(module, fn, analysis));
    }

    /// <summary>Review R9 and R9c (pass 5, N13): a function over a library
    /// <c>Bag</c> whose check is <paramref name="check"/>, and an integer
    /// its decisions alone read.</summary>
    private static (ModuleDecl, FunctionDecl, ModuleAnalysis) BagAndCount(string check) => ParseSystem($$"""
        module Test.Lib

        error E {
          Bad
        }

        pure Least(n: Integer): Integer
          verify "l" {
            (0) == 0
          }
        {
          return n;
        }

        shape Bag {
          Quantity: Integer

          check {{check}} rejects E.Bad
        }

        pure Make(n: Integer): Bag
          verify "m" {
            (1) == Bag { Quantity: 1 }
          }
        {
          return Bag { Quantity: 1 };
        }
        """, """
        module Test.App

        import Test.Lib { Bag, Make }

        pure F(b: Bag, n: Integer): Integer
          verify "row" {
            (Make(1), 1) == 0
          }
          verify "never negative" forall (b: Bag, n: Integer) where n >= 0 {
            (b, n) >= 0
          }
        {
          if (n > 5) {
            if (n < 3) {
              return 2;
            }
            return 1;
          }
          return 0;
        }
        """);

    [Fact]
    public void AParameterWhoseChecksCannotBeStated_CreditsTheClaimNothing_AndReportsNothingDeadInTheFunction()
    {
        // R9: the decisions read only `n`, and still the claim credits none
        // and the dead `n < 3` is not reported: one input whose checks the
        // domain cannot state leaves the whole domain unstated.
        var (module, fn, analysis) = BagAndCount("Quantity >= Least(0)");

        Assert.Null(OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Empty(DeadInSystem(module, fn, analysis));
    }

    [Fact]
    public void AParameterWhoseChecksReadOnlyItsFields_LeavesTheFunctionsOtherDecisionsCredited()
    {
        // R9c: the same function, with a check the domain states.
        var (module, fn, analysis) = BagAndCount("Quantity >= 0");

        Assert.Equal(
            [new OutcomeKey(13, 3, BranchSiteKind.If, 0), new OutcomeKey(13, 3, BranchSiteKind.If, 1), new OutcomeKey(14, 5, BranchSiteKind.If, 0)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Equal([(new OutcomeKey(14, 5, BranchSiteKind.If, 1), "13 14", "")], DeadInSystem(module, fn, analysis));
    }

    [Fact]
    public void InputOfAnAliasOverAnAliasALocalAliasIsNamedLike_HoldsTheDeclaredChainsChecks()
    {
        // The sweep's case: `Stock`'s base is the library's `Qty` (>= 0),
        // not `App`'s own `Qty` (>= 100), so `s < 100` is a branch a run takes
        // and `s < 0` is one no run takes.
        var (module, fn, analysis) = ParseSystem("""
            module Test.Lib

            error E {
              Bad
            }

            type Qty: Integer
              check value >= 0 rejects E.Bad
              verify "q" {
                (-1) rejects E.Bad
                (0) == 0
              }

            type Stock: Qty
            """, """
            module Test.App

            import Test.Lib { Stock }

            error F {
              Small
            }

            type Qty: Integer
              check value >= 100 rejects F.Small
              verify "q" {
                (1) rejects F.Small
                (100) == 100
              }

            pure Level(s: Stock): Integer
              verify "at least minus one" forall (s: Stock) {
                (s) >= -1
              }
            {
              if (s < 0) {
                return -2;
              }
              if (s < 100) {
                return -1;
              }
              return 0;
            }
            """);

        Assert.Equal(
            [new OutcomeKey(21, 3, BranchSiteKind.If, 0),
             new OutcomeKey(24, 3, BranchSiteKind.If, 0), new OutcomeKey(24, 3, BranchSiteKind.If, 1)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Equal([(new OutcomeKey(21, 3, BranchSiteKind.If, 1), "21", "Stock")], DeadInSystem(module, fn, analysis));
    }

    private const string OtherColorSource = """
        module Test.Other

        shape Color {
          Hue: Integer
        }
        """;

    [Fact]
    public void InputOfAUnionARecordElsewhereIsNamedLike_IsCredited()
    {
        // Review Q1: `Test.Other`'s `Color` is not this module's `Color`.
        var (module, fn, analysis) = ParseSystem(OtherColorSource, """
            module Test.App

            union Color {
              Red
              Green
            }

            pure Code(c: Color, n: Integer): Integer
              verify "never negative" forall (c: Color, n: Integer) where n >= 0 {
                (c, n) >= 0
              }
            {
              if (n > 5) {
                return 1;
              }
              return n;
            }
            """);

        Assert.Equal(
            [new OutcomeKey(13, 3, BranchSiteKind.If, 0), new OutcomeKey(13, 3, BranchSiteKind.If, 1)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
    }

    [Fact]
    public void FieldOfAUnionARecordElsewhereIsNamedLike_IsCredited_AndTheRecordsDeadBranchReported()
    {
        // Review Q1b: the same collision on a field of a shape input.
        var (module, fn, analysis) = ParseSystem(OtherColorSource, """
            module Test.App

            error E {
              Bad
            }

            union Color {
              Red
              Green
            }

            shape Pen {
              Ink: Color
              Size: Integer

              check Size >= 0 rejects E.Bad
            }

            pure Width(p: Pen): Integer
              verify "at least minus one" forall (p: Pen) {
                (p) >= -1
              }
            {
              if (p.Size > 5) {
                return 5;
              }
              if (p.Size < 0) {
                return -1;
              }
              return p.Size;
            }
            """);

        Assert.Equal(
            [new OutcomeKey(24, 3, BranchSiteKind.If, 0), new OutcomeKey(24, 3, BranchSiteKind.If, 1),
             new OutcomeKey(27, 3, BranchSiteKind.If, 0)],
            OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Equal([(new OutcomeKey(27, 3, BranchSiteKind.If, 1), "27", "Pen")], DeadInSystem(module, fn, analysis));
    }

    [Fact]
    public void BranchNoValueOfANestedShapeTakes_IsDead()
    {
        // `Box` has no check of its own; the `Bag` in it passed its check.
        Assert.Equal(
            [(new OutcomeKey(23, 3, BranchSiteKind.If, 1), "23", "Bag")],
            Dead("""
                module Test.Reach

                error E {
                  Bad
                }

                shape Bag {
                  Quantity: Integer

                  check Quantity >= 0 rejects E.Bad
                }

                shape Box {
                  Inner: Bag
                  Label: Integer
                }

                pure Size(b: Box): Integer
                  verify "at least minus one" forall (b: Box) {
                    (b) >= -1
                  }
                {
                  if (b.Inner.Quantity < 0) {
                    return -1;
                  }
                  return b.Inner.Quantity;
                }
                """).Select(d => (d.Key, string.Join(" ", d.ConditionLines), string.Join(" ", d.AliasTypes))));
    }

    [Fact]
    public void BranchNoValueOfTheEntityTakes_IsDead()
    {
        Assert.Equal(
            [(new OutcomeKey(19, 3, BranchSiteKind.If, 1), "19", "Account")],
            Dead("""
                module Test.Reach

                error E {
                  Bad
                }

                entity Account {
                  Id: Uuid
                  Balance: Integer

                  check Balance >= 0 rejects E.Bad
                }

                pure Size(a: Account): Integer
                  verify "at least minus one" forall (a: Account) {
                    (a) >= -1
                  }
                {
                  if (a.Balance < 0) {
                    return -1;
                  }
                  return a.Balance;
                }
                """).Select(d => (d.Key, string.Join(" ", d.ConditionLines), string.Join(" ", d.AliasTypes))));
    }

    [Fact]
    public void BranchNoValueOfAFieldsAliasTakes_IsDead()
    {
        // A field's alias check holds where the field is read.
        Assert.Equal(
            [(new OutcomeKey(23, 3, BranchSiteKind.If, 1), "23")],
            Dead("""
                module Test.Reach

                error E {
                  Bad
                }

                type Qty: Integer
                  check value >= 0 rejects E.Bad
                  verify "q" {
                    (-1) rejects E.Bad
                    (0) == 0
                  }

                shape Bag {
                  Quantity: Qty
                }

                pure Size(b: Bag): Integer
                  verify "at least minus one" forall (b: Bag) {
                    (b) >= -1
                  }
                {
                  if (b.Quantity < 0) {
                    return -1;
                  }
                  return b.Quantity;
                }
                """).Select(d => (d.Key, string.Join(" ", d.ConditionLines))));
    }

    [Theory]
    [InlineData("""
        return match a {
          Has(v) when v < 0 => -1
          Has(v) => v
          Empty => 0
        };
        """)]
    [InlineData("""
        return match a {
          Has(v) => if (v < 0) { -1 } else { v }
          Empty => 0
        };
        """)]
    public void DecisionOverAUnionPayload_IsNotRead_SoItIsNeitherCreditedNorDead(string body)
    {
        // A payload's alias (`Qty`) is a fact of every value; the encoder
        // does not read a payload, so it credits and kills nothing there.
        // Should it start to, this goes red: the payload's alias checks then
        // belong in the domain.
        var source = """
            module Test.Reach

            error E {
              Bad
            }

            type Qty: Integer
              check value >= 0 rejects E.Bad
              verify "q" {
                (-1) rejects E.Bad
                (0) == 0
              }

            union Amount {
              Empty
              Has(Value: Qty)
            }

            pure Size(a: Amount): Integer
              verify "at least minus one" forall (a: Amount) {
                (a) >= -1
              }
            {
            BODY
            }
            """.Replace("BODY", body, System.StringComparison.Ordinal);
        var (module, fn, analysis) = Parse(source);

        Assert.Equal([], OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Empty(Dead(source));
    }

    [Fact]
    public void DecisionOverAListElement_IsNotRead_SoItIsNeitherCreditedNorDead()
    {
        // An element's alias (`Qty`) is a fact of every element; the encoder
        // keeps elements opaque. Should it read one, this goes red.
        var source = """
            module Test.Reach

            error E {
              Bad
            }

            type Qty: Integer
              check value >= 0 rejects E.Bad
              verify "q" {
                (-1) rejects E.Bad
                (0) == 0
              }

            pure First(xs: List<Qty>): Integer
              verify "at least minus one" forall (xs: List<Qty>) where xs.Length > 0 {
                (xs) >= -1
              }
            {
              if (xs[0] < 0) {
                return -1;
              }
              return 0;
            }
            """;
        var (module, fn, analysis) = Parse(source);

        Assert.Equal([], OutcomeReachability.ReachedByClaim(fn.ForallBlocks.Single(), fn, module, analysis));
        Assert.Empty(Dead(source));
    }

    [Fact]
    public void BodyTheEncoderDoesNotRead_HasNoDeadOutcome()
    {
        // A table is outside the encoder: Z3 cannot decide its rows, so the
        // rule says nothing, even about the unreachable last row.
        Assert.Empty(Dead("""
            module Test.Reach

            pure Pick(n: Integer): Integer {
              let k = table (n) {
                (>= 0) => 1
                (< 0) => 2
                (_) => 3
              };
              if (n > n) {
                return k;
              }
              return 0;
            }
            """));
    }
}
