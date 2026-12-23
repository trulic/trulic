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
        var comparison = CoreEvaluatorParity.Compare(Refunds(run.Results), run.BranchTables, evaluator, rows);
        Assert.True(comparison.Ran && comparison.Mismatches.Count == 0 && comparison.Refusals.Count == 0, comparison.Report);
        Assert.Equal(10, comparison.Compared);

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
                Assert.Equal(amount.ToString(System.Globalization.CultureInfo.InvariantCulture), call.Arguments[1]);
                Assert.True(call.Exit is CallExit.Returned or CallExit.Rejected);
                if (call.Exit == CallExit.Returned) paid += amount;
                Assert.Equal(paid > 100 ? VerificationState.Failed : VerificationState.Verified, step.State);
                if (paid > 100) failures.Add(history);
            }
        }
        var invariants = run.Results.Where(r => r.Claim == ModuleVcClaim.InvariantPreservation).ToArray();
        if (faulty)
        {
            Assert.Empty(invariants);
            var shortest = Assert.Single(failures);
            Assert.Equal([60, 60], shortest);
            var replay = Compile(true, [shortest]);
            Assert.All(Refunds(replay.Results), row => Assert.Equal(CallExit.Returned, Assert.Single(row.Calls!).Exit));
            Assert.Equal([VerificationState.Verified, VerificationState.Failed],
                Refunds(replay.Results).Select(r => r.State));
        }
        else
        {
            Assert.Empty(failures);
            Assert.Equal(VerificationState.Verified, Assert.Single(invariants).State);
        }
    }

    private static VerificationResult[] Refunds(IEnumerable<VerificationResult> rows) =>
        rows.Where(r => r.TargetFunction == "Pilot.Payments.Payment" && r.Claim == ModuleVcClaim.None).OrderBy(r => r.Line).ToArray();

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
            shape Payment {
              State: Status
              Captured: Integer
              {{(faulty ? "" : "Paid: Integer\n  check Paid >= 0 && Paid <= Captured rejects E.OverCapture")}}
              transitions on State {
                init Captured
                Refund(amount: Integer): Captured => unchanged
                  check amount > 0 && {{(faulty ? "amount <= Captured" : "amount <= Captured - Paid")}} rejects E.OverCapture
                  {{(faulty ? "" : "with { Paid: Paid + amount }")}}
                {{string.Join("\n", histories.Select(h => History(h, faulty)))}}
              }
              example Start {
                State: Status.Captured
                Captured: 100
                {{(faulty ? "" : "Paid: 0")}}
              }
            }
            """;
        var run = VerifyRunner.RunParsed([ParsedSource.Parse("Payments.trulic", source)], null, null, null, null, default);
        Assert.True(run.Results.Count > 0, string.Join("\n", run.Diagnostics.Select(d => d.Message)));
        return run;
    }

    private static string History(int[] amounts, bool faulty)
    {
        var paid = 0;
        var rows = new List<string>();
        foreach (var amount in amounts)
        {
            var command = rows.Count == 0 ? $"Refund(Payment.Start, {amount})" : $"then Refund({amount})";
            paid += amount;
            var fields = faulty ? "Captured: 100" : $"Captured: 100, Paid: {paid}";
            rows.Add(command + (paid > 100 ? " rejects E.OverCapture" : $" is {{ {fields} }}"));
        }
        return $"verify \"refund {string.Join(" ", amounts)}\" {{\n{string.Join("\n", rows)}\n}}";
    }
}
