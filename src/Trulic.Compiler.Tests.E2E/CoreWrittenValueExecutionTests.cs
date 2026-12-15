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
              verify "ok" { (2) == 2.0 }
              verify "low" { (0) rejects Price.Low }
            {
              return n;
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
              verify "two" { (2) == true }
              verify "three" { (3) == false }
            {
              return match r {
                4 / 2 => true
                _ => false
              };
            }

            pure RationalTimes(r: Rational): Boolean
              verify "four" { (4) == true }
              verify "five" { (5) == false }
            {
              return match r {
                2 * 2 => true
                _ => false
              };
            }

            pure DecimalSum(d: Decimal): Boolean
              verify "two" { (2.0) == true }
              verify "three" { (3.0) == false }
            {
              return match d {
                1 + 1 => true
                _ => false
              };
            }

            pure ScoreFour(s: Score): Boolean
              verify "four" { (Score(4)) == true }
              verify "five" { (Score(5)) == false }
            {
              return match s {
                2 * 2 => true
                _ => false
              };
            }

            pure ScoreAbove(s: Score): Boolean
              verify "five" { (Score(5)) == true }
              verify "four" { (Score(4)) == false }
            {
              return match s {
                > (2 * 2) => true
                _ => false
              };
            }

            pure Double(n: Integer): Boolean
              verify "four" { (4) == true }
              verify "five" { (5) == false }
            {
              return match n {
                2 * 2 => true
                _ => false
              };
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
              verify "both" {
                (Holder { Values: [1, 2, 3], ByKey: Map<String, Integer> { } })
                  == Holder { Values: [10, 20, 3], ByKey: Map<String, Integer> { } }
              }
            {
              return h with { Values[0]: 10, Values[1]: 20 };
            }

            pure SetKeys(h: Holder): Holder
              verify "both" {
                (Holder { Values: [], ByKey: Map<String, Integer> { "a": 1, "b": 2, "c": 3 } })
                  == Holder { Values: [], ByKey: Map<String, Integer> { "a": 10, "b": 20, "c": 3 } }
              }
            {
              return h with { ByKey["a"]: 10, ByKey["b"]: 20 };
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
              verify "last" { (D.Subject.Sample.Items) == Some(2) }
            {
              return items.Last;
            }

            pure CountSample(items: List<Integer>): Integer
              verify "count" { (D.Subject.Sample.Items) == 2 }
            {
              return items.Length;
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
              verify "one" { (1) == 1 }
            {
              return n;
            }
            """;
        var right = """
            module Links.Right

            shape Item {
              V: String
            }

            pure Item(n: Integer): Integer
              verify "two" { (1) == 2 }
            {
              return n * 2;
            }
            """;
        var use = """
            module Links.Use

            import Links.Right as R { Item }

            pure Run(n: Integer): Integer
              verify "four" { (1) == 4 }
            {
              return R.Item(R.Item(n));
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
              verify "utc" { () == Zone.Of("UTC") }
            {
              return Zone.Utc;
            }

            pure UtcLength(): Integer
              verify "utc" { () == 3 }
            {
              return Zone.Utc.Text.Length;
            }

            pure UtcContains(): Boolean
              verify "utc" { () == true }
            {
              return Zone.Utc.Text.contains("T");
            }

            pure UuidLength(): Integer
              verify "uuid" { () == 36 }
            {
              return Uuid.Empty.Text.Length;
            }

            pure RedLength(): Integer
              verify "red" { () == 3 }
            {
              return Color.Red.Text.Length;
            }

            pure RedContains(): Boolean
              verify "red" { () == true }
            {
              return Color.Red.Text.contains("R");
            }

            pure EmptyLength(): Integer
              verify "empty" { () == 5 }
            {
              return Box<String>.Empty.Text.Length;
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
              verify "ok" { (2) == Positive(2) }
              verify "bad" { (0) rejects E.Bad }
            {
              if (x == 0) { reject E.Bad; }
              return Positive(x);
            }

            pure RiskB(d: Date): Born
              rejects E
              verify "ok" { (Date("2000-01-02")) == Born(Birthday(Date("2000-01-02"))) }
              verify "bad" { (Date("1900-01-02")) rejects E.Bad }
            {
              if (d.Year == 1900) { reject E.Bad; }
              return Born(Birthday(d));
            }

            pure RiskF(x: Integer): Flag
              rejects E
              verify "ok" { (2) == Flag(true) }
              verify "bad" { (0) rejects E.Bad }
            {
              if (x == 0) { reject E.Bad; }
              return Flag(x > 1);
            }

            pure RiskC(x: Integer): Couple
              rejects E
              verify "ok" { (2) == Couple(Pair { A: 2, B: 3 }) }
              verify "bad" { (0) rejects E.Bad }
            {
              if (x == 0) { reject E.Bad; }
              return Couple(Pair { A: x, B: 3 });
            }

            pure Next(x: Integer): Integer
              verify "ok" { (2) == 3 }
              verify "bad" { (0) == 0 }
            {
              return match RiskP(x) {
                E.Bad => 0
                p => p + 1
              };
            }

            pure Year(d: Date): Integer
              verify "ok" { (Date("2000-01-02")) == 2000 }
              verify "bad" { (Date("1900-01-02")) == 0 }
            {
              return match RiskB(d) {
                E.Bad => 0
                b => b.Year
              };
            }

            pure Day(d: Date): Integer
              verify "ok" { (Date("2000-01-02")) == 2 }
              verify "other" { (Date("1999-01-03")) == 0 }
              verify "bad" { (Date("1900-01-02")) == 0 }
            {
              return match RiskB(d) {
                E.Bad => 0
                Date b { Year: 2000 } => b.Day
                _ => 0
              };
            }

            pure Pick(x: Integer): Integer
              verify "yes" { (2) == 1 }
              verify "no" { (1) == 2 }
              verify "bad" { (0) == 0 }
            {
              return match RiskF(x) {
                E.Bad => 0
                true => 1
                false => 2
              };
            }

            pure Sum(x: Integer): Integer
              verify "ok" { (2) == 5 }
              verify "one" { (1) == 100 }
              verify "bad" { (0) == 0 }
            {
              return match RiskC(x) {
                E.Bad => 0
                Pair { A: 1 } => 100
                c => c.A + c.B
              };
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
              verify "len" { (Uuid.Empty.Sample.S) == 3 }
            {
              return s.Length;
            }

            pure UuidHas(s: String): Boolean
              verify "has" { (Uuid.Empty.Sample.S) == true }
            {
              return s.contains("b");
            }
            """;

        var rows = ListSlotElementGridTests.RunRows([lib, use], withActual: true, fullNames: true);

        Assert.Equal(["UuidLen_len: Pass", "UuidHas_has: Pass"], rows);
    }
}
