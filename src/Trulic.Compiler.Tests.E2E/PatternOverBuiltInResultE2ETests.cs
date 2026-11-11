namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An <c>is { }</c> over a result that is itself a built-in value reads that
/// value's members (#1353): <c>Length</c> of an alias over <c>String</c>,
/// <c>Text</c> of a <c>DayOfWeek</c>, <c>Distinct.Length</c> of a list.
/// Analysis accepts each one, so the emitted manifest must compile, and each
/// row must decide on the value it reads: the holding row passes and the
/// falsified row fails.
/// </summary>
public class PatternOverBuiltInResultE2ETests
{
    private const string Prelude = """
        module Pobr.Run

        type Name: String

        type Lines: List<Integer>

        shape Person {
          Who: Name
        }

        pure Short(): Name
          verify "a name of two" { () is { Length: LEN } }
        {
          return "ab";
        }

        pure Weekday(d: Date): DayOfWeek
          verify "a Tuesday" { ("2026-11-10") is { Text: DAY } }
        {
          return d.DayOfWeek;
        }

        pure Same(xs: List<Integer>): List<Integer>
          verify "one distinct item" { ([1, 1]) is { Distinct.Length: DISTINCT } }
        {
          return xs;
        }

        pure Kept(xs: Lines): Lines
          verify "two lines" { ([4, 5]) is { Length: LINES } }
        {
          return xs;
        }

        pure Plain(s: String): String
          verify "a string of three" { ("abc") is { Length: PLAIN } }
        {
          return s;
        }

        pure Named(): Person
          verify "a person named by two letters" { () is { Who.Length: WHO } }
        {
          return Person { Who: "ab" };
        }
        """;

    private static string Fixture(
        string len = "2", string day = "\"Tuesday\"", string distinct = "1",
        string lines = "2", string plain = "3", string who = "2") =>
        Prelude
            .Replace("LEN", len, StringComparison.Ordinal)
            .Replace("DAY", day, StringComparison.Ordinal)
            .Replace("DISTINCT", distinct, StringComparison.Ordinal)
            .Replace("LINES", lines, StringComparison.Ordinal)
            .Replace("PLAIN", plain, StringComparison.Ordinal)
            .Replace("WHO", who, StringComparison.Ordinal);

    [Fact]
    public void EveryRowPasses_WhenThePatternHolds()
    {
        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(Fixture());

        Assert.Equal(6, rows.Count);
        Assert.All(rows, row => Assert.True(
            row.Outcome == VerifyOutcome.Pass, $"{row.Name}: {row.Context}"));
    }

    [Theory]
    [InlineData("Short")]
    [InlineData("Weekday")]
    [InlineData("Same")]
    [InlineData("Kept")]
    [InlineData("Plain")]
    [InlineData("Named")]
    public void TheRowFails_WhenItsValueIsWrong(string function)
    {
        var source = function switch
        {
            "Short" => Fixture(len: "3"),
            "Weekday" => Fixture(day: "\"Monday\""),
            "Same" => Fixture(distinct: "2"),
            "Kept" => Fixture(lines: "3"),
            "Plain" => Fixture(plain: "2"),
            _ => Fixture(who: "3"),
        };

        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(source);

        Assert.All(rows, row => Assert.True(
            row.Outcome == (row.Name.StartsWith(function + "_", StringComparison.Ordinal)
                ? VerifyOutcome.Fail
                : VerifyOutcome.Pass),
            $"{row.Name}: {row.Outcome}"));
    }
}
