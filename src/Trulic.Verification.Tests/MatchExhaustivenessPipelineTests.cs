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
/// <para>The shapes here matter for a second reason. <c>TransitionAnalyzer</c>'s
/// own match collector has no <c>LambdaExpr</c> case while
/// <c>BoundSites.Visit</c> does, so a match inside a lambda is invisible to
/// TRULIC2097 and visible to this tier. That makes lambda-nested matches the
/// family's only live inputs — and the position where its answer is least
/// corroborated by the syntactic tier.</para>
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

    [Fact]
    public void MatchInsideALambda_IsReachable_AndReportsTheGenuineGap()
    {
        // The claim family is NOT unreachable. `compile check` passes — the
        // syntactic tier never walks into the lambda — and the SMT tier both
        // sees the site and finds the real gap at n == 0.
        WriteSource("live.trulic", """
            module Test.Live

            pure Keep(ns: List<Integer>, n: Integer): List<Integer>
              verify "keeps everything when n is positive" {
                ([1, 2], 3) == [1, 2]
              }
            {
              return ns.filter(x => match n {
                _ when n > 0 => true,
                _ when n < 0 => false,
              });
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // No compile-time diagnostic reaches this position at all.
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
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
              verify "keeps everything when n is positive" {
                ([1, 2], 3) == [1, 2]
              }
            {
              return ns.filter(x => match n {
                0 => true,
                _ when n > 0 => true,
              });
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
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
    /// it: a guarded match is TRULIC2097 wherever the syntactic tier walks, a
    /// lambda is the one position it does not, and a bare variant pattern in a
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
              verify "counts the positive readings" {
                ([Reading.Sensor { Value: 1 }, Reading.Missing]) == 1
              }
            {
              return rs.filter(r => match r {
                Sensor(v) when v > 0 => true
                Missing when true => false
              }).length;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // The program compiles and runs: the gap is a VERIFICATION verdict, not
        // a build failure, which is what makes the row worth reading.
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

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
              verify "counts the positive readings" {
                ([Reading.Sensor { Value: 1 }, Reading.Missing]) == 1
                ([Reading.Sensor { Value: 0 }]) == 0
              }
            {
              return rs.filter(r => match r {
                Sensor(v) when v > 0 => true
                Sensor(v) when v <= 0 => false
                Missing when true => false
              }).length;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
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
              verify "keeps everything when n is positive" {
                ([1, 2], 3) == [1, 2]
              }
              verify "drops everything when n is negative" {
                ([1, 2], -1) == []
              }
            {
              return ns.filter(x => match n {
                0 => true,
                _ when n > 0 => true,
                _ when n < 0 => false,
              });
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var matchVc = run.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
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
              verify "keeps big values" {
                ([1.50], 7) == [1.50]
              }
              verify "the fractional value has no arm" {
                ([0.50], 7) == []
              }
            {
              return xs.filter(n => match n {
                _ when n >= 1 => true,
                _ when n <= 0 => false,
              });
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var matchVc = run.Results.Single(
            r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
        Assert.Equal(
            "match in `Keep` has uncovered input under guards (subject: Decimal)",
            matchVc.Message);

        var row = run.Results.Single(r => r.EntryName.Contains("fractional", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, row.State);
        Assert.Contains("Non-exhaustive match", row.Message ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void PathGuardedMatch_DoesNotTurnACorrectProgramRed()
    {
        // `n > 5` implies `n > 3`, so the match cannot fall through. The
        // enclosing path guard is an antecedent this tier does not encode;
        // answering without it reported an uncovered input and failed the
        // build of a correct program.
        WriteSource("guarded.trulic", """
            module Test.Guarded

            pure Keep(xs: List<Integer>, n: Integer): List<Integer>
              verify "path guard makes the match total" {
                ([1, 2], 6) == [1, 2]
              }
            {
              if (n > 5) {
                return xs.filter(x => match n {
                  _ when n > 3 => true,
                });
              }
              return xs;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var matchVc = run.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Refused, matchVc.State);
        Assert.Contains("under a path guard", matchVc.Message ?? "", StringComparison.Ordinal);

        // Refused is not a build failure; the program stays green.
        Assert.DoesNotContain(run.Results, r => r.State == VerificationState.Failed);
        Assert.False(run.HasFailures);
    }

    [Fact]
    public void EarlyExitGuardClause_DoesNotTurnACorrectProgramRed()
    {
        // The flow-sensitive sibling of the test above, and the one the lexical
        // rule missed: `site.Guards` is empty here because the narrowing is an
        // early return rather than an `else`, yet the match runs only under
        // `n > 5` and `n > 5` implies `n > 3`. Guard clauses are an ordinary
        // idiom, so the tier's verdict must not depend on which form the author
        // chose.
        WriteSource("guardclause.trulic", """
            module Test.GuardClause

            pure Keep(xs: List<Integer>, n: Integer): List<Integer>
              verify "small n returns the input" {
                ([1, 2], 1) == [1, 2]
              }
              verify "large n keeps everything" {
                ([1, 2], 9) == [1, 2]
              }
            {
              if (n <= 5) { return xs; }
              return xs.filter(q => match n {
                _ when n > 3 => true,
              });
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var matchVc = run.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Refused, matchVc.State);
        Assert.Contains("referenced elsewhere", matchVc.Message ?? "", StringComparison.Ordinal);

        Assert.DoesNotContain(run.Results, r => r.State == VerificationState.Failed);
        Assert.False(run.HasFailures);
    }

    [Fact]
    public void ConditionalCollectionReceiver_ProducesTheExactGuardObligations()
    {
        WriteSource("conditional.trulic", """
            module Probe.ConditionalObligations

            pure Total(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer>
              verify "positive selection" {
                (true, [1], [2]) == [1]
              }
              verify "negative selection" {
                (false, [1], [-2]) == []
              }
            {
              return (if (flag) { left } else { right }).filter(n => match n {
                _ when n >= 0 => true
                _ when n < 0 => false
              });
            }

            pure Hole(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer>
              verify "positive selection" {
                (true, [1], [2]) == [1]
              }
              verify "negative selection" {
                (false, [1], [-2]) == []
              }
            {
              return (if (flag) { left } else { right }).filter(n => match n {
                _ when n > 0 => true
                _ when n < 0 => false
              });
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, diagnostic =>
            diagnostic.Severity == DiagnosticSeverity.Error);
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
                Assert.Equal("vc.match.Hole.25_58", holeVc.EntryName);
                Assert.Equal(ModuleVcClaim.MatchExhaustivenessUnderGuards, holeVc.Claim);
                Assert.Equal(VerificationState.Failed, holeVc.State);
                Assert.Equal(VerificationFailureReason.MatchInputUncovered, holeVc.Reason);
            },
            totalVc =>
            {
                Assert.Equal("vc.match.Total.11_58", totalVc.EntryName);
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
              verify "positive selection" {
                (true, [1], [2]) == [1]
              }
              verify "negative selection" {
                (false, [1], [-2]) == []
              }
            {
              return (match flag {
                true => left
                false => right
              }).filter(n => match n {
                _ when n >= 0 => true
                _ when n < 0 => false
              });
            }

            pure MatchHole(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer>
              verify "positive selection" {
                (true, [1], [2]) == [1]
              }
              verify "negative selection" {
                (false, [1], [-2]) == []
              }
            {
              return (match flag {
                true => left
                false => right
              }).filter(n => match n {
                _ when n > 0 => true
                _ when n < 0 => false
              });
            }

            pure TableTotal(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer>
              verify "positive selection" {
                (true, [1], [2]) == [1]
                (false, [1], [2]) == [2]
              }
            {
              return (table (flag) {
                (true) => left
                (false) => right
              }).filter(n => match n {
                _ when n >= 0 => true
                _ when n < 0 => false
              });
            }

            pure TableHole(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer>
              verify "positive selection" {
                (true, [1], [2]) == [1]
                (false, [1], [2]) == [2]
              }
            {
              return (table (flag) {
                (true) => left
                (false) => right
              }).filter(n => match n {
                _ when n > 0 => true
                _ when n < 0 => false
              });
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, diagnostic =>
            diagnostic.Severity == DiagnosticSeverity.Error);
        var results = run.Results.ToDictionary(result => result.EntryName, StringComparer.Ordinal);
        Assert.Equal(16, results.Count);
        AssertExact(results, "MatchTotal_positive_selection", VerificationState.Verified);
        AssertExact(results, "MatchTotal_negative_selection", VerificationState.Verified);
        AssertExact(results, "MatchHole_positive_selection", VerificationState.Verified);
        AssertExact(results, "MatchHole_negative_selection", VerificationState.Verified);
        AssertExact(results, "TableTotal_positive_selection_Case1", VerificationState.Verified);
        AssertExact(results, "TableTotal_positive_selection_Case2", VerificationState.Verified);
        AssertExact(results, "TableHole_positive_selection_Case1", VerificationState.Verified);
        AssertExact(results, "TableHole_positive_selection_Case2", VerificationState.Verified);
        AssertExact(results, "vc.table.reach.TableTotal.44_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "vc.table.reach.TableTotal.45_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "vc.table.reach.TableHole.59_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "vc.table.reach.TableHole.60_5", VerificationState.Verified,
            ModuleVcClaim.DecisionTableReachability);
        AssertExact(results, "vc.match.MatchTotal.14_18", VerificationState.Verified,
            ModuleVcClaim.MatchExhaustivenessUnderGuards);
        AssertExact(results, "vc.match.MatchHole.31_18", VerificationState.Failed,
            ModuleVcClaim.MatchExhaustivenessUnderGuards,
            VerificationFailureReason.MatchInputUncovered);
        AssertExact(results, "vc.match.TableTotal.46_18", VerificationState.Verified,
            ModuleVcClaim.MatchExhaustivenessUnderGuards);
        AssertExact(results, "vc.match.TableHole.61_18", VerificationState.Failed,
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
              verify "positive selection" { (Holder { Items: [9] }, [1]) == [1] }
            {
              return (holder with { Items: left }).Items.filter(n => match n {
                _ when n >= 0 => true
                _ when n < 0 => false
              });
            }

            pure WithHole(holder: Holder, left: List<Integer>): List<Integer>
              verify "positive selection" { (Holder { Items: [9] }, [1]) == [1] }
            {
              return (holder with { Items: left }).Items.filter(n => match n {
                _ when n > 0 => true
                _ when n < 0 => false
              });
            }
            """);
        WriteSource("mixed.trulic", """
            module Probe.MixedListObligations

            pure MixedTotal(whole: Integer, part: Decimal): List<Decimal>
              verify "positive selection" { (1, 2.5) == [1.0, 2.5] }
            {
              return [whole, part].filter(n => match n {
                _ when n >= 0.0 => true
                _ when n < 0.0 => false
              });
            }

            pure MixedHole(whole: Integer, part: Decimal): List<Decimal>
              verify "positive selection" { (1, 2.5) == [1.0, 2.5] }
            {
              return [whole, part].filter(n => match n {
                _ when n > 0.0 => true
                _ when n < 0.0 => false
              });
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, diagnostic =>
            diagnostic.Severity == DiagnosticSeverity.Error);
        var results = run.Results.ToDictionary(result => result.EntryName, StringComparer.Ordinal);
        Assert.Equal(8, results.Count);
        foreach (var ordinary in new[]
                 {
                     "WithTotal_positive_selection", "WithHole_positive_selection",
                     "MixedTotal_positive_selection", "MixedHole_positive_selection",
                 })
            AssertExact(ordinary, VerificationState.Verified);
        AssertExact("vc.match.WithTotal.8_58", VerificationState.Verified,
            ModuleVcClaim.MatchExhaustivenessUnderGuards);
        AssertExact("vc.match.WithHole.17_58", VerificationState.Failed,
            ModuleVcClaim.MatchExhaustivenessUnderGuards,
            VerificationFailureReason.MatchInputUncovered);
        AssertExact("vc.match.MixedTotal.6_36", VerificationState.Verified,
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

    [Fact]
    public void ExplicitListTargets_SelectAliasValidationOrBaseValues()
    {
        WriteSource("Alias.trulic", """
            module Probe.ListConstrainedAlias

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            pure Check(q: Positive): Integer
              verify "invalid alias element" { (2) == 2 }
            {
              let items: List<Positive> = [0, q];
              return items.length;
            }
            """);
        WriteSource("Base.trulic", """
            module Probe.ListConstrainedBase

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            pure Check(q: Positive): Integer
              verify "base elements" { (2) == 2 }
            {
              let items: List<Integer> = [0, q];
              return items.length;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, diagnostic =>
            diagnostic.Severity == DiagnosticSeverity.Error);
        var results = run.Results
            .OrderBy(result => Path.GetFileName(result.SourceFile), StringComparer.Ordinal)
            .ThenBy(result => result.EntryName, StringComparer.Ordinal)
            .ToList();
        Assert.Collection(
            results,
            alias =>
            {
                Assert.Equal("Check_invalid_alias_element", alias.EntryName);
                Assert.Equal(VerificationState.Unverified, alias.State);
                Assert.Equal("Value '0' is not a valid Positive (Parameter 'value')", alias.Message);
                Assert.Equal((7, 36), (alias.Line, alias.Column));
                Assert.Equal(ModuleVcClaim.None, alias.Claim);
            },
            aliasCheck => AssertAliasCheck(aliasCheck, "Alias.trulic"),
            @base =>
            {
                Assert.Equal("Check_base_elements", @base.EntryName);
                Assert.Equal(VerificationState.Verified, @base.State);
                Assert.Null(@base.Message);
                Assert.Equal((7, 28), (@base.Line, @base.Column));
                Assert.Equal(ModuleVcClaim.None, @base.Claim);
            },
            baseCheck => AssertAliasCheck(baseCheck, "Base.trulic"));

        static void AssertAliasCheck(VerificationResult result, string file)
        {
            Assert.Equal(file, Path.GetFileName(result.SourceFile));
            Assert.Equal("vc.check.Positive", result.EntryName);
            Assert.Equal(VerificationState.Verified, result.State);
            Assert.Equal((3, 1), (result.Line, result.Column));
            Assert.Equal(ModuleVcClaim.CheckSatisfiability, result.Claim);
            Assert.Null(result.Reason);
        }
    }

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
