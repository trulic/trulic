using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// The arrow operators (#744) through the real runner: a swapped target, a
/// dropped or negated guard and a reordered chain each run against the
/// transitions block's verify rows, and the rows a guarded transition owes
/// (one per distinct target, a <c>rejects</c> row for its <c>otherwise</c>)
/// tell every one of them apart.
/// </summary>
public sealed class ArrowMutationRunnerTests : IDisposable
{
    private readonly string _tempDir;

    public ArrowMutationRunnerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-arrowmut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string Source = """
        module Probe.ArrowMutation

        union FailureReason {
          Transient
          Permanent
        }

        error JobError {
          GaveUp
        }

        union Job {
          Candidate
          Failed
          Manual
          Deleted

          transitions {
            Fail(reason: FailureReason, attempts: Integer) {
              Candidate => Manual when reason == Permanent || attempts >= 3
              Candidate => Failed
            }
            Retry(attempts: Integer) {
              Failed => Candidate when attempts < 3
              otherwise rejects JobError.GaveUp
            }
            Succeed: Candidate => Deleted

            verify "fail" {
              Fail(Candidate, Permanent, 1) == Manual
              Fail(Candidate, Transient, 3) == Manual
              Fail(Candidate, Transient, 2) == Failed
            }
            verify "retry" {
              Retry(Failed, 2) == Candidate
              Retry(Failed, 3) rejects JobError.GaveUp
            }
            verify "succeed" {
              Succeed(Candidate) == Deleted
            }
          }
        }
        """;

    [Fact]
    public void EveryArrowEdit_IsToldApartByTheRowsTheChainOwes()
    {
        var path = Path.Combine(_tempDir, "arrows.trulic");
        File.WriteAllText(path, Source);
        var baseline = MutationBaseline.Run([path]);
        Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");

        using var runner = new MutationRunner();
        var report = runner.Run(baseline.Value);

        var arrowEdits = report.Variants
            .Where(v => v.Variant.Op is MutationOp.ArrowTargetSwap or MutationOp.ArrowGuardEdit
                or MutationOp.ArrowReorder)
            .ToList();
        Assert.Equal(
            new Dictionary<MutationOp, int>
            {
                [MutationOp.ArrowTargetSwap] = 3,
                [MutationOp.ArrowGuardEdit] = 4,
                [MutationOp.ArrowReorder] = 1,
            },
            arrowEdits.GroupBy(v => v.Variant.Op).ToDictionary(g => g.Key, g => g.Count()));
        // Each target swap, pinned to the gate that tells it apart (#744 N5).
        // A swap that leaves a guarded chain with a target no row ends in is
        // refused before it runs (TRULIC3001, the row the chain owes); a swap
        // the owed rows already cover runs and fails a row. `Succeed:
        // Candidate => Deleted` is a plain arrow, whose target is not stepped;
        // `Candidate => Failed` is plain too, but an arm of Fail's guarded
        // chain, so it is.
        Assert.Equal(
            """
            Candidate => Manual when reason == Permanent || attempts >= 3 -> Candidate => Deleted when reason == Permanent || attempts >= 3: DistinguishedByAnalysis
            Candidate => Failed -> Candidate => Manual: DistinguishedByRowFailure
            Failed => Candidate when attempts < 3 -> Failed => Failed when attempts < 3: DistinguishedByAnalysis
            """,
            string.Join("\n", arrowEdits
                .Where(v => v.Variant.Op == MutationOp.ArrowTargetSwap)
                .Select(v => $"{v.Variant.Original} -> {v.Variant.Replacement}: {v.Outcome}")),
            ignoreLineEndingDifferences: true);

        // The reorder and the dropped guard run: the rows, not the type system,
        // catch them.
        Assert.Equal(
            MutationVariantOutcome.DistinguishedByRowFailure,
            arrowEdits.Single(v => v.Variant.Op == MutationOp.ArrowReorder).Outcome);
        Assert.All(
            arrowEdits.Where(v => v.Variant.Op == MutationOp.ArrowGuardEdit),
            v => Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, v.Outcome));
        Assert.Equal(0, report.IndistinguishableCount);
    }

    [Fact]
    public void AnArrowNoRowTakes_SurvivesItsTargetSwap()
    {
        // A new first arrow to Failed for `attempts == 0`. The chain owes one
        // Failed row, and the unguarded last arrow already pays it, so no row
        // takes the new arrow: its reorder and its target swap survive, and
        // the gate reports them (in run order, by where the edit starts).
        var weak = Source.ReplaceLineEndings("\n").Replace(
            "      Candidate => Manual when reason == Permanent || attempts >= 3\n",
            "      Candidate => Failed when attempts == 0\n"
                + "      Candidate => Manual when reason == Permanent || attempts >= 3\n",
            StringComparison.Ordinal);
        Assert.NotEqual(Source, weak);
        var path = Path.Combine(_tempDir, "weak.trulic");
        File.WriteAllText(path, weak);
        var baseline = MutationBaseline.Run([path]);
        Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");

        using var runner = new MutationRunner();
        var report = runner.Run(baseline.Value);

        var survivors = report.Variants
            .Where(v => v.Outcome == MutationVariantOutcome.Indistinguishable)
            .Select(v => $"{v.Variant.Op} {v.Variant.Original} -> {v.Variant.Replacement}")
            .ToList();
        Assert.Equal(
            [
                "ArrowReorder Candidate => Failed when attempts == 0; Candidate => Manual when reason == Permanent || attempts >= 3 -> "
                    + "Candidate => Manual when reason == Permanent || attempts >= 3; Candidate => Failed when attempts == 0",
                "ArrowTargetSwap Candidate => Failed when attempts == 0 -> Candidate => Manual when attempts == 0",
            ],
            survivors);
    }

    [Fact]
    public void AGuardEditOnlyATransitionClaimSees_IsDistinguishedByTheProofTier()
    {
        // The rows sit off the boundary of `attempts >= 3`, and the block's
        // forall claim pins `attempts == 3`. `>=` to `>` passes every row, so
        // only a rerun of the transition claim tells it apart (#744 D4).
        var path = Path.Combine(_tempDir, "claimed.trulic");
        File.WriteAllText(path, """
            module Probe.ArrowClaim

            union Job {
              Candidate
              Failed

              transitions {
                Fail(attempts: Integer) {
                  Candidate => Failed when attempts >= 3
                  Candidate => Candidate
                }

                verify "fail" {
                  Fail(Candidate, 5) == Failed
                  Fail(Candidate, 0) == Candidate
                }
                verify "three attempts fail" forall (state, attempts) where attempts == 3 {
                  Fail(state, attempts) == Failed
                }
              }
            }
            """);
        var baseline = MutationBaseline.Run([path]);
        Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
        Assert.Contains(baseline.Value.Results, r =>
            r.EntryName == "forall_Job_three_attempts_fail" && r.State == Trulic.Verification.VerificationState.Verified);

        using var runner = new MutationRunner();
        static MutationVariantResult Swap(MutationRunReport report) => Assert.Single(report.Variants,
            v => v.Variant.Op == MutationOp.RelationalSwap && v.Variant.Original == ">=" && v.Variant.Replacement == ">");

        Assert.Equal(MutationVariantOutcome.Indistinguishable, Swap(runner.Run(baseline.Value)).Outcome);
        Assert.Equal(
            MutationVariantOutcome.DistinguishedByProof,
            Swap(runner.Run(baseline.Value, new MutationRunOptions { IncludeProofTier = true })).Outcome);
    }
    [Fact]
    public void ADecoratingClause_OnATwoArrowTransition_IsKilledByARowThroughEitherArrow()
    {
        // #744 F3: the shape's `check` stands on both arrows of the union's
        // `Fail`, and its rows go through the second arrow only. The variant
        // that swaps `==` edits every copy, so the row rejecting
        // `WrongAmount` kills it.
        var path = Path.Combine(_tempDir, "decorated.trulic");
        File.WriteAllText(path, """
            module Probe.Decorated

            error DeleteError {
              WrongAmount
            }

            union FailureReason {
              Transient
              Permanent
            }

            union DeletionStatus {
              DeletionCandidate
              Failed
              NeedsManualDeletion

              transitions {
                Fail(reason: FailureReason, attempts: Integer) {
                  DeletionCandidate => NeedsManualDeletion when reason == Permanent || attempts >= 3
                  DeletionCandidate => Failed
                }

                verify "fail" {
                  Fail(DeletionCandidate, FailureReason.Permanent, 1) == NeedsManualDeletion
                  Fail(DeletionCandidate, FailureReason.Transient, 3) == NeedsManualDeletion
                  Fail(DeletionCandidate, FailureReason.Transient, 1) == Failed
                }
              }
            }

            shape Record {
              Status: DeletionStatus
              Total: Integer
              Billed: Integer

              example Candidate {
                Status: DeletionStatus.DeletionCandidate
                Total: 5
                Billed: 0
              }

              transitions on Status {
                Fail(amount: Integer)
                  check amount == Total rejects DeleteError.WrongAmount
                  with { Billed: amount }

                verify "fail" {
                  Fail(Record.Candidate, FailureReason.Transient, 1, 5) is { Status: DeletionStatus.Failed, Billed: 5 }
                  Fail(Record.Candidate, FailureReason.Transient, 1, 4) rejects DeleteError.WrongAmount
                }
              }
            }
            """);
        var baseline = MutationBaseline.Run([path]);
        Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");

        using var runner = new MutationRunner();
        var report = runner.Run(baseline.Value);
        var swap = Assert.Single(report.Variants, v =>
            v.Variant.TargetFqn == "Probe.Decorated.Record" && v.Variant.Op == MutationOp.RelationalSwap);
        Assert.Equal("==", swap.Variant.Original);
        Assert.NotEqual(MutationVariantOutcome.Indistinguishable, swap.Outcome);
    }
}
