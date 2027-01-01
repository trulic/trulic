using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>The Core-IR evaluator against the emitted C#: every verify row of a corpus runs on both, and each row the
/// evaluator runs gives the evidence the emitted C# gives, field by field.</summary>
public sealed class CoreEvaluatorDifferentialTests(ITestOutputHelper output)
{
    [Fact]
    public void ListLookupAgreesAtBothBounds()
    {
        const string source = """
            module Test.Lookup
            pure Read(xs: List<Integer>, i: Integer): Option<Integer> {
              return xs.get(i)

              verify "bounds" {
                ([], 0) == None
                ([10, 20], -1) == None
                ([10, 20], 0) == Some(10)
                ([10, 20], 1) == Some(20)
                ([10, 20], 2) == None
              }
            }
            """;
        var (modules, paths) = Analyze([("Lookup.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.Empty(comparison.Refusals);
        Assert.Empty(comparison.Mismatches);
        Assert.Equal(5, comparison.Compared);
    }

    /// <summary>The bindings and the branches that the evidence of a row lists: a <c>let</c> in the block of a callback,
    /// and a <c>match</c> and a conditional whose results convert to one type.</summary>
    [Fact]
    public void BindingsInACallback_AndResultsThatConvert_GiveOneEvidence()
    {
        const string source = """
            module Test.Parcel

            error Refused { TooLight }

            type Kg: Integer
              check value >= -2 rejects Refused.TooLight
              verify "limit" {
                (-3) rejects Refused.TooLight
                (-2) == -2
              }

            pure Labels(xs: List<Integer>, cut: Integer): List<String> {
              return xs.map(x => {
                let size = x < cut ? "small" : "large"
                return size
              })
              verify "each" { ([1, 5], 4) == ["small", "large"] }
            }

            pure Widened(kg: Kg, flag: Boolean): Integer {
              let chosen: Integer = flag ? kg : kg
              let looked: Integer = match (kg, flag) {
                (< 0, _) => kg
                (_, true) => kg
                (_, _) => kg
              }
              return match kg {
                < -1 => kg
                _ => chosen + looked
              }
              verify "arms" {
                (kg: -2, flag: true) == -2
                (kg: 1, flag: true) == 2
                (kg: -1, flag: false) == -2
              }
            }

            pure Narrowed(n: Integer): Kg rejects Refused {
              return match n {
                1 => 5
                _ => n
              }
              verify "lands" {
                (1) == 5
                (3) == 3
                (-9) rejects Refused.TooLight
              }
            }
            """;
        var (modules, paths) = Analyze([("Parcel.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.Empty(comparison.Refusals);
        Assert.Empty(comparison.Mismatches);
        Assert.Equal(9, comparison.Compared);
    }

    /// <summary>A value in the rejection of a check lands in the type of its field, as one in a <c>reject</c> does, so
    /// the checks of that type run on it.</summary>
    [Fact]
    public void TheRejectionOfACheck_LandsItsValuesInTheTypesOfItsFields()
    {
        const string source = """
            module Test.Sizes

            error Code { Short }
            error Size {
              Wrong(Got: Token)
              Seen(Got: Option<Token>, Length: Decimal)
            }

            type Token: String
              check value.Length > 3 rejects Code.Short
              verify "token" {
                ("abcd") == "abcd"
                ("abc") rejects Code.Short
              }

            type Label: String
              check value.Length > 5 rejects Size.Seen { Got: Some(value), Length: value.Length }
              verify "label" {
                ("abcdef") == "abcdef"
                ("abcd") rejects Size.Seen
              }

            shape Tag {
              Text: String
              check Text.Length > 5 rejects Size.Seen { Got: Some(Text), Length: Text.Length }
            }

            pure Tagged(raw: String): Integer rejects Size.Seen {
              return Tag { Text: raw }.Text.Length
              verify "tag" {
                ("abcdef") == 6
                ("abcd") rejects Size.Seen { Got: Some("abcd"), Length: 4 }
              }
            }

            pure Measured(raw: String): Integer
              rejects Size.Wrong | Code.Short
              check raw.Length > 5 rejects Size.Wrong(raw)
            {
              return raw.Length
              verify "measured" {
                ("abcdef") == 6
                ("abcd") rejects Size.Wrong("abcd")
                ("abc") rejects Code.Short
              }
            }
            """;
        var (modules, paths) = Analyze([("Sizes.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.Empty(comparison.Refusals);
        Assert.Empty(comparison.Mismatches);
        Assert.Equal(9, comparison.Compared);
    }

    [Fact]
    public void AConstantAndATypeOfOneName_AreEachReadAsThemselves()
    {
        const string source = """
            module Test.Limits

            error Bad { Low }

            type Limit: Integer
              check value > 0 rejects Bad.Low
              verify "limit" {
                (1) == 1
                (0) rejects Bad.Low
              }

            const Limit: Integer = 20

            pure Above(limit: Limit): Boolean {
              return limit.Value > Limit
              verify "above" {
                (21) == true
                (20) == false
              }
            }
            """;
        var (modules, paths) = Analyze([("Limits.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.Empty(comparison.Refusals);
        Assert.Empty(comparison.Mismatches);
        Assert.Equal(4, comparison.Compared);
    }

    /// <summary>Dates, times, zones and spans, with the rejections their members can give.</summary>
    [Fact]
    public void TemporalRowsAgreeWithTheEmittedCode()
    {
        const string source = """
            module Test.Calendar

            error Closed { Full }

            type DueDate: Date
              check value >= "2020-01-01" rejects Closed.Full
              verify "first" {
                ("2019-12-31") rejects Closed.Full
                ("2020-01-01") == "2020-01-01"
              }

            pure PartsOf(d: Date): List<Integer> {
              return [d.Year, d.Month, d.Day, d.DayOfYear, d.DaysInMonth, d.daysUntil(d.EndOfMonth), d.StartOfMonth.Day]
              verify "leap day" { ("2024-02-29") == [2024, 2, 29, 60, 29, 0, 1] }
            }

            pure Weekend(d: Date): Boolean {
              match d.DayOfWeek {
                Saturday => return true
                Sunday => return true
                _ => return false
              }
              verify "days" {
                ("2024-02-10") == true
                ("2024-02-11") == true
                ("2024-02-12") == false
              }
            }

            pure NextDue(d: DueDate, months: Integer): Date rejects CalendarShiftFault {
              let next = d.plus(CalendarDuration.Months(months))
              return next.plusClamping(CalendarDuration.Days(1))
              verify "month ends" {
                ("2026-01-31", 1) rejects CalendarShiftFault.NoSuchDayInMonth
                ("2026-01-30", 2) == "2026-03-31"
              }
            }

            pure Shifted(d: Date, span: CalendarDuration): Date {
              match d.plus(span) {
                NoSuchDayInMonth => return d.EndOfMonth
                next => return next
              }
              verify "handled" {
                ("2026-01-31", CalendarDuration.Of(0, 1, 0)) == "2026-01-31"
                ("2026-01-15", CalendarDuration.Of(1, 1, 1)) == "2027-02-16"
              }
            }

            pure Span(a: Date, b: Date): CalendarDuration {
              return a.calendarDurationUntil(b)
              verify "months" { ("2026-01-01", "2026-02-03") == CalendarDuration.Of(0, 1, 2) }
            }

            pure Clock(t: Time, by: Duration): Integer {
              let later = t.add(by)
              return later.Hour * 3600 + later.Minute * 60 + later.Second
              verify "past midnight" { ("23:00:01", "PT2H") == 3601 }
            }

            union Slot(Instant, LocalDateTime, Date, Time, Duration, CalendarDuration, Zone, DayOfWeek, Uuid, Bytes, Locale, String)

            pure KindOf(slot: Slot): Integer {
              return match slot {
                Instant _s => 1
                LocalDateTime _s => 2
                Date _s => 3
                Time _s => 4
                Duration _s => 5
                CalendarDuration _s => 6
                Zone _s => 7
                DayOfWeek _s => 8
                Uuid _s => 9
                Bytes _s => 10
                Locale _s => 11
                String _s => 12
              }
              verify "each type" {
                (Slot.Instant("2026-01-01T00:00:00Z")) == 1
                (Slot.LocalDateTime("2026-01-01T00:00:00")) == 2
                (Slot.Date("2026-01-01")) == 3
                (Slot.Time("09:30:00")) == 4
                (Slot.Duration("PT1H")) == 5
                (Slot.CalendarDuration(CalendarDuration.Of(0, 1, 0))) == 6
                (Slot.Zone(Zone.Utc)) == 7
                (Slot.DayOfWeek(DayOfWeek.Monday)) == 8
                (Slot.Uuid("11111111-1111-1111-1111-111111111111")) == 9
                (Slot.Bytes([0x01])) == 10
                (Slot.Locale(Locale.Turkic)) == 11
                ("2026-01-01") == 12
              }
            }

            pure Late(t: Time): Boolean {
              return t >= "17:00:00"
              verify "close" {
                ("17:00:00") == true
                ("16:59:59") == false
              }
            }

            pure Civil(at: Instant, zone: Zone): LocalDateTime {
              let local = at.in(zone)
              return local.Time < "12:00:00" ? local.StartOfDay : local.plusClamping(CalendarDuration.Days(1))
              verify "zones" {
                ("2026-06-01T23:30:00Z", Zone.Of("Europe/Stockholm")) == "2026-06-02T00:00:00"
                ("2026-06-01T13:30:00Z", Zone.Utc) == "2026-06-02T13:30:00"
              }
            }

            pure Booked(local: LocalDateTime, zone: Zone, seats: Integer): Instant rejects DaylightSavingFault | Closed {
              if (seats <= 0) { reject Closed.Full }
              return local.at(zone)
              verify "clock changes" {
                ("2026-03-29T02:30", Zone.Of("Europe/Stockholm"), 1) rejects DaylightSavingFault.SkippedByDaylightSaving
                ("2026-10-25T02:30", Zone.Of("Europe/Stockholm"), 0) rejects Closed.Full
                ("2026-10-25T02:30", Zone.Of("Europe/Stockholm"), 1) rejects DaylightSavingFault.AmbiguousByDaylightSaving
                ("2026-01-25T02:30", Zone.FixedOffset(1, 0), 1) == "2026-01-25T01:30:00Z"
              }
            }

            pure Overlap(local: LocalDateTime, zone: Zone): Duration {
              return local.atLater(zone) - local.atEarlier(zone)
              verify "one hour" { ("2026-10-25T02:30", Zone.Of("Europe/Stockholm")) == "PT1H" }
            }

            pure Fits(a: Instant, b: Instant, step: Duration, n: Integer): Boolean {
              return a + step * n <= b - step || b - a > step + step
              verify "steps" {
                ("2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z", "PT1H", 3) == true
                ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "PT1H", 3) == false
              }
            }

            pure Shown(d: Date, t: Time, w: Duration, z: Zone): String {
              return d.Text + " " + t.Text + " " + w.Text + " " + z.Text
              verify "text" { ("2026-01-01", "09:30:00", "PT1H", Zone.Utc) == "2026-01-01 09:30:00 01:00:00 UTC" }
            }
            """;
        var (modules, paths) = Analyze([("Calendar.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.Empty(comparison.Refusals);
        Assert.Empty(comparison.Mismatches);
        Assert.Equal(36, comparison.Compared);
    }

    /// <summary>Each module is one that an author can write: it compiles, and the editor and the CLI give its rows
    /// the same evidence.</summary>
    [Theory]
    [InlineData(12, """
        shape Access { Scopes: Set<String> }

        pure Allowed(scopes: Set<String>, required: String): Boolean {
          return scopes.contains(required)
          verify "granted" {
            (Set<String> { "read", "write" }, "read") == true
            (Set<String> { }, "read") == false
          }
        }

        pure Sorted(scopes: Set<String>): List<String> {
          return scopes.Values
          verify "one copy per scope" {
            (Set<String> { "x", "x", "a" }) == ["a", "x"]
            (Set<String> { }) == []
          }
        }

        pure Grant(scopes: Set<String>): Set<String> {
          return scopes.add("write").remove("read")
          verify "replace" {
            (Set<String> { "read", "write" }) == Set<String> { "write" }
            (Set<String> { "view" }) == Set<String> { "write", "view" }
          }
        }

        pure Actual(scopes: Set<String>, defaults: Set<String>, blocked: Set<String>): Set<String> {
          return scopes.union(defaults).except(blocked)
          verify "deny overrides defaults" {
            (scopes: Set<String> { "read", "write" }, defaults: Set<String> { "copy", "read" }, blocked: Set<String> { "write" }) == Set<String> { "copy", "read" }
          }
        }

        pure MayView(grants: Set<String>): Boolean {
          return Set<String> { "read", "view" }.isSubsetOf(grants)
          verify "all required" {
            (Set<String> { "view", "read", "write" }) == true
            (Set<String> { "read" }) == false
          }
        }

        pure Shared(left: Set<Integer>, right: Set<Integer>): Integer {
          return left.intersect(right).Length
          verify "overlap" {
            (left: Set<Integer> { 2, 1, 2 }, right: Set<Integer> { 1, 2, 3 }) == 2
            (left: Set<Integer> { 2 }, right: Set<Integer> { 1 }) == 0
          }
        }

        pure DecimalKeys(): List<Decimal> {
          return Set<Decimal> { 2, 1.0, 1.00 }.Values
          verify "equal amounts" { () == [1, 2] }
        }
        """)]
    [InlineData(2, """
        type Words: List<String>

        pure Label(xs: List<Integer>, names: Words): Option<List<String>> {
          return xs.zip(names, (n, name) => n.Text + ":" + name)
          verify "one" { ([1], Words(["tea"])) == Some(["1:tea"]) }
        }

        pure Join(xs: List<String>, names: Words): List<String> {
          return xs.concat(names)
          verify "both" { (["a"], Words(["b"])) == ["a", "b"] }
        }
        """)]
    [InlineData(1, """
        pure ByRate(xs: List<Integer>): Map<Decimal, List<Integer>> {
          return xs.groupBy(x => 1.5)
          verify "one rate" { ([2, 1]) == Map<Decimal, List<Integer>> { 1.5: [2, 1] } }
        }
        """)]
    [InlineData(44, """
        shape Entry {
          Amount: Integer
        }

        pure Price(row: MapEntry<String, Integer>): Integer {
          return row.Value

          verify "read" { (Map<String, Integer> { "a": 2 }.reduce((first, _) => first)) == 2 }
        }

        pure Ordered(prices: Map<String, Integer>): List<Integer> {
          return prices.Entries.map(row => Price(Pass(row)))

          verify "order" { (Map<String, Integer> { "z": 1, "a": 2 }) == [2, 1] }
        }

        pure Next(start: Integer, count: Integer): Option<List<Integer>> {
          return List.Range(start, count)

          verify "count" {
            (start: 3, count: 5) == Some([3, 4, 5, 6, 7])
            (start: 1, count: -1) == Some([])
            (start: 9223372036854775807, count: 2) == None
            (start: 0, count: 1000001) == None
          }
        }

        pure Join(a: List<Integer>, b: List<Integer>): List<Integer> {
          return a.concat(b)

          verify "duplicates" { (a: [1], b: [1, 2]) == [1, 1, 2] }
        }

        pure Wider(xs: List<Integer>): Option<List<Decimal>> {
          return xs.zip(xs, (x, y) => x)

          verify "wider" { ([2, 1]) == Some([2.0, 1.0]) }
        }

        pure Nested(xs: List<Integer>): Option<List<List<Decimal>>> {
          return xs.zip(xs, (x, y) => [x])

          verify "wider elements" { ([2, 1]) == Some([[2.0], [1.0]]) }
        }

        pure Codes(xs: List<Integer>): Option<List<Integer>> {
          return xs.zip(xs, (x, y) => 3)

          verify "codes" { ([2, 1]) == Some([3, 3]) }
        }

        pure Together(xs: List<String>): Map<Integer, List<String>> {
          return xs.groupBy(x => 3)

          verify "one group" { (["tea", "cup"]) == Map<Integer, List<String>> { 3: ["tea", "cup"] } }
        }

        type Line: MapEntry<String, Integer>

        pure ReadLine(row: Line): Integer {
          return row.Value

          verify "price" { (Line(Map { "tea": 2 }.reduce((first, _) => first))) == 2 }
        }

        pure Sum(a: List<Integer>, b: List<String>): Option<List<Integer>> {
          return a.zip(b, (n, text) => n + text.Length)

          verify "same length" {
            ([3, 9], ["a", "ab"]) == Some([4, 11])
            ([1], []) == None
            ([], []) == Some([])
          }
        }

        pure Group(xs: List<String>): Map<Integer, List<String>> {
          return xs.groupBy(x => x.Length)

          verify "stable" {
            (["cc", "z", "a"]) == Map<Integer, List<String>> { 1: ["z", "a"], 2: ["cc"] }
            ([]) == Map<Integer, List<String>> { }
          }
        }

        pure Find(xs: List<String>, code: String): Option<Integer> {
          return xs.indexOf(code)

          verify "first" {
            (["a", "b", "b"], "b") == Some(1)
            ([], "missing") == None
          }
        }

        pure At(text: String, part: String): Option<Integer> {
          return text.indexOf(part)

          verify "code points" {
            (text: "🚚ab", part: "ab") == Some(1)
            (text: "", part: "") == Some(0)
            (text: "a", part: "A") == None
          }
        }

        pure Number(text: String): Option<Integer> {
          return Integer.tryParse(text)

          verify "whole" {
            ("+045") == Some(45)
            ("1.5") == None
            ("9223372036854775808") == None
            ("-9223372036854775808") == Some(-9223372036854775808)
            ("١") == None
            ("") == None
          }
        }

        pure Rate(text: String): Option<Decimal> {
          return Decimal.tryParse(text)

          verify "exact" {
            ("-0.50") == Some(-0.5)
            ("1e2") == None
            ("1,2") == None
            (" 2") == None
            ("1.") == None
            (".2") == None
            ("1.00000000000000000000000000001") == None
            ("1.00000000000000000000000000000") == Some(1.0)
            ("79228162514264337593543950336") == None
          }
        }

        pure Classes(c: String): List<Boolean> {
          return [c.IsAsciiDigit, c.IsAsciiLetter, c.IsAsciiLetterOrDigit, c.IsAsciiHexDigit]

          verify "one character" {
            ("9") == [true, false, true, true]
            ("a") == [false, true, true, true]
            ("G") == [false, true, true, false]
            ("12") == [false, false, false, false]
            ("١") == [false, false, false, false]
            ("") == [false, false, false, false]
          }
        }

        pure Pass(row: MapEntry<String, Integer>): MapEntry<String, Integer> {
          return row

          verify "same entry" {
            (Map<String, Integer> { "a": 2 }.reduce((a, b) => a)) == Map<String, Integer> {
              "a": 2
            }.reduce((a, b) => a)
          }
        }
        """)]
    [InlineData(5, """
        // A bare rejection finds the check of an inline alias, and a check can be named after a C# keyword.
        error Refusal { Closed }
        type Level: Integer
          check value > 0 rejects OutOfRange
          check value < 9 rejects fixed
        pure Checked(n: Integer): Integer rejects Refusal | Level.OutOfRange {
          if (n == 50) { reject OutOfRange }
          if (n == 51) { reject Refusal.Closed }
          return n
          verify "a bare rejection" {
            (1) == 1
            (50) rejects Level.OutOfRange
            (51) rejects Refusal.Closed
          }
        }
        pure Leveled(n: Integer): Level rejects Level.OutOfRange {
          return Level(n)
          verify "a check" {
            (3) == 3
            (0) rejects Level.OutOfRange
          }
        }
        """)]
    [InlineData(3, """
        // A copy of a record goes where a union or a trait that takes the record is expected.
        shape Paint { Name: String, Grams: Integer }
        trait Weighed { Grams: Integer }
        shape Sack: Weighed { Grams: Integer, Note: String }
        union Stock(Paint) { Empty }
        pure Refill(p: Paint): Stock {
          return p with { Grams: 100 }
          verify "a union" { (Paint { Name: "red", Grams: 1 }) == Paint { Name: "red", Grams: 100 } }
        }
        pure Refills(p: Paint): List<Stock> {
          return [p with { Grams: 5 }, Empty]
          verify "a list" { (Paint { Name: "red", Grams: 1 }) == [Paint { Name: "red", Grams: 5 }, Empty] }
        }
        pure Lighter(s: Sack): Weighed {
          return s with { Grams: 1 }
          verify "a trait" { (Sack { Grams: 5, Note: "a" }) is { Grams: 1 } }
        }
        """)]
    [InlineData(8, """
        // A case that a pattern names is copied, given back, compared and matched as a value of its union.
        shape Batch { N: Integer }
        union Stock(Batch) { Empty, Mixed(Parts: Integer, Note: String) }
        pure Halved(s: Stock): Stock {
          return match s {
            Mixed m => m with { Parts: m.Parts - 2 }
            Batch b => b with { N: 4 }
            _ => s
          }
          verify "a copy" {
            (Mixed { Parts: 4, Note: "a" }) == Mixed { Parts: 2, Note: "a" }
            (Batch { N: 1 }) == Batch { N: 4 }
            (Empty) == Empty
          }
        }
        pure Kept(s: Option<Stock>): List<Stock> {
          return match s {
            Some(Mixed m) => [m, m]
            _ => []
          }
          verify "a value" {
            (Some(Mixed { Parts: 4, Note: "a" })) == [Mixed { Parts: 4, Note: "a" }, Mixed { Parts: 4, Note: "a" }]
            (Some(Batch { N: 1 })) == []
          }
        }
        pure Plain(s: Stock): Boolean {
          return match s {
            Mixed m => m == Mixed { Parts: 1, Note: "a" } && m == s && Some(m) == Some(s) && [m] != [Empty]
            _ => false
          }
          verify "an equality" {
            (Mixed { Parts: 1, Note: "a" }) == true
            (Mixed { Parts: 2, Note: "a" }) == false
            (Batch { N: 1 }) == false
          }
        }
        """)]
    [InlineData(4, """
        // An expectation reads a field behind an alias, and the text of an enum member. A tag has fields named `Class`
        // and `String`.
        tag Label { Class: Integer, String: String }
        enum Color { Red, Blue }
        shape Paint { @Label(Class: 1, String: "a") Grams: Integer }
        type Batch: Paint
        shape Shelf { Batch: Batch, Color: Color }
        pure Shelved(n: Integer): Shelf {
          return Shelf { Batch: Paint { Grams: n }, Color: Color.Red }
          verify "fields" {
            (3) is { Batch.Grams: > 2 }
            (3) is { Color.Text: > "A" }
            (3) is { Batch: { Grams: > 2 }, Color: { Text: "Red" } }
          }
        }
        pure Same(n: Integer): Integer {
          return n
          verify "no event" { (1) == 1 emits [] }
        }
        """)]
    [InlineData(10, """
        // A nested block means its items written with dotted names.
        type Key: Integer
        type Code: String
        enum Dot { Red, Blue }
        type Kind: Dot
        shape Piece { Id: Key, Code: Code, May: Option<Key>, Many: List<Key>, Kind: Kind }
        shape Mid { Piece: Piece }
        shape Box { Piece: Piece, Mid: Mid }
        error Refused { Low(Piece: Piece) }
        pure Make(k: Key): Box
          rejects Refused
        {
          let piece = Piece { Id: k, Code: "a", May: Some(k), Many: [k], Kind: Dot.Red }
          if (k.Value < 0) { reject Refused.Low(piece) }
          return Box { Piece: piece, Mid: Mid { Piece: piece } }
          verify "nested" {
            (1) is { Piece: { Id: 1 } }
            (1) is { Piece: { Id: > 0, Code: "a" } }
            (1) is { Piece: { May: Some(1) } }
            (1) is { Piece: { Many: [1] } }
            (1) is { Piece: { Kind: Dot.Red } }
            (1) is { Mid: { Piece: { Id: 1 } } }
            (1) is { Mid: { Piece.Id: 1 }, Piece.Id: 1, Piece: { Code: "a" } }
            (-1) rejects Refused.Low { Piece: { Id: -1 } }
            (-1) rejects Refused.Low { Piece: { Id: < 0, Many: [-1] } }
            (-1) rejects Refused.Low { Piece.Id: -1 }
          }
        }
        """)]
    [InlineData(9, """
        // An instance of a generic declaration converts at each slot when its type arguments do, field by field and
        // inside a container.
        type Grams: Integer
        shape Box<T> { V: T }
        shape Chain<T> { V: T, Next: Option<Chain<T>> }
        type Boxed: Box<Decimal>
        shape Shelf { One: Box<Decimal>, Many: List<Box<Decimal>>, ByName: Map<String, Box<Decimal>> }
        pure Read(b: Box<Decimal>): String {
          return b.V.Text
          verify "read" { (Box<Decimal> { V: 1.5 }) == "1.5" }
        }
        pure Returned(b: Box<Integer>): Box<Decimal> {
          return b
          verify "a return" { (Box<Integer> { V: 3 }) == Box<Decimal> { V: 3.0 } }
        }
        pure Passed(b: Box<Grams>): String {
          return Read(b)
          verify "an argument" { (Box<Grams> { V: 3 }) == "3" }
        }
        pure Named(b: Box<Integer>): String {
          let wide: Box<Decimal> = b
          return wide.V.Text + b.V.Text
          verify "a let" { (Box<Integer> { V: 3 }) == "33" }
        }
        pure Shelved(b: Box<Integer>, m: Map<String, Box<Integer>>): Shelf {
          return Shelf { One: b, Many: [b, b], ByName: m }
          verify "a field and a container" {
            (Box<Integer> { V: 3 }, Map { "a": Box<Integer> { V: 4 } }) is { One.V: 3.0, Many.Length: 2, ByName.Length: 1 }
            (Box<Integer> { V: 3 }, Map { "a": Box<Integer> { V: 4 } }) is { Many: [Box<Decimal> { V: 3.0 }, Box<Decimal> { V: 3.0 }] }
          }
        }
        pure Aliased(b: Box<Integer>): Boxed {
          return b
          verify "an alias" { (Box<Integer> { V: 3 }) == Box<Decimal> { V: 3.0 } }
        }
        pure Mapped(m: Map<String, Integer>): Map<String, Decimal> {
          return m
          verify "a map" { (Map { "a": 3 }) == Map { "a": 3.0 } }
        }
        pure Linked(c: Chain<Integer>): Chain<Decimal> {
          return c
          verify "a recursive declaration" {
            (Chain<Integer> { V: 1, Next: Some(Chain<Integer> { V: 2, Next: None }) }) == Chain<Decimal> { V: 1.0, Next: Some(Chain<Decimal> { V: 2.0, Next: None }) }
          }
        }
        """)]
    [InlineData(10, """
        shape Span {
          Lo: Integer
          Hi: Integer

          check Lo <= Hi rejects "ordered"
        }

        type Pos: Integer
          check value > 0 rejects "positive"

        shape Trip { Leg: Span, Size: Pos }

        pure Wider(s: Span, by: Pos): Span {
          return s with { Hi: s.Hi + by.Value }

          verify "a checked record is expected" {
            (Span { Lo: 0, Hi: 9 }, Pos(1)) == Span { Lo: 0, Hi: 10 }
            (Span { Lo: 0, Hi: 9 }, Pos(1)) != Span { Lo: 1, Hi: 10 }
            (Span { Lo: 0, Hi: 9 }, Pos(1)) == (Span { Lo: 0, Hi: 9 } with { Hi: 10 })
          }
        }

        pure Size(n: Integer): Pos {
          return n > 0 ? Pos(n) : Pos(1)

          verify "a checked number is expected" {
            (3) == Pos(3)
            (3) == 3
            (0) != Pos(3)
          }
        }

        pure Plan(s: Span): Trip {
          return Trip { Leg: s, Size: Pos(2) }

          verify "a checked value is held" {
            (Span { Lo: 0, Hi: 9 }) == Trip { Leg: Span { Lo: 0, Hi: 9 }, Size: Pos(2) }
            (Span { Lo: 0, Hi: 9 }) is { Leg: Span { Lo: 0, Hi: 9 }, Size: Pos(2) }
          }
        }

        pure Legs(s: Span): List<Span> {
          return [s, Span { Lo: 0, Hi: 1 }]

          verify "a list of checked values" {
            (Span { Lo: 0, Hi: 9 }) == [Span { Lo: 0, Hi: 9 }, Span { Lo: 0, Hi: 1 }]
            (Span { Lo: 0, Hi: 9 }) != [Span { Lo: 0, Hi: 9 }]
          }
        }
        """)]
    [InlineData(7, """
        // A name holds the value below the alias, not the alias.
        type Pos: Integer
          check value > 0 rejects "positive"

        type Money: Decimal

        shape Line { Count: Pos, Price: Money }

        pure Next(p: Pos): Integer {
          let n = p.Value
          return n + 1

          verify "below an alias" {
            (Pos(3)) == 4
            (Pos(1)) == 2
          }
        }

        pure Same(p: Pos): Pos {
          let n = p.Value
          return n

          verify "back into the alias" { (Pos(3)) == Pos(3) }
        }

        pure Total(line: Line): Rational {
          let price = line.Price.Value
          return line.Count > 1 ? price * line.Count.Value : price

          verify "below a field" {
            (Line { Count: Pos(2), Price: Money(1.5) }) == 3.0
            (Line { Count: Pos(1), Price: Money(1.5) }) == 1.5
          }
        }

        pure Up(xs: List<Integer>, by: Pos): List<Integer> {
          return xs.map(x => {
            let step = by.Value
            return x + step
          })

          verify "in a lambda" {
            ([1, 2], Pos(2)) == [3, 4]
            ([], Pos(2)) == []
          }
        }
        """)]
    [InlineData(8, """
        // A member's receiver runs before its argument, an argument can be an alias, and a type can take a .NET name.
        type Mark: String

        shape System { Pause: Duration }

        pure Doubled(s: System, times: Integer): Duration {
          return s.Pause * times + times * s.Pause

          verify "a time span scales" { (System { Pause: Duration("PT1H") }, 2) == Duration("PT4H") }
        }

        pure Parts(text: String, by: Mark): List<String> {
          return text.split(by)

          verify "an alias separates" {
            ("a-b", Mark("-")) == ["a", "b"]
            ("a", Mark("-")) == ["a"]
          }
        }

        pure Between(a: Date, b: Date, swap: Boolean): Integer {
          return (swap ? b : a).daysUntil(swap ? a : b)

          verify "days in both directions" {
            (Date("2024-02-28"), Date("2024-03-01"), false) == 2
            (Date("2024-02-28"), Date("2024-03-01"), true) == -2
            (Date("0001-01-01"), Date("9999-12-31"), false) == 3652058
          }
        }

        pure Shown(data: Bytes, day: Date, locale: Locale): String {
          let first = match data.get(0) { Some(octet) => octet.Text, None => "none" }
          return first + day.DayOfWeek.Text + locale.Text

          verify "a byte, a weekday and a locale" {
            ([0x01, 0xff], Date("2024-02-29"), Locale.Turkic) == "1ThursdayTurkic"
            ([], Date("2024-02-29"), Locale.Invariant) == "noneThursdayInvariant"
          }
        }
        """)]
    [InlineData(6, """
        // A field, a case, a state and a function can share a name, and each use reads the one it names.
        const Value: Integer = 5
        const Next: Integer = Value + 1

        pure After(n: Integer): Integer {
          return n + Next

          verify "a constant that reads a constant named Value" { (1) == 7 }
        }

        union Door {
          Open
          Shut
          Broken
        }

        shape Room {
          Door: Door
          Shut: Door

          transitions on Door {
            Close: Open => Shut

            verify "a target is a state, also beside a field of its name" {
              Close(Room { Door: Door.Open, Shut: Door.Broken }) == Room { Door: Door.Shut, Shut: Door.Broken }
            }
          }
        }

        shape Line {
          Total: Integer
          check Total(Total) > 1 rejects Low
        }

        pure Total(n: Integer): Integer {
          return n + 1

          verify "a function beside a field of its name" { (1) == 2 }
        }

        type Pinged: Integer

        union Ping {
          Pinged(N: Integer)
          Quiet
        }

        pure Sent(n: Integer): Pinged {
          emit Ping.Pinged(n)
          return Pinged(n)

          verify "a type beside a case of its name" { (2) == Pinged(2) emits [Ping.Pinged(2)] }
        }

        union Mail {
          Read(Text: String)
          Lost
        }

        union Box {
          Empty
          Full

          transitions {
            init Empty
            Mail {
              Read m: Empty => Full when m.Text == "go"
              Read: _ => unchanged
              Lost: _ => unchanged
            }

            verify "a fact's field named as a member of every value" {
              [Mail.Read("go")] == Full
              [Mail.Read("no")] == Empty
            }
          }
        }
        """)]
    // A case of a generic union, and a list or a branch written at a slot, at the types that their slots give.
    [InlineData(16, """
        union Slot<T> {
          Full(V: T)
          Pair(A: T, Bs: List<T>)
          Empty
        }

        shape Cat { Name: String }

        union Pet<T>(Cat, List<T>)

        const One: Slot<Integer> = Slot.Full(1)

        pure Held(n: Integer): Slot<Integer> {
          return n > 1 ? Slot.Full(n) : One

          verify "a constant" { (1) == Slot.Full(1) }
          verify "a case" { (2) == Full(2) }
          verify "a failing row" { (3) == Slot.Empty }
        }

        pure Wider(s: Slot<Integer>): Slot<Decimal> {
          return s

          verify "each payload" { (Slot.Pair { A: 1, Bs: [2] }) == Slot.Pair { A: 1.0, Bs: [2.0] } }
        }

        pure Updated(s: Slot<Decimal>, n: Integer): Slot<Decimal> {
          return match s {
            Pair pair => pair with { A: n, Bs: [n].add(1.5) }
            other => other
          }

          verify "the update" { (Slot.Pair { A: 0.5, Bs: [] }, 1) == Slot.Pair { A: 1.0, Bs: [1.0, 1.5] } }
        }

        type Key: Integer

        pure Listed(pet: Pet<Key>): Pet<Integer> {
          return pet

          verify "a listed type" { ([Key(1)]) == [1] }
          verify "a listed shape" { (Cat { Name: "a" }) == Cat { Name: "a" } }
        }

        pure Added(n: Integer): List<Decimal> {
          return [n].add(n)

          verify "added" { (1) == [1.0, 1.0] }
          verify "a failing sum" { (1) == [1.0] }
        }

        pure Nested(n: Integer): List<List<Decimal>> {
          return [[n]].add([n])

          verify "nested" { (1) == [[1.0], [1.0]] }
        }

        pure Seeded(n: Integer): List<Decimal> {
          return [1, 2].fold([n].add(n), (items, i) => items.add(1.5))

          verify "seeded" { (1) == [1.0, 1.0, 1.5, 1.5] }
        }

        type Row: List<Decimal>

        pure RowOf(n: Integer): Row {
          return n > 1 ? [n].add(n) : List.Repeat(n, 2)

          verify "an added item" { (2) == Row([2.0, 2.0]) }
          verify "a repeated value" { (1) == Row([1.0, 1.0]) }
        }

        pure Repeated(n: Integer): List<Rational> {
          let two = Two { A: [1.5], B: List.Repeat(1, n) }
          return two.B

          verify "a repeated literal" { (2) == [1.0, 1.0] }
        }

        shape Two<T> { A: T, B: T }

        type Tabby: Cat

        pure Chosen(cat: Cat, tabby: Tabby): List<Tabby> {
          return cat.Name == "a" ? [cat] : [tabby]

          verify "the shape" { (Cat { Name: "a" }, Tabby(Cat { Name: "b" })) == [Tabby(Cat { Name: "a" })] }
          verify "its alias" { (Cat { Name: "c" }, Tabby(Cat { Name: "b" })) == [Tabby(Cat { Name: "b" })] }
        }
        """)]
    // A union that lists a trait holds each shape and entity that declares it.
    [InlineData(7, """
        trait Named { Name: String }

        shape Cat : Named { Name: String, Lives: Integer }

        entity Dog(Id) : Named { Id: Integer, Name: String }

        shape Box<T> : Named { Name: String, V: T }

        shape Rock { Mass: Integer }

        union Pet(Rock, Named, Integer)

        const Tom: Pet = Cat { Name: "tom", Lives: 9 }

        pure NameOf(pet: Pet): String {
          return match pet {
            Rock rock => "rock"
            Named named => named.Name
            Integer number => "a number"
          }

          verify "a shape" { (Cat { Name: "a", Lives: 1 }) == "a" }
          verify "an entity" { (Dog { Id: 1, Name: "b" }) == "b" }
          verify "a generic shape" { (Box<Integer> { Name: "c", V: 1 }) == "c" }
          verify "a shape that declares no trait" { (Rock { Mass: 1 }) == "rock" }
          verify "a failing row" { (4) == "4" }
        }

        pure Held(cat: Cat): Boolean {
          let pet: Pet = cat
          return pet == Tom

          verify "the constant" { (Cat { Name: "tom", Lives: 9 }) == true }
          verify "another cat" { (Cat { Name: "tom", Lives: 8 }) == false }
        }
        """)]
    // Values of a narrower instance, a copy and an argument, at the types that their slots give.
    [InlineData(18, """
        shape Box<T> { V: T }

        shape Pair<T> { A: T, B: T }

        union Slot<T> {
          Full(V: T)
          Both(A: T, B: T)
          Empty
        }

        pure Bound(s: Slot<Integer>): Slot<Decimal> {
          return match s {
            Both both => both with { A: 7 }
            Full full => full
            Empty => Slot.Empty
          }

          verify "an updated case" { (Slot.Both { A: 1, B: 2 }) == Slot.Both { A: 7.0, B: 2.0 } }
          verify "a case" { (Full(3)) == Full(3.0) }
        }

        pure Copied(box: Box<Integer>, n: Integer): Box<Decimal> {
          return box with { V: n }

          verify "copied" { (Box { V: 1 }, 5) == Box { V: 5.0 } }
          verify "a failing copy" { (Box { V: 1 }, 5) == Box { V: 1.0 } }
        }

        error E { High }

        type Small: Box<Decimal>
          check value.V < 10 rejects E.High
          verify "small" { (Box { V: 1 }) == Small(Box { V: 1.0 }) }

        pure Entered(n: Integer): Small rejects E.High {
          return Box { V: 1 } with { V: n }

          verify "a copy enters its alias" { (5) == Small(Box { V: 5.0 }) }
          verify "a copy fails the check" { (50) rejects E.High }
        }

        pure Reduced(ns: List<Integer>): Box<Decimal> {
          return ns.fold(Box { V: 1 }, (acc, n) => acc) with { V: 0.5 }

          verify "a copy of a fold" { ([1]) == Box { V: 0.5 } }
        }

        pure Case(s: Slot<Integer>, all: List<Slot<Decimal>>): List<Slot<Decimal>> {
          return match s {
            Full full => all.add(full).add(full with { V: 7 })
            _ => all
          }

          verify "a case as an argument" { (Slot.Full(2), []) == [Slot.Full(2.0), Slot.Full(7.0)] }
        }

        pure HeldCase(s: Slot<Integer>, all: List<Option<List<Slot<Decimal>>>>): Boolean {
          match s {
            Full full => {
              let held = Some([full])
              return all.contains(held)
            }
            _ => { return false }
          }

          verify "a stored case" { (Slot.Full(2), [Some([Slot.Full(2.0)])]) == true }
          verify "another stored case" { (Slot.Full(2), [Some([Slot.Full(3.0)])]) == false }
        }

        pure Later(first: Boolean, n: Integer, b: Pair<Decimal>): Decimal {
          let pair = first ? Pair { A: 1, B: 2 } with { A: n } : b
          return FirstOf(pair)

          verify "a type from a later use" { (true, 4, Pair { A: 0.5, B: 0.5 }) == 4.0 }
        }

        pure FirstOf(pair: Pair<Decimal>): Decimal {
          return pair.A

          verify "first" { (Pair { A: 0.5, B: 1.5 }) == 0.5 }
        }

        pure Arms(n: Integer, d: Decimal): List<Rational> {
          let items = match n > 1 {
            true => [n]
            false => [d, 1.5]
          }
          return items

          verify "a narrower arm" { (2, 0.5) == [2] }
        }

        pure Folded(ns: List<Integer>): List<Rational> {
          let pair = Pair { A: [1.5], B: ns.fold([0], (acc, n) => [n]) }
          return pair.B

          verify "a step beside a wider field" { ([1, 2]) == [2] }
        }

        pure Added(rows: List<List<Decimal>>, n: Integer): List<List<Decimal>> {
          return rows.add([n])

          verify "added" { ([[0.5]], 2) == [[0.5], [2.0]] }
        }

        pure Has(rows: List<List<Decimal>>, n: Integer): Boolean {
          return rows.contains([n])

          verify "an equal list" { ([[2.0]], 2) == true }
          verify "another list" { ([[2.5]], 2) == false }
        }
        """)]
    public void AModuleAnAuthorCanWrite_RunsAlikeInTheEditorAndTheCli(int rows, string source)
    {
        var (modules, paths) = Analyze([("Written.trulic", "module Test.Written\n" + source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.Empty(comparison.Refusals);
        Assert.Empty(comparison.Mismatches);
        Assert.Equal(rows, comparison.Compared);
    }

    /// <summary>The repository's own project: its examples, patterns and every dogfooded module.</summary>
    [Fact]
    public void RepositoryProject_EvaluatorEvidenceMatchesEmittedCSharp()
    {
        // The repository is a workspace (ADR-0050): each member with its own settings.
        var workspace = TrulicRoot.Open(Path.Combine(RecordedProjectMetadata.RepositoryRoot, "trulic.json"));
        Assert.True(workspace.IsWorkspace && workspace.Members.Count > 0);
        var compared = workspace.Members.Sum(member => AssertParity(member.ConfigPath, requireRows: false));
        Assert.True(compared > 0, "the evaluator ran no row of the corpus");
    }

    /// <summary>The adopter fixture's domain project.</summary>
    [Fact]
    public void AdopterProject_EvaluatorEvidenceMatchesEmittedCSharp() =>
        AssertParity(Path.Combine(RecordedProjectMetadata.RepositoryRoot, "src", "Trulic.Testing.Tests", "Adopter", "Domain", "trulic.json"));

    private int AssertParity(string configPath, bool requireRows = true)
    {
        var project = ParityProject.Open(configPath);
        var comparison = CoreEvaluatorParity.Compare(project.Modules, project.Paths, project.Root.Config);
        output.WriteLine(comparison.Report);
        if (Environment.GetEnvironmentVariable("TRULIC_PARITY_REPORT") is { Length: > 0 } reportPath)
            File.AppendAllText(reportPath, configPath + Environment.NewLine + comparison.Report);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(!requireRows || comparison.Compared > 0, "the evaluator ran no row of the corpus");
        return comparison.Compared;
    }

    internal static (List<ParsedModule> Modules, List<string> Paths) Analyze(IReadOnlyList<(string Path, string Source)> files)
    {
        var modules = new List<ParsedModule>();
        var paths = new List<string>();
        foreach (var (path, source) in files)
        {
            var (module, parseDiagnostics) = TrulicParser.TryParse(source);
            Assert.NotNull(module);
            Assert.DoesNotContain(parseDiagnostics, d => d.Severity == DiagnosticSeverity.Error);
            modules.Add(module!);
            paths.Add(path);
        }
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return (analysis.Modules.ToList(), paths);
    }
}
