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
                [MutationOp.ArrowTargetSwap] = 4,
                [MutationOp.ArrowGuardEdit] = 4,
                [MutationOp.ArrowReorder] = 1,
            },
            arrowEdits.GroupBy(v => v.Variant.Op).ToDictionary(g => g.Key, g => g.Count()));
        Assert.All(arrowEdits, v => Assert.True(
            v.Outcome is MutationVariantOutcome.DistinguishedByRowFailure
                or MutationVariantOutcome.DistinguishedByAnalysis,
            $"{v.Variant.Op} {v.Variant.Original} -> {v.Variant.Replacement}: {v.Outcome}"));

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
        var weak = Source.Replace(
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
}
