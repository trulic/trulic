using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A universal claim and a mutant's equivalence read the result of a decision table as they read a <c>match</c>: the
/// first row whose cells all hold gives the result (#1439).
/// </summary>
public sealed class DecisionResultProofTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "trulic-decision-proof-" + Guid.NewGuid().ToString("N"));

    public DecisionResultProofTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private static string Pause(string form, string whenActive, string claims) => $$"""
        module Example.Pause

        pure MayPause(ended: Boolean): Boolean
        {
          return {{(form == "table"
              ? $"match (ended, ended) {{\n    (false, _) => {whenActive}\n    (true, _) => true\n  }}"
              : $"match ended {{\n    false => {whenActive}\n    true => true\n  }}")}}

          verify "both schedules" {
            (false) == {{whenActive}}
            (true) == true
          }
          {{claims}}
        }
        """;

    [Theory]
    [InlineData("table")]
    [InlineData("match")]
    public void ABooleanDecision_ProvesClaimsOverEachInputAndBoth(string form)
    {
        var run = Verify(Pause(form, "false", """
            verify "an active schedule never pauses" forall (ended) where ended == false {
                (ended) == false
              }
              verify "an ended schedule pauses" forall (ended) where ended == true {
                (ended) == true
              }
              verify "either schedule" forall (ended) {
                (ended) == ended
              }
            """));

        var claims = Claims(run);
        Assert.Equal(3, claims.Count);
        Assert.All(claims, claim => Assert.Equal(VerificationState.Verified, claim.State));
    }

    [Theory]
    [InlineData("table")]
    [InlineData("match")]
    public void AChangedFirstResult_FailsWithACounterExampleThatFailsWhenRun(string form)
    {
        var run = Verify(Pause(form, "true", """
            verify "an active schedule never pauses" forall (ended) where ended == false {
                (ended) == false
              }
            """));

        var claim = Assert.Single(Claims(run));
        Assert.Equal(VerificationState.Failed, claim.State);
        Assert.Equal("counter-example: ended = false", claim.Message?[(claim.Message.IndexOf("counter-example", StringComparison.Ordinal))..]);
        Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
    }

    [Theory]
    [InlineData("table")]
    [InlineData("match")]
    public void AClaimOverNoInput_IsAnEmptyDomain_NotAProof(string form)
    {
        var run = Verify(Pause(form, "false", """
            verify "no schedule" forall (ended) where ended == false && ended == true {
                (ended) == false
              }
            """));

        var claim = Assert.Single(Claims(run));
        Assert.Equal(VerificationState.Unverified, claim.State);
        Assert.Equal(CrossCheckKind.EmptyDomain, claim.CrossCheck?.Kind);
    }

    private static string Fee(string form, int first) => $$"""
        module Audit.Bands

        pure Fee(rush: Boolean, kg: Integer): Integer
        {
          return {{(form == "table"
              ? $"match (rush, kg) {{\n    (true, _) => {first}\n    (_, <= 20) => 5\n    (_, _) => 12\n  }}"
              : $"match rush {{\n    true => {first}\n    false => kg <= 20 ? 5 : 12\n  }}")}}

          verify "rates" {
            (true, 20) == {{first}}
            (false, 20) == 5
            (false, 21) == 12
          }
          verify "rush" forall (kg) {
            (true, kg) == 15
          }
          verify "the first row wins where two rows hold" forall (kg) where kg <= 20 {
            (true, kg) == 15
          }
        }
        """;

    [Theory]
    [InlineData("table", 15, VerificationState.Verified)]
    [InlineData("match", 15, VerificationState.Verified)]
    [InlineData("table", 16, VerificationState.Failed)]
    [InlineData("match", 16, VerificationState.Failed)]
    public void ATwoColumnDecision_TakesTheFirstRowThatHolds(string form, int first, VerificationState expected)
    {
        var claims = Claims(Verify(Fee(form, first)));

        Assert.Equal(2, claims.Count);
        Assert.All(claims, claim => Assert.Equal(expected, claim.State));
        if (expected == VerificationState.Failed)
            Assert.All(claims, claim => Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind));
    }

    [Theory]
    [InlineData("table")]
    [InlineData("match")]
    public void RowsOverEachCaseOfAUnion_CloseIt(string form)
    {
        var run = Verify($$"""
            module Audit.Pay

            union Status {
              Draft
              Paid
              Sent
            }

            pure Ready(s: Status, rush: Boolean): Boolean
            {
              return {{(form == "table"
                  ? "match (s, rush) {\n    (Draft, _) => false\n    (Paid, _) => true\n    (Sent, _) => true\n  }"
                  : "match s {\n    Draft => false\n    Paid => true\n    Sent => true\n  }")}}

              verify "three" {
                (Status.Draft, true) == false
                (Status.Paid, false) == true
                (Status.Sent, false) == true
              }
              verify "a draft is never ready" forall (rush) {
                (Status.Draft, rush) == false
              }
            }
            """);

        Assert.Equal(VerificationState.Verified, Assert.Single(Claims(run)).State);
    }

    [Fact]
    public void RowsThatLeaveAnInputUntaken_RefuseTheClaim_AndCoverageNamesTheInput()
    {
        var run = Verify("""
            module Audit.Gap

            pure Fee(kg: Integer): Integer
            {
              return match (kg, kg) {
                (< 0, _) => 1
                (> 0, _) => 2
              }

              verify "rates" {
                (-1) == 1
                (1) == 2
              }
              verify "negative" forall (kg) where kg < 0 {
                (kg) == 1
              }
            }
            """);

        var claim = Assert.Single(Claims(run));
        Assert.Equal(VerificationState.Unverified, claim.State);
        Assert.Contains("table rows do not close the inputs' domain", claim.Message, StringComparison.Ordinal);
        var coverage = Assert.Single(run.Results, r => r.EntryName.StartsWith("vc.table.coverage.", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Failed, coverage.State);
        Assert.Contains("kg = 0", coverage.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARowOnlyAClaimReaches_StaysCredited_OnAWarmBuild()
    {
        // The row for an ended schedule has no verify row; the proven claim is its evidence, cold and from the cache.
        var file = Path.Combine(_directory, "Pause.trulic");
        File.WriteAllText(file, """
            module Example.Pause

            pure MayPause(active: Boolean, ended: Boolean): Boolean
            {
              return match (active, ended) {
                (_, true) => true
                (_, false) => false
              }

              verify "an active schedule" {
                (true, false) == false
              }
              verify "an ended schedule pauses" forall (active) {
                (active, true) == true
              }
            }
            """.ReplaceLineEndings("\n"));
        var cache = Path.Combine(_directory, "cache");

        foreach (var run in new[] { VerifyRunner.RunFiles([file], cacheRoot: cache), VerifyRunner.RunFiles([file], cacheRoot: cache) })
        {
            Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}"));
            Assert.Equal(
                ["Example.Pause.MayPause::forall_MayPause_an_ended_schedule_pauses=Table#0"],
                run.ClaimOutcomes.Select(kv => $"{kv.Key}={string.Join(",", kv.Value.Select(k => $"{k.Kind}#{k.OutcomeId}"))}"));
        }
    }

    private static string Band(string rows) => $$"""
        module Audit.Band

        pure Fee(kg: Integer): Integer
        {
          return match (kg, kg) {
            (<= 20, _) => 5
            (>= 20, _) => 12
          }

            verify "rates" {
          {{rows}}
            }
        }
        """;

    [Fact]
    public void ABoundaryEditTheFirstRowShadows_IsProvedEquivalent_AndAnEditAtTheOverlapIsWitnessed()
    {
        var verdicts = Mutants(Band("    (19) == 5\n    (21) == 12"));

        Assert.Equal(
            [
                "(_ <= 20, _); (_ >= 20, _) -> (_ >= 20, _); (_ <= 20, _): Indistinguishable Disproved witness kg = 20, row (20) == 5",
                "<= -> <: Indistinguishable Disproved witness kg = 20, row (20) == 5",
                ">= -> >: EquivalentProved Proved",
            ],
            verdicts);
    }

    [Fact]
    public void ARowAtTheOverlap_CatchesTheEditToTheFirstRow_AndTheOtherOrder()
    {
        var verdicts = Mutants(Band("    (19) == 5\n    (20) == 5\n    (21) == 12"));

        Assert.Equal(
            [
                "(_ <= 20, _); (_ >= 20, _) -> (_ >= 20, _); (_ <= 20, _): DistinguishedByRowFailure",
                "<= -> <: DistinguishedByRowFailure",
                ">= -> >: EquivalentProved Proved",
            ],
            verdicts);
    }

    private List<string> Mutants(string source)
    {
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".trulic");
        File.WriteAllText(path, source.ReplaceLineEndings("\n"));
        var baseline = MutationBaseline.Run([path]);
        Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
        using var runner = new MutationRunner();
        return [.. runner.Run(baseline.Value).Variants
            .Select(v => $"{v.Variant.Original} -> {v.Variant.Replacement}: {v.Outcome}" + (v.EquivalenceAssessment switch
            {
                null => "",
                { Witness: { } witness } a => $" {a.Verdict} witness {witness}, row {a.Row}",
                var a => $" {a.Verdict}",
            }))
            .Order(StringComparer.Ordinal)];
    }

    private static List<VerificationResult> Claims(VerifyRun run) =>
        [.. run.Results.Where(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal))];

    private VerifyRun Verify(string source)
    {
        var file = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".trulic");
        File.WriteAllText(file, source.ReplaceLineEndings("\n"));
        var run = VerifyRunner.RunFiles([file]);
        var errors = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze(run.Modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Code + " " + d.Message)
            .ToList();
        Assert.True(errors.Count == 0, "the fixture is not analysis-clean:\n  " + string.Join("\n  ", errors));
        return run;
    }
}
