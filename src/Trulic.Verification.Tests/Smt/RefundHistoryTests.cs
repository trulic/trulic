using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.Smt;

public sealed class RefundHistoryTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SuccessfulRefundsCannotExceedTheCapture(bool faulty)
    {
        var histories = Sequences().ToArray();
        output.WriteLine($"Capture 100, Refund 40 or 60, depth 3, {histories.Length} histories, 34 steps");
        var run = Compile(histories, trackTotal: !faulty, guardTotal: !faulty);
        var evaluator = CoreEvaluator.Build(run.Modules, run.ModulePaths, run.Config);
        var rows = CoreEvaluatorParity.Run(evaluator, null, default);
        var comparison = CoreEvaluatorParity.Compare(Refunds(run.Results), run.BranchTables, evaluator, rows);
        output.WriteLine(comparison.Report);
        Assert.True(comparison.Ran && comparison.Mismatches.Count == 0 && comparison.Refusals.Count == 0, comparison.Report);
        Assert.Equal(34, comparison.Compared);

        var refunds = Refunds(rows.Select(r => r.Result!));
        Assert.Equal(34, refunds.Length);
        var offset = 0;
        int[]? shortest = null;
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
                Assert.Equal(VerificationState.Verified, step.State);
                if (paid > 100) shortest ??= history;
            }
        }
        var invariants = run.Results.Where(r => r.Claim == ModuleVcClaim.InvariantPreservation).ToArray();
        if (faulty)
        {
            Assert.Empty(invariants);
            Assert.NotNull(shortest);
            output.WriteLine($"Shortest failure: {string.Join(", ", shortest)}");
            Assert.Equal([60, 60], shortest);
            var replay = Compile([shortest], trackTotal: false, guardTotal: false, assertLimit: true);
            Assert.All(Refunds(replay.Results), row => Assert.Equal(CallExit.Returned, Assert.Single(row.Calls!).Exit));
            Assert.Equal([VerificationState.Verified, VerificationState.Failed],
                Refunds(replay.Results).Select(r => r.State));
        }
        else
        {
            Assert.Null(shortest);
            Assert.Equal(VerificationState.Verified, Assert.Single(invariants).State);
        }
    }

    [Fact]
    public void TheOneStepProofDetectsTheBadGuardOnceTheStateTracksTheSum()
    {
        var run = Compile([[40]], trackTotal: true, guardTotal: false);
        var proof = Assert.Single(run.Results, r => r.Claim == ModuleVcClaim.InvariantPreservation);
        Assert.Equal(VerificationState.Failed, proof.State);
        Assert.Single(run.Diagnostics, d => d.Code == "TRULIC3020");
    }

    private static VerificationResult[] Refunds(IEnumerable<VerificationResult> rows) =>
        rows.Where(r => r.TargetFunction == "Pilot.Payments.Payment" && r.Claim == ModuleVcClaim.None).OrderBy(r => r.Line).ToArray();

    private static IEnumerable<int[]> Sequences()
    {
        IEnumerable<int[]> level = [Array.Empty<int>()];
        for (var depth = 1; depth <= 3; depth++)
        {
            level = level.SelectMany(prefix => new[] { 40, 60 }.Select(amount => prefix.Append(amount).ToArray())).ToArray();
            foreach (var history in level) yield return history;
        }
    }

    private static VerifyRun Compile(int[][] histories, bool trackTotal, bool guardTotal, bool assertLimit = false)
    {
        var invariant = trackTotal ? """
            Paid: Integer
              check Captured <= 100 && Paid >= 0 && Paid <= Captured rejects E.OverCapture
            """ : "";
        var source = $$"""
            module Pilot.Payments
            error E { OverCapture }
            union Status { Captured }
            shape Payment {
              State: Status
              Captured: Integer
              {{invariant}}
              transitions on State {
                init Captured
                Refund(amount: Integer): Captured => unchanged
                  check amount > 0 && {{(guardTotal ? "amount <= Captured - Paid" : "amount <= Captured")}} rejects E.OverCapture
                  {{(!trackTotal ? "" : "with { Paid: Paid + amount }")}}
                {{string.Join("\n", histories.Select(h => History(h, trackTotal, guardTotal || assertLimit)))}}
              }
              example Start {
                State: Status.Captured
                Captured: 100
                {{(!trackTotal ? "" : "Paid: 0")}}
              }
            }
            """;
        var run = VerifyRunner.RunParsed([ParsedSource.Parse("Payments.trulic", source)], null, null, null, null, default);
        Assert.True(run.Results.Count > 0, string.Join("\n", run.Diagnostics.Select(d => d.Message)));
        return run;
    }

    private static string History(int[] amounts, bool trackTotal, bool assertLimit)
    {
        var paid = 0;
        var rows = new List<string>();
        foreach (var amount in amounts)
        {
            var command = rows.Count == 0 ? $"Refund(Payment.Start, {amount})" : $"then Refund({amount})";
            if (assertLimit && paid + amount > 100)
            {
                rows.Add(command + " rejects E.OverCapture");
                continue;
            }
            paid += amount;
            var fields = !trackTotal ? "Captured: 100" : $"Captured: 100, Paid: {paid}";
            rows.Add($"{command} is {{ {fields} }}");
        }
        return $"verify \"refund {string.Join(" ", amounts)}\" {{\n{string.Join("\n", rows)}\n}}";
    }
}
