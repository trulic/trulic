using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Tests.Smt;

public sealed class ExplorationBudgetTests
{
    private const string Target = "Check.Fees.Due";
    private const string Amounts = """
        module Check.Amounts
        pure Amount(n: Integer): Integer {
          return n
          verify "one" { (1) == 1 }
        }
        """;
    private const string Fees = """
        module Check.Fees
        import Check.Amounts
        pure Due(n: Integer): Integer {
          return Amount(n) + 0
          verify "one" { (1) == 1 }
          verify "same" forall (n) { (n) == n }
        }
        pure Other(n: Integer): Integer {
          return n
          verify "two" { (2) == 2 }
        }
        """;

    private static VerifyRun Program(string amounts = Amounts, string fees = Fees) => new([], [])
    {
        Modules = [TrulicParser.Parse(amounts), TrulicParser.Parse(fees)],
        ModulePaths = ["Amounts.trulic", "Fees.trulic"],
        ReferenceModules = new HashSet<string> { "Check.Amounts" },
    };

    private static readonly ExplorationConfig Options = new(Budget: 34, Engines: "evaluator", Claims: false);

    private static MutationRatchet.Stored Baseline(VerifyRun run)
    {
        var entries = MutationRatchet.Current(run.Modules)
            .ToDictionary(p => p.Key, p => p.Value with { Variants = [], Verdicts = DocMutationCounts.Of([]) }, StringComparer.Ordinal);
        DocMutationVariant[] variants =
        [
            new(Target, [Target], "ArithmeticSwap", "+ -> -", 1, DocMutationVerdict.Indistinguishable,
                null, null, null, null, null, null),
        ];
        entries[Target] = entries[Target] with { Verdicts = DocMutationCounts.Of(variants), Variants = variants };
        return MutationRatchet.Read(MutationRatchet.Write(entries)).Stored!;
    }

    [Fact]
    public void RotateTheFirstTurnWhenOnlyOneInputFits()
    {
        var run = Program();
        foreach (var seed in new[] { 0, 1, 2 })
        {
            var checks = ProjectExploration.Run(run, Options with { Budget = 1, Seed = seed }, default);
            Assert.Equal(2, checks.Count);
            var active = checks[seed % 2];
            Assert.Equal((1, 1), (active.Spent, active.Search.Independent));
            Assert.True(Assert.Single(active.Search.Trials).Input.Source.HasFlag(InputSource.Draw));
            Assert.Equal("no budget", checks[1 - seed % 2].Search.Reason);
        }
    }

    [Fact]
    public void ACurrentSurvivorGetsExtraTurnsButTheCatalogMustMatch()
    {
        var run = Program();
        var baseline = Baseline(run);
        var checks = ProjectExploration.Run(run, Options, default, baseline);
        Assert.Equal([(Focus.Survivor, 23), (Focus.Routine, 11)], checks.Select(c => (c.Focus, c.Spent)));
        var stale = ProjectExploration.Run(run, Options, default, baseline with { Catalog = baseline.Catalog - 1 });
        Assert.Equal([(Focus.Routine, 17), (Focus.Routine, 17)], stale.Select(c => (c.Focus, c.Spent)));
    }

    [Theory]
    [InlineData("return n", "return 0", true)]
    [InlineData("verify \"one\" { (1) == 1 }", "verify \"one\" { (2) == 2 }", false)]
    [InlineData("(n) == n", "(n) >= n", false)]
    public void AChangeInvalidatesTheSurvivor(string from, string to, bool imported)
    {
        var baseline = Baseline(Program());
        var run = imported ? Program(amounts: Amounts.Replace(from, to, StringComparison.Ordinal))
            : Program(fees: Fees.Replace(from, to, StringComparison.Ordinal));
        var checks = ProjectExploration.Run(run, Options, default, baseline);
        Assert.Equal([(Focus.Changed, 21), (Focus.Routine, 13)], checks.Select(c => (c.Focus, c.Spent)));
        var fresh = ProjectExploration.Run(run, Options, default, baseline);
        Assert.Equal(checks.SelectMany(Calls), fresh.SelectMany(Calls));
        if (imported) Assert.All(Calls(checks[0]), c => Assert.Equal(System.Numerics.BigInteger.Zero, c.Result));

        static IEnumerable<(object Input, object Result)> Calls(ExplorationCheck check) =>
            check.Search.Trials.Select(t => (t.Input.Values["n"], t.Result!.Value.Value));
    }

    [Fact]
    public void ADisputedProofOutranksARefusalAndAMissedOutcome()
    {
        var key = new OutcomeKey(4, 3, BranchSiteKind.If, 1);
        var run = Program() with
        {
            UntakenOutcomes = new Dictionary<string, IReadOnlySet<OutcomeKey>> { [Target] = new HashSet<OutcomeKey> { key } },
        };
        var refusal = new VerificationResult("claim", "Fees.trulic", 6, 3, VerificationState.Verified,
            TargetFunction: Target, SampledCases: 100);
        var dispute = refusal with { CrossCheck = new(CrossCheckKind.Disputed, "different answers") };
        var dead = run with { DeadOutcomes = run.UntakenOutcomes };
        Assert.Equal([Focus.Routine, Focus.MissedOutcome, Focus.SolverGap, Focus.Disagreement],
            new[] { dead, run, run with { Results = [refusal] }, run with { Results = [dispute] } }
                .Select(r => ProjectExploration.Run(r, Options, default)[0].Focus));
    }

    [Fact]
    public void AProvedRuleKeepsFreshDrawsAcrossChangedTargets()
    {
        var run = Program();
        var proof = new VerificationResult("forall_Due_same", "Fees.trulic", 6, 3, VerificationState.Verified,
            TargetFunction: Target, ClaimKind: Trulic.Runtime.Internal.Verification.ClaimKind.Forall);
        var config = Options with { Budget = 100, Rule = Target, Claims = true };
        var checks = ProjectExploration.Run(run with { Results = [proof] }, config, default);
        Assert.Equal([(false, 100, 10), (true, 0, 0)], checks.Select(c => (c.Proved, c.Spent, c.Search.Independent)));
        Assert.Equal(100, checks[1].Search.Checked);
        var changed = Program(fees: Fees.Replace("(1) == 1", "(7000) == 7000", StringComparison.Ordinal));
        var other = ProjectExploration.Run(changed, config with { Claims = false }, default)[0];
        Assert.Equal(Control(checks[0]), Control(other));
        Assert.NotEqual(Control(other), Control(ProjectExploration.Run(changed,
            config with { Claims = false, Seed = 123 }, default)[0]));

        static object[] Control(ExplorationCheck c) =>
            c.Search.Trials.Take(c.Search.Independent).Select(t => t.Input.Values["n"]).ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnsupportedEntriesCannotTakeTheOnlyTurn(bool emitting)
    {
        const string events = """
            module Check.Events
            union Event { Done }
            pure Notify(n: Integer): Integer {
              emit Event.Done
              return n
              verify "one" { (1) == 1 emits [Event.Done] }
            }
            """;
        const string host = """
            extern module Check.Host impl "Host.impl.cs"
            public extern Cap(n: Integer): Integer because "the host caps"
            """;
        const string imported = """
            module Check.Use
            import Check.Host
            pure ViaHost(n: Integer): Integer rejects ExternFault {
              return Cap(n)
              verify "one" { (1) == 1 }
              verify "identity" forall (n) { (n) == n }
            }
            """;
        var run = new VerifyRun([], [])
        {
            Modules = emitting ? [TrulicParser.Parse(Amounts), TrulicParser.Parse(events)]
                : [TrulicParser.Parse(Amounts), TrulicParser.Parse(host), TrulicParser.Parse(imported)],
            ModulePaths = emitting ? ["Amounts.trulic", "Events.trulic"] : ["Amounts.trulic", "Host.trulic", "Use.trulic"],
        };
        var checks = ProjectExploration.Run(run, new(Budget: 1, Seed: 1), default);
        Assert.Equal(("Check.Amounts.Amount", 1, 1), (checks[0].Target, checks[0].Spent, checks[0].Search.Checked));
        Assert.Equal(emitting ? ["the rule emits events"] : new[] { "host call Check.Host.Cap", "unsupported function" },
            checks.Skip(1).Select(c => c.Search.Reason));
        Assert.All(checks.Skip(1), c => Assert.Equal((SearchStop.Unavailable, 0), (c.Search.Stop, c.Spent)));
    }

    [Theory]
    [InlineData("(n) == Cap(n)", "")]
    [InlineData("(n) == n", "where Cap(n) > 0")]
    public void AHostCallInTheAssertionOrFilterCannotUseTheBudget(string row, string filter)
    {
        var host = TrulicParser.Parse("""
            extern module Check.Host impl "Host.impl.cs"
            public extern Cap(n: Integer): Integer because "the host caps"
            """);
        var app = TrulicParser.Parse($$"""
            module Check.Use
            import Check.Host
            pure Fee(n: Integer): Integer {
              return n
              verify "one" { (1) == 1 }
              verify "identity" forall (n) {{filter}} { {{row}} }
            }
            """);
        var run = new VerifyRun([], [])
        {
            Modules = [TrulicParser.Parse(Amounts), host, app],
            ModulePaths = ["Amounts.trulic", "Host.trulic", "Use.trulic"],
        };
        var checks = ProjectExploration.Run(run, new(Budget: 1, Seed: 1), default);
        Assert.Equal([1, 0, 0], checks.Select(c => c.Spent));
        Assert.Equal([null, "scope contains host code", "host call Check.Host.Cap"], checks.Select(c => c.Search.Reason));
    }

    [Theory]
    [InlineData(true, 21, 13)]
    [InlineData(false, 17, 17)]
    public void AHistoryInTheInputTypeGetsExtraTurns(bool history, int expected, int other)
    {
        var off = history ? "then Stop()" : "Stop(Lamp { State: Light.On })";
        var module = TrulicParser.Parse($$"""
            module Check.Signals
            union Light { Off, On }
            shape Lamp {
              State: Light
              transitions on State {
                Go: Off => On
                Stop: On => Off
                verify "cycle" {
                  Go(Lamp { State: Light.Off }) is { State: Light.On }
                  {{off}} is { State: Light.Off }
                }
              }
            }
            pure Due(lamp: Lamp, n: Integer): Integer {
              return lamp.State == Light.On ? n : 0
              verify "off" { (Lamp { State: Light.Off }, 2) == 0 }
            }
            pure Other(n: Integer): Integer {
              return n
              verify "two" { (2) == 2 }
            }
            """);
        var run = new VerifyRun([], []) { Modules = [module], ModulePaths = ["Signals.trulic"] };
        var checks = ProjectExploration.Run(run, Options, default);
        Assert.Equal([(history ? Focus.History : Focus.Routine, expected), (Focus.Routine, other)],
            checks.Select(c => (c.Focus, c.Search.Checked)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DrawBetweenTheLimitsOfAPercentage(bool nested)
    {
        var module = TrulicParser.Parse(nested ? """
            module Check.Rates
            error E { Invalid }
            shape Rate { A: Integer, B: Integer }
            shape Order {
              Percent: Rate
              check Percent.A >= 0 && Percent.A <= 100 && Percent.B >= 0 && Percent.B <= 100 rejects E.Invalid
            }
            pure Total(order: Order): Integer {
              return order.Percent.A + order.Percent.B
              verify "one" { (Order { Percent: Rate { A: 0, B: 1 } }) == 1 }
            }
            """ : """
            module Check.Rates
            error E { Invalid }
            type Percent: Integer
              check value >= 0 && value <= 100 rejects E.Invalid
              verify "zero" { (0) == 0 }
            pure Total(a: Percent, b: Percent): Integer {
              return a + b
              verify "one" { (0, 1) == 1 }
            }
            """);
        var run = new VerifyRun([], []) { Modules = [module], ModulePaths = ["Rates.trulic"] };
        var search = Assert.Single(ProjectExploration.Run(run, Options with { Budget = 10000 }, default)).Search;
        Assert.True(search.Checked >= 1000, $"Only {search.Checked} percentage pairs reached the rule.");
        Assert.Equal((10000, 0), (search.Checked + search.Excluded, search.Trials.Count(t => t.Lost)));
    }

    [Fact]
    public void ALowerBoundAboveTheSmallDrawsStillLeavesWideInputs()
    {
        var module = TrulicParser.Parse("""
            module Check.Rates
            error E { Invalid }
            type Large: Integer
              check value >= 2000 rejects E.Invalid
              verify "least" { (2000) == 2000 }
            pure Total(a: Large): Integer {
              return a
              verify "least" { (2000) == 2000 }
            }
            """);
        var run = new VerifyRun([], []) { Modules = [module], ModulePaths = ["Rates.trulic"] };
        var search = Assert.Single(ProjectExploration.Run(run, Options with { Budget = 1000 }, default)).Search;
        Assert.True(search.Checked >= 100, $"Only {search.Checked} large inputs reached the rule.");
        Assert.Equal((1000, 0), (search.Checked + search.Excluded, search.Trials.Count(t => t.Lost)));
    }

    [Fact]
    public void AFilterCanAdmitSeveralBindingsTogether()
    {
        var module = TrulicParser.Parse("""
            module Check.Rates
            union Event { Done }
            pure Sum(a: Integer, b: Integer, c: Integer): Integer {
              emit Event.Done
              return a * 7 + b * 3 + c > 9000 ? 0 : a
              verify "one" { (1, 1, 1) == 1 emits [Event.Done] }
              verify "filtered" forall (a, b, c) where a >= 0 && b >= 0 && c >= 0 && a < 1000 && b < 1000 && c < 1000 {
                (a, b, c) == a
              }
            }
            """);
        var run = new VerifyRun([], []) { Modules = [module], ModulePaths = ["Rates.trulic"] };
        var claim = Assert.Single(ProjectExploration.Run(run, new(Budget: 1000, Seed: 5), default), c => c.Assertion == 1);
        Assert.Equal(Finding.Violation, claim.Finding);
        Assert.True(claim.Search.Checked >= 100, $"Only {claim.Search.Checked} triples passed the filter.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NamedLimitsGuideTheSearch(bool alias)
    {
        var type = alias ? "Percent" : "Integer";
        var filter = alias ? "" : "where a >= Least && a <= Most && b >= Least && b <= Most";
        var module = TrulicParser.Parse($$"""
            module Check.Rates
            error E { Invalid }
            union Event { Done }
            const Least: Integer = 0
            const Most: Integer = 100
            type Percent: Integer
              check value >= Least && value <= Most rejects E.Invalid
              verify "one" { (1) == 1 }
            pure Total(a: {{type}}, b: {{type}}): Integer {
              emit Event.Done
              return a * 7 + b * 3 > 500 && a * 7 + b * 3 < 600 && a + b < 95 ? 0 : a
              verify "one" { (1, 1) == 1 emits [Event.Done] }
              verify "same" forall (a: {{type}}, b: {{type}}) {{filter}} { (a, b) == a + 0 }
            }
            """);
        var run = new VerifyRun([], []) { Modules = [module], ModulePaths = ["Rates.trulic"] };
        var claim = Assert.Single(ProjectExploration.Run(run, new(Budget: 10000, Seed: 2), default), c => c.Assertion == 1);
        Assert.Equal(Finding.Violation, claim.Finding);
        Assert.True(claim.Search.Checked >= 1000, $"Only {claim.Search.Checked} pairs reached the assertion.");
    }

    [Theory]
    [InlineData("value >= 0 && value <= 100", 101, 101)]
    [InlineData("-1 < value && Limit > value", 101, 101)]
    [InlineData("value >= Limit && value <= Most", 50, 50)]
    [InlineData("value >= 0 && value <= 100 && value != 50", 101, 100)]
    [InlineData("value >= 0 || value <= 100", 1000, 1000)]
    [InlineData("value >= 0 && value <= 100000", 1000, 1000)]
    public void AnIntegerBetweenTwoLimitsEndsAtItsLastValue(string condition, int inputs, int checkedInputs)
    {
        var module = TrulicParser.Parse($$"""
            module Check.Rates
            error E { Invalid }
            const Limit: Integer = 101
            const Most: Integer = 150
            type Percent: Integer
              check {{condition}} rejects E.Invalid
              verify "one" { (1) == 1 }
            pure Keep(a: Percent): Integer {
              return a
              verify "one" { (1) == 1 }
            }
            """);
        var run = new VerifyRun([], []) { Modules = [module], ModulePaths = ["Rates.trulic"] };
        var search = Assert.Single(ProjectExploration.Run(run, new(Budget: 1000, Seed: 42), default)).Search;
        Assert.Equal((inputs < 1000 ? SearchStop.Exhausted : SearchStop.Budget, inputs, checkedInputs),
            (search.Stop, search.Trials.Count, search.Checked));
        Assert.Equal(inputs < 1000 ? checkedInputs : 1000,
            search.Trials.Where(t => !t.Excluded).Select(t => t.Input.Values["a"]).Distinct().Count());
    }

    /// <summary>The rule compares with 200, which the type excludes. Only the input at half the peak overflows the sum.</summary>
    [Theory]
    [InlineData("shape Line { X: Integer\n check X >= 10 && X <= 16 rejects E.Invalid }", "Line { X: 11 }", "a.X", 26, 7, 7)]
    [InlineData("type Line: Integer\n check value >= 100 && value <= 130 && value * value >= 11025 && value * value < 16641 rejects E.Invalid",
        "105", "a", 226, 31, 24)]
    public void AFiniteSearchHoldsEveryValueBetweenTheLimits(string type, string example, string x, int peak, int inputs, int checkedInputs)
    {
        var module = TrulicParser.Parse($$"""
            module Check.Rates
            error E { Invalid }
            {{type}}
            pure Fee(a: Line): Boolean {
              return 9223372036854775807 + (1 - ({{x}} * 2 - {{peak}}) * ({{x}} * 2 - {{peak}})) < 0 || {{x}} == 200
              verify "one" { ({{example}}) == false }
            }
            """);
        var run = new VerifyRun([], []) { Modules = [module], ModulePaths = ["Rates.trulic"] };
        for (var seed = 1; seed <= 20; seed++)
        {
            var check = Assert.Single(ProjectExploration.Run(run, new(Rule: "Check.Rates.Fee", Budget: 1000, Seed: seed), default));
            Assert.Equal((SearchStop.Exhausted, inputs, checkedInputs, Finding.Defect),
                (check.Search.Stop, check.Search.Trials.Count, check.Search.Checked, check.Finding));
        }
    }

    [Fact]
    public void ARecordLimitsItsOwnFieldsOnly()
    {
        var module = TrulicParser.Parse("""
            module Check.Rates
            error E { Invalid }
            shape Rate { A: Integer, B: Integer }
            shape Order {
              A: Boolean
              Rate: Rate
              check Rate.A >= 0 && Rate.A <= 4 && Rate.B >= 0 && Rate.B < 3 rejects E.Invalid
              check Rate.A + Rate.B != 6 rejects E.Invalid
            }
            shape Open {
              Rate: Rate
              B: Integer
              check B >= 0 && B <= 4 rejects E.Invalid
            }
            pure Total(order: Order): Integer {
              return order.A ? order.Rate.A : order.Rate.B
              verify "one" { (Order { A: true, Rate: Rate { A: 1, B: 0 } }) == 1 }
            }
            pure Sum(open: Open): Boolean {
              return open.Rate.B > open.B
              verify "one" { (Open { Rate: Rate { A: 1, B: 0 }, B: 1 }) == false }
            }
            """);
        var run = new VerifyRun([], []) { Modules = [module], ModulePaths = ["Rates.trulic"] };
        var searches = ProjectExploration.Run(run, new(Budget: 1000, Seed: 42), default).Select(check => check.Search).ToArray();
        Assert.Equal([(SearchStop.Exhausted, 30L, 28, 2), (SearchStop.Budget, null, 970, 0)],
            searches.Select(s => (s.Stop, s.Population, s.Checked, s.Excluded)));
    }
}
