using System.Numerics;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Lowering;
using Trulic.Verification.Coverage;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Tests.Smt;

public sealed class ExplorationTests
{
    private static (BoundModule Module, BoundFunctionDecl Function) Bind(string source)
    {
        var module = TrulicParser.Parse("module Test.Search\n" + source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Empty(errors);
        var hir = EngineModules.Bind(module);
        return (hir, hir.DeclarationsOf<BoundFunctionDecl>().Single(fn => fn.Name == "Rate"));
    }

    private const string Pairs = """
        pure Rate(a: Boolean, b: Boolean): Boolean {
          return a && b

          verify "off" { (a: false, b: false) == false }
          verify "both" forall (a, b) {
            (a: a, b: b) == false
            (a: a, b: b) == (a && b)
          }
          verify "first off" forall (a, b) where a == false {
            (a: a, b: b) == false
          }
          verify "never" forall (a, b) where a && !a {
            (a: a, b: b) == true
          }
        }
        """;

    [Fact]
    public void OneInputCanHaveSeveralSourcesButCannotStandInForAMissingPair()
    {
        var (hir, fn) = Bind(Pairs);
        var fields = new Dictionary<string, WitnessModel>
        {
            ["a"] = new(WitnessKind.Primitive, "false"), ["b"] = new(WitnessKind.Primitive, "false"),
        };
        var witness = SearchInput.FromWitness(fn, hir, new WitnessModel(WitnessKind.Shape, Fields: fields))!;
        fields.Remove("a");
        Assert.Null(SearchInput.FromWitness(fn, hir, new WitnessModel(WitnessKind.Shape, Fields: fields)));
        var options = new SearchOptions(3, 5)
        {
            Prior = [witness, new(InputSource.Trace, witness.Values)],
            Claim = fn.Forall[0],
        };
        var partial = Explore(fn, hir, options);
        Assert.Equal((SearchStop.Budget, 4L, 3), (partial.Stop, partial.Population, partial.Checked));
        Assert.True(partial.Trials[0].Input.Source.HasFlag(InputSource.Example | InputSource.Witness | InputSource.Trace));

        var all = Explore(fn, hir, options with { Budget = 4 });
        Assert.Equal((SearchStop.Exhausted, 4, 0), (all.Stop, all.Checked, all.Excluded));
        Assert.Equal([(false, false), (true, false), (false, true), (true, true)],
            all.Trials.Select(t => ((bool)t.Input.Values["a"], (bool)t.Input.Values["b"])));
        Assert.Equal([CaseKind.Held, CaseKind.Held, CaseKind.Held, CaseKind.Fails],
            all.Trials.Select(t => t.Assertion!.Value.Kind));
        var second = Explore(fn, hir, options with { Budget = 4, Assertion = 1 });
        Assert.Equal(4, second.Checked);
        Assert.All(second.Trials, t => Assert.Equal(CaseKind.Held, t.Assertion!.Value.Kind));
        var filtered = Explore(fn, hir, options with { Budget = 4, Claim = fn.Forall[1] });
        Assert.Equal((SearchStop.Exhausted, 2, 2), (filtered.Stop, filtered.Checked, filtered.Excluded));
        var empty = Explore(fn, hir, options with { Budget = 4, Claim = fn.Forall[2] });
        Assert.Equal((SearchStop.Empty, 0, 4), (empty.Stop, empty.Checked, empty.Excluded));
        var unfinished = Explore(fn, hir, options with { Claim = fn.Forall[2] });
        Assert.Equal((SearchStop.Budget, 0, 3), (unfinished.Stop, unfinished.Checked, unfinished.Excluded));
    }

    private const string Fee = """
        pure Rate(amount: Integer, premium: Boolean, day: Integer): Integer {
          return amount >= 10000 && premium && day < 30 ? 5 : 0

          verify "ordinary" { (amount: 0, premium: false, day: 1) == 0 }
        }
        """;

    [Fact]
    public void ChangeEachConditionInIsolation()
    {
        var (hir, fn) = Bind(Fee);
        var options = new SearchOptions(6, 42);
        var guided = Explore(fn, hir, options);
        Assert.False(guided.Withheld);
        Assert.Equal((SearchStop.Budget, 6), (guided.Stop, guided.Checked));
        static (long, bool, long, long)[] Cases(Search run) => [.. run.Trials.Select(t => (
            (long)(BigInteger)t.Input.Values["amount"], (bool)t.Input.Values["premium"],
            (long)(BigInteger)t.Input.Values["day"], (long)(BigInteger)t.Result!.Value.Value))];
        Assert.Equal([(0L, false, 1L, 0L), (10000, true, 29, 5), (9999, true, 29, 0),
            (10000, false, 29, 0), (10000, true, 30, 0), (10001, true, 29, 5)], Cases(guided));
        Assert.NotEmpty(guided.Trials[1].Taken);
        Assert.All(guided.Trials.Skip(2).Take(3), t => Assert.NotEqual(guided.Trials[1].Taken, t.Taken));
        var control = Explore(fn, hir, options with { Guided = false });
        Assert.Equal(guided.Checked, control.Checked);
        Assert.Equal([0L, 0L, 0L, 0L, 5L, 0L], Cases(control).Select(c => c.Item4));
        Assert.Equal(Cases(control), Cases(Explore(fn, hir, options with { Guided = false })));
        Assert.Equal(Cases(guided), Cases(Explore(fn, hir, options)));
    }

    [Fact]
    public void AVariantNeedsItsOwnObservation()
    {
        var (hir, fn) = Bind(Fee);
        var (changed, _) = Bind(Fee.Replace(">= 10000", "> 10000", StringComparison.Ordinal));
        var options = new SearchOptions(6, 42) { Variant = changed };
        var comparison = Explore(fn, hir, options);
        Assert.Equal((SearchStop.Distinguished, 2), (comparison.Stop, comparison.Checked));
        var difference = Assert.Single(comparison.Trials, t => t.Differs);
        Assert.Equal(new BigInteger(5), difference.Result!.Value.Value);
        Assert.Equal(BigInteger.Zero, difference.Variant!.Value.Value);
        var skipped = Explore(fn, hir, options with { Variant = hir, Comparison = EquivalenceAssessment.Proved() });
        Assert.Equal(SearchStop.Equivalent, skipped.Stop);
        Assert.Empty(skipped.Trials);
    }

    [Fact]
    public void ARecordInsideAUnionContributesItsWholeProduct()
    {
        var (hir, fn) = Bind("""
            shape Flags {
              A: Boolean
              B: Boolean
            }
            union Plan {
              Empty
              Selected(Value: Flags)
            }
            pure Rate(plan: Plan): Plan {
              return plan

              verify "none" { (Plan.Empty) == Plan.Empty }
            }
            """);
        var search = Explore(fn, hir, new(8, 1));
        Assert.Equal((SearchStop.Exhausted, 5L, 5), (search.Stop, search.Population, search.Checked));
        Assert.All(search.Trials, trial => Assert.Equal(SubjectOutcomeKind.Returned, trial.Result!.Value.Kind));
        Assert.Equal([(false, false), (true, false), (false, true), (true, true)], search.Trials.Skip(1).Select(t =>
        {
            var value = Assert.IsType<VariantValue>(t.Result!.Value.Value);
            var record = Assert.IsType<RecordValue>(Assert.Single(value.Payload!));
            return ((bool)record.Fields["A"], (bool)record.Fields["B"]);
        }));
    }

    [Fact]
    public void ListsAreBoundedButNeverExhaustive()
    {
        var (hir, fn) = Bind("""
            pure Rate(flags: List<Boolean>): Integer {
              return flags.Length

              verify "empty" { ([]) == 0 }
            }
            """);
        var search = Explore(fn, hir, new(4, 1));
        Assert.Null(search.Population);
        Assert.Equal(SearchStop.Budget, search.Stop);
        Assert.Equal([0L, 1L, 2L, 3L], search.Trials.Select(t => (long)(BigInteger)t.Result!.Value.Value));
        Assert.Equal([false, false], (object[])search.Trials[2].Input.Values["flags"]);
    }

    [Fact]
    public void StringsObservedByLengthCannotUseNameRepresentatives()
    {
        var (hir, fn) = Bind("""
            private pure Size(s: String): Integer { return s.Length }
            pure Rate(s: String): Integer {
              return Size(s)

              verify "empty" { ("") == 0 }
            }
            """);
        Assert.Null(ExhaustiveComparison(fn, fn, hir, hir, default));
        var search = Explore(fn, hir, new(40, 1));
        Assert.Equal((SearchStop.Budget, null, 40), (search.Stop, search.Population, search.Checked));
        Assert.All(search.Trials, t => Assert.Equal(new BigInteger(((string)t.Input.Values["s"]).EnumerateRunes().Count()),
            t.Result!.Value.Value));
    }

    [Fact]
    public void ExcludeInvalidAliasesAndKeepValidRejections()
    {
        var (hir, fn) = Bind("""
            error E { Bad }
            type Positive: Integer
              check value > 0 rejects E.Bad
              verify "boundary" {
                (0) rejects E.Bad
                (1) == 1
              }

            pure Rate(q: Positive): Integer
              rejects E
              check q != Positive(50) rejects E.Bad
            {
              return 1

              verify "boundary" {
                (1) == 1
                (50) rejects E.Bad
              }
            }
            """);
        var search = Explore(fn, hir, new(4, 1)
        {
            Prior = [
                new(InputSource.Trace, new Dictionary<string, object> { ["q"] = BigInteger.Zero }),
                new(InputSource.Trace, new Dictionary<string, object> { ["q"] = new BigInteger(51) }),
            ],
        });
        Assert.Equal((SearchStop.Budget, 3, 1), (search.Stop, search.Checked, search.Excluded));
        Assert.Equal([SubjectOutcomeKind.Returned, SubjectOutcomeKind.Rejected, null, SubjectOutcomeKind.Returned],
            search.Trials.Select(t => t.Result?.Kind));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    public void DecimalScaleIsPartOfAnInput(string sign)
    {
        var (hir, fn) = Bind($$"""
            pure Rate(d: Decimal): Boolean {
              return d >= {{sign}}1.00

              verify "zero" { (-2.0) == false }
            }
            """);
        var search = Explore(fn, hir, new(3, 1)
        {
            Prior = [new(InputSource.Trace, new Dictionary<string, object> { ["d"] = 1.0m })],
        });
        Assert.Equal(3, search.Checked);
        Assert.Equal(decimal.GetBits(1.0m), decimal.GetBits((decimal)search.Trials[1].Input.Values["d"]));
        Assert.Equal(decimal.GetBits(sign.Length == 0 ? 1.00m : -1.00m), decimal.GetBits((decimal)search.Trials[2].Input.Values["d"]));
    }

    [Fact]
    public void NeverSerializeRawInputsOrSeeds()
    {
        var (hir, fn) = Bind("""
            tag Secret redacts
            @Secret
            private pure Limit(): Integer { return 53951 }
            pure Rate(n: Integer): Boolean {
              return n >= Limit()

              verify "low" { (1) == false }
            }
            """);
        var search = Explore(fn, hir, new(2, 123));
        Assert.True(search.Withheld);
        Assert.Equal("{}", JsonSerializer.Serialize(search));
        Assert.Equal("{}", JsonSerializer.Serialize(search.Trials[1]));
        Assert.Equal("{}", JsonSerializer.Serialize(search.Trials[1].Input));
    }

    [Fact]
    public void AskForAnUnreachedBranchAndVerifyTheAnswer()
    {
        var (hir, fn) = Bind("""
            pure Rate(n: Integer): Integer {
              if (n + n == 8000) { return 7 }
              return 0

              verify "low" { (0) == 0 }
            }
            """);
        var key = new OutcomeKey(3, 3, BranchSiteKind.If, 1);
        var options = new SearchOptions(4, 42) { Missing = [key] };
        var solved = Explore(fn, hir, options);
        var trial = Assert.Single(solved.Trials, t => t.Input.Source == InputSource.Outcome);
        Assert.Equal([key], trial.Taken);
        Assert.Equal(new BigInteger(4000), trial.Input.Values["n"]);
        Assert.Equal(new BigInteger(7), trial.Result!.Value.Value);
        var prior = Explore(fn, hir, options with { Prior = [new(InputSource.Trace, trial.Input.Values)] });
        Assert.Equal(InputSource.Trace, Assert.Single(prior.Trials, t => t.Taken.Contains(key)).Input.Source);
        var dead = Explore(fn, hir, options with { Dead = [key] });
        Assert.DoesNotContain(dead.Trials, t => t.Input.Source == InputSource.Outcome);
    }

    [Fact]
    public void NamedThresholdDoesNotOverflowAtTheTypeLimit()
    {
        var (hir, fn) = Bind("""
            const Maximum: Integer = 9223372036854775807
            pure Rate(n: Integer): Boolean {
              return n == Maximum

              verify "zero" { (0) == false }
            }
            """);
        var search = Explore(fn, hir, new(3, 17));
        Assert.Equal([BigInteger.Zero, new BigInteger(long.MaxValue), new BigInteger(long.MaxValue - 1)],
            search.Trials.Select(t => (BigInteger)t.Input.Values["n"]));
        Assert.Equal([false, true, false], search.Trials.Select(t => (bool)t.Result!.Value.Value));
    }

    [Fact]
    public void FractionalInputsKeepTheExactValue()
    {
        var (hir, fn) = Bind("""
            pure Rate(n: Rational): Rational {
              return n

              verify "zero" { (0.0) == 0.0 }
            }
            """);
        var search = Explore(fn, hir, new(2, 1));
        Assert.Equal(new Runtime.Rational(1, 3), search.Trials[1].Result!.Value.Value);
    }

    [Fact]
    public void TextLengthBoundariesRemainSamples()
    {
        var (hir, fn) = Bind("""
            error E { Invalid }
            type Code: String
              check value.Length == 5 rejects E.Invalid
              verify "length" {
                ("12345") == "12345"
                ("") rejects E.Invalid
              }

            pure Rate(code: Code): Code {
              return code

              verify "local" { ("12345") == "12345" }
            }
            """);
        var search = Explore(fn, hir, new(12, 42));
        Assert.Equal((SearchStop.Budget, null, 12, 0), (search.Stop, search.Population, search.Checked, search.Excluded));
        Assert.All(search.Trials, t => Assert.Equal(5, ((string)t.Input.Values["code"]).Length));
    }

    [Fact]
    public void AnUnresolvedComparisonKeepsItsReasonAndAnInputCanResolveIt()
    {
        var (hir, fn) = Bind(Fee);
        var (other, _) = Bind(Fee.Replace(">= 10000", "> 10000", StringComparison.Ordinal));
        var comparison = new EquivalenceAssessment(EquivalenceVerdict.Refused, Cause: "unsupported expression");
        var options = new SearchOptions(1, 42) { Variant = other, Comparison = comparison };
        var incomplete = Explore(fn, hir, options);
        Assert.Equal((SearchStop.Budget, "unsupported expression"), (incomplete.Stop, incomplete.Reason));
        var input = new Dictionary<string, object>
        {
            ["amount"] = new BigInteger(10000), ["day"] = new BigInteger(12), ["premium"] = true,
        };
        var resolved = Explore(fn, hir, options with
        {
            Budget = 2,
            Comparison = comparison with { Arguments = input, ArgumentsComplete = true },
        });
        Assert.Equal(SearchStop.Distinguished, resolved.Stop);
        Assert.Null(resolved.Reason);
        Assert.Equal(InputSource.Mutation, Assert.Single(resolved.Trials, t => t.Differs).Input.Source);
    }

    [Fact]
    public void CancellationAndZeroBudgetSupplyNoEvidence()
    {
        var (hir, fn) = Bind(Pairs);
        var empty = Explore(fn, hir, new(0, 1));
        Assert.Equal((SearchStop.Budget, 4L, 0), (empty.Stop, empty.Population, empty.Checked));
        Assert.Throws<OperationCanceledException>(() => Explore(fn, hir, new(4, 1), new CancellationToken(true)));
    }

    [Theory]
    [InlineData(0, 5000)]
    [InlineData(1, 10000)]
    public void TargetsIncludeTheFilterAndSelectedAssertion(int index, int threshold)
    {
        var (hir, fn) = Bind("""
            pure Rate(n: Integer): Integer {
              return n

              verify "zero" { (0) == 0 }
              verify "window" forall (n) where n >= 5000 && n <= 5010 {
                (n) == 0
              }
              verify "exception" forall (n) {
                (n) == (n == 10000 ? 0 : n)
              }
            }
            """);
        var search = Explore(fn, hir, new(2, 42) { Claim = fn.Forall[index] });
        Assert.Equal(new BigInteger(threshold), search.Trials[1].Input.Values["n"]);
        Assert.Equal(CaseKind.Fails, search.Trials[1].Assertion!.Value.Kind);
    }

    [Fact]
    public void GenerateInsideRecordChecks()
    {
        var (hir, fn) = Bind("""
            error Fault { Bad }
            shape Order {
              N: Integer
              check N >= 10000 && N <= 10001 rejects Fault.Bad
            }
            pure Rate(order: Order): Integer {
              return order.N

              verify "first" { (Order { N: 10000 }) == 10000 }
            }
            """);
        var search = Explore(fn, hir, new(30, 42));
        Assert.Equal([10000L, 10001L], search.Trials.Where(t => !t.Excluded).Select(t => (long)(BigInteger)t.Result!.Value.Value));
    }

    [Fact]
    public void GenerateTheExactRationalThreshold()
    {
        var (hir, fn) = Bind("""
            pure Rate(n: Rational): Boolean {
              return n == 7 / 11

              verify "zero" { (0.0) == false }
            }
            """);
        var search = Explore(fn, hir, new(2, 42));
        Assert.Equal(new Runtime.Rational(7, 11), search.Trials[1].Input.Values["n"]);
        Assert.Equal(true, search.Trials[1].Result!.Value.Value);
    }

    [Fact]
    public void SuppliedListsCanExceedTheDrawLimit()
    {
        var (hir, fn) = Bind("""
            pure Rate(xs: List<Integer>): Integer {
              return xs.Length

              verify "long" { ([1, 2, 3, 4]) == 4 }
            }
            """);
        var trial = Assert.Single(Explore(fn, hir, new(1, 42)).Trials);
        Assert.Equal(InputSource.Example, trial.Input.Source);
        Assert.Equal(new BigInteger(4), trial.Result!.Value.Value);
    }

    [Fact]
    public void LaterFieldsCanVaryBeyondTheProductLimit()
    {
        var (hir, fn) = Bind("""
            shape Flags {
              A: Boolean
              B: Boolean
              C: Boolean
              D: Boolean
              E: Boolean
              F: Boolean
              G: Boolean
              H: Boolean
              I: Boolean
            }
            pure Rate(flags: Flags): Boolean {
              return flags.I

              verify "off" {
                (Flags { A: false, B: false, C: false, D: false, E: false, F: false, G: false, H: false, I: false }) == false
              }
            }
            """);
        foreach (var guided in new[] { true, false })
        {
            var search = Explore(fn, hir, new(20, 42, guided));
            Assert.Equal(20, search.Checked);
            Assert.Equal([false, true], search.Trials.Select(t => (bool)t.Result!.Value.Value).Distinct().Order());
        }
    }

    [Theory]
    [InlineData("enum Status { Ordinary, Premium }")]
    [InlineData("union Status { Ordinary\n Premium }")]
    public void FocusOnTheComparedCaseAndResumeAfterAnUnansweredGoal(string declaration)
    {
        var (hir, fn) = Bind(declaration + "\n" + """
            pure Rate(amount: Integer, status: Status, day: Integer): Integer {
              return amount >= 10000 && status == Status.Premium && day < 30 ? 5 : 0

              verify "ordinary" { (amount: 0, status: Status.Ordinary, day: 1) == 0 }
            }
            """);
        var search = Explore(fn, hir, new(6, 42) { Missing = [new OutcomeKey(10, 1, BranchSiteKind.If, 1)] });
        Assert.Equal([(10000L, "Premium", 29L), (9999, "Premium", 29), (10000, "Ordinary", 29),
            (10000, "Premium", 30), (10001, "Premium", 29)], search.Trials.Skip(1).Select(t =>
            ((long)(BigInteger)t.Input.Values["amount"], ((VariantValue)t.Input.Values["status"]).Variant,
                (long)(BigInteger)t.Input.Values["day"])));
    }

    [Fact]
    public void AModelCanNameAnEnumOrAPayloadFreeCase()
    {
        var (hir, fn) = Bind("""
            enum Status { Ordinary, Premium }
            union Plan { Standard
              Premium }
            pure Rate(status: Status, plan: Plan): Boolean {
              return status == Status.Premium && plan == Plan.Premium

              verify "ordinary" { (Status.Ordinary, Plan.Standard) == false }
            }
            """);
        var model = new WitnessModel(WitnessKind.Shape, Fields: new Dictionary<string, WitnessModel>
        {
            ["status"] = new(WitnessKind.Primitive, "Premium"),
            ["plan"] = new(WitnessKind.Variant, VariantName: "Premium"),
        });
        Assert.Null(SearchInput.FromWitness(fn, hir, model with { Fields = new Dictionary<string, WitnessModel>(model.Fields!)
        {
            ["status"] = new(WitnessKind.Primitive, "Missing"),
        } }));
        var input = Assert.IsType<SearchInput>(SearchInput.FromWitness(fn, hir, model));
        var search = Explore(fn, hir, new(2, 42) { Prior = [input] });
        Assert.Equal(InputSource.Witness, search.Trials[1].Input.Source);
        Assert.Equal(true, search.Trials[1].Result!.Value.Value);
    }

    [Fact]
    public void FocusOnTheComparedFieldsOfOneOrder()
    {
        var (hir, fn) = Bind("""
            shape Order {
              Amount: Integer
              Premium: Boolean
              Day: Integer
            }
            pure Rate(order: Order): Integer {
              return order.Amount >= 10000 && order.Premium && order.Day < 30 ? 5 : 0

              verify "ordinary" { (Order { Amount: 0, Premium: false, Day: 1 }) == 0 }
            }
            """);
        var search = Explore(fn, hir, new(6, 42));
        Assert.Equal([0L, 5L, 0L, 0L, 0L, 5L], search.Trials.Select(t => (long)(BigInteger)t.Result!.Value.Value));
    }

    [Fact]
    public void NeverProposeAProtectedConstantOrItsNeighbours()
    {
        var (hir, fn) = Bind("""
            tag Credential redacts
            @Credential
            const Threshold: Integer = 9139
            pure Rate(n: Integer): Boolean {
              return n >= Threshold

              verify "low" { (1) == false }
            }
            """);
        var search = Explore(fn, hir, new(8, 42));
        Assert.Equal(8, search.Checked);
        Assert.DoesNotContain(search.Trials, t => Math.Abs((decimal)(BigInteger)t.Input.Values["n"] - 9139) <= 1);
        Assert.True(search.Withheld);
    }

    [Fact]
    public void ProtectEvidenceWhenAHelperReadsAProtectedConstant()
    {
        var (hir, fn) = Bind("""
            tag Secret redacts
            @Secret
            const Threshold: Integer = 53951
            private pure Above(n: Integer): Boolean { return n >= Threshold }
            pure Rate(n: Integer): Boolean {
              return Above(n)

              verify "low" { (1) == false }
            }
            """);
        var search = Explore(fn, hir, new(8, 42));
        Assert.True(search.Withheld);
        Assert.Equal(8, search.Checked);
    }

    [Theory]
    [InlineData("private pure Pin(): @Secret Integer { return 53951 }", "Pin()")]
    [InlineData("private pure IsPin(n: @Secret Integer): Boolean { return n == 53951 }", "IsPin(n)")]
    public void ProtectSeedsFromAHelperEvenWhenItsResultDoesNotDecideABranch(string helper, string call)
    {
        var (hir, fn) = Bind($$"""
            tag Secret redacts
            {{helper}}
            pure Rate(n: Integer): Integer {
              let _unused = {{call}}
              return n
              verify "low" { (1) == 1 }
            }
            """);
        var search = Explore(fn, hir, new(50, 42));
        Assert.Contains(search.Trials, trial => (BigInteger)trial.Input.Values["n"] == 53951);
        Assert.True(search.Withheld);
    }

    [Theory]
    [InlineData("const Threshold: Integer = 53951", "Threshold", false)]
    [InlineData("@Secret\nconst Threshold: Integer = 53951", "Threshold", true)]
    [InlineData("pure Minimum(): @Secret Integer { return 53951\nverify \"limit\" { () == 53951 } }", "Minimum()", true)]
    public void ProtectThresholdsInParameterChecks(string declaration, string threshold, bool secret)
    {
        var (hir, fn) = Bind($$"""
            error E { Bad }
            tag Secret redacts
            {{declaration}}
            type Big: Integer
              check value >= {{threshold}} rejects E.Bad
              verify "big" {
                (60000) == 60000
                (1) rejects E.Bad
              }
            pure Rate(n: Big): Integer {
              if (n > 100000) { return 7 }
              return 0
              verify "x" { (200000) == 7 }
            }
            """);
        var key = new OutcomeKey(fn.Location.Line + 1, 3, BranchSiteKind.If, 0);
        var search = Explore(fn, hir, new(8, 42) { Missing = [key] });
        Assert.Contains(search.Trials, t => t.Taken.Contains(key));
        Assert.Equal(secret, search.Withheld);
    }

    [Theory]
    [InlineData("type Big: Integer check value >= Threshold rejects E.Bad", "let b: Big = n", "b")]
    [InlineData("shape Item { Amount: Integer\ncheck Amount >= Threshold rejects E.Bad }", "let item = Item { Amount: n }", "item.Amount")]
    [InlineData("type Big: Integer check value >= Threshold rejects E.Bad\npure Make(n: Integer): Big rejects E { return n\nverify \"both\" { (60000) == 60000\n(1) rejects E.Bad } }", "let b = Make(n)", "b")]
    public void ProtectTypeChecksInsideTheBody(string declaration, string step, string amount)
    {
        var (hir, fn) = Bind($$"""
            error E { Bad }
            tag Credential redacts
            @Credential
            const Threshold: Integer = 53951
            {{declaration}}
            pure Rate(n: Integer): Integer rejects E {
              {{step}}
              if ({{amount}} > 100000) { return 7 }
              return 0
              verify "high" {
                (200000) == 7
                (1) rejects E.Bad
              }
            }
            """);
        var key = new OutcomeKey(fn.Location.Line + 2, 3, BranchSiteKind.If, 0);
        var search = Explore(fn, hir, new(8, 42) { Missing = [key] });
        Assert.Contains(search.Trials, t => t.Taken.Contains(key));
        Assert.True(search.Withheld);
    }

    [Fact]
    public void ProtectChecksInsideAListOfRecords()
    {
        var (hir, fn) = Bind("""
            tag Secret redacts
            error E { Bad }
            @Secret
            const Threshold: Integer = 53951
            shape Item {
              Amount: Integer
              check Amount >= Threshold rejects E.Bad
            }
            pure Rate(items: List<Item>): Integer {
              return items.Length
              verify "empty" { ([]) == 0 }
            }
            """);
        var search = Explore(fn, hir, new(8, 42));
        Assert.True(search.Checked > 0);
        Assert.True(search.Withheld);
    }

    [Fact]
    public void StartAtBothConstrainedConstants()
    {
        var (hir, fn) = Bind("""
            error E { Bad }
            type Money: Integer
              check value >= 0 rejects E.Bad
              verify "valid" {
                (1) == 1
                (-1) rejects E.Bad
              }
            const Free: Money = 10000
            const Minimum: Money = 5000
            pure Rate(amount: Money, deposit: Money): Boolean {
              return amount >= Free && deposit >= Minimum
              verify "low" { (1, 1) == false }
            }
            """);
        var search = Explore(fn, hir, new(2, 42));
        Assert.Equal([false, true], search.Trials.Select(t => (bool)t.Result!.Value.Value));
    }

    [Fact]
    public void KeepNegatedAndExplicitlyFalseConditionsSatisfied()
    {
        const string source = """
            shape Flags {
              A: Boolean
              B: Boolean
              C: Boolean
              D: Boolean
              E: Boolean
              F: Boolean
              N: Integer
            }
            pure Rate(flags: Flags): Boolean {
              return !flags.A && flags.B == false && flags.C

              verify "off" {
                (Flags { A: false, B: false, C: false, D: false, E: false, F: false, N: 0 }) == false
              }
            }
            """;
        var (hir, fn) = Bind(source);
        var (changed, _) = Bind(source.Replace("flags.C", "flags.D", StringComparison.Ordinal));
        var search = Explore(fn, hir, new(6, 42) { Variant = changed });
        var trial = Assert.Single(search.Trials, t => t.Differs);
        var fields = Assert.IsType<RecordValue>(trial.Input.Values["flags"]).Fields;
        Assert.Equal([false, false, true, false], new[] { fields["A"], fields["B"], fields["C"], fields["D"] });
        Assert.Equal(true, trial.Result!.Value.Value);
        Assert.Equal(false, trial.Variant!.Value.Value);
    }

    [Fact]
    public void AContradictedProofRequiresFreshEvidence()
    {
        var (hir, fn) = Bind(Pairs);
        var options = new SearchOptions(4, 42) { Claim = fn.Forall[0] };
        var first = Explore(fn, hir, options);
        var failing = first.Trials.Last();
        Trial? Replay(SearchInput input) => Explore(fn, hir, options with { Replay = input }).Trials.SingleOrDefault();
        Assert.Equal((Finding.ToolchainError, failing), ProjectExploration.Confirm(first, true, Replay));
        Assert.Equal((Finding.Violation, failing), ProjectExploration.Confirm(first, false, Replay));
        Assert.Equal((Finding.Incomplete, failing), ProjectExploration.Confirm(first, true, _ => null));
        Assert.Equal((Finding.Incomplete, failing), ProjectExploration.Confirm(first, false, _ => first.Trials[0]));
    }

    [Fact]
    public void AClaimUsesItsOwnDomainAndFilter()
    {
        var (hir, fn) = Bind("""
            pure Rate(n: Integer): Integer {
              return n
              verify "zero" { (0) == 0 }
              verify "only one" forall (positive: Boolean) where positive {
                (positive ? 1 : 0) == 0
              }
            }
            """);
        var search = Explore(fn, hir, new(4, 42) { Claim = fn.Forall[0] });
        Assert.Equal((SearchStop.Exhausted, 2L, 1, 1), (search.Stop, search.Population, search.Checked, search.Excluded));
        Assert.Equal([CaseKind.Excluded, CaseKind.Fails], search.Trials.Select(t => t.Assertion!.Value.Kind));
    }
}
