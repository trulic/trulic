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

            pure LastSample(): Option<Integer>
              verify "last" { () == Some(2) }
            {
              return D.Subject.Sample.Items.Last;
            }

            pure CountSample(): Integer
              verify "count" { () == 2 }
            {
              return D.Subject.Sample.Items.Length;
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
}
