using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Whole-pipeline coverage for the match-exhaustiveness-under-guards claim:
/// parse → analyze → emit → Roslyn compile → execute, from source on disk.
///
/// <para>The unit corpus in <c>ModuleVcGeneratorTests</c> calls
/// <c>TrulicParser.Parse</c> only — no semantic analysis, no binder scope from
/// a real declaration, no codegen — so every fixture there is a hand-typed AST
/// with the subject conveniently at function-parameter level. A soundness
/// defect can live entirely in the gap that harness leaves, unobservable from
/// it. These tests close it: they are the only place the claim is exercised
/// the way a user meets it.</para>
///
/// <para>The shapes here matter for a second reason. TRULIC2097 leaves a
/// guarded match to this tier wherever this tier answers it (#605), so these
/// matches, in a lambda body or out of one, get no verdict from
/// analysis.</para>
/// </summary>
public class MatchExhaustivenessPipelineTests : IDisposable
{
    private readonly string _tempDir;

    public MatchExhaustivenessPipelineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-match-vc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    private static void AssertCoverageErrors(VerifyRun run, int count)
    {
        var errors = run.Diagnostics.Where(IsErrorBesidesUntakenOutcomes).ToList();
        Assert.Equal(count, errors.Count);
        Assert.All(errors, error => Assert.Equal(DiagnosticCodes.IncompleteDecision, error.Code));
    }

    /// <summary>
    /// An error other than an untaken outcome (TRULIC3005). These fixtures pin
    /// the exhaustiveness proof's answer, and several hold a genuine gap no row
    /// can take without failing, so the rows' reach is not what they measure;
    /// the outcome obligation is <c>OutcomeObligationTests</c>'.
    /// </summary>
    private static bool IsErrorBesidesUntakenOutcomes(Diagnostic d) =>
        d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.UntakenOutcome;

    [Fact]
    public void MatchInsideALambda_IsReachable_AndReportsTheGenuineGap()
    {
        // The claim family is NOT unreachable. Analysis passes, as
        // TRULIC2097 leaves this match to the proof, and the SMT tier both
        // sees the site and finds the real gap at n == 0.
        WriteSource("live.trulic", """
            module Test.Live

            pure Keep(ns: List<Integer>, n: Integer): List<Integer>
            {
              return ns.filter(x => match n {
                _ when n > 0 => true,
                _ when n < 0 => false,
              })

              verify "keeps everything when n is positive" {
                ([1, 2], 3) == [1, 2]
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // TRULIC2097 leaves the match to the proof, so check reports no error.
        AssertCoverageErrors(run, 1);
        Assert.DoesNotContain(run.Diagnostics,
            d => string.Equals(d.Code, DiagnosticCodes.GuardedArmCannotCloseMatch, StringComparison.Ordinal));

        var matchVc = run.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void LiteralArmAndGuardedWildcard_ReportTheGapBetweenThem()
    {
        // A literal arm covers one value and the guarded wildcard covers the
        // positives, so every negative falls through. This REFUSED until
        // #897 item 10 — the tier stated the wildcard alone, so a literal was a
        // condition it could not write and the whole question declined. The
        // literal is now the equality the shared encoder writes for it.
        WriteSource("literal.trulic", """
            module Test.Literal

            pure Keep(ns: List<Integer>, n: Integer): List<Integer>
            {
              return ns.filter(x => match n {
                0 => true,
                _ when n > 0 => true,
              })

              verify "keeps everything when n is positive" {
                ([1, 2], 3) == [1, 2]
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertCoverageErrors(run, 1);
        var matchVc = run.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    /// <summary>
    /// A guarded UNION match with a real gap reports it and names the
    /// constructor, end to end.
    /// </summary>
    /// <remarks>
    /// <para>PR #1030 widened this VC to union subjects and pinned the gap
    /// direction at the generator's own altitude, because nothing could reach
    /// it: a guarded match was TRULIC2097 wherever the syntactic tier walked, a
    /// lambda was the one position it did not, and a bare variant pattern in a
    /// lambda did not lower (`deferred.md` §9). Both halves are closed now, so
    /// the claim is held where a user meets it.</para>
    /// <para>`Sensor(v)` is covered only for a positive payload and `Missing`
    /// is covered outright, so every `Sensor` with a non-positive value falls
    /// through. The row says which constructor, in the spelling an author
    /// writes, because the row is read by someone about to edit the arms.</para>
    /// </remarks>
    [Fact]
    public void GuardedUnionMatch_ReportsTheUncoveredConstructor()
    {
        WriteSource("uniongap.trulic", """
            module Test.UnionGap

            union Reading {
              Sensor(Value: Integer)
              Missing
            }

            pure CountPositive(rs: List<Reading>): Integer
            {
              return rs.filter(r => match r {
                Sensor(v) when v > 0 => true
                Missing when true => false
              }).Length

              verify "counts the positive readings" {
                ([Reading.Sensor { Value: 1 }, Reading.Missing]) == 1
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertCoverageErrors(run, 1);

        var matchVc = run.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
        Assert.Contains("Reading.Sensor", matchVc.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The same match with the missing arm restored Verifies, so the row above
    /// reads as a real gap rather than as the tier answering Failed to every
    /// guarded union match.
    /// </summary>
    [Fact]
    public void GuardedUnionMatch_ThatCoversItsDomain_Verifies()
    {
        WriteSource("unioncovered.trulic", """
            module Test.UnionCovered

            union Reading {
              Sensor(Value: Integer)
              Missing
            }

            pure CountPositive(rs: List<Reading>): Integer
            {
              return rs.filter(r => match r {
                Sensor(v) when v > 0 => true
                Sensor(v) when v <= 0 => false
                Missing when true => false
              }).Length

              verify "counts the positive readings" {
                ([Reading.Sensor { Value: 1 }, Reading.Missing]) == 1
                ([Reading.Sensor { Value: 0 }]) == 0
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => IsErrorBesidesUntakenOutcomes(d));
        var matchVc = run.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
    }

    [Fact]
    public void LiteralArmThatCompletesTheGuards_Verifies()
    {
        // The other direction, end to end: the literal is what closes the hole
        // the two guards leave at zero. Without the pattern predicate the same
        // match Refused, so this row could not be Verified by any spelling.
        WriteSource("closed.trulic", """
            module Test.Closed

            pure Keep(ns: List<Integer>, n: Integer): List<Integer>
            {
              return ns.filter(x => match n {
                0 => true,
                _ when n > 0 => true,
                _ when n < 0 => false,
              })

              verify "keeps everything when n is positive" {
                ([1, 2], 3) == [1, 2]
              }
              verify "drops everything when n is negative" {
                ([1, 2], -1) == []
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => IsErrorBesidesUntakenOutcomes(d));
        var matchVc = run.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
    }

    /// <summary>The error shows an input that no arm takes, with each value the arms and their guards read. The checks of
    /// another value do not change the verdict, and the error shows no such value.</summary>
    [Theory]
    [InlineData("kg: Integer", "match kg { n when n > 20 => 12, n when n < 20 => 5 }", "(21) == 12", "kg = 20")]
    [InlineData("kg: Integer, n: String", "match kg { n when n > 20 => 12, n when n < 20 => 5 }", "(21, \"a\") == 12", "kg = 20")]
    [InlineData("kg: Integer, n: Boolean", "match kg { n when n > 20 => 12, _ when kg < 20 || n => 5 }", "(21, true) == 12", "kg = 20, n = false")]
    [InlineData("region: Region", "match region { Domestic => 5, Abroad when false => 12 }", "(Region.Domestic) == 5", "region = Region.Abroad")]
    [InlineData("region: Region, kg: Weight", "match region { Domestic => 5, Abroad when kg > 1 => 12 }",
        "(Region.Domestic, 1) == 5", "region = Region.Abroad, kg = 1")]
    [InlineData("payment: Payment, fast: Boolean",
        "match payment { Free => 0, Paid(a) when a > 5 => 1, Paid(a) when a < 5 || fast => 2 }",
        "(Payment.Free, true) == 0", "payment = Payment.Paid { Amount: 5 }, fast = false")]
    [InlineData("order: Order, fast: Boolean", "match order { Open when fast => 0, Held(_) => 1 }", "(Order.Open, true) == 0",
        "order = Order.Open, fast = false")]
    [InlineData("order: Order, fast: Boolean", "match order { Open => 0, Held(_) when fast => 1 }", "(Order.Open, true) == 0",
        "order = Order.Held, fast = false")]
    [InlineData("parcel: Parcel, fast: Boolean", "match parcel { Item when fast => 0, Word => 1 }", "(Item { Weight: 1 }, true) == 0",
        "parcel = Parcel.Item, fast = false")]
    public void AnUncoveredInput_IsShownWithEachValueTheGuardsRead(string parameters, string decision, string row, string input)
    {
        WriteSource("gap.trulic", $$"""
            module Test.Gap

            union Region { Domestic, Abroad }

            union Payment { Free, Paid(Amount: Integer) }

            type Weight: Integer
                check value > 0 rejects NotPositive

            type Never: Integer
                check value > 0 && value < 0 rejects Unreachable

            union Order { Open, Held(Amount: Never) }

            shape Item {
                Weight: Integer
                check Weight > 0 rejects Weightless
            }

            type Word: String
                check value.contains("x") rejects Unread

            union Parcel(Item, Word)

            pure Fee({{parameters}}): Integer {
                return {{decision}}

                verify "a row" { {{row}} }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var claim = run.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal((VerificationState.Failed, $"match in `Fee` is not exhaustive: no arm matches {input}"), (claim.State, claim.Message));
        Assert.Equal(claim.Message, Assert.Single(run.Diagnostics, d => d.Code == DiagnosticCodes.IncompleteDecision).Message);
    }

    [Fact]
    public void ShadowingCollectionLambdaParameter_UsesTheElementTypeInProof()
    {
        // The subject is the lambda's `n: Decimal`, not the function's
        // `n: Integer`; 0.5 satisfies neither guard, and the row that executes
        // it reports the throw honestly. Typing the subject from `fn.Params`
        // instead of the binder's scope certified this match exhaustive — a
        // false `Verified` sitting next to its own counterexample.
        WriteSource("shadow.trulic", """
            module Test.Shadow

            pure Keep(xs: List<Decimal>, n: Integer): List<Decimal>
            {
              return xs.filter(n => match n {
                _ when n >= 1 => true,
                _ when n <= 0 => false,
              })

              verify "keeps big values" {
                ([1.50], 7) == [1.50]
              }
              verify "the fractional value has no arm" {
                ([0.50], 7) == []
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var matchVc = run.Results.Single(
            r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
        Assert.Equal(
            "match in `Keep` is not exhaustive: no arm matches n = 0.1",
            matchVc.Message);

        var row = run.Results.Single(r => r.EntryName.Contains("fractional", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, row.State);
        Assert.Contains("Non-exhaustive match", row.Message ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void PathGuardedMatch_KeepsTRULIC2097_AndNeverReachesTheProof()
    {
        // `n > 5` implies `n > 3`, so the match cannot fall through. The
        // enclosing path guard is an antecedent this tier does not encode, so
        // it would refuse the site (`ModuleVcGeneratorTests` holds that
        // refusal). TRULIC2097 therefore keeps the match (#605), in a lambda
        // body as outside one (#610), and verify stops at the check error.
        WriteSource("guarded.trulic", """
            module Test.Guarded

            pure Keep(xs: List<Integer>, n: Integer): List<Integer>
            {
              if (n > 5) {
                return xs.filter(x => match n {
                  _ when n > 3 => true,
                })
              }
              return xs

              verify "path guard makes the match total" {
                ([1, 2], 6) == [1, 2]
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertKeptByTRULIC2097(run);
    }

    [Fact]
    public void EarlyExitGuardClause_KeepsTRULIC2097_AndNeverReachesTheProof()
    {
        // The flow-sensitive sibling of the test above, and the one the lexical
        // rule missed: `site.Guards` is empty here because the narrowing is an
        // early return rather than an `else`, yet the match runs only under
        // `n > 5` and `n > 5` implies `n > 3`. The proof refuses the site as
        // the subject is read elsewhere, so TRULIC2097 keeps it, whichever
        // form the author chose.
        WriteSource("guardclause.trulic", """
            module Test.GuardClause

            pure Keep(xs: List<Integer>, n: Integer): List<Integer>
            {
              if (n <= 5) { return xs }
              return xs.filter(q => match n {
                _ when n > 3 => true,
              })

              verify "small n returns the input" {
                ([1, 2], 1) == [1, 2]
              }
              verify "large n keeps everything" {
                ([1, 2], 9) == [1, 2]
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertKeptByTRULIC2097(run);
    }

    /// <summary>TRULIC2097 refuses the match at check, so verify stops before
    /// the proof and no guard-cover row exists to contradict it.</summary>
    private static void AssertKeptByTRULIC2097(VerifyRun run)
    {
        Assert.Contains(run.Diagnostics, d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.DoesNotContain(run.Results, r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
    }

    [Fact]
    public void ConditionalCollectionReceiver_ProducesTheExactGuardObligations()
    {
        WriteSource("conditional.trulic", """
            module Probe.ConditionalObligations

            pure Total(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer>
            {
              return (flag ? left : right).filter(n => match n {
                _ when n >= 0 => true
                _ when n < 0 => false
              })

              verify "positive selection" {
                (true, [1], [2]) == [1]
              }
              verify "negative selection" {
                (false, [1], [-2]) == []
              }
            }

            pure Hole(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer>
            {
              return (flag ? left : right).filter(n => match n {
                _ when n > 0 => true
                _ when n < 0 => false
              })

              verify "positive selection" {
                (true, [1], [2]) == [1]
              }
              verify "negative selection" {
                (false, [1], [-2]) == []
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertCoverageErrors(run, 1);
        Assert.Collection(
            run.Results.OrderBy(result => result.EntryName, StringComparer.Ordinal),
            holeNegative =>
            {
                Assert.Equal("Hole_negative_selection", holeNegative.EntryName);
                Assert.Equal(ModuleVcClaim.None, holeNegative.Claim);
                Assert.Equal(VerificationState.Verified, holeNegative.State);
                Assert.Null(holeNegative.Reason);
            },
            hole =>
            {
                Assert.Equal("Hole_positive_selection", hole.EntryName);
                Assert.Equal(ModuleVcClaim.None, hole.Claim);
                Assert.Equal(VerificationState.Verified, hole.State);
                Assert.Null(hole.Reason);
            },
            totalNegative =>
            {
                Assert.Equal("Total_negative_selection", totalNegative.EntryName);
                Assert.Equal(ModuleVcClaim.None, totalNegative.Claim);
                Assert.Equal(VerificationState.Verified, totalNegative.State);
                Assert.Null(totalNegative.Reason);
            },
            total =>
            {
                Assert.Equal("Total_positive_selection", total.EntryName);
                Assert.Equal(ModuleVcClaim.None, total.Claim);
                Assert.Equal(VerificationState.Verified, total.State);
                Assert.Null(total.Reason);
            },
            holeVc =>
            {
                Assert.Equal("vc.match.Hole.20_44", holeVc.EntryName);
                Assert.Equal(ModuleVcClaim.MatchExhaustivenessUnderGuards, holeVc.Claim);
                Assert.Equal(VerificationState.Failed, holeVc.State);
                Assert.Equal(VerificationFailureReason.MatchInputUncovered, holeVc.Reason);
            },
            totalVc =>
            {
                Assert.Equal("vc.match.Total.5_44", totalVc.EntryName);
                Assert.Equal(ModuleVcClaim.MatchExhaustivenessUnderGuards, totalVc.Claim);
                Assert.Equal(VerificationState.Verified, totalVc.State);
                Assert.Null(totalVc.Reason);
            });
    }

    [Fact]
    public void MatchAndTableCollectionReceivers_ProduceTheExactGuardObligations()
    {
        WriteSource("branches.trulic", """
            module Probe.BranchObligations

            pure MatchTotal(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer>
            {
              return (match flag {
                true => left
                false => right
              }).filter(n => match n {
                _ when n >= 0 => true
                _ when n < 0 => false
              })

              verify "positive selection" {
                (true, [1], [2]) == [1]
              }
              verify "negative selection" {
                (false, [1], [-2]) == []
              }
            }

            pure MatchHole(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer>
            {
              return (match flag {
                true => left
                false => right
              }).filter(n => match n {
                _ when n > 0 => true
                _ when n < 0 => false
              })

              verify "positive selection" {
                (true, [1], [2]) == [1]
              }
              verify "negative selection" {
                (false, [1], [-2]) == []
              }
            }

            pure TableTotal(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer>
            {
              return (match (flag, flag) {
                (true, _) => left
                (false, _) => right
              }).filter(n => match n {
                _ when n >= 0 => true
                _ when n < 0 => false
              })

              verify "positive selection" {
                (true, [1], [2]) == [1]
                (false, [1], [2]) == [2]
              }
            }

            pure TableHole(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer>
            {
              return (match (flag, flag) {
                (true, _) => left
                (false, _) => right
              }).filter(n => match n {
                _ when n > 0 => true
                _ when n < 0 => false
              })

              verify "positive selection" {
                (true, [1], [2]) == [1]
                (false, [1], [2]) == [2]
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertCoverageErrors(run, 2);
        var results = run.Results.ToDictionary(result => result.EntryName, StringComparer.Ordinal);
        Assert.Equal(20, results.Count);
        AssertExact(results, "vc.table.reach.MatchTotal.6_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "vc.table.reach.MatchTotal.7_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "vc.table.reach.MatchHole.24_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "vc.table.reach.MatchHole.25_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "MatchTotal_positive_selection", VerificationState.Verified);
        AssertExact(results, "MatchTotal_negative_selection", VerificationState.Verified);
        AssertExact(results, "MatchHole_positive_selection", VerificationState.Verified);
        AssertExact(results, "MatchHole_negative_selection", VerificationState.Verified);
        AssertExact(results, "TableTotal_positive_selection_Case1", VerificationState.Verified);
        AssertExact(results, "TableTotal_positive_selection_Case2", VerificationState.Verified);
        AssertExact(results, "TableHole_positive_selection_Case1", VerificationState.Verified);
        AssertExact(results, "TableHole_positive_selection_Case2", VerificationState.Verified);
        AssertExact(results, "vc.table.reach.TableTotal.42_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "vc.table.reach.TableTotal.43_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "vc.table.reach.TableHole.58_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "vc.table.reach.TableHole.59_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "vc.match.MatchTotal.8_18", VerificationState.Verified,
            ModuleVcClaim.MatchExhaustivenessUnderGuards);
        AssertExact(results, "vc.match.MatchHole.26_18", VerificationState.Failed,
            ModuleVcClaim.MatchExhaustivenessUnderGuards,
            VerificationFailureReason.MatchInputUncovered);
        AssertExact(results, "vc.match.TableTotal.44_18", VerificationState.Verified,
            ModuleVcClaim.MatchExhaustivenessUnderGuards);
        AssertExact(results, "vc.match.TableHole.60_18", VerificationState.Failed,
            ModuleVcClaim.MatchExhaustivenessUnderGuards,
            VerificationFailureReason.MatchInputUncovered);

        static void AssertExact(
            IReadOnlyDictionary<string, VerificationResult> results,
            string name,
            VerificationState state,
            ModuleVcClaim claim = ModuleVcClaim.None,
            VerificationFailureReason? reason = null)
        {
            var result = results[name];
            Assert.Equal(state, result.State);
            Assert.Equal(claim, result.Claim);
            Assert.Equal(reason, result.Reason);
        }
    }

    [Fact]
    public void WithAndMixedNumericListReceivers_ProduceTheExactGuardObligations()
    {
        WriteSource("with.trulic", """
            module Probe.WithObligations

            shape Holder { Items: List<Integer> }

            pure WithTotal(holder: Holder, left: List<Integer>): List<Integer>
            {
              return (holder with { Items: left }).Items.filter(n => match n {
                _ when n >= 0 => true
                _ when n < 0 => false
              })

              verify "positive selection" { (Holder { Items: [9] }, [1]) == [1] }
            }

            pure WithHole(holder: Holder, left: List<Integer>): List<Integer>
            {
              return (holder with { Items: left }).Items.filter(n => match n {
                _ when n > 0 => true
                _ when n < 0 => false
              })

              verify "positive selection" { (Holder { Items: [9] }, [1]) == [1] }
            }
            """);
        WriteSource("mixed.trulic", """
            module Probe.MixedListObligations

            pure MixedTotal(whole: Integer, part: Decimal): List<Decimal>
            {
              return [whole, part].filter(n => match n {
                _ when n >= 0.0 => true
                _ when n < 0.0 => false
              })

              verify "positive selection" { (1, 2.5) == [1.0, 2.5] }
            }

            pure MixedHole(whole: Integer, part: Decimal): List<Decimal>
            {
              return [whole, part].filter(n => match n {
                _ when n > 0.0 => true
                _ when n < 0.0 => false
              })

              verify "positive selection" { (1, 2.5) == [1.0, 2.5] }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertCoverageErrors(run, 2);
        var results = run.Results.ToDictionary(result => result.EntryName, StringComparer.Ordinal);
        Assert.Equal(8, results.Count);
        foreach (var ordinary in new[]
                 {
                     "WithTotal_positive_selection", "WithHole_positive_selection",
                     "MixedTotal_positive_selection", "MixedHole_positive_selection",
                 })
            AssertExact(ordinary, VerificationState.Verified);
        AssertExact("vc.match.WithTotal.7_58", VerificationState.Verified,
            ModuleVcClaim.MatchExhaustivenessUnderGuards);
        AssertExact("vc.match.WithHole.17_58", VerificationState.Failed,
            ModuleVcClaim.MatchExhaustivenessUnderGuards,
            VerificationFailureReason.MatchInputUncovered);
        AssertExact("vc.match.MixedTotal.5_36", VerificationState.Verified,
            ModuleVcClaim.MatchExhaustivenessUnderGuards);
        AssertExact("vc.match.MixedHole.15_36", VerificationState.Failed,
            ModuleVcClaim.MatchExhaustivenessUnderGuards,
            VerificationFailureReason.MatchInputUncovered);

        void AssertExact(
            string name,
            VerificationState state,
            ModuleVcClaim claim = ModuleVcClaim.None,
            VerificationFailureReason? reason = null)
        {
            var result = results[name];
            Assert.Equal(state, result.State);
            Assert.Equal(claim, result.Claim);
            Assert.Equal(reason, result.Reason);
        }
    }

    /// <summary>
    /// An explicit list target selects the elements' conversion: at
    /// <c>List&lt;Positive&gt;</c> each element lands as a <c>Positive</c>, at
    /// <c>List&lt;Integer&gt;</c> it stays a base value. The constant <c>0</c>
    /// fails <c>Positive</c>'s check on every path, so the build reports it
    /// (TRULIC2173, #751) where the row once threw at run time; the base list
    /// holds it and the row passes.
    /// </summary>
    [Fact]
    public void ExplicitListTargets_SelectAliasValidationOrBaseValues()
    {
        WriteSource("Alias.trulic", """
            module Probe.ListConstrainedAlias

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            pure Check(q: Positive): Integer
            {
              let items: List<Positive> = [0, q]
              return items.Length

              verify "invalid alias element" { (2) == 2 }
            }
            """);
        WriteSource("Base.trulic", """
            module Probe.ListConstrainedBase

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            pure Check(q: Positive): Integer
            {
              let items: List<Integer> = [0, q]
              return items.Length

              verify "base elements" { (2) == 2 }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var error = Assert.Single(run.Diagnostics, diagnostic =>
            IsErrorBesidesUntakenOutcomes(diagnostic));
        Assert.Equal(DiagnosticCodes.SureLandingFailure, error.Code);
        Assert.Equal((8, 32), (error.Location.Line, error.Location.Column));
        Assert.Contains("0 is not a valid Positive", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(run.Results, result =>
            result.EntryName == "Check_base_elements" && result.State != VerificationState.Verified);
    }

    /// <summary>
    /// A row that names its inputs blames the one that fails to land, not a
    /// valid constant named before it: `good: 1` is a valid <c>Positive</c>,
    /// and `bad: MakeInvalid()` is the input that fails on every run.
    /// </summary>
    [Fact]
    public void ANamedRowInputThatFailsToLand_IsTheOneBlamed()
    {
        WriteSource("Named.trulic", """
            module Probe.NamedLanding

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            pure MakeInvalid(): Integer
            {
              return 0

              verify "zero" { () == 0 }
            }

            pure Sum(good: Positive, bad: Positive): Integer
            {
              return good + bad

              verify "named" { (good: 1, bad: MakeInvalid()) == 1 }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var error = Assert.Single(run.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.SureLandingFailure);
        Assert.StartsWith("`Sum_named` passes `MakeInvalid()` as `bad`, which is not a valid Positive", error.Message, StringComparison.Ordinal);
        Assert.Equal((17, 35), (error.Location.Line, error.Location.Column));
    }

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
