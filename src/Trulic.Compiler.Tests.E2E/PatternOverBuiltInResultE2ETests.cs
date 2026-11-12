namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An <c>is { }</c> over a result that is itself a built-in value reads that
/// value's members (#1353): <c>Length</c> of an alias over <c>String</c>,
/// <c>Text</c> of a <c>DayOfWeek</c>, <c>Distinct.Length</c> of a list, and a
/// byte string's <c>Reverse</c>. A record whose fields are spelled like those
/// members still reads its fields. A member reads as a field does, anywhere
/// in the item: compared (<c>Length: &gt;= 2</c>), on the right
/// (<c>2 &lt;= Length</c>), negated, or as a call's receiver. Analysis accepts each
/// one, so the emitted manifest must compile, and each row must decide on the
/// value it reads: the holding row passes and the falsified row fails.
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

        type Nick: Name

        enum Markup {
          Text
          Html
        }

        shape Doc {
          Kind: Markup
        }

        shape Titled {
          Kind: Markup
          Text: String
        }

        shape Entry {
          Name: String
          Tags: List<String>
        }

        shape Ledger {
          Line: Entry
        }

        pure Above(n: Integer, floor: Integer): Boolean
          verify "above its floor" { (n: 3, floor: @Above ) == true }
        {
          return n > floor;
        }

        pure Year(n: Integer): Integer
          verify "doubled" { (n: 3) == @Year }
        {
          return n * 2;
        }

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

        pure AtLeast(): Name
          verify "a name of at least two" { () is { Length: >= @AtLeast } }
        {
          return "ab";
        }

        pure Codes(s: String): String
          verify "at most two code points" { ("a😀") is { Length: <= @Codes } }
        {
          return s;
        }

        pure Spread(xs: List<Integer>): List<Integer>
          verify "more than one distinct item" { ([1, 1, 2]) is { Distinct.Length: > @Spread } }
        {
          return xs;
        }

        pure Nested(xs: List<Integer>): List<Integer>
          verify "a nested block" { ([1, 1]) is { Distinct: { Length: >= @Nested } } }
        {
          return xs;
        }

        pure Between(xs: Lines): Lines
          verify "one to two lines" { ([4, 5]) is { Length: >= 1 && <= @Between } }
        {
          return xs;
        }

        pure Backwards(): Bytes
          verify "at least two bytes reversed" { () is { Reverse.Length: >= @Backwards } }
        {
          return Bytes.FromHex("0102");
        }

        pure Later(d: Date): Date
          verify "this year or later" { ("2026-11-10") is { Year: >= @Later } }
        {
          return d;
        }

        pure DayName(d: Date): DayOfWeek
          verify "a Tuesday by comparison" { ("2026-11-10") is { Text: == @DayName } }
        {
          return d.DayOfWeek;
        }

        pure Unwrapped(): Name
          verify "an unwrapped name of two" { () is { Value.Length: >= @Unwrapped } }
        {
          return "ab";
        }

        pure Counted(): Tagged
          verify "its own field by comparison" { () is { Length: >= @Counted } }
        {
          return Tagged { Text: "x", Length: 7 };
        }

        pure Bossed(): Boss
          verify "its own field behind an alias by comparison" { () is { Length: >= @Bossed } }
        {
          return Tagged { Text: "x", Length: 7 };
        }

        pure Nicked(): Nick
          verify "a nick of at least two" { () is { Length: >= @Nicked } }
        {
          return "ab";
        }

        pure Sized(m: Map<String, Integer>): Map<String, Integer>
          verify "at least one key" { (Map { "a": 1 }) is { Keys.Length: >= @Sized } }
        {
          return m;
        }

        pure Dow(d: Date): Date
          verify "a Tuesday off a date" { ("2026-11-10") is { DayOfWeek: == @Dow } }
        {
          return d;
        }

        pure Repeats(xs: List<Integer>): List<Integer>
          verify "no repeats" { (@Repeats ) is { Length >= 1 && Distinct.Length == Length } }
        {
          return xs;
        }

        pure Written(): Doc
          verify "a variant spelled like a member" { () is { Kind: == @Written } }
        {
          return Doc { Kind: Text };
        }

        pure Captioned(): Titled
          verify "a member, then a case its slot asks for" { () is { Text != "" && Kind == @Captioned } }
        {
          return Titled { Kind: Text, Text: "x" };
        }

        pure Flipped(s: String): String
          verify "a member on the right" { ("ab") is { @Flipped <= Length } }
        {
          return s;
        }

        pure Negated(s: String): String
          verify "a member under a negation" { ("ab") is { !(Length >= @Negated ) } }
        {
          return s;
        }

        pure Lowered(s: String): String
          verify "a member as a call's receiver" { ("ab") is { Length: >= 1 && Length.Above(@Lowered ) } }
        {
          return s;
        }

        pure Spelled(d: Date): Date
          verify "a case's member beside the member it is spelled like" {
            ("2026-11-10") is { DayOfWeek.Text: == @Spelled }
          }
        {
          return d;
        }

        pure Siblings(): Ledger
          verify "two entries of a nested block, each its own type" {
            () is { Line: { Name.Length: @Siblings , Tags.Length: 2 } }
          }
        {
          return Ledger { Line: Entry { Name: "a", Tags: ["x", "y"] } };
        }

        pure Dated(d: Date): Date
          verify "a member beside a function of its name" { ("2026-11-10") is { Year: >= Year(@Dated ) } }
        {
          return d;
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
        ["AtLeast"] = ("2", "3"),
        // Two code points; C#'s three UTF-16 units would fail `<= 2`.
        ["Codes"] = ("2", "1"),
        ["Spread"] = ("1", "2"),
        ["Nested"] = ("1", "2"),
        ["Between"] = ("2", "1"),
        ["Backwards"] = ("2", "3"),
        ["Later"] = ("2026", "2027"),
        ["DayName"] = ("\"Tuesday\"", "\"Monday\""),
        ["Unwrapped"] = ("2", "3"),
        // The declared field (7), not the length of its rendering.
        ["Counted"] = ("7", "8"),
        ["Bossed"] = ("7", "8"),
        ["Nicked"] = ("2", "3"),
        ["Sized"] = ("1", "2"),
        // The value names the type that the compared member is spelled like.
        ["Dow"] = ("DayOfWeek.Tuesday", "DayOfWeek.Monday"),
        // `Text` here is the variant, not the rendering every value has.
        ["Written"] = ("Text", "Html"),
        // A compared member read again on the right of another comparison.
        ["Repeats"] = ("[1, 2]", "[1, 1]"),
        ["Above"] = ("2", "3"),
        // The first `Text` is the field, the second the case its slot asks for.
        ["Captioned"] = ("Text", "Html"),
        ["Flipped"] = ("2", "3"),
        ["Negated"] = ("3", "2"),
        ["Lowered"] = ("1", "2"),
        // `DayOfWeek.Tuesday.Text` names the case, though `DayOfWeek` is a member.
        ["Spelled"] = ("DayOfWeek.Tuesday.Text", "DayOfWeek.Monday.Text"),
        ["Year"] = ("6", "7"),
        // `Year(…)` calls the function; the bare `Year` is the member.
        ["Dated"] = ("1000", "1014"),
        // A string's length beside a list's, in one nested block.
        ["Siblings"] = ("1", "2"),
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
