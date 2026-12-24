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

    [Fact]
    public void ADecimalSampleWidensAtARationalParameter()
    {
        var (hir, _) = Bind("""
            module Check.Values
            pure Due(n: Rational): Rational {
              return n
              verify "amount" { (0.25) == 1 / 4 }
            }
            """);
        var evaluator = Trulic.Compiler.CoreIr.Evaluation.CoreEvaluator.Build([hir.Syntax], ["Check.trulic"], config: null);
        var fn = evaluator.Program.Function("Check.Values", "Due")!;
        var slot = fn.Core.Parameters[0].Type!;
        var expected = new Trulic.Runtime.Rational(1, 4);
        Assert.Equal(expected, SampleValues.ToEvaluator(evaluator, 0.25m, slot, fn.Module, fn.Core));
        Assert.True(SampleValues.TryToEvaluator(evaluator, 0.25m, slot, fn.Module, fn.Core, out var value));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void AComparisonReleasesTheGeneratedRecordType()
    {
        var weak = CompareRecords();
        for (var i = 0; i < 10 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(weak.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference CompareRecords()
    {
        var (hir, fn) = Bind("""
            module Check.Values
            shape Receipt { Total: Integer }
            pure Due(n: Integer): Receipt {
              return Receipt { Total: n }
              verify "total" { (1) == Receipt { Total: 1 } }
            }
            """);
        var loaded = ExecutionStage.Load([hir.Syntax], ["Check.trulic"], null, VerificationPipeline.BuildReferences(), default);
        using var stage = loaded.Stage!;
        var weak = new WeakReference(stage.LoadContext);
        using var batch = new EngineBatch(hir, ["Check.trulic"], compile: () => loaded, ownsStage: false);
        var trial = Assert.Single(batch.Run(fn, new(1, 42)).Trials);
        Assert.Equal(ComparisonState.Agreement, trial.Engines!.State);
        return weak;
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
        var search = batch.Run(fn, new(3, 42));
        var first = search.Trials.Single(t => (BigInteger)t.Input.Values["n"] == n);
        var replay = batch.Replay(fn, first.Input)!;
        Assert.All(new[] { first, replay }, t =>
        {
            Assert.Equal(ComparisonState.Disagreement, t.Engines!.State);
            Assert.Equal(fields, t.Engines.Differences);
        });
        Assert.Equal((4, 4, 0), (batch.Evaluations, batch.EmittedCalls, batch.Hits));
        Assert.Equal(Finding.ToolchainError, ProjectExploration.Confirm(search, false, input => batch.Replay(fn, input)).Finding);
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
        Assert.Equal((ComparisonState.SharedDefect, nameof(DefectKind.ArithmeticOverflow), nameof(DefectKind.ArithmeticOverflow)),
            (fault.Engines!.State, fault.Engines.EvaluatedFailure, fault.Engines.EmittedFailure));
        Assert.Empty(fault.Engines.Differences);
        using var limited = new EngineBatch(hir, ["Share.trulic"], maxSteps: 0);
        var search = limited.Run(fn, new(1, 1));
        Assert.Equal((SearchStop.Incomplete, 0, 0), (search.Stop, search.Checked, limited.EmittedCalls));
        Assert.Equal(ComparisonState.ResourceLimit, Assert.Single(search.Trials).Engines!.State);
        using var unavailable = new EngineBatch(hir, ["Share.trulic"], compile: () => new(null, [], new Dictionary<string,
            IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>>(), new HashSet<string>(StringComparer.Ordinal)));
        var refused = unavailable.Run(fn, new(1, 1));
        Assert.Equal("emission failed", Assert.Single(refused.Trials).Engines!.Reason);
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
              check value >= 0 && value <= 20 && value != 13 rejects E.Invalid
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
        var result = batch.Run(fn, new(21, 42));
        Assert.Equal((SearchStop.Exhausted, 20, 1), (result.Stop, result.Checked, result.Excluded));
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
        Assert.False(search.Withheld);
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
        Assert.Equal(nameof(DefectKind.ArithmeticOverflow), comparison.EvaluatedFailure);
        Assert.Null(comparison.EmittedFailure);
        Assert.Equal(["Defect", "Calls"], comparison.Differences);
    }

    [Fact]
    public void GuidedDrawsStillRunIndependently()
    {
        var (hir, fn) = Bind(Fee);
        using var batch = new EngineBatch(hir, ["Fee.trulic"]);
        var options = new SearchOptions(100, 42);
        var first = batch.Run(fn, options);
        var draws = first.Trials.Count(t => t.Input.Source == InputSource.Draw);
        Assert.InRange(draws, 1, 99);
        Assert.Equal(100, batch.Run(fn, options).Checked);
        Assert.Equal((100 + draws, 100 + draws), (batch.Evaluations, batch.EmittedCalls));
    }

    [Fact]
    public void TheEmittedEntryReceivesOnlyValidCheckedRecords()
    {
        var (hir, fn) = Bind("""
            module Check.Orders
            error Fault { Bad }
            shape Order {
              N: Integer
              check N >= 10000 && N <= 10001 rejects Fault.Bad
            }
            pure Due(order: Order): Integer {
              return order.N
              verify "first" { (Order { N: 10000 }) == 10000 }
            }
            """);
        using var batch = new EngineBatch(hir, ["Orders.trulic"]);
        var search = batch.Run(fn, new(30, 42));
        Assert.Equal((2, 2, 2), (search.Checked, batch.Evaluations, batch.EmittedCalls));
        Assert.Equal(search.Trials.Count - 2, search.Excluded);
        Assert.All(search.Trials.Where(t => !t.Excluded), t => Assert.Equal(ComparisonState.Agreement, t.Engines!.State));
    }

    [Theory]
    [InlineData("Integer", "Box<Integer>", "Box<Integer> { Item: n }", "1", "Box<Integer> { Item: 1 }")]
    [InlineData("Box<Integer>", "Integer", "n.Item", "Box<Integer> { Item: 1 }", "1")]
    public void ClosedGenericRecordsCrossBothSignatures(string input, string output, string body, string argument, string expected)
    {
        var (hir, fn) = Bind($$"""
            module Check.Boxes
            shape Box<T> { Item: T }
            pure Due(n: {{input}}): {{output}} {
              return {{body}}
              verify "one" { ({{argument}}) == {{expected}} }
            }
            """);
        using var batch = new EngineBatch(hir, ["Boxes.trulic"]);
        var search = batch.Run(fn, new(8, 42));
        Assert.Equal(8, search.Checked);
        Assert.All(search.Trials, t => Assert.Equal(ComparisonState.Agreement, t.Engines!.State));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void CompareMapEntries(int emitted, bool same)
    {
        const string source = """
            module Check.Index
            pure Due(): Map<String, Integer> {
              return Map<String, Integer> { "x": 1 }
              verify "one" { () == Map<String, Integer> { "x": 1 } }
            }
            """;
        var (hir, fn) = Bind(source);
        var (other, _) = Bind(source.Replace(": 1", ": " + emitted, StringComparison.Ordinal));
        using var batch = new EngineBatch(hir, ["Index.trulic"], compile: () =>
            ExecutionStage.Load([other.Syntax], ["Index.trulic"], null, VerificationPipeline.BuildReferences(), default));
        var comparison = Assert.Single(batch.Run(fn, new(1, 1)).Trials).Engines!;
        Assert.Equal(same ? ComparisonState.Agreement : ComparisonState.Disagreement, comparison.State);
        Assert.Equal(same ? [] : new[] { "Result", "Calls" }, comparison.Differences);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFailedLandingIsACompleteOutcome(bool shared)
    {
        const string source = """
            module Check.Aliases
            error E { Invalid }
            type Money: Integer
              check value >= 0 rejects E.Invalid
              verify "positive" {
                (1) == 1
                (-1) rejects E.Invalid
              }
            pure Due(n: Integer): Money {
              return Money(n)
              verify "one" { (1) == 1 }
            }
            """;
        var (hir, fn) = Bind(shared ? source : source.Replace("Money(n)", "Money(1)", StringComparison.Ordinal));
        var (other, _) = Bind(source);
        using var batch = new EngineBatch(hir, ["Aliases.trulic"], compile: () =>
            ExecutionStage.Load([other.Syntax], ["Aliases.trulic"], null, VerificationPipeline.BuildReferences(), default));
        var trial = batch.Replay(fn, Input(-1))!;
        Assert.Equal(shared ? ComparisonState.SharedDefect : ComparisonState.Disagreement, trial.Engines!.State);
        Assert.False(trial.Lost);
        Assert.Equal(shared ? [] : new[] { "Defect", "BranchPath", "Calls" }, trial.Engines.Differences);
    }

    [Theory]
    [InlineData("main", true)]
    [InlineData("renamed", false)]
    public void CompareEveryFieldOfARejectedEntity(string label, bool same)
    {
        const string source = """
            module Check.Accounts
            entity Account { Id: Uuid, Label: String }
            error E { TooBig(Holder: Account) }
            pure Due(n: Integer): Integer rejects E {
              if (n > 10) {
                reject E.TooBig { Holder: Account { Id: "11111111-1111-1111-1111-111111111111", Label: "main" } }
              }
              return n
              verify "limit" {
                (5) == 5
                (11) rejects E.TooBig
              }
            }
            """;
        var (hir, fn) = Bind(source);
        var (other, _) = Bind(source.Replace("main", label, StringComparison.Ordinal));
        using var batch = new EngineBatch(hir, ["Accounts.trulic"], compile: () =>
            ExecutionStage.Load([other.Syntax], ["Accounts.trulic"], null, VerificationPipeline.BuildReferences(), default));
        var actual = batch.Replay(fn, Input(11))!.Engines!;
        Assert.Equal(same ? ComparisonState.Agreement : ComparisonState.Disagreement, actual.State);
        Assert.Equal(same ? [] : new[] { "Result", "Calls" }, actual.Differences);
    }

    [Fact]
    public void UnsupportedCasesKeepTheEvaluatorReason()
    {
        var (hir, fn) = Bind("""
            module Check.Choices
            union Choice<T> {
              Full(Item: T)
              Empty
            }
            pure Due(n: Integer): Choice<Integer> {
              return Choice.Full(n)
              verify "one" { (1) == Choice.Full(1) }
            }
            """);
        using var batch = new EngineBatch(hir, ["Choices.trulic"]);
        var actual = Assert.Single(batch.Run(fn, new(1, 42)).Trials).Engines!;
        Assert.Equal(ComparisonState.Refused, actual.State);
        Assert.Equal("a case of the generic Choice at line 7, column 10", actual.Reason);
    }

    [Fact]
    public void CompareAssumedStatesWithoutAnOrdinaryConstructor()
    {
        var (hir, fn) = Bind("""
            module Check.States
            union Light { Off, On }
            shape Lamp {
              State: Light
              transitions on State {
                Go: Off => On
                verify "on" { Go(Lamp { State: Light.Off }) is { State: Light.On } }
              }
            }
            union Switch {
              Open
              Closed
              transitions {
                Close: Open => Closed
                verify "close" { Close(Open) == Closed }
              }
            }
            pure Due(lamp: Lamp, s: Switch): Boolean {
              return match s { Open => false, Closed => lamp.State == Light.On }
              verify "off" { (Lamp { State: Light.Off }, Switch.Open) == false }
            }
            """);
        using var batch = new EngineBatch(hir, ["States.trulic"]);
        var result = batch.Run(fn, new(4, 42));
        Assert.Equal((SearchStop.Exhausted, 4, 4), (result.Stop, result.Checked, batch.EmittedCalls));
        Assert.All(result.Trials, t => Assert.Equal(ComparisonState.Agreement, t.Engines!.State));
    }

    [Fact]
    public void EmptyFieldsCannotHideADifferentTypeArgument()
    {
        const string source = """
            module Check.Boxes
            shape Box<T> { Items: List<T> }
            pure Due(): Box<Integer> {
              return Box<Integer> { Items: [] }
              verify "nothing" { () == Box<Integer> { Items: [] } }
            }
            """;
        var (hir, fn) = Bind(source);
        var (other, _) = Bind(source.Replace("Integer", "Boolean", StringComparison.Ordinal));
        using var batch = new EngineBatch(hir, ["Boxes.trulic"], compile: () =>
            ExecutionStage.Load([other.Syntax], ["Boxes.trulic"], null, VerificationPipeline.BuildReferences(), default));
        var actual = Assert.Single(batch.Run(fn, new(1, 42)).Trials).Engines!;
        Assert.Equal(ComparisonState.Disagreement, actual.State);
        Assert.Equal(["ResultType"], actual.Differences);
    }

    [Fact]
    public void ARejectedArgumentIsNotACompletedCall()
    {
        const string source = """
            module Check.Price
            error E { Invalid }
            type Money: Integer
              check value >= 0 rejects E.Invalid
              verify "valid" {
                (1) == 1
                (-1) rejects E.Invalid
              }
            pure Due(n: Money): Integer {
              return n
              verify "one" { (1) == 1 }
            }
            """;
        var (hir, fn) = Bind(source);
        var (other, _) = Bind(source.Replace(">= 0", ">= 2", StringComparison.Ordinal).Replace("(1) == 1", "(3) == 3", StringComparison.Ordinal));
        using var batch = new EngineBatch(hir, ["Price.trulic"], compile: () =>
            ExecutionStage.Load([other.Syntax], ["Price.trulic"], null, VerificationPipeline.BuildReferences(), default));
        var search = batch.Run(fn, new(1, 42));
        Assert.Equal((SearchStop.Incomplete, 0, 0), (search.Stop, search.Checked, batch.EmittedCalls));
        var actual = Assert.Single(search.Trials).Engines!;
        Assert.Equal((ComparisonState.Refused, "emitted input rejected"), (actual.State, actual.Reason));
    }

    [Fact]
    public void EmptyArgumentsAndHelperResultsRetainTheirTypes()
    {
        const string source = """
            module Check.Kinds
            pure Empty(): List<Integer> {
              return []
              verify "none" { () == [] }
            }
            pure Due(items: List<Integer>): Boolean {
              return items.Length == Empty().Length
              verify "none" { ([]) == true }
            }
            """;
        var (hir, fn) = Bind(source);
        var (other, _) = Bind(source.Replace("List<Integer>", "List<Boolean>", StringComparison.Ordinal));
        using var batch = new EngineBatch(hir, ["Kinds.trulic"], compile: () =>
            ExecutionStage.Load([other.Syntax], ["Kinds.trulic"], null, VerificationPipeline.BuildReferences(), default));
        var comparison = Assert.Single(batch.Run(fn, new(1, 42)).Trials).Engines!;
        Assert.Equal(ComparisonState.Disagreement, comparison.State);
        Assert.Equal(["ParameterTypes", "Calls"], comparison.Differences);
    }

    [Fact]
    public void TraitParameterUsesTheEmittedInterface()
    {
        var (hir, fn) = Bind("""
            module Check.Taxes
            trait Taxable { Total: Integer }
            shape Invoice : Taxable { Total: Integer }
            pure Read(invoice: Taxable): Integer {
              return invoice.Total
              verify "some" { (Invoice { Total: 3 }) == 3 }
            }
            pure Due(n: Integer): Integer {
              return Read(Invoice { Total: n })
              verify "some" { (3) == 3 }
            }
            """);
        using var batch = new EngineBatch(hir, ["Taxes.trulic"]);
        var actual = Assert.Single(batch.Run(fn, new(1, 42)).Trials).Engines!;
        Assert.Equal(ComparisonState.Agreement, actual.State);
    }

    [Fact]
    public void OptionalExternFaultKeepsItsRuntimeType()
    {
        var (hir, fn) = Bind("""
            module Check.Faults
            pure Read(fault: Option<ExternFault>): Integer {
              return match fault { Some(_) => 1, None => 0 }
              verify "absent" { (None) == 0 }
            }
            pure Due(): Integer {
              return Read(None)
              verify "absent" { () == 0 }
            }
            """);
        using var batch = new EngineBatch(hir, ["Faults.trulic"]);
        var actual = Assert.Single(batch.Run(fn, new(1, 42)).Trials).Engines!;
        Assert.Equal(ComparisonState.Agreement, actual.State);
    }

    [Fact]
    public void DifferentHelperArityIsACallDifference()
    {
        const string source = """
            module Check.Kinds
            pure Empty(): Integer {
              return 0
              verify "none" { () == 0 }
            }
            pure Due(): Integer {
              return Empty()
              verify "none" { () == 0 }
            }
            """;
        var (hir, fn) = Bind(source);
        var (other, _) = Bind("""
            module Check.Kinds
            pure Empty(x: Integer): Integer {
              return x
              verify "none" { (0) == 0 }
            }
            pure Due(): Integer {
              return Empty(0)
              verify "none" { () == 0 }
            }
            """);
        using var batch = new EngineBatch(hir, ["Kinds.trulic"], compile: () =>
            ExecutionStage.Load([other.Syntax], ["Kinds.trulic"], null, VerificationPipeline.BuildReferences(), default));
        var search = batch.Run(fn, new(1, 42));
        var comparison = Assert.Single(search.Trials).Engines!;
        Assert.Equal(ComparisonState.Disagreement, comparison.State);
        Assert.Equal(["Calls"], comparison.Differences);
        Assert.Equal(1, search.Checked);
    }
}
