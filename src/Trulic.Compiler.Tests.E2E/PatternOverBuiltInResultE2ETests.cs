namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An <c>is { }</c> over a result that is itself a built-in value reads that
/// value's members (#1353): <c>Length</c> of an alias over <c>String</c>,
/// <c>Text</c> of a <c>DayOfWeek</c>, <c>Distinct.Length</c> of a list, and a
/// byte string's <c>Reverse</c>. A record whose fields are spelled like those
/// members still reads its fields. Analysis accepts each one, so the emitted
/// manifest must compile, and each row must decide on the value it reads:
/// the holding row passes and the falsified row fails.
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

        shape Blob {
          Data: Bytes
        }

        shape Tagged {
          Text: String
          Length: Integer
        }

        type Boss: Tagged

        enum Shade {
          Light
          Dark
        }

        type Tone: Shade

        pure Short(): Name
          verify "a name of two" { () is { Length: @Short } }
        {
          return "ab";
        }

        pure Weekday(d: Date): DayOfWeek
          verify "a Tuesday" { ("2026-11-10") is { Text: @Weekday } }
        {
          return d.DayOfWeek;
        }

        pure Same(xs: List<Integer>): List<Integer>
          verify "one distinct item" { ([1, 1]) is { Distinct.Length: @Same } }
        {
          return xs;
        }

        pure Kept(xs: Lines): Lines
          verify "two lines" { ([4, 5]) is { Length: @Kept } }
        {
          return xs;
        }

        pure Plain(s: String): String
          verify "two code points" { ("a😀") is { Length: @Plain } }
        {
          return s;
        }

        pure Named(): Person
          verify "a person named by two letters" { () is { Who.Length: @Named } }
        {
          return Person { Who: "ab" };
        }

        pure Raw(): Bytes
          verify "two bytes reversed" { () is { Reverse.Length: @Raw } }
        {
          return Bytes.FromHex("0102");
        }

        pure Held(): Blob
          verify "a blob of two bytes" { () is { Data.Reverse.Length: @Held } }
        {
          return Blob { Data: Bytes.FromHex("0102") };
        }

        pure Labelled(): Tagged
          verify "its own fields" { () is { Text: "x", Length: @Labelled } }
        {
          return Tagged { Text: "x", Length: 7 };
        }

        pure Toned(): Tone
          verify "a light tone" { () is { Value.Text: @Toned } }
        {
          return Shade.Light;
        }

        pure Chief(): Boss
          verify "its own fields behind an alias" { () is { Text: "x", Length: @Chief } }
        {
          return Tagged { Text: "x", Length: 7 };
        }
        """;

    /// <summary>Each function's holding expectation, and a wrong one.</summary>
    private static readonly Dictionary<string, (string Holds, string Wrong)> Expected = new(StringComparer.Ordinal)
    {
        ["Short"] = ("2", "3"),
        ["Weekday"] = ("\"Tuesday\"", "\"Monday\""),
        ["Same"] = ("1", "2"),
        ["Kept"] = ("2", "3"),
        // Two code points, three UTF-16 units: C#'s own `string.Length` reads 3.
        ["Plain"] = ("2", "3"),
        ["Named"] = ("2", "3"),
        ["Raw"] = ("2", "3"),
        ["Held"] = ("2", "3"),
        ["Labelled"] = ("7", "8"),
        ["Chief"] = ("7", "8"),
        ["Toned"] = ("\"Light\"", "\"Dark\""),
    };

    private static string Fixture(string? wrong = null) =>
        Expected.Aggregate(Prelude, (source, entry) => source.Replace(
            "@" + entry.Key + " ", (entry.Key == wrong ? entry.Value.Wrong : entry.Value.Holds) + " ",
            StringComparison.Ordinal));

    [Fact]
    public void EveryRowPasses_WhenThePatternHolds()
    {
        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(Fixture());

        Assert.Equal(Expected.Count, rows.Count);
        Assert.All(rows, row => Assert.True(
            row.Outcome == VerifyOutcome.Pass, $"{row.Name}: {row.Context}"));
    }

    public static TheoryData<string> Functions => [.. Expected.Keys];

    [Theory]
    [MemberData(nameof(Functions))]
    public void TheRowFails_WhenItsValueIsWrong(string function)
    {
        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(Fixture(wrong: function));

        Assert.Equal(Expected.Count, rows.Count);
        Assert.Single(rows, row => row.Name.StartsWith(function + "_", StringComparison.Ordinal));
        Assert.All(rows, row => Assert.True(
            row.Outcome == (row.Name.StartsWith(function + "_", StringComparison.Ordinal)
                ? VerifyOutcome.Fail
                : VerifyOutcome.Pass),
            $"{row.Name}: {row.Outcome}"));
    }
}
