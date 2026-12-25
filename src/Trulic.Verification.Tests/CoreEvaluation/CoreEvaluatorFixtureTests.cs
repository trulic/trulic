using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>The evaluator against the emitted C# over a module written to reach each kind of evidence: rounding,
/// mod and rem, overflow, Rational and Decimal, unions, records and landings, with rows that fail and throw.</summary>
public sealed class CoreEvaluatorFixtureTests(ITestOutputHelper output)
{
    /// <summary>The evaluator compiles a function that a search calls many times. The compiled function gives the
    /// answers and the defects of the first calls.</summary>
    [Theory]
    [InlineData("Integer", "-(n + 1)", "-1")]
    [InlineData("Integer", "-(-n)", "0")]
    [InlineData("Boolean", "-(n * 2) > n - 1", "true")]
    [InlineData("Decimal", "0.50", "0.50")]
    public void ALaterCall_GivesTheAnswerOfTheFirst(string result, string expression, string zero)
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("repeated.trulic", $$"""
            module Test.Repeated
            pure Answer(n: Integer): {{result}}
            {
              return {{expression}}
              verify "zero" { (0) == {{zero}} }
            }
            """)]);
        long[] inputs = [0, 5, -7, long.MaxValue, long.MinValue];
        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        string Answer(long input)
        {
            try
            {
                return FormattableString.Invariant($"{evaluator.Call("Test.Repeated", "Answer", [input])}");
            }
            catch (OverflowException defect)
            {
                return defect.Message;
            }
        }

        var first = inputs.Select(Answer).ToList();
        for (var call = 0; call < 500; call++) Answer(call);

        Assert.Equal(first, inputs.Select(Answer));
    }

    [Fact]
    public void MappedTraitReadsUseTheSelectedTraitAndItsFullPath()
    {
        const string source = """
            module Test.Mapped
            trait Rated { Rating: Integer }
            trait Ranked { Rating: Integer }
            shape Detail { Score: Integer }
            shape Product : Rated, Ranked {
              Rating: Integer
              Data: Detail
              Rank: Integer
              implement Rated { Rating = Data.Score }
              implement Ranked { Rating = Rank }
            }
            pure Read(p: Product): Integer
            {
              let score: Rated = p; let rank: Ranked = p; return p.Rating * 100 + score.Rating * 10 + rank.Rating

              verify "mapped" { (Product { Rating: 1, Data: Detail { Score: 2 }, Rank: 3 }) == 123 }
              verify "wrong" { (Product { Rating: 1, Data: Detail { Score: 2 }, Rank: 3 }) == 111 }
            }
            """;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("mapped.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran && comparison.Compared == 2 && comparison.Mismatches.Count == 0, comparison.Report);
        var rows = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default);
        Assert.Equal([VerificationState.Verified, VerificationState.Failed], rows.Select(row => row.Result!.State));
    }

    internal const string Fixture = """
        module Probe.Evidence

        error SizeError {
          TooSmall
        }

        error MathError {
          Zero
        }

        type Size: Integer
          check "at-least-one" value >= 1 rejects SizeError.TooSmall

        union Shape {
          Circle(Radius: Rational)
          Square(Side: Rational)
          Dot
        }

        shape Box {
          Width: Integer
          Height: Integer
        }

        pure Banker(value: Rational): Rational
        {
          return value rounded HalfEven to 0

          verify "rounding" {
            (2.5) == 2
            (3.5) == 4
            (2.5) == 3
          }
        }

        pure Floors(value: Rational): Rational
        {
          return value rounded Floor to 0

          verify "floor and down" {
            (-2.5) == -3
          }
        }

        pure Truncates(value: Rational): Rational
        {
          return value rounded Truncate to 0

          verify "truncate and half down" {
            (-2.5) == -2
          }
        }

        pure HalfDowns(value: Rational): Rational
        {
          return (value rounded HalfDown to 0) + (value rounded Away to 1) - (value rounded Away to 1)

          verify "half down and away" {
            (2.5) == 2
            (-2.25) == -2.3
          }
        }

        pure Mod(value: Integer, divisor: Integer): Integer
          rejects MathError
          check divisor != 0 rejects MathError.Zero
        {
          return value.mod(divisor)

          verify "mod" {
            (7, 0) rejects MathError.Zero
            (-7, 3) == 2
            (7, -3) == -2
          }
        }

        pure Rem(value: Integer, divisor: Integer): Integer
          rejects MathError
          check divisor != 0 rejects MathError.Zero
        {
          return value.rem(divisor)

          verify "rem" {
            (7, 0) rejects MathError.Zero
            (-7, 3) == -1
            (-7, 3) == 1
          }
        }

        pure Grow(value: Integer): Integer
        {
          return value + 1

          verify "overflow" {
            (1) == 2
            (9223372036854775807) == 0
          }
        }

        pure Share(part: Integer, whole: Integer): Rational
          rejects MathError
          check whole != 0 rejects MathError.Zero
        {
          return part / whole

          verify "rational" {
            (1, 0) rejects MathError.Zero
            (1, 3) == 1 / 3
            (1, 4) == 0.25
          }
        }

        pure Scale(value: Decimal, factor: Decimal): Rational
        {
          return value * factor

          verify "decimal" {
            (1.25, 2.0) == 2.50
            (0.1, 0.2) == 0.03
          }
        }

        pure Area(figure: Shape): Rational
        {
          return match figure {
            Circle(r) => 3 * r * r
            Square(s) => s * s
            Dot => 0
          }

          verify "unions" {
            (Shape.Square(3)) == 9
            (Shape.Dot) == 0
            (Shape.Circle(1)) == 4
          }
        }

        pure Surface(box: Box): Integer
        {
          return box.Width * box.Height

          verify "records" {
            ({ Width: 2, Height: 3 }) == 6
            ({ Width: 2, Height: 3 }) == 5
          }
        }

        pure Shrink(value: Integer): Size
        {
          return value - 1

          verify "landings" {
            (5) == 4
            (1) == 1
          }
        }
        """;

    [Fact]
    public void AModuleOfEveryKindOfEvidence_GivesTheEmittedEvidence_IncludingRowsThatFailAndThrow()
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-evidence.trulic", Fixture)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        output.WriteLine(comparison.Report);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(comparison.Refusals.Count == 0, comparison.Report);

        // The rows reach what the comparison has to see: failures with their values and a trace, an overflow, and a
        // value an alias's check throws on.
        var results = Evaluated(out _);
        Assert.Contains(results, result => result.State == VerificationState.Failed && result.Actual is not null && result.Trace is { Branches.Count: > 0 });
        Assert.Contains(results, result => result.Message?.Contains("overflow", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Contains(results, result => result.ThrownValidation is { OwnerName: var owner } && owner == "Size");
    }

    /// <summary>A function that rejects through two owners: its rejection is a case of a rejection union, which the
    /// emitted C# renders as a variant record.</summary>
    internal const string RejectionUnionFixture = """
        module Probe.Union

        error E1 {
          A
        }

        error E2 {
          B
        }

        pure F(x: Integer): Integer
          rejects E1 | E2
          check x >= 0 rejects E1.A
          check x != 0 rejects E2.B
        {
          return x

          verify "both owners" {
            (1) == 1
            (-1) rejects E1.A
            (0) rejects E2.B
            (0) == 0
          }
        }
        """;

    /// <summary>A value enters an alias over another checked alias: the emitted landing runs the checks of every layer
    /// from the base, even when the value already holds the inner alias.</summary>
    internal const string ChainedAliasFixture = """
        module Probe.Chain

        error NumErr {
          NotPos
          TooBig
        }

        type Pos: Integer
          check value > 0 rejects NumErr.NotPos
          verify "positive" {
            (1) == 1
            (0) rejects NumErr.NotPos
          }

        type SmallPos: Pos
          check value < 10 rejects NumErr.TooBig
          verify "small" {
            (5) == 5
            (20) rejects NumErr.TooBig
          }

        pure Through(x: Integer): SmallPos
          rejects NumErr
        {
          let p: Pos = x
          let s: SmallPos = p
          return s

          verify "through the inner alias" {
            (5) == 5
            (0) rejects NumErr.NotPos
            (20) rejects NumErr.TooBig
          }
        }

        pure Direct(x: Integer): SmallPos
          rejects NumErr
        {
          return x

          verify "from the base" {
            (5) == 5
            (0) rejects NumErr.NotPos
            (20) rejects NumErr.TooBig
          }
        }

        pure Handle(x: Integer): Integer
        {
          return match SmallPos(x) { NumErr.TooBig => 0, s => 1 }

          verify "handled from the base" {
            (5) == 1
            (20) == 0
            (0) == 0
          }
        }
        """;

    /// <summary>A check that fails on a case of a union writes the case into its message as C# interpolation does.</summary>
    // A check whose condition is a conditional or a match is a site of its own beside the decision it holds.
    internal const string ConditionalGuardFixture = """
        module Probe.ConditionalGuard

        error E {
          Bad
        }

        pure G(a: Boolean, n: Integer): Integer
          rejects E
          check (a ? n > 0 : n > 1) rejects E.Bad
        {
          return 1

          verify "rows" {
            (true, 1) == 1
            (false, 5) == 1
            (true, 0) rejects E.Bad
          }
        }

        pure M(n: Integer): Integer
          rejects E
          check match n {
            0 => false
            _ => true
          } rejects E.Bad
        {
          return 1

          verify "rows" {
            (1) == 1
            (0) rejects E.Bad
          }
        }
        """;

    internal const string InterpolatedCaseFixture = """
        module Probe.Interpolated

        union Status {
          Open
          Closed
        }

        error StatusError {
          ClosedNotAllowed
        }

        type Active: Status
          check value != Status.Closed rejects StatusError.ClosedNotAllowed
          verify "open only" {
            (Status.Open) == Status.Open
            (Status.Closed) == Status.Open
          }
        """;

    /// <summary>Records and cases that hold other values, which a failing row and a call's result write out as the
    /// emitted C# record renders itself.</summary>
    internal const string RenderingFixture = """
        module Probe.Rendering

        union Status {
          Open
          Closed
        }

        union Note {
          Plain(Text: String)
          Marked(Mark: Status, Text: String)
        }

        shape Inner {
          Count: Integer
        }

        shape Holder {
          Mark: Status
          Text: String
          Amount: Decimal
          Delta: Integer
          Flag: Boolean
          Nested: Inner
          Remark: Note
        }

        pure Hold(mark: Status, delta: Integer): Holder
        {
          return { Mark: mark, Text: "a", Amount: 1.5, Delta: delta, Flag: true, Nested: { Count: 2 }, Remark: Note.Marked { Mark: mark, Text: "y" } }

          verify "holds" {
            (Status.Closed, -3) == { Mark: Status.Open, Text: "a", Amount: 1.5, Delta: -3, Flag: true, Nested: { Count: 1 }, Remark: Note.Plain("x") }
          }
        }

        pure Remark(mark: Status): Note
        {
          return Note.Marked { Mark: mark, Text: "y" }

          verify "remarks" {
            (Status.Closed) == Note.Plain("z")
          }
        }
        """;

    /// <summary>The <c>.Text</c> projection of each value kind the evaluator renders: an enum member with and
    /// without an alias, through a member read and through a match arm, and the scalars, a rational among them.</summary>
    internal const string TextFixture = """
        module Probe.Text

        enum Channel {
          Web
          Store = 5
          Phone as "call_center"
        }

        pure ChannelText(channel: Channel): String
        {
          return channel.Text

          verify "each member" {
            (Channel.Web) == "Web"
            (Channel.Store) == "Store"
            (Channel.Phone) == "call_center"
          }
        }

        pure ArmText(channel: Channel): String
        {
          return match channel {
            Web => "online"
            Store => "in store"
            Phone => channel.Text
          }

          verify "the arm" {
            (Channel.Web) == "online"
            (Channel.Phone) == "call_center"
          }
        }

        pure IntegerText(n: Integer): String
        {
          return n.Text

          verify "integers" {
            (0) == "0"
            (-42) == "-42"
            (9223372036854775807) == "9223372036854775807"
          }
        }

        pure DecimalText(amount: Decimal): String
        {
          return amount.Text

          verify "decimals" {
            (1.50) == "1.5"
            (-2.5) == "-2.5"
            (0) == "0"
          }
        }

        pure LiteralText(flag: Boolean): String
        {
          let amount: Decimal = flag ? 1.50 : -0.0
          return amount.Text

          verify "a written decimal is normalized" {
            (true) == "1.5"
            (false) == "0"
          }
        }

        pure ProductText(a: Decimal, b: Decimal): String
        {
          return (a * b).Text

          verify "a product of decimals is a rational" {
            (1.5, 1.0) == "3/2"
            (0.1, 3) == "3/10"
          }
        }

        pure FlagText(flag: Boolean): String
        {
          return flag.Text

          verify "booleans" {
            (true) == "true"
            (false) == "false"
          }
        }

        pure BytesText(bytes: Bytes): String
        {
          return bytes.Text

          verify "bytes" {
            (Bytes.FromString("ab")) == "6162"
            (Bytes.Empty) == ""
          }
        }

        pure UuidText(flag: Boolean): String
        {
          return Uuid.Empty.Text

          verify "a uuid" {
            (true) == "00000000-0000-0000-0000-000000000000"
          }
        }

        type Name: String
          check value.Length >= 1 rejects EmptyName("not empty")

        type Amount: Decimal

        pure NameText(name: Name): String
        {
          return name.Text

          verify "an alias over text" {
            ("ab") == "ab"
          }
        }

        pure AmountText(amount: Amount): String
        {
          return amount.Text

          verify "an alias over a number" {
            (-2.5) == "-2.5"
          }
        }

        pure StringText(text: String): String
        {
          return text.Text + "!"

          verify "strings" {
            ("a \"b\"") == "a \"b\"!"
            ("") == "!"
          }
        }
        """;

    /// <summary>A stored container that lands in a checked alias over a wider container: its contents convert to the
    /// alias's element type before the alias checks them, and a failed check rejects to the caller. The alias over a
    /// container of the same element type is the twin that took a conversion already.</summary>
    internal const string WiderAliasFixture = """
        module Probe.WiderAlias

        shape Holder {
          Items: List<Integer>
          Maybe: Option<Integer>
          example One { Items: [1], Maybe: Some(1) }
          example Two { Items: [2], Maybe: Some(2) }
          example Empty { Items: [1], Maybe: None }
          example Long { Items: [1, 1], Maybe: Some(1) }
        }

        type Decimals: List<Decimal>
          check value.contains(1.0) rejects MissingOne("must contain one")

        type MaybeDecimals: Option<Decimal>
          check value == Some(1.0) rejects Missing("must hold one")

        pure ListIntoAlias(holder: Holder): Decimals
          rejects Decimals.MissingOne
        {
          return holder.Items

          verify "lands" {
            (Holder.One) == [1.0]
            (Holder.Two) rejects Decimals.MissingOne
          }
        }

        type Integers: List<Integer>
          check value.contains(1) rejects NoOne("must contain one")

        pure SameIntoAlias(holder: Holder): Integers
          rejects Integers.NoOne
        {
          return holder.Items

          verify "lands" {
            (Holder.One) == [1]
            (Holder.Two) rejects Integers.NoOne
          }
        }

        pure Count(items: Decimals): Integer
        {
          return items.Length

          verify "counts" { ([1.0]) == 1 }
        }

        pure ArgumentIntoAlias(holder: Holder): Integer
          rejects Decimals.MissingOne
        {
          return Count(holder.Items)

          verify "counts" {
            (Holder.One) == 1
            (Holder.Two) rejects Decimals.MissingOne
          }
        }

        pure FromList(n: Integer): Decimals
          rejects Decimals.MissingOne
        {
          return [n]

          verify "a written list" {
            (1) == [1.0]
            (2) rejects Decimals.MissingOne
          }
        }

        pure FromRepeat(n: Integer): Decimals
          rejects Decimals.MissingOne
        {
          return List.Repeat(n, 2)

          verify "a repeated list" {
            (1) == [1.0, 1.0]
            (2) rejects Decimals.MissingOne
          }
        }

        pure FromSome(n: Integer): MaybeDecimals
          rejects MaybeDecimals.Missing
        {
          return Some(n)

          verify "a written option" {
            (1) == Some(1.0)
            (2) rejects MaybeDecimals.Missing
          }
        }

        type Ints: List<Integer>

        shape Aliased {
          Items: Ints
          example One { Items: [1] }
          example Two { Items: [2] }
        }

        pure FromAlias(aliased: Aliased): Decimals
          rejects Decimals.MissingOne
        {
          return aliased.Items

          verify "an aliased list" {
            (Aliased.One) == [1.0]
            (Aliased.Two) rejects Decimals.MissingOne
          }
        }

        type ShortDecimals: Decimals
          check value.Length <= 1 rejects TooLong("at most one")

        pure IntoTwoLayers(holder: Holder): ShortDecimals
          rejects Decimals.MissingOne
        {
          return holder.Items

          verify "two layers" {
            (Holder.One) == [1.0]
            (Holder.Two) rejects Decimals.MissingOne
          }
        }

        pure IntoTheOuterLayer(holder: Holder): ShortDecimals
          rejects ShortDecimals.TooLong
        {
          return holder.Items

          verify "the outer layer checks" {
            (Holder.One) == [1.0]
            (Holder.Long) rejects ShortDecimals.TooLong
          }
        }

        pure ExpectedWidened(holder: Holder): Decimals
          rejects Decimals.MissingOne
        {
          return holder.Items

          verify "a widened expectation" {
            (Holder.One) == Holder.One.Items
            (Holder.Two) rejects Decimals.MissingOne
          }
        }

        pure OptionIntoAlias(holder: Holder): MaybeDecimals
          rejects MaybeDecimals.Missing
        {
          return holder.Maybe

          verify "lands" {
            (Holder.One) == Some(1.0)
            (Holder.Two) rejects MaybeDecimals.Missing
            (Holder.Empty) rejects MaybeDecimals.Missing
          }
        }
        """;

    private const string ContainerUnionFixture = """
        module Probe.ContainerUnion

        union Held(List<Integer>, List<String>, Map<String, Integer>, Integer)

        pure Kind(h: Held): String
        {
          return match h {
            List<Integer> => "numbers"
            List<String> => "texts"
            Map<String, Integer> => "map"
            Integer => "one"
          }

          verify "each case" {
            ([1, 2]) == "numbers"
            (["a"]) == "texts"
            (Map { "a": 1 }) == "map"
            (7) == "one"
          }
        }

        pure Numbers(ns: List<Integer>): Held
        {
          return ns

          verify "holds the list" {
            ([1]) == [1]
            ([1]) == [2]
          }
        }
        """;

    private const string IndexedPathFixture = """
        module Probe.IndexedPath

        shape Line { Quantity: Integer }
        shape Box { Lines: List<Line>, Count: Integer }
        shape Order { Box: Box, Total: Integer }

        pure Change(o: Order, i: Integer): Order
        {
          return o with { Box.Lines[i].Quantity: 9, Box.Count: 2, Total: 5 }

          verify "changes one line" {
            (Order { Box: Box { Lines: [Line { Quantity: 1 }, Line { Quantity: 2 }], Count: 0 }, Total: 0 }, 1)
              == Order { Box: Box { Lines: [Line { Quantity: 1 }, Line { Quantity: 9 }], Count: 2 }, Total: 5 }
            (Order { Box: Box { Lines: [], Count: 0 }, Total: 0 }, -1) is { Total: 5 }
          }
        }
        """;

    /// <summary>Evidence the repository's rows did not reach: a rejection-union value, a landing through a chain of
    /// checked aliases, and a union case written into a message.</summary>
    [Theory]
    [InlineData("RejectionUnion")]
    [InlineData("ChainedAlias")]
    [InlineData("InterpolatedCase")]
    [InlineData("Rendering")]
    [InlineData("Text")]
    [InlineData("WiderAlias")]
    [InlineData("ConditionalGuard")]
    [InlineData("ContainerUnion")]
    [InlineData("IndexedPath")]
    public void AFixtureTheCorpusDoesNotReach_GivesTheEmittedEvidence(string fixture)
    {
        var source = fixture switch
        {
            "RejectionUnion" => RejectionUnionFixture,
            "ChainedAlias" => ChainedAliasFixture,
            "Rendering" => RenderingFixture,
            "Text" => TextFixture,
            "WiderAlias" => WiderAliasFixture,
            "ConditionalGuard" => ConditionalGuardFixture,
            "ContainerUnion" => ContainerUnionFixture,
            "IndexedPath" => IndexedPathFixture,
            _ => InterpolatedCaseFixture,
        };
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([($"probe-{fixture}.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        output.WriteLine(comparison.Report);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(comparison.Refusals.Count == 0, comparison.Report);
    }

    /// <summary>A message shows a number as the language writes it, also where the host's culture writes another minus
    /// sign.</summary>
    [Fact]
    public void AMessage_ShowsANegativeNumberTheSameInEveryCulture()
    {
        const string source = """
            module Probe.Negative

            type Level: Integer
              check value >= 0 rejects "low"
            shape Line { Levels: List<Integer> }

            pure Lowered(n: Integer): Level
            {
              return n - 5

              verify "lands" { (1) == 1 }
            }

            pure Changed(line: Line, i: Integer): Line
            {
              return line with { Levels[i]: 5 }

              verify "changes" { (Line { Levels: [1] }, -1) is { Levels: [5] } }
            }
            """;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-negative.trulic", source)]);
        const string refused = "module Probe.Refused\ntype Low: Integer\n  check value >= -9223372036854775809 rejects \"low\"\n";
        List<string> Messages(string culture)
        {
            var before = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(culture);
            try
            {
                var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
                Assert.True(comparison.Ran && comparison.Mismatches.Count == 0, comparison.Report);
                return
                [
                    .. CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default).Select(row => row.Result!.Message!),
                    .. SemanticAnalyzer.Analyze([TrulicParser.Parse(refused)]).Diagnostics.Select(diagnostic => diagnostic.Message),
                ];
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = before;
            }
        }

        var english = Messages("en-US");
        Assert.Equal(3, english.Count(message => message.Contains('-', StringComparison.Ordinal)));
        Assert.Equal(english, Messages("sv-SE"));
    }

    /// <summary>Each row of a fixture passes on the evaluator, so the values the fixture pins are the values the
    /// evaluator gives, and the parity above holds for passing rows, not only for rows that fail the same way.</summary>
    [Theory]
    [InlineData("Text", 24)]
    [InlineData("WiderAlias", 24)]
    public void EachRowOfTheFixture_Passes(string fixture, int count)
    {
        var source = fixture == "Text" ? TextFixture : WiderAliasFixture;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([($"probe-{fixture}.trulic", source)]);
        var rows = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default);
        Assert.Equal(count, rows.Count);
        Assert.All(rows, row => Assert.True(
            row.Result?.State == VerificationState.Verified,
            $"{row.Result?.EntryName}: {row.Refusal ?? row.Result?.Message ?? row.Result?.Actual}"));
    }

    /// <summary>The evaluator refuses the <c>.Text</c> of a value it holds in its own form, a record, an alias over an
    /// enum and an option, because its text could differ from the text the emitted C# gives.</summary>
    [Theory]
    [InlineData("""
        shape Point {
          X: Integer
        }

        pure Shown(x: Integer): String
        {
          let point: Point = { X: x }
          return point.Text

          verify "a point" {
            (1) == "Point { X = 1 }"
          }
        }
        """, "a `Point`")]
    [InlineData("""
        enum Channel {
          Web
          Phone as "call_center"
        }

        type Preferred: Channel

        pure Shown(channel: Preferred): String
        {
          return channel.Text

          verify "an alias over an enum" {
            (Channel.Phone) == "call_center"
          }
        }
        """, "a `Preferred`")]
    [InlineData("""
        pure Shown(x: Integer): String
        {
          return Some(x).Text

          verify "an option" {
            (1) == "Some(1)"
          }
        }
        """, "an Option")]
    public void TheTextProjectionOfAValueInTheEvaluatorsOwnForm_IsRefused_NotJudged(string declarations, string kind)
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-refused-text.trulic", "module Probe.RefusedText\n\n" + declarations)]);
        var rows = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default);
        var row = Assert.Single(rows);
        Assert.Contains($"the Text projection of {kind}", row.Refusal ?? "judged: " + row.Result?.State, StringComparison.Ordinal);
    }

    /// <summary>Each field the comparison reads makes a difference when only that field changes.</summary>
    [Fact]
    public void EachFieldTheComparisonReads_ShowsADifference_WhenOnlyThatFieldChanges()
    {
        var results = Evaluated(out var tables);
        var changes = new (string Field, Func<VerificationResult, VerificationResult?> Change)[]
        {
            ("State", r => r with { State = r.State == VerificationState.Verified ? VerificationState.Failed : VerificationState.Verified }),
            ("Message", r => r.Message is null ? null : r with { Message = r.Message + "!" }),
            ("Actual", r => r.Actual is null ? null : r with { Actual = r.Actual + "!" }),
            ("Expected", r => r.Expected is null ? null : r with { Expected = r.Expected + "!" }),
            ("TargetFunction", r => r with { TargetFunction = r.TargetFunction + "!" }),
            ("Reason", r => r with { Reason = r.Reason is null ? VerificationFailureReason.InvariantViolated : null }),
            ("Subject", r => r.Subject is null ? null : r with { Subject = r.Subject with { To = r.Subject.To + 1 } }),
            ("ThrownValidation", r => r.ThrownValidation is null ? null : r with { ThrownValidation = r.ThrownValidation with { RejectionKind = "Other" } }),
            ("TraceHashes.Count", r => r with { TraceHashes = [.. r.TraceHashes ?? [], 1UL] }),
            ("BranchPath", r => r.BranchPath is not { Count: > 0 } path ? null : r with { BranchPath = [.. path.Take(path.Count - 1)] }),
            ("Trace.Branches", r => r.Trace is not { Branches.Count: > 0 } trace ? null : r with { Trace = trace with { Branches = [.. trace.Branches.Skip(1)] } }),
            ("Trace.Bindings", r => r.Trace is not { Bindings.Count: > 0 } trace ? null : r with { Trace = trace with { Bindings = [.. trace.Bindings.Skip(1)] } }),
            ("Calls", r => r.Calls is not { Count: > 0 } calls ? null : r with { Calls = [.. calls.Take(calls.Count - 1)] }),
        };
        foreach (var (field, change) in changes)
        {
            var pair = results.Select(result => (Result: result, Changed: change(result))).FirstOrDefault(each => each.Changed is not null);
            Assert.True(pair.Changed is not null, $"no row of the fixture carries {field}");
            Assert.Empty(CoreEvaluatorParity.Differences(pair.Result, tables, pair.Result, tables));
            var differences = CoreEvaluatorParity.Differences(pair.Result, tables, pair.Changed!, tables);
            Assert.True(
                differences.Any(line => line.StartsWith(field + ":", StringComparison.Ordinal)),
                $"{field} changed but the comparison reports: {string.Join("; ", differences)}");
        }
    }

    [Theory]
    [InlineData("Before")]
    [InlineData("Accept")]
    public void RepeatedStringOrderPreservesScalarOrder(string rule)
    {
        const string source = """
            module Probe.Order
            type Early: String
              check value < "😀" rejects Late

            pure Before(s: String): Boolean {
              return s < "😀"
              verify "earlier" { ("a") == true }
            }

            pure Accept(s: String): Early {
              return s
              verify "early" { ("a") == "a" }
            }
            """;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("Order.trulic", source)]);
        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        for (var i = 0; i < 300; i++)
        {
            var result = evaluator.Call("Probe.Order", rule, ["Ｚ"]);
            if (rule == "Before")
                Assert.Equal(true, result);
            else
                Assert.Equal("Ｚ", Assert.IsAssignableFrom<EvaluatedAlias>(result).Value);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RepeatedCallsChargeOnlyTheExpressionsThatRun(bool first)
    {
        const string source = """
            module Probe.Budget
            type Allowed: Integer
              check value == 0 || value > -1 rejects Invalid

            pure Keep(x: Boolean): Boolean {
              return x || !x
              verify "keep" { (true) == true }
            }

            pure Above(n: Integer): Boolean {
              return n > -1
              verify "above" { (0) == true }
            }

            pure Check(n: Integer): Allowed {
              return n == 0 ? 0 : 2
              verify "check" { (0) == 0 }
            }
            """;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("Budget.trulic", source)]);
        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        (long Keep, long Above, long Check) Run()
        {
            Assert.Equal(true, evaluator.Call("Probe.Budget", "Keep", [first]));
            var keep = evaluator.Budget.Steps;
            Assert.Equal(first, evaluator.Call("Probe.Budget", "Above", [first ? 0L : -1L]));
            var above = evaluator.Budget.Steps;
            evaluator.Call("Probe.Budget", "Check", [first ? 0L : 2L]);
            return (keep, above, evaluator.Budget.Steps);
        }
        var initial = Run();
        for (var i = 0; i < 300; i++)
            Assert.Equal(initial, Run());
    }

    [Fact]
    public void ARunPastItsStepBudget_IsRefused_NotJudged()
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-evidence.trulic", Fixture)]);
        var evaluator = CoreEvaluator.Build(modules, paths, config: null, new CoreEvaluationBudget(maxSteps: 3));
        var rows = CoreEvaluatorParity.Run(evaluator, filter: null, default);
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Contains("budget of 3 steps", row.Refusal ?? "judged: " + row.Result?.State, StringComparison.Ordinal));
    }

    [Fact]
    public void ARunPastItsCallDepthBudget_IsRefused_NotJudged()
    {
        const string calls = """
            module Probe.Depth

            pure Inner(value: Integer): Integer
            {
              return value + 1

              verify "inner" {
                (2) == 3
              }
            }

            pure Outer(value: Integer): Integer
            {
              return Inner(value)

              verify "depth" {
                (1) == 2
              }
            }
            """;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-depth.trulic", calls)]);

        static bool OfOuter(CoreRowEntry row) => row.Entry.TargetFunction == "Probe.Depth.Outer";
        var shallow = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null, new CoreEvaluationBudget(maxCallDepth: 1)), OfOuter, default);
        var deep = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null, new CoreEvaluationBudget(maxCallDepth: 2)), OfOuter, default);

        var refused = Assert.Single(shallow);
        Assert.Contains("call-depth budget of 1", refused.Refusal ?? "judged: " + refused.Result?.State, StringComparison.Ordinal);
        var judged = Assert.Single(deep);
        Assert.Null(judged.Refusal);
        Assert.Equal(VerificationState.Verified, judged.Result!.State);
    }

    [Fact]
    public void ACallWhoseRunIsCancelled_EndsCancelled_NotRefused()
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-evidence.trulic", Fixture)]);
        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        using var cancellation = new System.Threading.CancellationTokenSource();

        Assert.Equal(2L, evaluator.Call("Probe.Evidence", "Grow", [1L], cancellation.Token));
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => evaluator.Call("Probe.Evidence", "Grow", [1L], cancellation.Token));
    }

    [Fact]
    public void ACoreFormTheLowererCouldNotResolve_IsRefused_NotJudged()
    {
        // Not a checked program: the name resolves to nothing, so the lowerer leaves a CoreUnresolved in the body.
        const string unresolved = """
            module Probe.Unresolved

            pure Broken(value: Integer): Integer
            {
              return missing + value

              verify "broken" {
                (1) == 2
              }
            }
            """;
        var (module, _) = Trulic.Compiler.Syntax.TrulicParser.TryParse(unresolved);
        var evaluator = CoreEvaluator.Build([module!], ["probe-unresolved.trulic"], config: null);

        var row = Assert.Single(CoreEvaluatorParity.Run(evaluator, filter: null, default));
        Assert.Contains("the core IR has no form", row.Refusal ?? "judged: " + row.Result?.State, StringComparison.Ordinal);
    }

    private static List<VerificationResult> Evaluated(
        out IReadOnlyDictionary<string, IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>> tables)
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe-evidence.trulic", Fixture)]);
        var evaluator = Trulic.Compiler.CoreIr.Evaluation.CoreEvaluator.Build(modules, paths, config: null);
        tables = evaluator.BranchTables;
        return CoreEvaluatorParity.Run(evaluator, filter: null, default).Select(row => row.Result!).ToList();
    }
}
