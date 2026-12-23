using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public sealed class RefundHistoryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SuccessfulRefundsCannotExceedTheCapture(bool faulty)
    {
        var histories = Sequences().ToArray();
        var run = Compile(faulty, histories);
        var evaluator = CoreEvaluator.Build(run.Modules, run.ModulePaths, run.Config);
        var rows = CoreEvaluatorParity.Run(evaluator, null, default);
        var comparison = CoreEvaluatorParity.Compare(run.Results.Where(r => !VerificationStatePolicy.IsForall(r)).ToArray(),
            run.BranchTables, evaluator, rows);
        Assert.True(comparison.Ran && comparison.Mismatches.Count == 0 && comparison.Refusals.Count == 0, comparison.Report);
        Assert.Equal(12, comparison.Compared);

        var refunds = Refunds(rows.Select(r => r.Result!));
        Assert.Equal(10, refunds.Length);
        var offset = 0;
        var failures = new List<int[]>();
        foreach (var history in histories)
        {
            var paid = 0;
            foreach (var amount in history)
            {
                var step = refunds[offset++];
                var call = Assert.Single(step.Calls!, c => c.Function.EndsWith(".Refund", StringComparison.Ordinal));
                Assert.True(call.Exit is CallExit.Returned or CallExit.Rejected);
                if (call.Exit == CallExit.Returned) paid += amount;
                Assert.Equal(paid > 100 ? VerificationState.Failed : VerificationState.Verified, step.State);
                if (paid > 100) failures.Add(history);
            }
        }
        var proof = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.Null(proof.SampledCases);
        Assert.Equal(CrossCheckKind.Confirmed, proof.CrossCheck?.Kind);
        if (faulty)
        {
            Assert.Equal(VerificationState.Failed, proof.State);
            Assert.Equal(VerificationFailureReason.ProofDisproven, proof.Reason);
            var shortest = Assert.Single(failures);
            Assert.Equal([60, 60], shortest);
            var replay = Compile(true, [shortest]);
            Assert.Equal([VerificationState.Verified, VerificationState.Failed],
                Refunds(replay.Results).Select(r => r.State));
        }
        else
        {
            Assert.Equal(VerificationState.Verified, proof.State);
            Assert.Empty(failures);
        }
    }

    private static VerificationResult[] Refunds(IEnumerable<VerificationResult> rows) =>
        rows.Where(r => r.TargetFunction == "Pilot.Payments.Payment").OrderBy(r => r.Line).ToArray();

    private static IEnumerable<int[]> Sequences()
    {
        IEnumerable<int[]> level = [Array.Empty<int>()];
        for (var depth = 1; depth <= 2; depth++)
        {
            level = level.SelectMany(prefix => new[] { 40, 60 }.Select(amount => prefix.Append(amount).ToArray())).ToArray();
            foreach (var history in level) yield return history;
        }
    }

    private static VerifyRun Compile(bool faulty, int[][] histories)
    {
        var source = $$"""
            module Pilot.Payments
            error E { OverCapture }
            union Status { Captured }
            pure Allows(paid: Integer, amount: Integer): Boolean {
              return {{(faulty ? "amount" : "paid + amount")}} <= 100
              verify "single" {
                (0, 60) == true
                (0, 101) == false
              }
              verify "preserves the limit" forall (paid, amount)
                where paid >= 0 && paid <= 100 && amount > 0 && amount <= 100 {
                (paid, amount) == (paid + amount <= 100)
              }
            }
            shape Payment {
              State: Status
              Paid: Integer
              transitions on State {
                init Captured
                Refund(amount: Integer): Captured => unchanged
                  check Allows(Paid, amount) rejects E.OverCapture
                  with { Paid: Paid + amount }
                {{string.Join("\n", histories.Select(History))}}
              }
              example Start { State: Status.Captured, Paid: 0 }
            }
            """;
        var run = VerifyRunner.RunParsed([ParsedSource.Parse("Payments.trulic", source)], null, null, null, null, default);
        Assert.True(run.Results.Count > 0, string.Join("\n", run.Diagnostics.Select(d => d.Message)));
        return run;
    }

    private static string History(int[] amounts)
    {
        var paid = 0;
        var rows = new List<string>();
        foreach (var amount in amounts)
        {
            var command = rows.Count == 0 ? $"Refund(Payment.Start, {amount})" : $"then Refund({amount})";
            paid += amount;
            rows.Add(command + (paid > 100 ? " rejects E.OverCapture" : $" is {{ Paid: {paid} }}"));
        }
        return $"verify \"refund {string.Join(" ", amounts)}\" {{\n{string.Join("\n", rows)}\n}}";
    }
}
