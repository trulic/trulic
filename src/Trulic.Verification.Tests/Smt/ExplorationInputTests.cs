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

    [Theory]
    [InlineData("Set<Integer>", "Set<Integer> { 2, 1 }", "xs.Length")]
    [InlineData("MapEntry<String, Integer>", "Map { \"a\": 2 }.reduce((first, _) => first)", "xs.Value")]
    public void TheEvaluatorRecognizesACollectionTypeCase(string type, string value, string read)
    {
        var run = Build($$"""
            union Mix({{type}}, Integer)
            pure Read(m: Mix): Integer {
              return match m {
                {{type}} xs => {{read}}
                Integer n => n
              }
              verify "both" {
                ({{value}}) == 2
                (7) == 7
              }
            }
            pure Count(n: Integer): Integer {
              let item: Mix = {{value}}
              return Read(item) + n
              verify "one" { (1) == 3 }
            }
            """);
        var check = Assert.Single(ProjectExploration.Run(run, new(Rule: "Test.Fees.Count", Budget: 1, Engines: "both"), default));
        Assert.Equal(1, check.Search.Checked);
        Assert.Equal(ComparisonState.Agreement, Assert.Single(check.Search.Trials).Engines!.State);
    }

    [Theory]
    [InlineData("Set<Integer>", "Set<Integer> { n, n }", "Set<Integer> { 1 }")]
    [InlineData("List<Set<Integer>>", "[Set<Integer> { n }, Set<Integer> {}]", "[Set<Integer> { 1 }, Set<Integer> {}]")]
    public void BothEnginesAgreeOnSetResults(string type, string body, string expected)
    {
        var run = Build($$"""
            pure Grant(n: Integer): {{type}} {
              return {{body}}
              verify "one" { (1) == {{expected}} }
            }
            """);
        var check = Assert.Single(ProjectExploration.Run(run, new(Budget: 1, Engines: "both"), default));
        Assert.Equal(1, check.Search.Checked);
        Assert.Equal(ComparisonState.Agreement, Assert.Single(check.Search.Trials).Engines!.State);
    }

    [Fact]
    public void ALongTraceLeavesRoomForAnOutcomeAndBoundaries()
    {
        var run = Build($$"""
            pure Fee(n: Integer): Integer {
              if (n + n == 8000) { return 7 }
              return 0
              verify "low" { (0) == 0 }
            }
            pure Total(ns: List<Integer>): Integer {
              return ns.sum(n => Fee(n))
              verify "total" { ([{{string.Join(", ", Enumerable.Range(1, 40))}}]) == 0 }
            }
            """);
        var check = Assert.Single(ProjectExploration.Run(run, new(Rule: "Test.Fees.Fee", Budget: 12), default));
        Assert.Equal(12, check.Search.Checked);
        Assert.Equal(Finding.Defect, check.Finding);
        var trial = Assert.Single(check.Search.Trials, t => t.Input.Source.HasFlag(InputSource.Outcome));
        Assert.Equal(new BigInteger(4000), trial.Input.Values["n"]);
        Assert.Single(check.Search.Trials, t => t.Input.Source.HasFlag(InputSource.Trace));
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
        var prior = Assert.Single(run.Inputs!.For("Test.Fees.Fee", 6));
        Assert.Equal(InputSource.Outcome, prior.Source);
        using var work = new ObservationTests.Work();
        var check = Assert.Single(ProjectExploration.Run(run, new(Budget: 6, Engines: "both"), default));
        Assert.Equal(0, work.Queries);
        var control = Assert.Single(ProjectExploration.Run(run with { Inputs = null }, new(Budget: 6, Engines: "both"), default));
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
            tag Secret redacts
            {{(hidden ? "@Secret" : "")}}
            pure Quote(n: Decimal): Decimal {
              return Fee(Order { Weight: n })
              verify "price" { (42.31) == 42.31 }
            }
            """;
        var run = Build(source);
        var check = Assert.Single(ProjectExploration.Run(run, new(Rule: "Test.Fees.Fee", Budget: 4, Engines: "both"), default));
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

    [Theory]
    [InlineData("Pin", "n")]
    [InlineData("1", "Pin")]
    public void AProtectedArgumentDoesNotReachAPublicHelper(string example, string argument)
    {
        var run = Build($$"""
            tag Secret redacts
            @Secret
            const Pin: Integer = 9139
            pure Fee(n: Integer): Integer {
              return n
              verify "low" { (1) == 1 }
            }
            pure Quote(n: Integer): Integer {
              return Fee({{argument}}) - Fee({{argument}})
              verify "price" { ({{example}}) == 0 }
            }
            """);
        var quote = Assert.Single(run.Results, r => r.TargetFunction == "Test.Fees.Quote");
        Assert.Equal(VerificationState.Verified, quote.State);
        Assert.Equal(2, quote.Calls!.Count(c => c.Function == "Test.Fees.Fee"));
        Assert.Empty(run.Inputs!.For("Test.Fees.Fee", 6));
    }

    [Theory]
    [InlineData("Pin", "Integer", "n", "1", false)]
    [InlineData("a.Pin", "Integer", "n", "1", false)]
    [InlineData("a", "Account", "n.Name", "Account.Sample", false)]
    [InlineData("a.Name", "Integer", "n", "1", true)]
    public void OnlyPublicArgumentsInAnIntermediateCallCanSupplyInputs(
        string argument, string type, string result, string example, bool visible)
    {
        var run = Build($$"""
            tag Secret redacts
            @Secret
            const Pin: Integer = 9139
            shape Account {
              @Secret Pin: Integer
              Name: Integer
              example Sample { Pin: 9139, Name: 42 }
            }
            pure Fee(n: {{type}}): Integer {
              return {{result}}
              verify "low" { ({{example}}) == {{(type == "Integer" ? 1 : 42)}} }
            }
            private pure Mid(a: Account): Integer {
              let _unused = Fee({{argument}})
              return a.Name
            }
            pure Quote(a: Account): Integer {
              return Mid(a)
              verify "price" { (Account.Sample) == 42 }
            }
            """);
        var quote = Assert.Single(run.Results, r => r.TargetFunction == "Test.Fees.Quote");
        Assert.Equal(VerificationState.Verified, quote.State);
        Assert.Single(quote.Calls!, c => c.Function == "Test.Fees.Fee");
        var inputs = run.Inputs!.For("Test.Fees.Fee", 6);
        if (visible) Assert.Equal(new BigInteger(42), Assert.Single(inputs).Values["n"]);
        else Assert.Empty(inputs);
    }

    [Fact]
    public void ACompleteCaseWitnessKeepsPayloadOrder()
    {
        var run = Build("""
            union Plan { Standard
              Premium(Amount: Integer, Paid: Boolean) }
            pure Fee(plan: Plan): Plan {
              return plan
              verify "low" { (Plan.Standard) == Plan.Standard }
            }
            """);
        var hir = EngineModules.Bind(run.Modules.Single());
        var fn = hir.Declaration<Trulic.Compiler.Hir.BoundFunctionDecl>("Fee")!;
        var fields = new Dictionary<string, WitnessModel> { ["Paid"] = new(WitnessKind.Primitive, "true") };
        var model = new WitnessModel(WitnessKind.Shape, Fields: new Dictionary<string, WitnessModel>
        {
            ["plan"] = new(WitnessKind.Variant, VariantName: "Premium", Fields: fields),
        });
        Assert.Null(SearchInput.FromWitness(fn, hir, model));
        fields.Add("Amount", new(WitnessKind.Primitive, "8743"));
        var prior = Assert.IsType<SearchInput>(SearchInput.FromWitness(fn, hir, model));
        var trial = Assert.Single(Explore(fn, hir, new(1, 42) { Replay = prior }).Trials);
        var plan = Assert.IsType<VariantValue>(trial.Result!.Value.Value);
        Assert.Equal("Premium", plan.Variant);
        Assert.Equal(new object[] { new BigInteger(8743), true }, plan.Payload);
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
