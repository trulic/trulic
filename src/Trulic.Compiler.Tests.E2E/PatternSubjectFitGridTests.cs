using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A pattern answers to the type of the position it matches (language
/// reference §3.15.12). A record destructure (<c>R { N: 3 }</c>) fits only a
/// position of that record; a literal (<c>3</c>) fits only a position of a
/// scalar it spells. A pattern that cannot fit its position is refused at the
/// pattern, so the module never reaches the host with a case label the host
/// refuses.
/// <para>
/// The PATTERN axis is the two kinds whose position can be of a type that
/// holds no such value. The SUBJECT axis is each kind of position type (a
/// number, a text, an <c>Option</c>, a list, a map, a union, an enum, the record,
/// another record) and each way a value reaches the arm: a parameter's call, a call
/// whose rejects clause names several owners, a <c>let</c> bound from one, a
/// field read, a record field, a variant payload, an <c>Option</c> payload and
/// a table column. The outcome follows the position's type alone
/// (<see cref="Expected"/>); a clean cell compiles and answers.
/// </para>
/// <para>
/// Both axes are hand-kept: no owner enumerates the ways a value reaches an
/// arm, so a position missing here is a cell no test runs.
/// </para>
/// </summary>
public class PatternSubjectFitGridTests
{
    /// <summary>The type of the value at the pattern's position.</summary>
    public enum Held
    {
        Integer,
        Text,
        Option,
        List,
        Map,
        Union,
        Enum,
        OwnRecord,
        OtherRecord,
    }

    /// <summary>A subject. <c>Wrap</c> places the pattern at its position,
    /// <c>Let</c> binds the subject before the match, and <c>Clause</c> is the
    /// host's rejects clause.</summary>
    public sealed record Subject(
        string Id,
        string Expression,
        Held Held,
        string Wrap = "{0}",
        string Clause = "",
        string Let = "",
        bool Table = false);

    private const string Propagates = "\n  rejects E | Late";

    private static readonly Subject[] Subjects =
    [
        new("integer", "n", Held.Integer),
        new("text", "Name(n)", Held.Text),
        new("option", "Maybe(n)", Held.Option),
        new("list", "Many(n)", Held.List),
        new("map", "Keyed(n)", Held.Map),
        new("union", "Paint(n)", Held.Union),
        new("enum", "Chan(n)", Held.Enum),
        new("record", "Rec(n)", Held.OwnRecord),
        new("other-record", "SIOf(n)", Held.OtherRecord),
        new("several-owner-integer", "Same(n)", Held.Integer, Clause: Propagates),
        new("several-owner-union", "TwoColor(n)", Held.Union, Clause: Propagates),
        new("let-several-owner-integer", "y", Held.Integer, Clause: Propagates, Let: "let y = Same(n);\n  "),
        new("let-several-owner-union", "y", Held.Union, Clause: Propagates, Let: "let y = TwoColor(n);\n  "),
        new("union-field-read", "HoldC(n).C", Held.Union),
        new("record-field-integer", "SIOf(n)", Held.Integer, Wrap: "SI {{ F: {0} }}"),
        new("record-field-union", "SCOf(n)", Held.Union, Wrap: "SC {{ F: {0} }}"),
        new("variant-payload-integer", "PIOf(n)", Held.Integer, Wrap: "PV.PI({0})"),
        new("variant-payload-union", "PCOf(n)", Held.Union, Wrap: "PV.PC({0})"),
        new("option-payload-integer", "Maybe(n)", Held.Integer, Wrap: "Some({0})"),
        new("option-payload-union", "MaybeColor(n)", Held.Union, Wrap: "Some({0})"),
        new("table-column-integer", "n", Held.Integer, Table: true),
        new("table-column-union", "c", Held.Union, Let: "let c = Paint(n);\n  ", Table: true),
    ];

    /// <summary>A pattern kind and the one position type it fits.</summary>
    public sealed record Kind(string Id, string Text, Held Fits);

    private static readonly Kind[] Kinds =
    [
        new("record-destructure", "R { N: 3 }", Held.OwnRecord),
        new("literal", "3", Held.Integer),
    ];

    /// <summary>
    /// What a cell must do. A pattern at the position it fits is clean. A
    /// record head over a union or an enum names no case of it (TRULIC2100);
    /// over any other position it is not the position's type (TRULIC2147). A
    /// literal anywhere else spells no value there (TRULIC2101).
    /// </summary>
    private static string Expected(Subject subject, Kind kind) =>
        subject.Held == kind.Fits ? "clean"
        : kind.Id == "literal" ? "TRULIC2101"
        : subject.Held is Held.Union or Held.Enum ? "TRULIC2100"
        : "TRULIC2147";

    private const string LibrarySource = """
        module K.Lib

        /// A failure.
        error E {
          Zero
          Bad(Why: String)
        }

        /// A late failure.
        error Late {
          Slow
        }

        /// A colour.
        union Color {
          Red
          Blue
        }

        /// A channel.
        enum Channel {
          Email
          Sms
        }

        /// A record of a number.
        shape R {
          N: Integer
        }

        /// A number field.
        shape SI {
          F: Integer
        }

        /// A colour field.
        shape SC {
          F: Color
        }

        /// A record of a colour.
        shape HC {
          C: Color
        }

        /// Payloads.
        union PV {
          PI(F: Integer)
          PC(F: Color)
        }

        /// A number, on two owners.
        pure Same(a: Integer): Integer
          rejects E | Late
          check a != 0 rejects E.Zero
          check a >= 0 rejects E.Bad("negative")
          check a < 100 rejects Late.Slow
          verify "keeps" {
            (3) == 3
            (0) rejects E.Zero
            (-1) rejects E.Bad
            (100) rejects Late.Slow
          }
        {
          return a;
        }

        /// Paints a number, on two owners.
        pure TwoColor(a: Integer): Color
          rejects E | Late
          check a != 0 rejects E.Zero
          check a >= 0 rejects E.Bad("negative")
          check a < 100 rejects Late.Slow
          verify "paints" {
            (2) == Color.Red
            (60) == Color.Blue
            (0) rejects E.Zero
            (-1) rejects E.Bad
            (100) rejects Late.Slow
          }
        {
          if (a > 50) {
            return Color.Blue;
          }
          return Color.Red;
        }

        /// Paints a number.
        pure Paint(a: Integer): Color
          verify "paints" {
            (2) == Color.Red
            (60) == Color.Blue
          }
        {
          if (a > 50) {
            return Color.Blue;
          }
          return Color.Red;
        }

        /// A channel for a number.
        pure Chan(a: Integer): Channel
          verify "picks" {
            (2) == Channel.Email
            (60) == Channel.Sms
          }
        {
          if (a > 50) {
            return Channel.Sms;
          }
          return Channel.Email;
        }

        /// Names a number.
        pure Name(a: Integer): String
          verify "names" {
            (3) == "3"
            (4) == "many"
          }
        {
          if (a == 3) {
            return "3";
          }
          return "many";
        }

        /// A number, when it is positive.
        pure Maybe(a: Integer): Option<Integer>
          verify "keeps a positive number" {
            (3) == Some(3)
            (0) == None
          }
        {
          if (a > 0) {
            return Some(a);
          }
          return None;
        }

        /// The number, keyed by itself.
        pure Keyed(a: Integer): Map<Integer, Integer>
          verify "keys" {
            (3) == Map<Integer, Integer> { 3: 3 }
          }
        {
          return Map<Integer, Integer> { 3: a };
        }

        /// The number, as a list.
        pure Many(a: Integer): List<Integer>
          verify "lists" {
            (3) == [3]
          }
        {
          return [a];
        }

        /// A colour, when the number is positive.
        pure MaybeColor(a: Integer): Option<Color>
          verify "paints a positive number" {
            (3) == Some(Color.Red)
            (0) == None
          }
        {
          if (a > 0) {
            return Some(Color.Red);
          }
          return None;
        }

        /// Records a number.
        pure Rec(a: Integer): R
          verify "records" {
            (3) == R { N: 3 }
          }
        {
          return R { N: a };
        }

        /// Records a number in a field.
        pure SIOf(a: Integer): SI
          verify "records" {
            (3) == SI { F: 3 }
          }
        {
          return SI { F: a };
        }

        /// Records a colour in a field.
        pure SCOf(a: Integer): SC
          verify "records" {
            (3) == SC { F: Color.Red }
          }
        {
          return SC { F: Paint(a) };
        }

        /// Holds a colour.
        pure HoldC(a: Integer): HC
          verify "holds" {
            (2) == HC { C: Color.Red }
          }
        {
          return HC { C: Paint(a) };
        }

        /// Carries a number.
        pure PIOf(a: Integer): PV
          verify "carries" {
            (3) == PV.PI(3)
          }
        {
          return PV.PI(a);
        }

        /// Carries a colour.
        pure PCOf(a: Integer): PV
          verify "carries" {
            (3) == PV.PC(Color.Red)
          }
        {
          return PV.PC(Paint(a));
        }
        """;

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var subject in Subjects)
            foreach (var kind in Kinds)
                data.Add(subject.Id, kind.Id);
        return data;
    }

    private static string Pattern(Subject subject, Kind kind) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, subject.Wrap, kind.Text);

    /// <summary>The host answers 1 where the pattern matches and 0 elsewhere;
    /// a clean cell matches at 3 and not at 4.</summary>
    private static string AppSource(Subject subject, string pattern)
    {
        var decision = subject.Table
            ? $"table ({subject.Expression}) {{\n    ({pattern}) => 1\n    (_) => 0\n  }}"
            : $"match {subject.Expression} {{\n    {pattern} => 1\n    _ => 0\n  }}";
        return $$"""
            module K.App

            import K.Lib

            /// The host.
            pure Host(n: Integer): Integer{{subject.Clause}}
              verify "answers" {
                (3) == 1
                (4) == 0
              }
            {
              {{subject.Let}}return {{decision}};
            }
            """;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_HasItsExactOutcome(string subjectId, string kindId)
    {
        var subject = Subjects.Single(s => s.Id == subjectId);
        var kind = Kinds.Single(k => k.Id == kindId);
        var pattern = Pattern(subject, kind);
        var app = AppSource(subject, pattern);
        var what = $"{subjectId}/{kindId}";
        var expected = Expected(subject, kind);
        var (modules, errors) = Analyse(app);

        if (expected == "clean")
        {
            AssertClean(errors, what);
            var host = Load(modules, what);
            Assert.Equal([1L, 0L], new long[] { 3, 4 }.Select(input => Unwrap(host.Invoke(null, [input]))).ToArray());
            return;
        }

        var error = Assert.Single(errors);
        Assert.True(error.Code == expected, $"{what}: {error.Code} {error.Location}: {error.Message}");
        var lines = app.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(pattern + " => 1", StringComparison.Ordinal)
            || l.Contains(pattern + ") => 1", StringComparison.Ordinal));
        Assert.Equal(
            (line + 1, lines[line].IndexOf(kind.Text, StringComparison.Ordinal) + 1),
            (error.Location!.Line, error.Location.Column));
    }

    /// <summary>
    /// The outcome rule partitions the grid into families of a fixed size, so
    /// an axis that gains or loses a value fails here rather than shifting a
    /// family in silence.
    /// </summary>
    [Fact]
    public void TheOutcomeFamilies_HaveTheirSizes()
    {
        var outcomes = Subjects.SelectMany(subject => Kinds.Select(kind => Expected(subject, kind)))
            .GroupBy(outcome => outcome)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["clean"] = 8, ["TRULIC2100"] = 9, ["TRULIC2101"] = 15, ["TRULIC2147"] = 12,
            },
            outcomes);
    }

    /// <summary>The whole message of each refusal this rule adds: a record
    /// head over a position that holds no record or another record, and a
    /// literal over a union, an enum, an <c>Option</c>, a list and a map. Each
    /// names the type of the position the pattern matches, at the top of the
    /// arm and nested.</summary>
    [Theory]
    [InlineData("integer", "record-destructure",
        "the arm head `R` names a record, and the position it matches is `Integer`, which is not a record, "
        + "so it can never match; write `_`, which matches any value at this position and so broadens the arm")]
    [InlineData("option-payload-integer", "record-destructure",
        "the arm head `R` names a record, and the position it matches is `Integer`, which is not a record, "
        + "so it can never match; write `_`, which matches any value at this position and so broadens the arm")]
    [InlineData("table-column-integer", "record-destructure",
        "the arm head `R` names a record, and the position it matches is `Integer`, which is not a record, "
        + "so it can never match; write `_`, which matches any value at this position and so broadens the arm")]
    [InlineData("option", "record-destructure",
        "the arm head `R` names a record, and the position it matches is `Option<Integer>`, which is not a record, "
        + "so it can never match; write `_`, which matches any value at this position and so broadens the arm")]
    [InlineData("other-record", "record-destructure",
        "the arm head `R` is not the type of the position it matches, `SI`, so it can never match; write `_`, which matches any value at this position and so broadens the arm")]
    [InlineData("map", "literal",
        "the pattern `3` is `Integer`, and the position it matches is `Map<Integer, Integer>`, which no literal spells, "
        + "so it can never match; write `_`, which matches any value at this position and so broadens the arm")]
    [InlineData("union", "literal",
        "the pattern `3` is `Integer`, and the position it matches is `Color`, which no literal spells, "
        + "so it can never match; match a case of `Color`, or write `_`, which matches any value at this position and so broadens the arm")]
    [InlineData("enum", "literal",
        "the pattern `3` is `Integer`, and the position it matches is `Channel`, which no literal spells, "
        + "so it can never match; match a case of `Channel`, or write `_`, which matches any value at this position and so broadens the arm")]
    [InlineData("option", "literal",
        "the pattern `3` is `Integer`, and the position it matches is `Option<Integer>`, which no literal spells, "
        + "so it can never match; match a case of `Option<Integer>`, or write `_`, which matches any value at this position and so broadens the arm")]
    [InlineData("list", "literal",
        "the pattern `3` is `Integer`, and the position it matches is `List<Integer>`, which no literal spells, "
        + "so it can never match; write `_`, which matches any value at this position and so broadens the arm")]
    public void ARefusal_SaysWhatThePositionHolds(string subjectId, string kindId, string message)
    {
        var subject = Subjects.Single(s => s.Id == subjectId);
        var kind = Kinds.Single(k => k.Id == kindId);
        var (_, errors) = Analyse(AppSource(subject, Pattern(subject, kind)));
        Assert.Equal(message, Assert.Single(errors).Message);
    }

    /// <summary>
    /// The further pattern forms the editor grid renames through
    /// (<c>PatternFieldRenameGridTests.AFurtherPatternForm_IsRenamedAtEveryWrittenPlace</c>)
    /// have illegal neighbours, each refused with one diagnostic: a payload of
    /// another record at a generic payload's instance, a payload on an enum
    /// case that has none, and a type case spelled through its union with
    /// fields. A named head over an alias of the record (<c>BoxA { … }</c>) is
    /// legal and a grid row there. A type case written with a positional
    /// payload (<c>Box(Inner { … })</c> over <c>union Hold(Box, Other)</c>) is
    /// no row of either list: a type case has no positional pattern (§3.5.3),
    /// yet analysis accepts it and the emitter drops the payload, so plan item
    /// AB refuses it. A path or a nested destructure in a transition source is
    /// TRULIC1014
    /// (<c>RetiredTransitionSpellingTests.SourcePathOrNestedDestructure_Produces_TRULIC1014_WithItsReason</c>).
    /// </summary>
    [Theory]
    [InlineData("payload-of-another-record", "x: Gen<Box>", "Held(Inner { A: 1 })", "TRULIC2147",
        "the arm head `Inner` is not the type of the position it matches, `Box`, so it can never match; "
        + "write `_`, which matches any value at this position and so broadens the arm")]
    [InlineData("payload-on-a-case-without-one", "x: Tag", "Via(Email(1))", "TRULIC2096",
        "Variant 'Channel.Email' has no payload but is applied to 1 argument.")]
    // Known defect: this pins the current, wrong field list ('Declared fields: .');
    // plan item AB decides the form and fixes the message.
    [InlineData("type-case-spelled-through-its-union", "x: Hold", "Hold.Box { In.A: 1 }", "TRULIC2070",
        "Variant 'Hold.Box' has no field 'In'. Declared fields: .")]
    public void AnIllegalFurtherForm_IsOneDiagnostic(string id, string parameter, string arm, string code, string message)
    {
        var source = $$"""
            module K.Forms

            /// Inner.
            shape Inner {
              A: Integer
            }

            /// Box.
            shape Box {
              In: Inner
            }

            /// Other.
            shape Other {
              Z: Integer
            }

            /// Generic.
            union Gen<T> {
              Held(V: T)
              Empty
            }

            /// Type cases.
            union Hold(Box, Other)

            /// Channel.
            enum Channel {
              Email
              Sms
            }

            /// Tag.
            union Tag {
              Via(C: Channel)
            }

            /// A form.
            pure Form({{parameter}}): Integer {
              return match x {
                {{arm}} => 1
                _ => 0
              };
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        var error = Assert.Single(errors);
        Assert.True((error.Code, error.Message) == (code, message), $"{id}: {error.Code} {error.Message}");
    }

    /// <summary>
    /// The help names no case, only the wildcard, and the wildcard fits the
    /// position: in the complete module, `_` in place of the refused `3`
    /// compiles and its arm answers both colours. It broadens the arm, so it
    /// is no automatic fix of the whole match: an arm after it never runs,
    /// which TRULIC2049 reports.
    /// </summary>
    [Fact]
    public void TheWildcardTheHelpNames_FitsThePositionAndBroadensTheArm()
    {
        static string Source(string arms) => $$"""
            module K.Wild

            /// A colour.
            union Color {
              Red
              Blue
            }

            /// Picks.
            pure Pick(c: Color): Integer
              verify "red" { (Color.Red) == 1 }
              verify "blue" { (Color.Blue) == 1 }
            {
              return match c {
                {{arms}}
              };
            }
            """;
        var refused = SemanticAnalyzer.Analyze([TrulicParser.Parse(Source("3 => 1\n    _ => 1"))]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).ToList();
        Assert.Equal(
            "the pattern `3` is `Integer`, and the position it matches is `Color`, which no literal spells, so it can never "
            + "match; match a case of `Color`, or write `_`, which matches any value at this position and so broadens the arm",
            Assert.Single(refused).Message);

        Assert.Equal(["red: Pass", "blue: Pass"], ListSlotElementGridTests.RunRows([Source("_ => 1")], withActual: true));

        var later = SemanticAnalyzer.Analyze([TrulicParser.Parse(Source("_ => 1\n    Blue => 2"))]).Diagnostics;
        Assert.DoesNotContain(later, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Contains(later, d => d.Code == "TRULIC2049" && d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning);
    }

    /// <summary>
    /// A path in a record pattern reads the field at its end, as the nested
    /// destructure it abbreviates does (§4.7.6): <c>Box { In.A: 3 }</c> is
    /// <c>Box { In: { A: 3 } }</c>. Each position compiles and answers 1 for
    /// a box whose <c>In.A</c> is the input's value 3, and 0 for 4.
    /// </summary>
    [Theory]
    [InlineData("top-level", "b", "Box { In.A: 3 } => 1")]
    [InlineData("headless", "b", "{ In.A: 3 } => 1")]
    [InlineData("beside-a-field", "b", "Box { N: 1, In.A: 3 } => 1")]
    [InlineData("two-paths-into-one-field", "b", "Box { In.A: 3, In.B: 2 } => 1")]
    [InlineData("three-segments", "o", "Outer { Bx.In.A: 3 } => 1")]
    [InlineData("nested-in-a-record", "o", "Outer { Bx: Box { In.A: 3 } } => 1")]
    [InlineData("variant-payload-by-name", "w", "Wrap.Boxed { B.In.A: 3 } => 1")]
    [InlineData("variant-payload-by-position", "w", "Wrap.Boxed(Box { In.A: 3 }) => 1")]
    [InlineData("option-payload", "Some(b)", "Some(Box { In.A: 3 }) => 1")]
    [InlineData("binder-at-the-end", "b", "Box { In.A: a } => 4 - a")]
    [InlineData("comparison-at-the-end", "b", "Box { In.A: < 4 } => 1")]
    [InlineData("scalar-member-at-the-end", "b", "Box { Tag.Length: 3 } => 1")]
    [InlineData("table-column", "b", "table")]
    public void APathInARecordPattern_ReadsTheFieldAtItsEnd(string id, string subject, string arm)
    {
        var decision = arm == "table"
            ? "table (b) {\n    (Box { In.A: 3 }) => 1\n    (_) => 0\n  }"
            : $"match {subject} {{\n    {arm}\n    _ => 0\n  }}";
        var app = PathSource(decision);
        var (modules, errors) = Analyse(app);
        AssertClean(errors, id);
        var host = Load(modules, id);
        Assert.Equal([1L, 0L], new long[] { 3, 4 }.Select(input => Unwrap(host.Invoke(null, [input]))).ToArray());
    }

    /// <summary>
    /// A path whose segment the record it reads does not declare is refused at
    /// that segment, as the nested destructure is (TRULIC2123): a segment a
    /// record does not declare, a member a number does not carry, a field of
    /// an <c>Option</c>, and a field after a union, which its cases hold.
    /// </summary>
    [Theory]
    [InlineData("unknown-first-segment", "b", "Box { Zz.A: 3 } => 1", "Zz", "`Box` declares no field `Zz` to match")]
    [InlineData("unknown-last-segment", "b", "Box { In.Zz: 3 } => 1", "Zz", "`Inner` declares no field `Zz` to match")]
    [InlineData("unknown-middle-segment", "o", "Outer { Bx.Zz.A: 3 } => 1", "Zz", "`Box` declares no field `Zz` to match")]
    [InlineData("member-of-a-number", "b", "Box { N.Zz: 3 } => 1", "Zz", null)]
    [InlineData("field-of-an-option", "b", "Box { Opt.A: 3 } => 1", ".A", "`Option` declares no field `A` to match")]
    [InlineData("field-after-a-union", "b", "Box { Kind.T: 3 } => 1", ".T",
        "`Kind` is a union, so this position has no field `T` to read directly; match a case of `Kind` that holds `T` first, and read `T` in that case's pattern")]
    [InlineData("field-no-case-holds", "b", "Box { Kind.Zz: 3 } => 1", "Zz", "`Kind` is a union, and no case of it holds a field `Zz` to match")]
    [InlineData("field-after-an-error", "b", "Box { Err.Why: \"x\" } => 1", ".Why",
        "`Fault` is an error, so this position has no field `Why` to read directly; match a case of `Fault` that holds `Why` first, and read `Why` in that case's pattern")]
    public void APathWhoseSegmentDoesNotResolve_IsRefusedAtIt(
        string id, string subject, string arm, string segment, string? message)
    {
        var app = PathSource($"match {subject} {{\n    {arm}\n    _ => 0\n  }}");
        var (_, errors) = Analyse(app);
        var error = Assert.Single(errors);
        Assert.True(error.Code == "TRULIC2123", $"{id}: {error.Code} {error.Location}: {error.Message}");
        if (message is not null) Assert.Equal(message, error.Message);
        var lines = app.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(arm, StringComparison.Ordinal));
        Assert.Equal(
            // A segment written `.A` is found after its dot.
            (line + 1, lines[line].IndexOf(arm, StringComparison.Ordinal) + arm.IndexOf(segment, StringComparison.Ordinal)
                + (segment.StartsWith('.') ? 2 : 1)),
            (error.Location!.Line, error.Location.Column));
    }

    /// <summary>
    /// A field a pattern names twice is TRULIC2036 at the second, with the
    /// path as the pattern writes it, whole and through as a `with` reads
    /// one; paths that share only a head name two fields.
    /// </summary>
    [Theory]
    [InlineData("Box { In.A: 1, In.A: 2 } => 1", "This pattern names 'In.A' twice; the first is at line 51, column 11.",
        "name 'In.A' once", 20)]
    [InlineData("Box { In: { A: 2 }, In.A: 1 } => 1", "This pattern names 'In' twice, whole and through 'In.A'; the first is at line 51, column 11.",
        "name 'In' whole once, or name only its fields", 25)]
    public void AFieldAPatternNamesTwice_IsOneErrorThatKeepsThePath(string arm, string message, string help, int column)
    {
        var app = PathSource($"match b {{\n    {arm}\n    _ => 0\n  }}");
        var (_, errors) = Analyse(app);
        var error = Assert.Single(errors);
        Assert.Equal(("TRULIC2036", message, help), (error.Code, error.Message, error.Help));
        Assert.Equal((51, column), (error.Location!.Line, error.Location.Column));
    }

    private static string PathSource(string decision) => $$"""
        module K.Paths

        /// The inner record.
        shape Inner {
          A: Integer
          B: Integer
        }

        /// A failure.
        error Fault {
          Bad(Why: String)
        }

        /// A kind of box.
        union Kind {
          Plain
          Tagged(T: Integer)
        }

        /// A box.
        shape Box {
          N: Integer
          Tag: String
          In: Inner
          Opt: Option<Inner>
          Kind: Kind
          Err: Fault
        }

        /// A box in a box.
        shape Outer {
          Bx: Box
        }

        /// Holds a box.
        union Wrap {
          Boxed(B: Box)
        }

        /// The host.
        pure Host(n: Integer): Integer
          verify "answers" {
            (3) == 1
            (4) == 0
          }
        {
          let b = Box { N: 1, Tag: if (n == 3) { "abc" } else { "abcd" }, In: Inner { A: n, B: 2 }, Opt: None, Kind: Kind.Plain, Err: Fault.Bad("x") };
          let o = Outer { Bx: b };
          let w = Wrap.Boxed(b);
          return {{decision}};
        }
        """;

    private static (Trulic.Compiler.Ast.ModuleDecl[] Modules, List<Trulic.Compiler.Diagnostics.Diagnostic> Errors) Analyse(string app)
    {
        var modules = app.StartsWith("module K.Paths", StringComparison.Ordinal)
            ? new[] { TrulicParser.Parse(app) }
            : new[] { TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app) };
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        return (modules, errors);
    }

    private static void AssertClean(List<Trulic.Compiler.Diagnostics.Diagnostic> errors, string what) =>
        Assert.True(errors.Count == 0, $"{what}: semantic analysis reported errors:\n" + string.Join(
            Environment.NewLine, errors.Select(d => $"  {d.Code} {d.Location}: {d.Message}")));

    private static long Unwrap(object? result) => result switch
    {
        long value => value,
        not null when result.GetType().GetProperty("IsOk") is { } isOk && (bool)isOk.GetValue(result)! =>
            (long)result.GetType().GetProperty("Value")!.GetValue(result)!,
        _ => throw new InvalidOperationException($"the host did not answer with a value: {result}"),
    };

    private static MethodInfo Load(Trulic.Compiler.Ast.ModuleDecl[] modules, string what)
    {
        var names = modules.Length == 1 ? new[] { "Paths.trulic" } : ["Lib.trulic", "App.trulic"];
        var emitted = CodeGenPipeline.EmitProject(modules, names, config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "PatternSubjectFit_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var roslyn = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(roslyn.Count == 0, $"{what}: the emitted project does not compile:\n" + string.Join(
            Environment.NewLine, roslyn.Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));
        using var pe = new MemoryStream();
        Assert.True(compilation.Emit(pe).Success, $"{what}: emit failed");
        var type = modules.Length == 1 ? "K.Paths.PathsFunctions" : "K.App.AppFunctions";
        return Assembly.Load(pe.ToArray()).GetType(type)!
            .GetMethod("Host", BindingFlags.Public | BindingFlags.Static)!;
    }
}
