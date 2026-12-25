using System.Numerics;
using System.Text.Json;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Tests.Smt;

/// <summary>What a search can supply for each kind of input.</summary>
public sealed class ExplorationTypeTests
{
    private static VerifyRun Parse(string source)
    {
        var run = VerifyRunner.RunParsed([ParsedSource.Parse("Fee.trulic", "module Test.Fee\n" + source)],
            null, null, null, null, default, execute: false);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Message));
        return run;
    }

    private static ExplorationCheck Explore(VerifyRun run, int budget = 1000) =>
        Assert.Single(ProjectExploration.Run(run, new(Rule: "Test.Fee.Fee", Budget: budget, Engines: "both"), default));

    private static (int Checked, int Excluded, int Lost) Counts(Search search) =>
        (search.Checked, search.Excluded, search.Trials.Count(t => t.Lost));

    [Theory]
    [InlineData("String", "\"A\"")]
    [InlineData("Uuid", "\"11111111-1111-1111-1111-111111111111\"")]
    [InlineData("Bytes", "[0x01]")]
    [InlineData("Instant", "\"2026-01-01T00:00:00Z\"")]
    [InlineData("Date", "\"2026-01-01\"")]
    [InlineData("Time", "\"09:30:00\"")]
    [InlineData("LocalDateTime", "\"2026-01-01T09:30:00\"")]
    [InlineData("Duration", "\"PT1H\"")]
    [InlineData("CalendarDuration", "CalendarDuration.Of(0, 1, 0)")]
    [InlineData("DayOfWeek", "DayOfWeek.Monday")]
    [InlineData("Zone", "Zone.Utc")]
    [InlineData("Locale", "Locale.Turkic")]
    [InlineData("Option<Date>", "None")]
    [InlineData("List<String>", "[\"A\"]")]
    [InlineData("Map<String, Integer>", "Map<String, Integer> { \"a\": 1 }")]
    [InlineData("Payment", "Payment.Free")]
    [InlineData("Price<Date>", "Price.Until(\"2026-01-01\")")]
    public void AFieldOfAnyTypeLeavesTheOtherFieldsOpenToTheSearch(string type, string example)
    {
        var check = Explore(Parse($$"""
            type Email: String
              check value.contains("@") rejects InvalidEmail("no address")
              verify "address" {
                ("a@b") == "a@b"
                ("a") rejects InvalidEmail
              }
            union Payment(Email, Integer) {
              Free
              Card(Number: String, Until: Date)
            }
            union Price<T>(List<T>, Integer) {
              Until(Last: T)
              Between(First: Option<T>, Last: T)
            }
            shape Line {
              Extra: {{type}}
              Quantity: Integer
              Share: Integer
            }
            pure Fee(line: Line): Integer {
              return line.Quantity * line.Share
              verify "two" { (Line { Extra: {{example}}, Quantity: 6, Share: 2 }) == 12 }
            }
            """));
        Assert.Equal(Finding.Defect, check.Finding);
        Assert.Equal((1000, 0, 0), Counts(check.Search));
        Assert.All(check.Search.Trials, t => Assert.True(t.Engines!.State is ComparisonState.Agreement or ComparisonState.SharedDefect));
        Assert.True(check.Search.Trials.Select(t => ReplayValue.Display(((RecordValue)t.Input.Values["line"]).Fields)).Distinct().Count() > 1);
    }

    [Fact]
    public void ARuleReadsItsCapabilitiesAsInputs()
    {
        var run = Parse("""
            contextual Fee(quantity: Integer, due: Instant): Integer
              using [Moment, CauseId]
            {
              if (CauseId == "00000000-0000-0000-0000-000000000000") { return 0 }
              return Moment > due ? quantity * 2 : quantity
              verify "late" {
                (6, "2026-01-01T00:00:00Z", Moment: "2026-02-01T00:00:00Z") == 12
                (6, "2026-01-01T00:00:00Z", Moment: "2026-01-01T00:00:00Z") == 6
                (6, "2026-01-01T00:00:00Z", CauseId: "00000000-0000-0000-0000-000000000000") == 0
              }
            }
            """);
        var check = Explore(run);
        Assert.Equal(Finding.Defect, check.Finding);
        Assert.Equal((1000, 0, 0), Counts(check.Search));
        Assert.All(check.Search.Trials, t => Assert.Equal(["quantity", "due", "Moment", "CauseId"], t.Input.Values.Keys));

        var saved = JsonSerializer.Deserialize<ReplayRecord>(JsonSerializer.SerializeToUtf8Bytes(ReplayRecord.Capture(run, check, "both")))!;
        var replay = ProjectExploration.Replay(run, saved, default);
        Assert.Equal(Reproduction.Confirmed, replay.Status);
        Assert.Equal("00000000-0000-0000-0000-000000000001", replay.Best!.Values["CauseId"].ToString());
        Assert.All([check.Witness!.Input, replay.Best],
            input => Assert.True((DateTimeOffset)input.Values["Moment"] > (DateTimeOffset)input.Values["due"]));
    }

    [Fact]
    public void ADraftNamesTheMomentThatSeparatesTheChange()
    {
        var run = Parse("""
            contextual Fee(fee: Integer): Integer
              using [Moment]
            {
              return Moment > "2026-03-01T00:00:00Z" ? fee + 1 : fee
              verify "late" {
                (5, Moment: "2026-04-01T00:00:00Z") == 6
                (5, Moment: "2026-02-01T00:00:00Z") == 5
              }
            }
            """);
        var source = run.Modules.Single();
        var variant = MutationVariantGenerator.Generate(source, run.Modules, run.Sources[source.Name]).Single(v => v.Replacement == ">=");
        var plan = ProjectExploration.Suggest(run, [Explore(run)], [variant], 100, default);
        Assert.Equal("(0, Moment: \"2026-03-01T00:00:00Z\") == ___", Assert.Single(plan.Choices).Candidate.Row);
    }

    [Fact]
    public void ValuesThatATypeRejectsDoNotSpendTheBudget()
    {
        var check = Explore(Parse("""
            type Sku: String
              check value.Length == 6 && value.startsWith("SE-") rejects InvalidSku("no item")
              verify "form" {
                ("SE-001") == "SE-001"
                ("1") rejects InvalidSku
              }
            type Price: Decimal
              check value >= 0.0 rejects InvalidPrice("negative")
              verify "zero" {
                (0.0) == 0.0
                (-1.0) rejects InvalidPrice
              }
            shape Line { Sku: Sku, Price: Price }
            pure Fee(lines: List<Line>): Integer {
              return lines.Length
              verify "one" { ([Line { Sku: "SE-001", Price: 2.0 }]) == 1 }
            }
            """));
        Assert.Equal((1000, 0, 0), Counts(check.Search));
        var lines = check.Search.Trials.SelectMany(t => (IReadOnlyList<object>)t.Input.Values["lines"]).Cast<RecordValue>().ToArray();
        Assert.True(lines.Select(line => line.Fields["Sku"]).Distinct().Count() > 100);
        // Most real amounts have few decimals and exceed the coefficients of the drawn fractions.
        Assert.Contains(lines, line => line.Fields["Price"] is decimal and > 2000m and < 900_000m and { Scale: 1 or 2 });
    }

    /// <summary>No usual start value or draw passes these checks, so the values come from the declarations.</summary>
    [Theory]
    [InlineData("Date", "value == \"2026-03-05\"", "\"2026-03-05\"", "")]
    [InlineData("Instant", "value > \"2150-01-01T00:00:00Z\"", "\"2150-01-02T00:00:00Z\"", "")]
    [InlineData("Rational", "value == Rate", "Rate", "const Rate: Rational = 7.0 / 3.0")]
    [InlineData("Decimal", "value * value == 2209.0", "47.0", "")]
    [InlineData("Integer", "value >= 0 && value <= 3000000000 && value * value == 4096", "64", "")]
    [InlineData("Integer", "value >= 0 && value <= 3000000000 && value / 100 == 531.01", "50000 + 3101", "")]
    [InlineData("String", "value.Length == Size && value.startsWith(Prefix)", "Prefix + \"-0001\"", "const Prefix: String = \"SE\"\nconst Size: Integer = 7")]
    public void ANarrowTypeLeavesTheOtherInputsOpenToTheSearch(string type, string condition, string valid, string constant)
    {
        var check = Explore(Parse($$"""
            {{constant}}
            type Narrow: {{type}}
              check {{condition}} rejects InvalidNarrow("no such value")
              verify "known" { ({{valid}}) == {{valid}} }
            pure Fee(_only: Narrow, quantity: Integer): Integer {
              return quantity * 2
              verify "one" { ({{valid}}, 1) == 2 }
            }
            """));
        Assert.Equal(Finding.Defect, check.Finding);
        Assert.Equal((1000, 0, 0), Counts(check.Search));
    }

    /// <summary>A message or a row of another rule says nothing about the values of the type.</summary>
    [Fact]
    public void AStartValueComesFromTheChecksOrTheRowsOfTheRule()
    {
        var check = Explore(Parse("""
            type Stamp: LocalDateTime
              check value.Date.Year >= 2200 && value.Date.Day == 1 rejects InvalidStamp("2222-01-01T05:30:00Z")
              verify "year" { ("2100-01-01T00:00:00") rejects InvalidStamp }
            pure Accept(_at: LocalDateTime): Boolean {
              return true
              verify "valid" { ("2233-01-01T00:00:00") == true }
            }
            pure Fee(at: Stamp): Integer {
              return at.Date.Year
              verify "ok" { ("2200-01-01T00:00:00") == 2200 }
            }
            """));
        Assert.Equal([2200], check.Search.Trials.Select(t => ((DateTime)t.Input.Values["at"]).Year).Distinct());
        Assert.Equal(0, check.Search.Independent);
    }

    /// <summary>A report shows the inputs of the search, and a row or an example can state a protected value.</summary>
    [Theory]
    [InlineData("Master", "(0) rejects InvalidNarrow", "Pin: 50000 + 3101")]
    [InlineData("50000 + 3101", "(Mask(53951)) rejects InvalidNarrow", "Pin: 50000 + 3101")]
    [InlineData("50000 + 3101", "(0) rejects InvalidNarrow", "Pin: 53951")]
    public void AModuleWithARedactingTagSuppliesNoRowOrExample(string pin, string typeRow, string example) =>
        OnlyAModuleWithoutARedactingTagShows(new BigInteger(53951), $$"""
            pure Mask(_pin: @Internal Integer): Integer {
              return 0
              verify "none" { (0) == 0 }
            }
            type Narrow: Integer
              check value / 100 > 530 && value / 100 < 540 && value.mod(10) == 1 rejects InvalidNarrow("invalid")
              verify "ok" { {{typeRow}} }
            shape Card {
              @Internal Pin: Narrow
              Name: String
              check Name != "none" rejects InvalidCard("no name")
              example Main { {{example}}, Name: "A" }
            }
            pure Fee(_pin: Narrow, _card: Card): Integer {
              return 0
              verify "one" { ({{pin}}, Card.Main) == 0 }
            }
            """);

    [Fact]
    public void AClaimInAModuleWithARedactingTagTakesNoRowOfTheRule() =>
        OnlyAModuleWithoutARedactingTagShows(new BigInteger(53951), """
            pure Fee(pin: Integer, _text: String): Integer {
              return pin
              verify "one" { (Master, "rare") == Master }
              verify "none" forall (p: Integer, t: String) where t.startsWith("rare") { (p, t) == 0 }
            }
            """);

    private static void OnlyAModuleWithoutARedactingTagShows(object hidden, string source)
    {
        Assert.False(Shows(" redacts"));
        Assert.True(Shows(""));

        bool Shows(string redacts) => ProjectExploration.Run(
                Parse($"tag Internal{redacts}\n@Internal\nconst Master: Integer = 53951\n{source}"), new(Rule: "Test.Fee.Fee"), default)
            .Where(check => !check.Search.Withheld).SelectMany(check => check.Search.Trials).SelectMany(trial => trial.Input.Values.Values)
            .Any(value => hidden.Equals(value is RecordValue card ? card.Fields["Pin"] : value));
    }

    [Fact]
    public void ATypeWithoutAKnownValueLeavesAGap()
    {
        var check = Explore(Parse("""
            type Narrow: Integer
              check value / 100 == 531.01 rejects InvalidNarrow("no such value")
              verify "none" { (0) rejects InvalidNarrow }
            pure Fee(codes: List<Narrow>, quantity: Integer): Integer {
              return codes.Length + quantity
              verify "one" { ([], 1) == 1 }
            }
            """));
        Assert.Equal((SearchStop.Unavailable, 0, "no valid value found for List<Narrow>"),
            (check.Search.Stop, check.Search.Trials.Count, check.Search.Reason));
    }

    [Theory]
    [InlineData("List<Tree>", "Tree([])")]
    [InlineData("Map<String, Tree>", "Tree(Map<String, Tree> { })")]
    public void AnAliasOfItselfEnds(string type, string leaf)
    {
        var check = Explore(Parse($$"""
            type Tree: {{type}}
            pure Fee(tree: Tree, quantity: Integer): Integer {
              return quantity * 2
              verify "leaf" { ({{leaf}}, 1) == 2 }
            }
            """));
        Assert.Equal(Finding.Defect, check.Finding);
        Assert.Equal((1000, 0, 0), Counts(check.Search));
    }

    [Fact]
    public void ADraftNamesTheTypeCase()
    {
        var run = Parse("""
            type UserId: Integer
            union Owner(UserId, Integer, Date, String)
            pure Fee(owner: Owner): Integer {
              return match owner {
                UserId _id => 1
                Integer _id => 2
                Date _id => 3
                String _id => 4
              }
              verify "text" { ("a") == 4 }
            }
            """);
        var module = EngineModules.Bind(run.Modules.Single());
        var type = module.DeclarationsOf<BoundFunctionDecl>().Single().Parameters.Single().Type;
        VariantValue[] owners = [new("Owner", "UserId", [BigInteger.Zero]), new("Owner", "Integer", [BigInteger.Zero]),
            new("Owner", "Date", [new DateOnly(2026, 1, 1)]), new("Owner", "String", ["a"])];
        Assert.Equal("Owner.UserId(0), 0, Owner.Date(\"2026-01-01\"), \"a\"",
            string.Join(", ", owners.Select(owner => EquivalenceWitness.Literal(owner, type, module.Analysis))));
    }

    /// <summary>The record comes from an attached example, or from a row of the rule.</summary>
    [Theory]
    [InlineData("example Short { From: \"ARN\", To: \"GOT\", Code: \"leg:ARN:GOT\", Price: 5 }", "[]")]
    [InlineData("", "[Leg { From: \"A\", To: \"B\", Code: \"leg:A:B\", Price: 1 }]")]
    public void AWrittenRecordSuppliesFieldsThatDependOnEachOther(string example, string row)
    {
        var check = Explore(Parse($$"""
            shape Leg {
              From: String
              To: String
              Code: String
              Price: Integer
              check Code == "leg:" + From + ":" + To rejects InvalidLeg("the code names other stops")
              {{example}}
            }
            pure Fee(legs: List<Leg>): Integer {
              return legs.sum(leg => leg.Price * 2)
              verify "row" { ({{row}}) == {{(row == "[]" ? 0 : 2)}} }
            }
            """));
        Assert.Equal(Finding.Defect, check.Finding);
        Assert.True(check.Search.Checked > 500, $"Only {check.Search.Checked} inputs passed the check.");
    }

    [Fact]
    public void ACheckThatOverflowsLeavesAGap()
    {
        var check = Explore(Parse("""
            type Half: Integer
              check value * 2 > 0 rejects InvalidHalf("not positive")
              verify "one" {
                (1) == 1
                (0) rejects InvalidHalf
              }
            pure Fee(half: Half): Integer {
              return half > 3 ? 1 : 0
              verify "limit" {
                (3) == 0
                (4) == 1
              }
            }
            """));
        Assert.Equal((SearchStop.Incomplete, "input evaluation failed"), (check.Search.Stop, check.Search.Reason));
        Assert.Contains(check.Search.Trials, t => t.Lost);
        Assert.Null(check.Finding);
    }

    [Theory]
    [InlineData("Billable")]
    [InlineData("Loadable<Integer>")]
    public void AnInputWithoutAGeneratorNamesItsType(string type)
    {
        var run = Parse($$"""
            trait Billable { Price: Integer }
            shape Bill : Billable { Price: Integer }
            union Loadable<T> { Loading, Loaded(Value: T) }
            pure Fee(held: {{type}}, share: Integer): Integer {
              return share
              verify "none" { ({{(type == "Billable" ? "Bill { Price: 1 }" : "Loadable.Loading")}}, 2) == 2 }
            }
            """);
        var search = Assert.Single(ProjectExploration.Run(run, new(Rule: "Test.Fee.Fee"), default)).Search;
        Assert.Equal((SearchStop.Unavailable, 0, "no generator for " + type), (search.Stop, search.Trials.Count, search.Reason));
    }

    [Fact]
    public void ReduceEachKindOfInput()
    {
        var run = Parse("""
            shape Line {
              Placed: Date
              Coupon: Option<String>
              Notes: Map<String, Integer>
              Tag: Uuid
              Quantity: Integer
            }
            pure Fee(line: Line): Integer {
              return line.Quantity * 2
              verify "two" {
                (Line {
                  Placed: "2026-01-01"
                  Coupon: None
                  Notes: Map<String, Integer> { }
                  Tag: "11111111-1111-1111-1111-111111111111"
                  Quantity: 6
                }) == 12
              }
            }
            """);
        var module = EngineModules.Bind(run.Modules.Single());
        var fn = module.DeclarationsOf<BoundFunctionDecl>().Single();
        using var batch = new EngineBatch(module, run.ModulePaths);
        var input = new SearchInput(InputSource.Draw, new Dictionary<string, object>
        {
            ["line"] = new RecordValue("Line", new Dictionary<string, object>
            {
                ["Placed"] = new DateOnly(1988, 7, 14),
                ["Coupon"] = Trulic.Runtime.Option.Some<object?>("SPRING"),
                ["Notes"] = new MapValue([new("a", new BigInteger(4)), new("b", new BigInteger(9))]),
                ["Tag"] = Guid.Parse("8b0c1df0-8a3f-4b3a-9d5e-1c2b3a495867"),
                ["Quantity"] = new BigInteger(long.MaxValue),
            }),
        });
        var original = Assert.IsType<ReplayObservation>(ReplayObservation.Of(batch.Replay(fn, input)));
        var result = ProjectExploration.Reduce(input, original, next => batch.Replay(fn, next));
        Assert.Equal("line = Line { Placed: \"2026-01-01\", Coupon: None, Notes: Map {  }, "
            + "Tag: \"00000000-0000-0000-0000-000000000001\", Quantity: 4611686018427387904 }",
            ReplayValue.Display(result.Best!.Values));
    }
}
