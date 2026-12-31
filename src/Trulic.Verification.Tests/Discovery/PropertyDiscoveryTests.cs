using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Verification.Discovery;
using Trulic.Verification.DiscoveryPolicy;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Discovery;

public sealed class PropertyDiscoveryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-discovery-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static VerifyRun Verify(string? cacheRoot, bool execute, params string[] modules)
    {
        var sources = modules.Select((text, i) => ParsedSource.Parse($"/rules/M{i}.trulic", text)).ToList();
        var run = VerifyRunner.RunParsed(sources, cacheRoot, config: null, "/rules", null, CancellationToken.None, execute);
        // The rules here owe rows (TRULIC3xxx), which the search does not read.
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal)));
        return run;
    }

    private static VerifyRun Analyze(params string[] modules) => Verify(cacheRoot: null, execute: false, modules);

    private static DiscoveryRun Search(VerifyRun run, bool wide = false, DiscoveryCache? cache = null,
        int limit = DiscoverySearch.DefaultLimit, uint steps = 0, CancellationToken token = default) =>
        PropertyDiscovery.Run(run, new(wide, Cache: cache) { Limit = limit, Steps = steps }, token);

    private DiscoveryRun Saved(params string[] modules) => Search(Analyze(modules), cache: DiscoveryCache.ForRoot(_root));

    private string[] SavedFiles() => Path.Combine(_root, ".trulic", "proof-cache", "discovery") is var folder && Directory.Exists(folder)
        ? Directory.GetFiles(folder) : [];

    private static string[] Confirmed(DiscoveryRun found) => [.. found.Confirmed.Select(Told)];

    private static string[] Answered(DiscoveryRun found) => [.. found.Properties.Select(p => $"{p.Answer} {Told(p)}")];

    private static string Told(DiscoveredProperty p) =>
        $"{p.Candidate.Target} {p.Candidate.Operator} {(p.Candidate.Constant is { } name ? name + "=" : "")}{p.Candidate.Shown}";

    private static string Points(string claims) => $$"""
        module Loyalty

        const Most: Integer = 12

        type Small: Integer
          check value >= 0 && value <= 3 rejects OutOfRange

        pure Points(orders: Integer): Integer {
          return orders > 12 ? 12 : orders

          verify "cap" {
            (13) == 12
            (11) == 11
          }
          {{claims}}
        }
        """;

    [Theory]
    [InlineData("""verify "discovery 0" forall (orders) { (orders) <= 12 }""")]
    [InlineData("""verify "discovery 0" forall (orders) { (orders) < 13 }""")]
    [InlineData("""verify "a named limit" forall (n: Integer) { (n) <= Most }""")]
    [InlineData("""verify "a law" forall (orders) { assert it(orders) <= 12 }""")]
    [InlineData("""verify "a law from the right" forall (orders) { assert 13 > it(orders) && it(orders) <= orders }""")]
    [InlineData("""verify "a law by name" forall (orders) { assert Points(orders) <= 12 }""")]
    [InlineData("""verify "a named input" forall (n: Integer) { (orders: n) <= 12 }""")]
    [InlineData("""verify "a law by name with a named input" forall (n: Integer) { assert 12 >= Points(orders: n) }""")]
    [InlineData("""verify "a pattern" forall (orders) { (orders) is { value <= 12 } }""")]
    [InlineData("""verify "a pattern from the right" forall (orders) { (orders) is { 13 > value } }""")]
    [InlineData("""verify "a pattern with a law" forall (orders) { (orders) is { it(orders) <= 12 } }""")]
    [InlineData("""verify "a pattern with a law by name" forall (orders) { (orders) is { Points(orders) <= 12 } }""")]
    [InlineData("""verify "a pattern with a law on any row" forall (orders) { (9) is { it(orders) <= 12 } }""")]
    [InlineData("""verify "a pattern with two parts" forall (orders) { (orders) is { value <= orders && value <= 12 } }""")]
    [InlineData("""verify "a pattern with two items" forall (orders) { (orders) is { value <= orders, value < 13 } }""")]
    public void ALimitThatTheAuthorStatesIsNotReported(string claim) =>
        Assert.Empty(Confirmed(Search(Analyze(Points(claim)))));

    [Theory]
    [InlineData("")]
    [InlineData("""verify "discovery 0" forall (orders) { (orders) <= 13 }""")]
    [InlineData("""verify "discovery 0" forall (orders) where orders > 0 { (orders) <= 12 }""")]
    [InlineData("""verify "discovery 0" forall (few: Small) { (few) <= 12 }""")]
    [InlineData("""verify "discovery 0" forall (orders) { assert it(orders) <= 12 || orders > 5 }""")]
    [InlineData("""verify "discovery 0" forall (orders) { (orders) is { value <= 12 || value <= orders } }""")]
    [InlineData("""verify "discovery 0" forall (orders) { assert Points(orders - 1) <= 12 }""")]
    [InlineData("""verify "discovery 0" forall (orders) { (9) is { value <= 12 } }""")]
    [InlineData("""verify "discovery 0" forall (value: Integer) { (value) is { it(value) <= 12 } }""")]
    public void AWeakerOrNarrowerClaimLeavesTheLimitToReport(string claim) =>
        Assert.Equal(["Loyalty.Points <= 12"], Confirmed(Search(Analyze(Points(claim)))));

    [Theory]
    [InlineData("(tier) <= 40")]
    [InlineData("(tier) <= Most")]
    [InlineData("assert it(tier) <= 40")]
    [InlineData("assert Off(tier) <= Most")]
    [InlineData("(tier) is { value <= 40 }")]
    [InlineData("(tier) is { value <= Most }")]
    [InlineData("assert it(tier).Value <= 40")]
    [InlineData("assert it(tier).Value <= Most.Value")]
    [InlineData("(tier) <= Most.Value")]
    [InlineData("(tier) is { value.Value <= 40 }")]
    [InlineData("(tier) is { Value <= 40 }")]
    [InlineData("(tier) is { Value: <= 40 }")]
    [InlineData("(tier) is { it(tier).Value <= 40 }")]
    public void ALimitOnAnAliasIsStatedTheSameWay(string claim)
    {
        var found = Search(Analyze($$"""
            module Discounts
            type Percent: Integer
              check value >= 0 && value <= 100 rejects OutOfRange
            const Most: Percent = 40

            pure Off(tier: Integer): Percent {
              return tier > 3 ? 40 : 10
              verify "most" forall (tier) { {{claim}} }
            }
            """));

        Assert.Equal(["Discounts.Off >= 10"], Confirmed(found));
    }

    [Theory]
    [InlineData("(tier) <= 40")]
    [InlineData("(tier) <= Most")]
    [InlineData("(tier) <= Most.Value.Value")]
    [InlineData("assert it(tier).Value.Value <= 40")]
    [InlineData("(tier) is { value.Value.Value <= Most }")]
    [InlineData("(tier) is { Value.Value <= 40 }")]
    [InlineData("(tier) is { Value.Value: <= 40 }")]
    [InlineData("(tier) is { Value.Value: 40 }", "tier > 3 ? 40 : 40")]
    public void ALimitOnAnAliasOfAnAliasIsStatedTheSameWay(string claim, string result = "tier > 3 ? 40 : 10")
    {
        var found = Search(Analyze($$"""
            module Discounts
            type Percent: Integer
            type Discount: Percent
            const Most: Discount = 40

            pure Off(tier: Integer): Discount {
              return {{result}}
              verify "most" forall (tier) { {{claim}} }
            }
            """));

        Assert.Equal(result.EndsWith("10", StringComparison.Ordinal) ? ["Discounts.Off >= 10"] : [], Confirmed(found));
    }

    [Theory]
    [InlineData("(units) <= 9", true)]
    [InlineData("(units) is { value <= 9 }", true)]
    [InlineData("(units) is { it(units) <= 9 }", true)]
    [InlineData("assert it(units) <= 9", true)]
    [InlineData("(units > 10 ? units : 0) is { it(units) <= 2 }", false)]
    [InlineData("(Bulk(units)) is { it(units) <= 2 }", false)]
    [InlineData("(units) is { value <= 2, value < Bulk(units) }", false)]
    [InlineData("(units) is { it(units) <= 2 && Bulk(units) > 10 }", false)]
    [InlineData("assert it(units) <= 2 && Bulk(units) > 10", false)]
    public void AClaimThatACallNarrowsIsNotAboutEachResult(string claim, bool stated)
    {
        var found = Search(Analyze($$"""
            module Orders
            error OrderError { Empty, Small }

            pure Bulk(units: Integer): Integer rejects OrderError
              check units > 10 rejects OrderError.Small
            {
              return units
            }

            pure Fee(units: Integer): Integer rejects OrderError
              check units > 0 rejects OrderError.Empty
            {
              return units > 9 ? 2 : (units > 5 ? 9 : 2)
              verify "fee" forall (units) { {{claim}} }
            }
            """));

        Assert.Equal(stated ? ["Orders.Fee >= 2"] : ["Orders.Fee <= 9", "Orders.Fee >= 2"],
            Confirmed(found).Where(limit => limit.StartsWith("Orders.Fee", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("(tier) == 40")]
    [InlineData("(tier) is { Value: 40 }")]
    [InlineData("(tier) is { value.Value == 40 }")]
    [InlineData("assert 40 == it(tier).Value")]
    public void AStatedResultIsBothLimits(string claim) => Assert.Empty(Search(Analyze($$"""
        module Discounts
        type Percent: Integer
          check value >= 0 && value <= 100 rejects OutOfRange

        pure Off(tier: Integer): Percent {
          return 40
          verify "always" forall (tier) { {{claim}} }
        }
        """)).Properties);

    [Theory]
    [InlineData("(a, b) <= b")]
    [InlineData("(b: b, a: a) <= b")]
    [InlineData("(b: a, a: b) <= a")]
    [InlineData("assert Least(b: b, a: a) <= b")]
    [InlineData("assert Least(b: a, a: b) <= a")]
    [InlineData("(a, b) is { value <= b }")]
    public void AStatedComparisonWithAnInputFollowsTheInputAndNotItsPlace(string claim)
    {
        var run = Analyze($$"""
            module Pairs
            pure Least(a: Integer, b: Integer): Integer {
              return a < b ? a : b
              verify "least" forall (a: Integer, b: Integer) { {{claim}} }
            }
            """);

        Assert.Equal(["Confirmed Pairs.Least <= a", "Disproved Pairs.Least >= a", "Disproved Pairs.Least >= b", "Disproved Pairs.Least >= 0"],
            Answered(Search(run, wide: true)));
    }

    [Theory]
    [InlineData("Integer", "9223372036854775807", "-9223372036854775807", "Next.R >= -9223372036854775807")]
    [InlineData("Integer", "9223372036854775806", "-9223372036854775808", "Next.R <= 9223372036854775806")]
    [InlineData("Decimal", "79228162514264337593543950335.0", "-79228162514264337593543950334.0", "Next.R >= -79228162514264337593543950334.0")]
    [InlineData("Decimal", "79228162514264337593543950334.0", "-79228162514264337593543950335.0", "Next.R <= 79228162514264337593543950334.0")]
    public void TheEndsOfABuiltInTypeAreNoLimit(string type, string most, string least, string kept)
    {
        var found = Search(Analyze($$"""
            module Next
            pure R(n: Integer): {{type}} { return n > 5 ? {{most}} : {{least}} }
            """));

        Assert.Equal([kept], found.Properties.Select(Told));
    }

    [Fact]
    public void ALimitNamesItsNumberAsTheAuthorWroteItAndCountsItsRun()
    {
        var found = Search(Analyze("""
            module Fees
            const MaxFee: Decimal = 14.90

            pure Fee(kg: Integer): Decimal {
              return kg <= 5 ? 4.90 : (kg <= 20 ? 9.90 : MaxFee)
            }
            """));

        Assert.Equal([("Fees.Fee <= MaxFee=14.90", 200), ("Fees.Fee >= 4.90", 200)], found.Confirmed.Select(p => (Told(p), p.Cases)));
        Assert.Equal((2, 0, 0, 0, 2), (found.Candidates, found.Left, found.Protected, found.Implied, found.Checked));
    }

    // Each body gives a number, so only the property of the rule in the case can leave it out.
    [Theory]
    [InlineData("pure R(): Integer { return 5 }", "it takes no input")]
    [InlineData("pure R(n: Integer): Boolean { return n > 5 }", "its result is not a number")]
    [InlineData("contextual R(n: Integer): Integer using [Moment] { return n > 5 ? 5 : 1 }", "it is not a pure rule")]
    [InlineData("""
        union Paid { Done(N: Integer) }
        pure R(n: Integer): Integer {
          emit Paid.Done { N: n }
          return n > 5 ? 5 : 1
        }
        """, "it emits events")]
    [InlineData("""
        import Host
        pure R(n: Integer): Integer rejects ExternFault { return Twice(n) > 5 ? 5 : 1 }
        """, "it reaches host code")]
    [InlineData("""
        tag Secret redacts
        @Secret
        pure R(n: Integer): Integer { return n > 5 ? 5 : 1 }
        """, "a tag protects its evidence")]
    [InlineData("pure Other(n: Integer): Integer { return n > 5 ? 5 : n + 1 }", "the project does not declare it")]
    [InlineData("pure R(n: Integer): Integer { return n > 5 ? 5 : 1 }", null)]
    public void TheSearchSaysWhyItLeavesARuleOut(string rule, string? reason)
    {
        var run = Analyze("module Rules\n" + rule, """
            extern module Host
            public extern Twice(n: Integer): Integer
              because "the host doubles it"
            """);

        Assert.Equal(reason, PropertyDiscovery.Unsupported(run, "Rules.R"));
        Assert.Equal(reason is null ? ["Rules.R <= 5", "Rules.R >= 1"] : [],
            Confirmed(Search(run)).Where(limit => limit.StartsWith("Rules.R ", StringComparison.Ordinal)));
    }

    [Fact]
    public void ALimitThatTheResultTypeGivesIsLeftOut()
    {
        var found = Search(Analyze("""
            module Discounts
            type Percent: Integer
              check value >= 0 && value <= 100 rejects OutOfRange

            pure Off(tier: Integer): Percent {
              return tier > 3 ? 100 : 10
            }
            """));

        Assert.Equal(["Discounts.Off >= 10"], Confirmed(found));
        Assert.Equal(1, found.Implied);
    }

    [Fact]
    public void OnlyTheValuesThatTheRuleReturnsAreCandidates()
    {
        var found = Search(Analyze("""
            module Lists
            pure Picked(items: List<Integer>, n: Integer): Integer {
              let marked = items.map(item => { return 99 })
              if (marked.Length == 0) {
                return 3
              }
              return n > 40 ? 7 : 5
            }
            """));

        Assert.Equal(["<= 7", ">= 3"], found.Properties.Select(p => $"{p.Candidate.Operator} {p.Candidate.Shown}"));
    }

    [Fact]
    public void ARuleThatRejectsKeepsItsLimitOnTheInputsItAccepts()
    {
        var found = Search(Analyze("""
            module Orders
            error OrderError { Empty }
            pure Fee(units: Integer): Integer
              rejects OrderError
              check units > 0 rejects OrderError.Empty
            {
              return units > 9 ? 2 : units
            }
            """));

        Assert.Equal(["Disproved Orders.Fee <= 2", "Disproved Orders.Fee >= 2"], Answered(found));
        found = Search(Analyze("""
            module Orders
            error OrderError { Empty }
            pure Fee(units: Integer): Integer
              rejects OrderError
              check units > 1 rejects OrderError.Empty
            {
              return units > 9 ? 2 : units
            }
            """));
        Assert.Equal(["Disproved Orders.Fee <= 2", "Confirmed Orders.Fee >= 2"], Answered(found));
        Assert.InRange(found.Confirmed.Single().Cases, 1, 199);
    }

    [Fact]
    public void JoinedLimitsAreConfirmedOnlyWhenEachOneHolds()
    {
        var run = Analyze("""
            module Fees

            error Refusal { Negative }

            const Cap: Decimal = 4.90

            pure Fee(grams: Integer): Decimal
              rejects Refusal
              check grams >= 0 rejects Refusal.Negative
            {
              return grams > 5 ? Cap : -1.5
            }
            """);
        var module = Assert.Single(run.Analysis!.Bound!);
        var limits = DiscoveryCandidates.Of(module, module.Declaration<BoundFunctionDecl>("Fee")!, wide: false).ToList();
        Assert.Equal(["<= 4.90", ">= -1.5"], limits.Select(limit => $"{limit.Operator} {limit.Shown}"));

        Assert.True(Together(limits));
        Assert.False(Together([limits[0], limits[1] with { Side = Side.AtMost }]));
        Assert.False(Together([limits[0] with { Side = Side.AtLeast }, limits[1]]));

        bool Together(IReadOnlyList<DiscoveryCandidate> joined) =>
            PropertyDiscovery.Together(joined, SampleProgram.OfRun(run)!, seed: 1, CancellationToken.None) is not null;
    }

    [Fact]
    public void EveryModuleGetsItsFirstCandidateBeforeAnyGetsASecond()
    {
        static string Module(string name, params string[] rules) => $"module {name}\n"
            + string.Join("\n", rules.Select(rule => $"pure {rule}(n: Integer): Integer {{ return n > 5 ? 5 : 1 }}"));
        string[] modules = [Module("B", "One", "Two"), Module("C", "Only"), Module("A", "First", "Next")];

        var found = Search(Analyze(modules), limit: 4);
        Assert.Equal(["A.First <= 5", "B.One <= 5", "C.Only <= 5", "A.First >= 1"], Confirmed(found));
        Assert.Equal((4, 6), (found.Candidates, found.Left));
        Assert.Equal(Confirmed(found), Confirmed(Search(Analyze([.. modules.Reverse()]), limit: 4)));
        Assert.Equal(0, Search(Analyze(modules), limit: 10).Left);
    }

    [Fact]
    public void TheWiderSearchAsksAboutTheInputsAndZero()
    {
        var run = Analyze("""
            module Stock
            type Count: Integer
              check value >= 0 && value <= 1000 rejects OutOfRange

            pure Shipped(ordered: Count, onHand: Count, label: Decimal): Integer {
              return ordered < onHand ? ordered : onHand
            }

            pure Points(orders: Integer): Integer {
              return orders > 12 ? 12 : (orders > 5 ? orders : 5)
            }
            """);

        Assert.Equal(["Confirmed Stock.Points <= 12", "Confirmed Stock.Points >= 5"], Answered(Search(run)));
        // Zero follows from 5, so the search asks about it and leaves it out.
        var wide = Search(run, wide: true);
        Assert.Equal([
            "Confirmed Stock.Shipped <= ordered", "Disproved Stock.Shipped >= ordered",
            "Confirmed Stock.Shipped <= onHand", "Disproved Stock.Shipped >= onHand",
            "Confirmed Stock.Shipped >= 0",
            "Confirmed Stock.Points <= 12", "Confirmed Stock.Points >= 5",
            "Disproved Stock.Points <= orders", "Disproved Stock.Points >= orders",
        ], Answered(wide));
        Assert.Equal(1, wide.Implied);
        Assert.All(wide.Properties.Where(p => p.Answer == Answer.Disproved),
            p => Assert.StartsWith("counter-example: ", p.Detail, StringComparison.Ordinal));
    }

    [Fact]
    public void AnInputThatOverflowsDecidesNothing()
    {
        // The rule gives no result at the largest Integer, so that input cannot disprove the limit.
        var found = Search(Analyze("""
            module Counters
            pure Next(n: Integer): Integer { return n < 10 ? 10 : n + 1 }
            """));

        Assert.Equal(["Disproved Counters.Next <= 10", "Undecided Counters.Next >= 10"], Answered(found));
        Assert.Empty(Confirmed(found));
    }

    private const string Priced = """
        module Shop
        const Cap: Integer = 40
        type Units: Integer
          check value >= 1 && value <= 50 rejects OutOfRange

        pure Base(units: Units): Integer { return units > 10 ? 5 : 9 }

        pure Fee(units: Units): Integer {
          return units > 20 ? Cap : (Base(units) > 5 ? 7 : 6)

          verify "fee" { (21) == 40 }
        }
        """;

    [Fact]
    public void AnUnchangedBuildChecksNothingAgain()
    {
        var first = Saved(Priced);
        Assert.Equal(["Shop.Base <= 9", "Shop.Base >= 5", "Shop.Fee <= Cap=40", "Shop.Fee >= 6"], Confirmed(first));
        Assert.Equal(4, first.Checked);

        var again = Saved(Priced);
        Assert.Equal(0, again.Checked);
        Assert.Equal(first.Properties.Select(p => (Told(p), p.Answer, p.Cases, p.Detail)), again.Properties.Select(p => (Told(p), p.Answer, p.Cases, p.Detail)));
    }

    [Theory]
    [InlineData("\"fee\"", "\"discovery 0\"", 0)]
    [InlineData("module Shop\n", "module Shop\n\n/// A comment.\n// Another one.\n", 0)]
    // The run tries the inputs of the examples first.
    [InlineData("(21) == 40", "(22) == 40", 2)]
    [InlineData("? 5 : 9", "? 5 : 8", 4)]
    [InlineData("? 7 : 6", "? 8 : 6", 2)]
    [InlineData("Integer = 40", "Integer = 41", 2)]
    [InlineData("value <= 50", "value <= 60", 4)]
    public void OnlyAnEditThatCanMoveALimitRepeatsItsCheck(string old, string edited, int repeated)
    {
        Saved(Priced);
        var source = Priced.Replace(old, edited, StringComparison.Ordinal);
        Assert.NotEqual(Priced, source);
        Assert.Equal(repeated, Saved(source).Checked);
    }

    [Fact]
    public void SavedLimitsAndClaimsOfTheSameNameStayApart()
    {
        // Both modules name a claim as an old search named its own, and one of the claims is false.
        static string Module(string name, int limit) => Points($$"""verify "discovery 0" forall (orders) where orders > 0 { (orders) <= {{limit}} }""")
            .Replace("module Loyalty", "module " + name, StringComparison.Ordinal);
        string[] modules = [Module("A", 12), Module("B", 3)];
        static string[] Claims(VerifyRun run) => [.. run.Results.Select(r => $"{r.TargetFunction} {r.EntryName} {r.State} {r.Message}")];

        var alone = Claims(Verify(cacheRoot: null, execute: true, modules));
        Assert.Single(alone, claim => claim.StartsWith("B.Points", StringComparison.Ordinal) && claim.Contains("Failed", StringComparison.Ordinal));
        for (var build = 0; build < 2; build++)
        {
            var run = Verify(_root, execute: true, modules);
            Assert.Equal(alone, Claims(run));
            var found = Search(run, cache: DiscoveryCache.ForRoot(_root));
            Assert.Equal(["A.Points <= 12", "B.Points <= 12"], Confirmed(found));
            Assert.Equal(build == 0 ? 4 : 0, found.Checked);
        }
        Assert.Single(SavedFiles());
    }

    private const string Nonlinear = """
        module Hard
        pure Cubes(a: Integer, b: Integer, c: Integer): Integer
        {
          return a * a * a + b * b * b == c * c * c + 1 && a > 1 && b > a && c > b ? 9 : 4
        }
        """;

    [Fact]
    public void AnAnswerPastTheStepLimitIsUndecidedAndSaved()
    {
        var run = Analyze(Nonlinear, "module Easy\npure Half(n: Integer): Integer { return n > 5 ? 5 : 1 }");
        DiscoveryRun Build(uint steps) => Search(run, cache: DiscoveryCache.ForRoot(_root), steps: steps);

        var found = Build(steps: 1);
        Assert.Contains("Undecided Hard.Cubes <= 9", Answered(found));
        Assert.All(Search(run, steps: 1).Properties.Where(p => p.Answer == Answer.Undecided), p => Assert.Equal("the solver reached its limit", p.Detail));
        Assert.Equal(["Easy.Half <= 5", "Easy.Half >= 1"], Confirmed(found));
        Assert.Equal(0, Build(steps: 1).Checked);
        Assert.Equal(4, Build(steps: 2).Checked);
    }

    [Fact]
    public void AnotherSolverChecksASavedAnswerAgain()
    {
        Saved(Priced);
        using (SolverBounds.UseInternalSolverDisabledForTests())
        {
            Assert.Equal(4, Saved(Priced).Checked);
            Assert.Equal(0, Saved(Priced).Checked);
        }
    }

    [Theory]
    [InlineData("tag Secret redacts", false)]
    [InlineData("tag Internal", true)]
    public void AnInputWithAProtectedFieldIsNotShown(string tag, bool shown)
    {
        // The rule does not read the field, so the tag leaves the rule itself open to the search.
        var name = tag.Split(' ')[1];
        var run = Analyze($$"""
            module Pay
            {{tag}}
            shape Card {
              @{{name}}
              Code: Integer
              Uses: Integer
            }
            pure Fee(card: Card): Integer { return card.Uses > 5 ? card.Uses : 1 }
            """);

        var found = Search(run, wide: true);
        Assert.Equal(["Disproved Pay.Fee <= 1", "Confirmed Pay.Fee >= 1"], Answered(found));
        Assert.Equal(shown, found.Properties[0].Detail!.Contains("Code", StringComparison.Ordinal));
        if (!shown) Assert.Equal("counter-example: [redacted]", found.Properties[0].Detail);

        Assert.All(Search(run, cache: DiscoveryCache.ForRoot(_root)).Properties, p => Assert.Null(p.Detail));
        Assert.DoesNotContain("Code", File.ReadAllText(Assert.Single(SavedFiles())), StringComparison.Ordinal);
    }

    [Fact]
    public void ACandidateThatStopsAnEngineDoesNotStopTheOthers()
    {
        var calls = 0;
        using (SolverBounds.ObserveWorkerStartsForTests(() =>
        {
            if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException("no worker");
        }))
        {
            var found = Saved(Priced);
            Assert.Equal((1, 3), (found.Properties.Count(p => p.Answer == Answer.Undecided), found.Confirmed.Count()));
            Assert.Equal("the check stopped: no worker", found.Properties.Single(p => p.Answer == Answer.Undecided).Detail);
        }

        // The next build asks again about that candidate only.
        var next = Saved(Priced);
        Assert.Equal((1, 4), (next.Checked, next.Confirmed.Count()));
    }

    [Fact]
    public void ACancelledSearchSavesNothing()
    {
        var run = Analyze(Nonlinear, "module Easy\npure Half(n: Integer): Integer { return n > 5 ? 5 : 1 }");
        using var source = new CancellationTokenSource();
        using (SolverBounds.ObserveWorkerStartsForTests(source.Cancel))
            Assert.ThrowsAny<OperationCanceledException>(() => Search(run, cache: DiscoveryCache.ForRoot(_root), token: source.Token));

        Assert.True(source.IsCancellationRequested);
        Assert.Empty(SavedFiles());
        Assert.ThrowsAny<OperationCanceledException>(() => Search(run, token: new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData("tag Secret redacts", "@Secret\npure Fee(n: Integer): Integer { return n > 5 ? 5 : 1 }")]
    [InlineData("tag Secret propagates redacts", "pure Fee(n: Integer): @Secret Integer { return n > 5 ? 5 : 1 }")]
    [InlineData("tag Secret propagates redacts", "pure Fee(n: @Secret Integer): Integer { return n > 5 ? 5 : 1 }")]
    [InlineData("tag Secret propagates redacts", "@Secret const Cap: Integer = 5\npure Fee(n: Integer): Integer { return n > 5 ? Cap : 1 }")]
    [InlineData("tag Secret propagates redacts", "@Secret const Cap: Integer = 5\npure Inner(n: Integer): Integer { return n > 5 ? Cap : 1 }\npure Fee(n: Integer): Integer { return n > 9 ? Inner(n) : 0 }")]
    [InlineData("tag Secret", "@Secret\npure Fee(n: Integer): Integer { return n > 5 ? 5 : 1 }")]
    public void AProtectedRuleHasNoLimits(string tag, string rules)
    {
        var found = Search(Analyze($"module Pay\n{tag}\n{rules}"), wide: true);
        Assert.Empty(found.Properties);
        Assert.Equal(rules.Contains("Inner", StringComparison.Ordinal) ? 2 : 1, found.Protected);
    }
}
