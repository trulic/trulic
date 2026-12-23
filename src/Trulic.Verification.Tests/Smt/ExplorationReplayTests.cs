using System.Numerics;
using System.Text.Json;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Config;
using Trulic.Runtime;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Smt;
using Xunit;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Tests.Smt;

public sealed class ExplorationReplayTests
{
    private static VerifyRun Parse(string source)
    {
        var run = VerifyRunner.RunParsed([ParsedSource.Parse("Fee.trulic", "module Test.Fee\n" + source)],
            null, null, null, null, default, execute: false);
        Assert.False(run.HasFailures, string.Join("\n", run.Diagnostics.Select(d => d.Message)));
        return run;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreserveBothTheLandingAndTheCheckThatFailed(bool claim)
    {
        var run = Parse("""
            error E { Invalid }
            type Level: Integer
              check value > 0 rejects E.Invalid
              check value <= 10 rejects E.Invalid
              verify "range" {
                (1) == 1
                (0) rejects E.Invalid
                (11) rejects E.Invalid
              }
            pure Fee(a: Integer, b: Integer): Integer {
              let first = Level(a)
              let second = Level(b)
              return first + second
              verify "low" { (1, 1) == 2 }
              verify "sum" forall (a, b) { (a, b) == a + b }
            }
            """);
        var module = EngineModules.Bind(run.Modules.Single());
        var fn = module.DeclarationsOf<Trulic.Compiler.Hir.BoundFunctionDecl>().Single();
        using var batch = new EngineBatch(module, run.ModulePaths);
        Trial? Execute(SearchInput next) => claim
            ? Explore(fn, module, new(1, 42) { Replay = next, Claim = fn.Forall.Single() }).Trials.SingleOrDefault()
            : batch.Replay(fn, next);
        var input = new SearchInput(InputSource.Trace, new Dictionary<string, object>
        {
            ["a"] = new BigInteger(11), ["b"] = new BigInteger(11),
        });
        var original = Assert.IsType<ReplayObservation>(ReplayObservation.Of(Execute(input)));
        var result = ProjectExploration.Reduce(input, original, Execute);
        Assert.Equal("a = 11, b = 0", ReplayValue.Display(result.Best!.Values));
    }

    [Fact]
    public void TryTheSecondListBeforeSimplifyingEveryItemOfTheFirst()
    {
        var run = Parse("""
            pure Fee(prices: List<Integer>, lines: List<Integer>): Integer {
              return prices.Length
              verify "low" { ([1], [1]) == 1 }
              verify "empty" forall (prices, lines) where prices.Length == 50 { (prices, lines) == 0 }
            }
            """);
        var module = EngineModules.Bind(run.Modules.Single());
        var fn = module.DeclarationsOf<Trulic.Compiler.Hir.BoundFunctionDecl>().Single();
        Trial? Execute(SearchInput next) =>
            Explore(fn, module, new(1, 42) { Replay = next, Claim = fn.Forall.Single() }).Trials.SingleOrDefault();
        var input = new SearchInput(InputSource.Trace, new Dictionary<string, object>
        {
            ["prices"] = Enumerable.Repeat<object>(BigInteger.One, 50).ToArray(),
            ["lines"] = Enumerable.Repeat<object>(BigInteger.One, 137).ToArray(),
        });
        var original = Assert.IsType<ReplayObservation>(ReplayObservation.Of(Execute(input)));
        var result = ProjectExploration.Reduce(input, original, Execute);
        Assert.Equal(50, Assert.IsType<object[]>(result.Best!.Values["prices"]).Length);
        Assert.Empty(Assert.IsType<object[]>(result.Best.Values["lines"]));
    }

    [Fact]
    public void AReplayCanReproduceAFailedClaimFromTheCompletedBuild()
    {
        var run = VerifyRunner.RunParsed([ParsedSource.Parse("Fee.trulic", """
            module Test.Fee
            pure Fee(n: Integer): Integer {
              return n
              verify "low" { (1) == 1 }
              verify "zero" forall (n) { (n) == 0 }
            }
            """)], null, null, null, null, default);
        Assert.Contains(run.Results, r => r.State == VerificationState.Failed);
        var check = Assert.Single(ProjectExploration.Run(run, new(Budget: 30, Engines: "both"), default), c => c.Assertion == 1);
        var saved = Assert.IsType<ReplayRecord>(ReplayRecord.Capture(run, check, "both"));
        Assert.Equal(Reproduction.Confirmed, ProjectExploration.Replay(run, saved, default).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreserveTheFailureButRemoveUnusedLinesAfterALargePrice(bool record)
    {
        var run = Parse(record ? """
            shape Order {
              Price: Integer
              Lines: List<Integer>
            }
            pure Fee(order: Order): Integer {
              return order.Price * 3 + order.Lines.Length
              verify "low" { (Order { Price: 1, Lines: [1] }) == 4 }
            }
            """ : """
            pure Fee(price: Integer, lines: List<Integer>): Integer {
              return price * 3 + lines.Length
              verify "low" { (1, [1]) == 4 }
            }
            """);
        var module = EngineModules.Bind(run.Modules.Single());
        var fn = module.DeclarationsOf<Trulic.Compiler.Hir.BoundFunctionDecl>().Single();
        using var batch = new EngineBatch(module, run.ModulePaths);
        var fields = new Dictionary<string, object>
        {
            [record ? "Price" : "price"] = new BigInteger(long.MaxValue),
            [record ? "Lines" : "lines"] = Enumerable.Repeat<object>(BigInteger.One, 137).ToArray(),
        };
        var input = new SearchInput(InputSource.Trace, record
            ? new Dictionary<string, object> { ["order"] = new RecordValue("Order", fields) } : fields);
        var original = Assert.IsType<ReplayObservation>(ReplayObservation.Of(batch.Replay(fn, input)));
        var result = ProjectExploration.Reduce(input, original, next => batch.Replay(fn, next));
        var best = result.Best!.Values;
        if (record) best = Assert.IsType<RecordValue>(best["order"]).Fields;
        Assert.Empty(Assert.IsType<object[]>(best[record ? "Lines" : "lines"]));
    }

    [Fact]
    public void PreserveTheFailureSiteForTwoOverflowsInTheSameExpression()
    {
        var run = Parse("""
            pure Fee(a: Integer, b: Integer): Integer {
              return a * 2 + b * 2
              verify "low" { (1, 2) == 6 }
            }
            """);
        var module = EngineModules.Bind(run.Modules.Single());
        var fn = module.DeclarationsOf<Trulic.Compiler.Hir.BoundFunctionDecl>().Single();
        using var batch = new EngineBatch(module, run.ModulePaths);
        var input = new SearchInput(InputSource.Trace, new Dictionary<string, object>
        {
            ["a"] = new BigInteger(long.MaxValue), ["b"] = new BigInteger(long.MaxValue),
        });
        var original = Assert.IsType<ReplayObservation>(ReplayObservation.Of(batch.Replay(fn, input)));
        var result = ProjectExploration.Reduce(input, original, next => batch.Replay(fn, next), limit: 1);
        Assert.Same(input, result.Best);
    }

    [Fact]
    public void PreserveTheFailureWhenAnotherRejectionAlsoViolatesTheAssertion()
    {
        var run = Parse("""
            error E { TooSmall, TooLarge }
            pure Fee(n: Integer): Integer rejects E
              check n > 0 rejects E.TooSmall
              check n <= 10 rejects E.TooLarge
            {
              return n
              verify "range" {
                (11) rejects E.TooLarge
                (0) rejects E.TooSmall
                (1) == 1
              }
              verify "accepted" forall (n) { (n) never rejects }
            }
            """);
        var check = Assert.Single(ProjectExploration.Run(run, new(Budget: 50, Engines: "both"), default), c => c.Assertion == 1);
        var original = Assert.Single(check.Search.Trials, t => t.Input.Values["n"].Equals(new BigInteger(11)));
        var saved = Assert.IsType<ReplayRecord>(ReplayRecord.Capture(run, check with { Witness = original }, "both"));
        var result = ProjectExploration.Replay(run, saved, default);
        Assert.Equal("n = 11", ReplayValue.Display(result.Best!.Values));
    }

    [Fact]
    public void ReduceAnExampleToOneAdmittedLine()
    {
        var lines = string.Join(", ", Enumerable.Repeat(9, 137));
        var run = Parse($$"""
            pure Fee(lines: List<Integer>): Integer {
              return lines.Length
              verify "long" { ([{{lines}}]) == 137 }
              verify "empty" forall (lines) where lines.Length > 0 { (lines) == 0 }
            }
            """);
        var check = Assert.Single(ProjectExploration.Run(run, new(Budget: 50, Engines: "both"), default), c => c.Assertion == 1);
        var original = Assert.Single(check.Search.Trials, t => t.Input.Source.HasFlag(InputSource.Example));
        var saved = Assert.IsType<ReplayRecord>(ReplayRecord.Capture(run, check with { Witness = original }, "both"));
        var result = ProjectExploration.Replay(run, saved, default);
        Assert.Equal(Reproduction.Confirmed, result.Status);
        Assert.InRange(result.Attempts, 1, 128);
        Assert.Equal("lines = [0]", ReplayValue.Display(result.Best!.Values));
        Assert.Equal(137, saved.Input["lines"].Items!.Length);
    }

    [Fact]
    public void TheFirstFreshCallCanContradictTheStoredObservation()
    {
        var run = Parse("""
            pure Fee(n: Integer): Integer {
              return n * 2
              verify "low" { (1) == 2 }
            }
            """);
        var check = Assert.Single(ProjectExploration.Run(run, new(Budget: 30, Engines: "both"), default));
        var saved = Assert.IsType<ReplayRecord>(ReplayRecord.Capture(run, check, "both"));
        Assert.Equal(Reproduction.Confirmed, ProjectExploration.Replay(run, saved, default).Status);
        var held = saved with { Input = new() { ["n"] = ReplayValue.Pack(BigInteger.One) } };
        Assert.Equal(new ReplayedCase(Reproduction.Irreproducible), ProjectExploration.Replay(run, held, default));
        Assert.Equal(new ReplayedCase(Reproduction.Incomplete), ProjectExploration.Replay(run, saved with { Input = [] }, default));
        foreach (var stale in new[] { saved with { Generator = 0 }, saved with { Toolchain = "" },
                     saved with { Revision = "" }, saved with { Configuration = "" }, saved with { Column = 9 } })
            Assert.Equal(new ReplayedCase(Reproduction.Stale), ProjectExploration.Replay(run, stale, default));
    }

    [Fact]
    public void AShorterInputWithADifferentDefectDoesNotReplaceTheWitness()
    {
        var run = Parse("""
            error E { Invalid }
            type Money: Integer
              check value >= 0 rejects E.Invalid
              verify "positive" {
                (1) == 1
                (-1) rejects E.Invalid
              }
            pure Fee(n: Integer): Money {
              return Money(n * 2 - 1)
              verify "low" { (1) == 1 }
            }
            """);
        var module = EngineModules.Bind(run.Modules.Single());
        var fn = module.DeclarationsOf<Trulic.Compiler.Hir.BoundFunctionDecl>().Single();
        var model = new WitnessModel(WitnessKind.Shape, Fields: new Dictionary<string, WitnessModel>
        {
            ["n"] = new(WitnessKind.Primitive, "9223372036854775807"),
        });
        var input = Assert.IsType<SearchInput>(SearchInput.FromWitness(fn, module, model));
        using var batch = new EngineBatch(module, run.ModulePaths);
        var seen = new List<string?>();
        Trial? Execute(SearchInput next)
        {
            var trial = batch.Replay(fn, next)!;
            seen.Add(ProjectExploration.Failure(trial));
            return trial;
        }
        var original = ReplayObservation.Of(batch.Replay(fn, input))!;
        var reduced = ProjectExploration.Reduce(input, original, Execute, limit: 1);
        Assert.Equal(["ArithmeticOverflow", "AliasValidationException"], seen);
        Assert.Same(input, reduced.Best);
        Assert.Equal((3, 3, 0), (batch.Evaluations, batch.EmittedCalls, batch.Hits));
    }

    [Fact]
    public void ReplayTheSameMutationFromTheCurrentCatalog()
    {
        var run = Parse("""
            pure Fee(n: Integer): Boolean {
              return n >= 10
              verify "low" { (1) == false }
            }
            """);
        var source = run.Modules.Single();
        var module = EngineModules.Bind(source);
        var fn = module.DeclarationsOf<Trulic.Compiler.Hir.BoundFunctionDecl>().Single();
        var variant = MutationVariantGenerator.Generate(source, run.Modules, run.Sources[source.Name])
            .First(v => v.Replacement == ">");
        var search = Explore(fn, module, new(1, 42)
        {
            Variant = EngineModules.Bind(variant.Module),
            Replay = new(InputSource.Mutation, new Dictionary<string, object> { ["n"] = new BigInteger(10) }),
        });
        var trial = Assert.Single(search.Trials);
        Assert.True(trial.Differs);
        var check = new ExplorationCheck(variant.TargetFqn, fn.Location, null, false, search, null, trial, 1, Focus.Survivor);
        var saved = Assert.IsType<ReplayRecord>(ReplayRecord.Capture(run, check, "evaluator", variant));
        var replay = ProjectExploration.Replay(run, saved, default);
        Assert.Equal(Reproduction.Confirmed, replay.Status);
        Assert.Equal("n = 10", ReplayValue.Display(replay.Best!.Values));
        Assert.Equal(Reproduction.Stale, ProjectExploration.Replay(run, saved with { Mutation = "unknown" }, default).Status);
    }

    [Fact]
    public void PreserveTheTypedPayloadAndDecimalBits()
    {
        var value = new RecordValue("Fee", new Dictionary<string, object>
        {
            ["Parts"] = new object[] { new VariantValue("Charge", "Fixed", [new decimal(0, 0, 0, true, 3)]),
                new Rational(7, 11), "a\nb", false },
        });
        var bytes = JsonSerializer.SerializeToUtf8Bytes(ReplayValue.Pack(value));
        var read = JsonSerializer.Deserialize<ReplayValue>(bytes)!;
        var copy = ReplayValue.Unpack(new() { ["fee"] = read })["fee"];
        Assert.Equal(Identity(value), Identity(copy));
        Assert.Equal(bytes, JsonSerializer.SerializeToUtf8Bytes(ReplayValue.Pack(copy)));
    }
}
