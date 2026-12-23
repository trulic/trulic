using System.Numerics;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Smt;
using Xunit;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Tests.Smt;

public sealed class ExplorationInputTests
{
    private static VerifyRun Build(string source, bool collect = true)
    {
        var run = VerifyRunner.RunParsed([ParsedSource.Parse("Fee.trulic", "module Test.Fees\n" + source)],
            null, null, null, null, default, collectInputs: collect);
        Assert.True(run.Results.Count > 0, string.Join("\n", run.Diagnostics.Select(d => d.Message)));
        return run;
    }

    [Fact]
    public void TryTheOutcomeModelBeforeTheBoundarySearch()
    {
        var run = Build("""
            pure Fee(n: Integer): Integer {
              if (n + n == 8000) { return 7 }
              return 0
              verify "low" { (0) == 0 }
            }
            """);
        var prior = Assert.Single(run.Inputs!.For("Test.Fees.Fee"));
        Assert.Equal(InputSource.Outcome, prior.Source);
        using var work = new ObservationTests.Work();
        var check = Assert.Single(ProjectExploration.Run(run, new(Budget: 6), default));
        Assert.Equal(0, work.Queries);
        var control = Assert.Single(ProjectExploration.Run(run with { Inputs = null }, new(Budget: 6), default));
        Assert.True(work.Queries > 0);
        Assert.Equal(check.Search.Checked, control.Search.Checked);
        var input = Assert.Single(check.Search.Trials, t => t.Input.Source == InputSource.Outcome);
        Assert.Equal(new BigInteger(4000), input.Input.Values["n"]);
        Assert.Equal(new BigInteger(7), input.Result!.Value.Value);
        Assert.Equal(ComparisonState.Agreement, input.Engines!.State);
        Assert.Equal(Assert.Single(run.UntakenOutcomes["Test.Fees.Fee"]), Assert.Single(input.Taken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHelperCanUseOnlyPublicCallerInputs(bool hidden)
    {
        var source = $$"""
            shape Order { Weight: Decimal }
            pure Fee(o: Order): Decimal {
              return o.Weight
              verify "low" { (Order { Weight: 1.0 }) == 1.0 }
            }
            {{(hidden ? "@Secret" : "")}}
            pure Quote(n: Decimal): Decimal {
              return Fee(Order { Weight: n })
              verify "price" { (42.31) == 42.31 }
            }
            """;
        var run = Build(source);
        var check = Assert.Single(ProjectExploration.Run(run, new(Rule: "Test.Fees.Fee", Budget: 4), default));
        var traces = check.Search.Trials.Where(t => t.Input.Source.HasFlag(InputSource.Trace));
        if (hidden) Assert.Empty(traces);
        else
        {
            var trial = Assert.Single(traces);
            var order = Assert.IsType<RecordValue>(trial.Input.Values["o"]);
            Assert.Equal(decimal.GetBits(42.31m), decimal.GetBits(Assert.IsType<decimal>(order.Fields["Weight"])));
            Assert.Equal(ComparisonState.Agreement, trial.Engines!.State);
        }
        Assert.Null(Build(source, collect: false).Inputs);
    }

    [Fact]
    public void RecheckARenamedWitnessAsBothACallAndAnAssertion()
    {
        var run = Build("""
            pure Fee(n: Integer): Integer {
              return n
              verify "low" { (1) == 1 }
              verify "claim" forall (amount: Integer) where amount == 7345 {
                (amount) == 0
              }
            }
            """);
        Assert.Single(run.Results, r => r.Witness is not null);
        var checks = ProjectExploration.Run(run, new(Budget: 10), default);
        Assert.Equal(2, checks.Count);
        foreach (var check in checks)
        {
            var trial = Assert.Single(check.Search.Trials, t => t.Input.Source.HasFlag(InputSource.Witness));
            Assert.Equal(new BigInteger(7345), trial.Input.Values[check.Assertion is null ? "n" : "amount"]);
            Assert.False(trial.Lost || trial.Excluded);
        }
        Assert.Equal(Finding.Violation, checks[1].Finding);
    }
}
