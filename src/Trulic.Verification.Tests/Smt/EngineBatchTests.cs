using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;
using Xunit;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Tests.Smt;

public sealed class EngineBatchTests
{
    private const string Fee = """
        module Check.Fee
        error Fault { Negative(N: Integer) }
        pure Due(n: Integer): Integer rejects Fault {
          if (n < 0) { reject Fault.Negative(n) }
          if (n >= 10000) { return 5 }
          return 5
          verify "fee" {
            (1) == 5
            (-1) rejects Fault.Negative
            (10000) == 5
          }
        }
        """;

    private static (BoundModule, BoundFunctionDecl) Bind(string source, params string[] imports)
    {
        var module = TrulicParser.Parse(source);
        ParsedModule[] modules = [.. imports.Select(text => TrulicParser.Parse(text)), module];
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        var hir = EngineModules.Bind(module, modules);
        return (hir, hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Name == "Due"));
    }

    private static SearchInput Input(long n) =>
        new(InputSource.Mutation, new Dictionary<string, object> { ["n"] = new BigInteger(n) });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExecuteOnlyMissingSidesAndRepeatIndependentDraws(bool reuse)
    {
        var (hir, fn) = Bind(Fee);
        var compilations = 0;
        using var batch = new EngineBatch(hir, ["Fee.trulic"], reuse: reuse, compile: () =>
        {
            compilations++;
            return ExecutionStage.Load([hir.Syntax], ["Fee.trulic"], null, VerificationPipeline.BuildReferences(), default);
        });
        var witness = SearchInput.FromWitness(fn, hir, new WitnessModel(WitnessKind.Shape, Fields:
            new Dictionary<string, WitnessModel> { ["n"] = new(WitnessKind.Primitive, "8100") }))!;
        var options = new SearchOptions(5, 42) { Prior = [witness, Input(9999)] };
        Assert.Equal(5, batch.Run(fn, options, compare: false).Checked);
        Assert.Equal((5, 0, 0), (batch.Evaluations, batch.EmittedCalls, compilations));
        var search = batch.Run(fn, options);
        Assert.Equal(5, search.Checked);
        Assert.All(search.Trials, t => Assert.Equal(ComparisonState.Agreement, t.Engines!.State));
        Assert.Equal([InputSource.Example, InputSource.Example, InputSource.Example, InputSource.Witness, InputSource.Mutation],
            search.Trials.Select(t => t.Input.Source));
        Assert.Equal((reuse ? 5 : 10, 5, 1), (batch.Evaluations, batch.EmittedCalls, compilations));
        Assert.Equal(5, batch.Run(fn, options).Checked);
        Assert.Equal(reuse ? (5, 5, 15) : (15, 10, 0), (batch.Evaluations, batch.EmittedCalls, batch.Hits));

        var draw = options with { Guided = false };
        Assert.All(batch.Run(fn, draw).Trials, t => Assert.Equal(InputSource.Draw, t.Input.Source));
        Assert.Equal(5, batch.Run(fn, draw).Checked);
        Assert.Equal(reuse ? (15, 15, 15) : (25, 20, 0), (batch.Evaluations, batch.EmittedCalls, batch.Hits));
        Assert.Equal(1, compilations);
    }

    [Theory]
    [InlineData(">= 10000", ">  10000", 10000, "BranchPath", "Calls")]
    [InlineData("Negative(n)", "Negative(n - 1)", -1, "Result", "Calls")]
    [InlineData("return 5", "return 4", 1, "Result", "Calls")]
    public void OneChangedEngineDisagreesAgainOnFreshCalls(string original, string changed, int n, params string[] fields)
    {
        var (hir, fn) = Bind(Fee);
        var (other, _) = Bind(Fee.Replace(original, changed, StringComparison.Ordinal));
        using var batch = new EngineBatch(hir, ["Fee.trulic"], compile: () =>
            ExecutionStage.Load([other.Syntax], ["Fee.trulic"], null, VerificationPipeline.BuildReferences(), default));
        var first = batch.Run(fn, new(3, 42)).Trials.Single(t => (BigInteger)t.Input.Values["n"] == n);
        var replay = batch.Replay(fn, first.Input)!;
        Assert.All(new[] { first, replay }, t =>
        {
            Assert.Equal(ComparisonState.Disagreement, t.Engines!.State);
            Assert.Equal(fields, t.Engines.Differences);
        });
        Assert.Equal((4, 4, 0), (batch.Evaluations, batch.EmittedCalls, batch.Hits));
    }

    [Fact]
    public void AnIndependentFeeScheduleDetectsASharedMistake()
    {
        var (hir, fn) = Bind(Fee);
        using var batch = new EngineBatch(hir, ["Fee.trulic"]);
        var actual = new[] { 10000, 9999 }.Select(n => batch.Replay(fn, Input(n))!).ToArray();
        Assert.All(actual, trial => Assert.Equal(ComparisonState.Agreement, trial.Engines!.State));
        Assert.Equal([true, false], actual.Zip(new BigInteger[] { 5, 3 }, (trial, fee) => fee.Equals(trial.Result!.Value.Value)));
    }

    [Fact]
    public void CommonDefectsAndIncompleteCallsAreDistinct()
    {
        var (hir, fn) = Bind("""
            module Check.Share
            pure Due(n: Integer): Integer {
              return n + 1
              verify "one" { (0) == 1 }
            }
            """);
        using var batch = new EngineBatch(hir, ["Share.trulic"]);
        var fault = batch.Replay(fn, Input(long.MaxValue))!;
        Assert.Equal((ComparisonState.SharedDefect, DefectKind.ArithmeticOverflow, DefectKind.ArithmeticOverflow),
            (fault.Engines!.State, fault.Engines.EvaluatedDefect, fault.Engines.EmittedDefect));
        Assert.Empty(fault.Engines.Differences);
        using var limited = new EngineBatch(hir, ["Share.trulic"], maxSteps: 0);
        var search = limited.Run(fn, new(1, 1));
        Assert.Equal((SearchStop.Incomplete, 0, 0), (search.Stop, search.Checked, limited.EmittedCalls));
        Assert.Equal(ComparisonState.ResourceLimit, Assert.Single(search.Trials).Engines!.State);
        using var unavailable = new EngineBatch(hir, ["Share.trulic"], compile: () => new(null, [], new Dictionary<string,
            IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>>(), new HashSet<string>(StringComparer.Ordinal)));
        var refused = unavailable.Run(fn, new(1, 1));
        Assert.Equal((SearchStop.Incomplete, 0, ComparisonState.Refused),
            (refused.Stop, refused.Checked, Assert.Single(refused.Trials).Engines!.State));
    }

    [Fact]
    public void NestedCasesAndListsCrossBothSignatures()
    {
        var (hir, fn) = Bind("""
            module Check.Plan
            enum Status { Active, Paused }
            shape Order { Flags: List<Boolean>, State: Status }
            union Plan {
              Empty
              Selected(Item: Order)
            }
            pure Due(plan: Plan): Plan {
              return plan
              verify "none" { (Plan.Empty) == Plan.Empty }
            }
            """);
        using var batch = new EngineBatch(hir, ["Plan.trulic"]);
        var search = batch.Run(fn, new(10, 1));
        Assert.Equal(10, search.Checked);
        Assert.All(search.Trials, trial => Assert.Equal(ComparisonState.Agreement, trial.Engines!.State));
    }

    [Fact]
    public void ImportedAliasesAreCheckedOnBothEntries()
    {
        var (hir, fn) = Bind("""
            module Check.App
            import Check.Items { Order, DueBeforeTax }
            pure Due(order: Order): Integer {
              return DueBeforeTax(order)
              verify "ten" { (Order.Draft) == 10 }
            }
            """, """
            module Check.Items
            error E { Invalid }
            type Money: Integer
              check value >= 0 rejects E.Invalid
              verify "valid" {
                (10) == 10
                (-1) rejects E.Invalid
              }
            shape Order {
              Total: Money
              example Draft { Total: 10 }
            }
            pure DueBeforeTax(order: Order): Integer {
              return order.Total
              verify "ten" { (Order.Draft) == 10 }
            }
            """);
        using var batch = new EngineBatch(hir, ["Items.trulic", "App.trulic"]);
        var result = batch.Run(fn, new(8, 42));
        Assert.True(result.Excluded > 0);
        Assert.Equal(8, result.Checked + result.Excluded);
        Assert.Equal((result.Checked, result.Checked), (batch.Evaluations, batch.EmittedCalls));
        Assert.All(result.Trials.Where(t => !t.Excluded), trial => Assert.Equal(ComparisonState.Agreement, trial.Engines!.State));
    }

    [Fact]
    public void ReportTheHostCallBeforeLoadingCode()
    {
        var host = TrulicParser.Parse("""
            extern module Check.Host impl "Host.impl.cs"
            public extern Price(n: Integer): Integer
            """);
        var pure = TrulicParser.Parse(Fee);
        var unrelated = EngineModules.Bind(pure, [host, pure]);
        using var control = new EngineBatch(unrelated, ["Host.trulic", "Fee.trulic"]);
        Assert.Equal(3, control.Run(unrelated.DeclarationsOf<BoundFunctionDecl>().Single(), new(3, 1)).Checked);

        var app = TrulicParser.Parse("""
            module Check.App
            import Check.Host
            pure Due(n: Integer): Integer {
              return Price(n)
              verify "free" { (0) == 0 }
            }
            """);
        var hir = EngineModules.Bind(app, [host, app]);
        using var batch = new EngineBatch(hir, ["Host.trulic", "App.trulic"]);
        var search = batch.Run(hir.DeclarationsOf<BoundFunctionDecl>().Single(), new(1, 1));
        Assert.Equal((SearchStop.Unavailable, "host call Check.Host.Price", 0), (search.Stop, search.Reason, search.Trials.Count));
    }

    [Fact]
    public void PreserveTheScaleOfTheInputAndOfAnIntermediateCall()
    {
        const string source = """
            module Check.Scale
            pure IsFree(n: Decimal): Boolean {
              return n == 0.0
              verify "free" { (0.0) == true }
            }
            pure Due(n: Decimal): Boolean {
              return IsFree(n)
              verify "zero" { (0.0) == true }
            }
            """;
        var (hir, fn) = Bind(source);
        var (other, _) = Bind(source.Replace("return IsFree(n)", "return IsFree(0.00)", StringComparison.Ordinal));
        using var batch = new EngineBatch(hir, ["Scale.trulic"], compile: () =>
            ExecutionStage.Load([other.Syntax], ["Scale.trulic"], null, VerificationPipeline.BuildReferences(), default));
        var options = new SearchOptions(2, 1)
        {
            Prior = [new(InputSource.Trace, new Dictionary<string, object> { ["n"] = 0.00m })],
        };
        var first = batch.Run(fn, options);
        Assert.Equal([ComparisonState.Agreement, ComparisonState.Disagreement], first.Trials.Select(t => t.Engines!.State));
        Assert.Equal(["Calls"], first.Trials[1].Engines!.Differences);
        Assert.Equal((2, 2, 0), (batch.Evaluations, batch.EmittedCalls, batch.Hits));
    }

    [Fact]
    public void ADefectOnOnlyOneSideIsADisagreement()
    {
        const string source = """
            module Check.Count
            pure Due(n: Integer): Integer {
              return n + 1
              verify "one" { (0) == 1 }
            }
            """;
        var (hir, fn) = Bind(source);
        var (other, _) = Bind(source.Replace("n + 1", "n - 1", StringComparison.Ordinal));
        using var batch = new EngineBatch(hir, ["Count.trulic"], compile: () =>
            ExecutionStage.Load([other.Syntax], ["Count.trulic"], null, VerificationPipeline.BuildReferences(), default));
        var comparison = batch.Replay(fn, Input(long.MaxValue))!.Engines!;
        Assert.Equal(ComparisonState.Disagreement, comparison.State);
        Assert.Equal(DefectKind.ArithmeticOverflow, comparison.EvaluatedDefect);
        Assert.Null(comparison.EmittedDefect);
        Assert.Equal(["Defect", "Calls"], comparison.Differences);
    }
}
