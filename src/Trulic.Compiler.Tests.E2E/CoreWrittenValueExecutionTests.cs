namespace Trulic.Compiler.Tests.E2E;

/// <summary>Values the C# writer writes from the core IR, run: a number widened into a checked alias, a pattern
/// written as arithmetic, several items or entries an update replaces, an example named through an import's alias, and
/// a call through an import's alias that a module of the same name does not take.</summary>
public sealed class CoreWrittenValueExecutionTests
{
    /// <summary>A whole number returned as a checked alias over <c>Decimal</c> is widened, then checked: a value the check
    /// fails rejects through the caller's channel.</summary>
    [Fact]
    public void WholeNumberIntoACheckedDecimalAlias_LandsOrRejects()
    {
        var source = """
            module Test.WidenedLanding

            type Price: Decimal
              check value > 0 rejects Low("low")

            pure Priced(n: Integer): Price
              rejects Price.Low
            {
              return n

              verify "ok" { (2) == 2.0 }
              verify "low" { (0) rejects Price.Low }
            }
            """;

        Assert.Equal(
            "Priced_ok: Pass|Priced_low: Pass",
            string.Join("|", ListSlotElementGridTests.RunRows([source], withActual: true, fullNames: true)));
    }

    /// <summary>A pattern written as arithmetic matches or compares by value, whether the subject is a number of the
    /// pattern's type, of a wider type, or an alias over a number.</summary>
    [Fact]
    public void ArithmeticPattern_MatchesAndComparesByValue()
    {
        var source = """
            module Test.ArithmeticPattern

            type Score: Integer

            pure RationalHalf(r: Rational): Boolean
            {
              return match r {
                4 / 2 => true
                _ => false
              }

              verify "two" { (2) == true }
              verify "three" { (3) == false }
            }

            pure RationalTimes(r: Rational): Boolean
            {
              return match r {
                2 * 2 => true
                _ => false
              }

              verify "four" { (4) == true }
              verify "five" { (5) == false }
            }

            pure DecimalSum(d: Decimal): Boolean
            {
              return match d {
                1 + 1 => true
                _ => false
              }

              verify "two" { (2.0) == true }
              verify "three" { (3.0) == false }
            }

            pure ScoreFour(s: Score): Boolean
            {
              return match s {
                2 * 2 => true
                _ => false
              }

              verify "four" { (Score(4)) == true }
              verify "five" { (Score(5)) == false }
            }

            pure ScoreAbove(s: Score): Boolean
            {
              return match s {
                > (2 * 2) => true
                _ => false
              }

              verify "five" { (Score(5)) == true }
              verify "four" { (Score(4)) == false }
            }

            pure Double(n: Integer): Boolean
            {
              return match n {
                2 * 2 => true
                _ => false
              }

              verify "four" { (4) == true }
              verify "five" { (5) == false }
            }
            """;

        Assert.Equal(
            "RationalHalf_two: Pass|RationalHalf_three: Pass|RationalTimes_four: Pass|RationalTimes_five: Pass|DecimalSum_two: Pass|DecimalSum_three: Pass|ScoreFour_four: Pass|ScoreFour_five: Pass|ScoreAbove_five: Pass|ScoreAbove_four: Pass|Double_four: Pass|Double_five: Pass",
            string.Join("|", ListSlotElementGridTests.RunRows([source], withActual: true, fullNames: true)));
    }

    /// <summary>An update that replaces several items of a list, or several entries of a map, replaces each.</summary>
    [Fact]
    public void SeveralIndexedReplacements_ReplaceEachItemAndEntry()
    {
        var source = """
            module Test.IndexedUpdates

            shape Holder {
              Values: List<Integer>
              ByKey: Map<String, Integer>
            }

            pure SetValues(h: Holder): Holder
            {
              return h with { Values[0]: 10, Values[1]: 20 }

              verify "both" {
                (Holder { Values: [1, 2, 3], ByKey: Map<String, Integer> { } })
                  == Holder { Values: [10, 20, 3], ByKey: Map<String, Integer> { } }
              }
            }

            pure SetKeys(h: Holder): Holder
            {
              return h with { ByKey["a"]: 10, ByKey["b"]: 20 }

              verify "both" {
                (Holder { Values: [], ByKey: Map<String, Integer> { "a": 1, "b": 2, "c": 3 } })
                  == Holder { Values: [], ByKey: Map<String, Integer> { "a": 10, "b": 20, "c": 3 } }
              }
            }
            """;

        Assert.Equal(["SetValues_both: Pass", "SetKeys_both: Pass"],
            ListSlotElementGridTests.RunRows([source], withActual: true, fullNames: true));
    }

    /// <summary>A field of an example named through an import's alias reads that example's field.</summary>
    [Fact]
    public void ImportQualifiedExampleField_ReadsTheExample()
    {
        var data = """
            module Links.Data

            shape Subject {
              Items: List<Integer>

              example Sample {
                Items: [1, 2]
              }
            }
            """;
        var use = """
            module Links.Reader

            import Links.Data as D { Subject }

            pure LastSample(items: List<Integer>): Option<Integer>
            {
              return items.LastOrNone

              verify "last" { (D.Subject.Sample.Items) == Some(2) }
            }

            pure CountSample(items: List<Integer>): Integer
            {
              return items.Length

              verify "count" { (D.Subject.Sample.Items) == 2 }
            }
            """;

        Assert.Equal(["last: Pass", "count: Pass"], ListSlotElementGridTests.RunRows([data, use], withActual: true));
    }

    /// <summary>A call through an import's alias calls the imported module's function, while a module the caller does
    /// not import shares the alias's name.</summary>
    [Fact]
    public void CallThroughAnImportAlias_BesideAModuleOfThatName_CallsTheImportedFunction()
    {
        var unrelated = """
            module R

            pure Other(n: Integer): Integer
            {
              return n

              verify "one" { (1) == 1 }
            }
            """;
        var right = """
            module Links.Right

            shape Item {
              V: String
            }

            pure Item(n: Integer): Integer
            {
              return n * 2

              verify "two" { (1) == 2 }
            }
            """;
        var use = """
            module Links.Use

            import Links.Right as R { Item }

            pure Run(n: Integer): Integer
            {
              return R.Item(R.Item(n))

              verify "four" { (1) == 4 }
            }
            """;

        Assert.Equal(["Item_two: Pass", "Run_four: Pass", "Other_one: Pass"],
            ListSlotElementGridTests.RunRows([unrelated, right, use], withActual: true, fullNames: true));
    }

    /// <summary>A dotted name whose head is a type reads members off the value its first parts name, a built-in value
    /// or a case, as it reads them off any value: each member after it, and a built-in operation that takes
    /// arguments.</summary>
    [Fact]
    public void MembersReadOffABuiltInValueOrACase_RunAsOnAValue()
    {
        var source = """
            module Test.ValueRoots

            enum Color {
              Red
              Green
            }

            union Box<T> {
              Full(Item: T)
              Empty
            }

            pure Utc(): Zone
            {
              return Zone.Utc

              verify "utc" { () == Zone.Of("UTC") }
            }

            pure UtcLength(): Integer
            {
              return Zone.Utc.Text.Length

              verify "utc" { () == 3 }
            }

            pure UtcContains(): Boolean
            {
              return Zone.Utc.Text.contains("T")

              verify "utc" { () == true }
            }

            pure UuidLength(): Integer
            {
              return Uuid.Empty.Text.Length

              verify "uuid" { () == 36 }
            }

            pure RedLength(): Integer
            {
              return Color.Red.Text.Length

              verify "red" { () == 3 }
            }

            pure RedContains(): Boolean
            {
              return Color.Red.Text.contains("R")

              verify "red" { () == true }
            }

            pure EmptyLength(): Integer
            {
              return Box<String>.Empty.Text.Length

              verify "empty" { () == 5 }
            }
            """;

        Assert.Equal(
            "Utc_utc: Pass|UtcLength_utc: Pass|UtcContains_utc: Pass|UuidLength_uuid: Pass|RedLength_red: Pass|"
            + "RedContains_red: Pass|EmptyLength_empty: Pass",
            string.Join("|", ListSlotElementGridTests.RunRows([source], withActual: true, fullNames: true)));
    }

    /// <summary>A <c>match</c> over a call that rejects reads a success value of an alias type as the alias, one hop or
    /// more, in a binder, a literal arm, a record pattern and a field read.</summary>
    [Fact]
    public void AnAliasedSuccessValue_ReachesTheArmsOfAMatchOverTheRejectingCall()
    {
        var source = """
            module Test.AliasedSuccess

            error E {
              Bad
            }

            type Positive: Integer
              check value > 0 rejects NotPositive("np")

            type Birthday: Date
            type Born: Birthday

            type Flag: Boolean

            shape Pair {
              A: Integer
              B: Integer
            }

            type Couple: Pair

            pure RiskP(x: Integer): Positive
              rejects E
            {
              if (x == 0) { reject E.Bad }
              return Positive(x)

              verify "ok" { (2) == Positive(2) }
              verify "bad" { (0) rejects E.Bad }
            }

            pure RiskB(d: Date): Born
              rejects E
            {
              if (d.Year == 1900) { reject E.Bad }
              return Born(Birthday(d))

              verify "ok" { (Date("2000-01-02")) == Born(Birthday(Date("2000-01-02"))) }
              verify "bad" { (Date("1900-01-02")) rejects E.Bad }
            }

            pure RiskF(x: Integer): Flag
              rejects E
            {
              if (x == 0) { reject E.Bad }
              return Flag(x > 1)

              verify "ok" { (2) == Flag(true) }
              verify "bad" { (0) rejects E.Bad }
            }

            pure RiskC(x: Integer): Couple
              rejects E
            {
              if (x == 0) { reject E.Bad }
              return Couple(Pair { A: x, B: 3 })

              verify "ok" { (2) == Couple(Pair { A: 2, B: 3 }) }
              verify "bad" { (0) rejects E.Bad }
            }

            pure Next(x: Integer): Integer
            {
              return match RiskP(x) {
                E.Bad => 0
                p => p + 1
              }

              verify "ok" { (2) == 3 }
              verify "bad" { (0) == 0 }
            }

            pure Year(d: Date): Integer
            {
              return match RiskB(d) {
                E.Bad => 0
                b => b.Year
              }

              verify "ok" { (Date("2000-01-02")) == 2000 }
              verify "bad" { (Date("1900-01-02")) == 0 }
            }

            pure Day(d: Date): Integer
            {
              return match RiskB(d) {
                E.Bad => 0
                Date b { Year: 2000 } => b.Day
                _ => 0
              }

              verify "ok" { (Date("2000-01-02")) == 2 }
              verify "other" { (Date("1999-01-03")) == 0 }
              verify "bad" { (Date("1900-01-02")) == 0 }
            }

            pure Pick(x: Integer): Integer
            {
              return match RiskF(x) {
                E.Bad => 0
                true => 1
                false => 2
              }

              verify "yes" { (2) == 1 }
              verify "no" { (1) == 2 }
              verify "bad" { (0) == 0 }
            }

            pure Sum(x: Integer): Integer
            {
              return match RiskC(x) {
                E.Bad => 0
                Pair { A: 1 } => 100
                c => c.A + c.B
              }

              verify "ok" { (2) == 5 }
              verify "one" { (1) == 100 }
              verify "bad" { (0) == 0 }
            }
            """;

        var rows = ListSlotElementGridTests.RunRows([source], withActual: true, fullNames: true);

        Assert.Equal(
            ["Next_ok: Pass", "Next_bad: Pass", "Year_ok: Pass", "Year_bad: Pass", "Day_ok: Pass", "Day_other: Pass",
                "Day_bad: Pass", "Pick_yes: Pass", "Pick_no: Pass", "Pick_bad: Pass", "Sum_ok: Pass", "Sum_one: Pass",
                "Sum_bad: Pass"],
            rows.Where(row => !row.StartsWith("Risk", StringComparison.Ordinal)));
    }

    [Fact]
    public void AnImportQualifierSpelledLikeABuiltIn_ReadsItsImportedExample_NotTheBuiltIn()
    {
        const string lib = """
            module Probe.Lib

            shape Empty {
              S: String
              example Sample { S: "abc" }
            }
            """;

        const string use = """
            module Probe.Use
            import Probe.Lib as Uuid

            pure UuidLen(s: String): Integer
            {
              return s.Length

              verify "len" { (Uuid.Empty.Sample.S) == 3 }
            }

            pure UuidHas(s: String): Boolean
            {
              return s.contains("b")

              verify "has" { (Uuid.Empty.Sample.S) == true }
            }
            """;

        var rows = ListSlotElementGridTests.RunRows([lib, use], withActual: true, fullNames: true);

        Assert.Equal(["UuidLen_len: Pass", "UuidHas_has: Pass"], rows);
    }
}
