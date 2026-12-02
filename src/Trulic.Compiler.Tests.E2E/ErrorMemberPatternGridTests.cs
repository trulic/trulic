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
/// A pattern that names a member of an error union answers to the position it
/// matches, as any case does (language reference §4.7.6). Over a value whose
/// type is not a union that holds the member it can never match, and the
/// pattern rules refuse it: <c>TRULIC2131</c> for a qualified head at a
/// position with no variants, <c>TRULIC2098</c> for a bare head there and for
/// any head over another union.
/// <para>
/// The SUBJECT axis holds the calls that are no handling form (§4.2): a callee
/// whose clause names several owners, called bare, from this module, through
/// an import alias and as a receiver, through <c>it(args)</c> and bare <c>it</c>
/// in a verify row, one of a union, a callee that also
/// emits, and a position nested in the success value of a several-owner call
/// (an <c>Option</c> payload, a record field). Their rejection propagates, so
/// the arms see the success value, and the message says so. Beside them stand a plain number, a record, another
/// union, a table column, and the positions nested in a record field, a
/// variant payload and an <c>Option</c> payload. Three controls hold the
/// member: an error value, the handling form of a one-owner callee, and a
/// record field of the error's type. The SPELLING axis is every way a pattern
/// names a member, a type alias of the error included. A control cell analyses
/// clean, compiles and answers; every other cell is refused with one error at
/// the pattern.
/// </para>
/// <para>
/// Both axes are hand-kept and nothing crosses them: no owner enumerates the
/// positions a pattern holds or the ways a member can be spelled, so a
/// position or a spelling missing here is a cell no test runs.
/// </para>
/// </summary>
public class ErrorMemberPatternGridTests
{
    /// <summary>A subject. <c>Wrap</c> places the spelling at its position,
    /// <c>Clause</c> is the host's own rejects clause, and <c>Union</c> says
    /// whether the position is a union without the member (else it has no
    /// variants). <c>Callee</c> names a call that is no handling form, whose
    /// refusal says why. A control's answers are for the inputs 0, -1 and 2,
    /// as (names Zero, names Bad) pairs.</summary>
    public sealed record Subject(
        string Id,
        string Expression,
        string Wrap,
        string Clause,
        string Rows,
        bool Union = false,
        Func<bool, bool, int[]>? Answers = null,
        string? Callee = null,
        string Form = "match",
        bool AliasImport = false);

    private const string Propagates = "\n  rejects E | Late";

    private static readonly Subject[] Subjects =
    [
        new("several-owner-call", "Two(n)", "{0}", Propagates, "    (2) == 0", Callee: "Two"),
        new("several-owner-call-in-this-module", "LocalTwo(n)", "{0}", Propagates, "    (2) == 0", Callee: "LocalTwo"),
        new("several-owner-call-through-an-alias", "L.Two(n)", "{0}", Propagates, "    (2) == 0",
            Callee: "L.Two", AliasImport: true),
        new("several-owner-call-on-a-receiver", "n.Two()", "{0}", Propagates, "    (2) == 0", Callee: "Two"),
        new("several-owner-call-of-a-union", "TwoColor(n)", "{0}", Propagates, "    (2) == 0", Union: true,
            Callee: "TwoColor"),
        new("emitting-call", "Both(n)", "{0}", "\n  rejects E", "    (2) == 0 emits [Ping.Pinged { N: 2 }]",
            Callee: "Both"),
        new("option-payload-of-a-several-owner-call", "TwoMaybe(n)", "Some({0})", Propagates, "    (2) == 0",
            Callee: "TwoMaybe"),
        new("record-field-of-a-several-owner-call", "TwoR(n)", "R {{ N: {0} }}", Propagates, "    (2) == 0",
            Callee: "TwoR"),
        new("several-owner-it-call", "it(2)", "{0}", Propagates, "", Callee: "Host", Form: "verify"),
        new("several-owner-bare-it", "it", "{0}", Propagates, "", Callee: "Host", Form: "verify"),
        new("integer", "n", "{0}", "", "    (2) == 0"),
        new("table-column", "n", "{0}", "", "    (2) == 0", Form: "table"),
        new("record", "Box(n)", "{0}", "", "    (2) == 0"),
        new("union-without-the-member", "Paint(n)", "{0}", "", "    (2) == 0", Union: true),
        new("record-field", "Box(n)", "R {{ N: {0} }}", "", "    (2) == 0"),
        new("variant-payload", "Pg(n)", "Ping.Pinged({0})", "", "    (2) == 0"),
        new("option-payload", "Maybe(n)", "Some({0})", "", "    (2) == 0"),
        new("error-value", "Pick(n)", "{0}", "", "",
            Answers: (zero, bad) => [zero ? 1 : 0, bad ? 1 : 0, bad ? 1 : 0]),
        new("handling-form", "One(n)", "{0}", "", "",
            Answers: (zero, bad) => [zero ? 1 : 0, bad ? 1 : 0, 0]),
        new("record-field-of-the-error", "Hold(n)", "H {{ Err: {0} }}", "", "",
            Answers: (zero, bad) => [zero ? 1 : 0, bad ? 1 : 0, bad ? 1 : 0]),
    ];

    /// <summary>A spelling of a member of <c>E</c>, with the import it
    /// needs. <c>Head</c> is the name the pattern writes before any payload or
    /// binding.</summary>
    public sealed record Spelling(string Id, string Import, string Text, bool NamesZero)
    {
        public string Head => Text.Split('(', ' ', '{')[0];
        public bool Qualified => Head.Contains('.');
        public string Member => Head.Split('.')[^1];
    }

    private static readonly Spelling[] Spellings =
    [
        new("bare", "import G.Lib", "Zero", NamesZero: true),
        new("qualified", "import G.Lib", "E.Zero", NamesZero: true),
        new("module-qualified", "import G.Lib", "G.Lib.E.Zero", NamesZero: true),
        new("aliased", "import G.Lib as L", "L.E.Zero", NamesZero: true),
        new("type-alias", "import G.Lib", "Alias.Zero", NamesZero: true),
        new("qualified-and-bound", "import G.Lib", "E.Zero z", NamesZero: true),
        new("bare-payload", "import G.Lib", "Bad(w)", NamesZero: false),
        new("qualified-payload", "import G.Lib", "E.Bad(w)", NamesZero: false),
        new("aliased-payload", "import G.Lib as L", "L.E.Bad(w)", NamesZero: false),
        new("type-alias-payload", "import G.Lib", "Alias.Bad(w)", NamesZero: false),
        new("qualified-named-payload", "import G.Lib", "E.Bad { Why: w }", NamesZero: false),
        new("module-qualified-named-payload", "import G.Lib", "G.Lib.E.Bad { Why: w }", NamesZero: false),
        new("aliased-named-payload", "import G.Lib as L", "L.E.Bad { Why: w }", NamesZero: false),
        new("type-alias-named-payload", "import G.Lib", "Alias.Bad { Why: w }", NamesZero: false),
        new("bare-named-payload", "import G.Lib", "Bad { Why: w }", NamesZero: false),
    ];

    private const string LibrarySource = """
        module G.Lib

        /// A failure.
        error E {
          Zero
          Bad(Why: String)
        }

        /// A late failure.
        error Late {
          Slow
        }

        /// Another name for a failure.
        type Alias: E

        /// A colour.
        union Color {
          Red
          Blue
        }

        /// A ping.
        union Ping {
          Pinged(N: Integer)
        }

        /// A record of a number.
        shape R {
          N: Integer
        }

        /// A record of a failure.
        shape H {
          Err: E
        }

        /// Doubles a number, on two owners.
        pure Two(a: Integer): Integer
          rejects E | Late
          check a != 0 rejects E.Zero
          check a >= 0 rejects E.Bad("negative")
          check a < 100 rejects Late.Slow
          verify "doubles" {
            (2) == 4
            (0) rejects E.Zero
            (-1) rejects E.Bad
            (100) rejects Late.Slow
          }
        {
          return a * 2;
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

        /// Boxes a doubled number, on two owners.
        pure TwoR(a: Integer): R
          rejects E | Late
          check a != 0 rejects E.Zero
          check a >= 0 rejects E.Bad("negative")
          check a < 100 rejects Late.Slow
          verify "boxes" {
            (2) == R { N: 4 }
            (0) rejects E.Zero
            (-1) rejects E.Bad
            (100) rejects Late.Slow
          }
        {
          return R { N: a * 2 };
        }

        /// A number above one, on two owners.
        pure TwoMaybe(a: Integer): Option<Integer>
          rejects E | Late
          check a != 0 rejects E.Zero
          check a >= 0 rejects E.Bad("negative")
          check a < 100 rejects Late.Slow
          verify "keeps a number above one" {
            (3) == Some(3)
            (1) == None
            (0) rejects E.Zero
            (-1) rejects E.Bad
            (100) rejects Late.Slow
          }
        {
          if (a > 1) {
            return Some(a);
          }
          return None;
        }

        /// Pings and doubles a number.
        pure Both(a: Integer): Integer
          rejects E
          verify "pings" {
            (2) == 4 emits [Ping.Pinged { N: 2 }]
            (0) rejects E.Zero
            (-1) rejects E.Bad
          }
        {
          emit Ping.Pinged { N: a };
          if (a == 0) {
            reject E.Zero;
          }
          if (a < 0) {
            reject E.Bad("negative");
          }
          return a * 2;
        }

        /// Doubles a number, on one owner.
        pure One(a: Integer): Integer
          rejects E
          check a != 0 rejects E.Zero
          check a >= 0 rejects E.Bad("negative")
          verify "doubles" {
            (2) == 4
            (0) rejects E.Zero
            (-1) rejects E.Bad
          }
        {
          return a * 2;
        }

        /// The failure a number names.
        pure Pick(a: Integer): E
          verify "picks" {
            (0) == E.Zero
            (1) == E.Bad("x")
          }
        {
          if (a == 0) {
            return E.Zero;
          }
          return E.Bad("x");
        }

        /// The record of the failure a number names.
        pure Hold(a: Integer): H
          verify "holds" {
            (0) == H { Err: E.Zero }
          }
        {
          return H { Err: Pick(a) };
        }

        /// Boxes a number.
        pure Box(a: Integer): R
          verify "boxes" {
            (1) == R { N: 1 }
          }
        {
          return R { N: a };
        }

        /// Pings a number.
        pure Pg(a: Integer): Ping
          verify "pings" {
            (1) == Ping.Pinged { N: 1 }
          }
        {
          return Ping.Pinged { N: a };
        }

        /// Paints a number.
        pure Paint(a: Integer): Color
          verify "paints" {
            (0) == Color.Red
            (1) == Color.Blue
          }
        {
          if (a == 0) {
            return Color.Red;
          }
          return Color.Blue;
        }

        /// A number, when it is positive.
        pure Maybe(a: Integer): Option<Integer>
          verify "keeps a positive number" {
            (1) == Some(1)
            (0) == None
          }
        {
          if (a > 0) {
            return Some(a);
          }
          return None;
        }
        """;

    /// <summary>A several-owner callee the host module declares itself.</summary>
    private const string LocalCallee = """

        /// Doubles a number, on two owners, in this module.
        pure LocalTwo(a: Integer): Integer
          rejects E | Late
          check a != 0 rejects E.Zero
          check a >= 0 rejects E.Bad("negative")
          check a < 100 rejects Late.Slow
          verify "doubles" {
            (2) == 4
            (0) rejects E.Zero
            (-1) rejects E.Bad
            (100) rejects Late.Slow
          }
        {
          return a * 2;
        }
        """;

    /// <summary>What a cell must do: run clean and answer, or be refused
    /// with one code.</summary>
    private static string Expected(Subject subject, Spelling spelling) =>
        subject.Answers is not null ? "clean"
        : subject.Union || !spelling.Qualified ? "TRULIC2098"
        : "TRULIC2131";

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var subject in Subjects)
            foreach (var spelling in Spellings)
                data.Add(subject.Id, spelling.Id);
        return data;
    }

    private static string Pattern(Subject subject, Spelling spelling) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, subject.Wrap, spelling.Text);

    private static string AppSource(Subject subject, Spelling spelling)
    {
        if (subject.Form == "verify")
            return ItSource(subject, Pattern(subject, spelling) + " => 1\n    _ => 0", spelling.Import);
        var rows = subject.Answers is { } answers
            ? string.Join("\n", answers(spelling.NamesZero, !spelling.NamesZero)
                .Zip(["0", "-1", "2"], (answer, input) => $"    ({input}) == {answer}"))
            : subject.Rows;
        var import = subject.AliasImport ? "import G.Lib as L" : spelling.Import;
        var decision = subject.Form == "table"
            ? $"table ({subject.Expression}) {{\n    ({Pattern(subject, spelling)}) => 1\n    (_) => 0\n  }}"
            : $"match {subject.Expression} {{\n    {Pattern(subject, spelling)} => 1\n    _ => 0\n  }}";
        return $$"""
            module G.App

            {{import}}

            /// The host.
            pure Host(n: Integer): Integer{{subject.Clause}}
              verify "answers" {
            {{rows}}
              }
            {
              return {{decision}};
            }
            {{(subject.Expression.StartsWith("LocalTwo", StringComparison.Ordinal) ? LocalCallee : "")}}
            """;
    }

    private static string ItSource(Subject subject, string arms, string import = "import G.Lib") => $$"""
        module G.App

        {{import}}

        /// The function under test.
        pure Host({{(subject.Expression == "it" ? "" : "n: Integer")}}): Integer
          rejects E | Late
          verify "answers" {
            ({{(subject.Expression == "it" ? "" : "2")}}) == match {{subject.Expression}} {
              {{arms}}
            }
          }
        {
          return 4;
        }
        """;

    /// <summary>The clause a refusal over a call that is no handling form
    /// ends with.</summary>
    private static string CauseOf(Subject subject) =>
        (subject.Callee == "Both"
            ? "A match does not handle a call that also emits"
            : "A match does not handle a call whose rejects clause names more than one owner")
        + $", so the rejection of '{subject.Callee}' propagates and the arms see its success value; remove the arm.";

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_HasItsExactOutcome(string subjectId, string spellingId)
    {
        var subject = Subjects.Single(s => s.Id == subjectId);
        var spelling = Spellings.Single(s => s.Id == spellingId);
        var app = AppSource(subject, spelling);
        var modules = new[] { TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app) };
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        var what = $"{subjectId}/{spellingId}";
        var expected = Expected(subject, spelling);

        if (expected == "clean")
        {
            Assert.True(errors.Count == 0, $"{what}: semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code} {d.Location}: {d.Message}")));
            var host = Load(modules, what);
            var answers = subject.Answers!(spelling.NamesZero, !spelling.NamesZero);
            Assert.Equal(
                answers.Select(a => (long)a).ToArray(),
                new long[] { 0, -1, 2 }.Select(input => (long)host.Invoke(null, [input])!).ToArray());
            return;
        }

        if (subject.Form == "verify")
            Assert.Equal(3, errors.RemoveAll(d => d.Code == "TRULIC3003"));
        Assert.True(errors.Count == (subject.Form == "verify" ? 2 : 1), $"{what}: unexpected errors:\n" + string.Join(
            Environment.NewLine, errors.Select(d => $"  {d.Code} {d.Location}: {d.Message}")));
        if (subject.Form == "verify") AssertRowRefusal(errors, subject);
        var error = Assert.Single(errors, d => d.Code != "TRULIC2141");
        Assert.True(error.Code == expected, $"{what}: {error.Code} {error.Location}: {error.Message}");
        var lines = app.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(Pattern(subject, spelling) + ")", StringComparison.Ordinal)
            || l.Contains(Pattern(subject, spelling) + " => 1", StringComparison.Ordinal));
        Assert.Equal(
            new SourceLocationText(line + 1, lines[line].IndexOf(spelling.Text, StringComparison.Ordinal) + 1),
            new SourceLocationText(error.Location!.Line, error.Location.Column));
        Assert.Contains(
            expected == "TRULIC2131" ? $"Pattern '{spelling.Head}' is not a variant of " : $"Pattern '{spelling.Member}' is a variant of 'E'",
            error.Message, StringComparison.Ordinal);
        if (subject.Callee is not null)
        {
            Assert.EndsWith(CauseOf(subject), error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("`if`", error.Message, StringComparison.Ordinal);
        }
    }

    private readonly record struct SourceLocationText(int Line, int Column);

    /// <summary>
    /// The outcome rule partitions the grid into families of a fixed size, so
    /// an axis that gains or loses a value fails here rather than shifting a
    /// family in silence.
    /// </summary>
    [Fact]
    public void TheOutcomeFamilies_HaveTheirSizes()
    {
        var outcomes = Subjects.SelectMany(subject => Spellings.Select(spelling => Expected(subject, spelling)))
            .GroupBy(outcome => outcome)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(
            new Dictionary<string, int> { ["clean"] = 45, ["TRULIC2098"] = 75, ["TRULIC2131"] = 180 },
            outcomes);
    }

    /// <summary>
    /// The whole message of a refusal over a call that is no handling form,
    /// one cell of each code and cause: it says why the arm sees the success
    /// value, and gives no remedy that cannot handle the rejection.
    /// </summary>
    [Theory]
    [InlineData("several-owner-call", "qualified",
        "Pattern 'E.Zero' is not a variant of the match subject 'Two(n)', whose type 'Integer' has no variants. "
        + "A match does not handle a call whose rejects clause names more than one owner, so the rejection of 'Two' "
        + "propagates and the arms see its success value; remove the arm.")]
    [InlineData("several-owner-call", "bare",
        "Pattern 'Zero' is a variant of 'E', and match subject 'Two(n)' has type 'Integer', which declares no variants. "
        + "The arm can never match. A match does not handle a call whose rejects clause names more than one owner, so "
        + "the rejection of 'Two' propagates and the arms see its success value; remove the arm.")]
    [InlineData("several-owner-call-of-a-union", "qualified",
        "Pattern 'Zero' is a variant of 'E', not of 'Color' — the declared union of match subject 'TwoColor(n)'. "
        + "The arm can never match. A match does not handle a call whose rejects clause names more than one owner, so "
        + "the rejection of 'TwoColor' propagates and the arms see its success value; remove the arm.")]
    [InlineData("option-payload-of-a-several-owner-call", "qualified",
        "Pattern 'E.Zero' is not a variant of the pattern position 'Some(…)', whose type 'Integer' has no variants. "
        + "A match does not handle a call whose rejects clause names more than one owner, so the rejection of "
        + "'TwoMaybe' propagates and the arms see its success value; remove the arm.")]
    [InlineData("record-field-of-a-several-owner-call", "bare",
        "Pattern 'Zero' is a variant of 'E', and field 'N' of 'R' has type 'Integer', which declares no variants. "
        + "The arm can never match. A match does not handle a call whose rejects clause names more than one owner, "
        + "so the rejection of 'TwoR' propagates and the arms see its success value; remove the arm.")]
    [InlineData("emitting-call", "qualified-payload",
        "Pattern 'E.Bad' is not a variant of the match subject 'Both(n)', whose type 'Integer' has no variants. "
        + "A match does not handle a call that also emits, so the rejection of 'Both' propagates and the arms see its "
        + "success value; remove the arm.")]
    public void ARefusalOverACallWithNoHandlingForm_SaysWhy(string subjectId, string spellingId, string message)
    {
        var subject = Subjects.Single(s => s.Id == subjectId);
        var spelling = Spellings.Single(s => s.Id == spellingId);
        var modules = new[] { TrulicParser.Parse(LibrarySource), TrulicParser.Parse(AppSource(subject, spelling)) };
        var error = Assert.Single(SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(message, error.Message);
    }

    [Theory]
    [InlineData("several-owner-it-call", "it(2)")]
    [InlineData("several-owner-bare-it", "it")]
    public void ARefusalOverIt_SaysWhy(string subjectId, string text)
    {
        var subject = Subjects.Single(s => s.Id == subjectId);
        var modules = new[] { TrulicParser.Parse(LibrarySource), TrulicParser.Parse(AppSource(subject, Spellings[1])) };
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).ToList();
        Assert.Equal(3, errors.RemoveAll(d => d.Code == "TRULIC3003"));
        Assert.Equal(2, errors.Count);
        AssertRowRefusal(errors, subject);
        var error = Assert.Single(errors, d => d.Code == "TRULIC2131");
        Assert.Equal($"Pattern 'E.Zero' is not a variant of the match subject '{text}', whose type 'Integer' has no variants. "
            + "A match does not handle a call whose rejects clause names more than one owner, so the rejection of 'Host' "
            + "propagates and the arms see its success value; remove the arm.", error.Message);
    }

    private static void AssertRowRefusal(
        IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> errors, Subject subject)
    {
        var error = Assert.Single(errors, d => d.Code == "TRULIC2141");
        Assert.Equal("A `verify` row of 'Host' calls 'it' (which rejects 'E | Late'); a row has no channel for a "
            + "rejection or an intent; write the value the call returns, or a `match` over it (§4.2) when it rejects "
            + "on one owner and does not emit; to test that it rejects, write a `rejects` row; "
            + "a match does not handle a call whose rejects clause names more than one owner", error.Message);
        Assert.Equal(subject.Expression == "it" ? 17 : 18, error.Location!.Column);
    }

    [Fact]
    public void AMatchInACheck_SaysWhyItCannotHandleTheCall()
    {
        const string app = """
            module G.App
            import G.Lib
            /// Tests the value.
            pure Host(n: Integer): Integer
              rejects E | Late
              check match Two(n) { v => v > 0 } rejects E.Zero
              verify "answers" {
                (2) == 4
                (0) rejects E.Zero
              }
            { return n * 2; }
            """;
        var modules = new[] { TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app) };
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).ToList();
        Assert.Equal(2, errors.RemoveAll(d => d.Code == "TRULIC3003"));
        var error = Assert.Single(errors);
        Assert.Equal("TRULIC2141", error.Code);
        Assert.Equal("Function 'Host' calls 'Two' (which rejects 'E | Late') in a `check` clause, "
            + "which is a precondition and cannot carry the call's effect; bind the call in the body and test its value there; "
            + "a match does not handle a call whose rejects clause names more than one owner", error.Message);
    }

    [Fact]
    public void AConditionalCall_NamesEveryRejectionOwner()
    {
        const string app = """
            module G.App
            import G.Lib
            pure Host(xs: List<Integer>): List<Integer>
              rejects E | Late
              verify "maps" { ([2]) == [4] }
            {
              return xs.map(x => match Two(x) { v => v });
            }
            """;
        var modules = new[] { TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app) };
        var error = Assert.Single(SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal("TRULIC2139", error.Code);
        Assert.Equal("Function 'Host' calls 'Two' (which rejects 'E | Late') in a lambda body, which runs only on some paths; "
            + "write the `if` or `match` as a statement, or bind the call with `let` before the expression, which runs it on every path", error.Message);
    }

    [Fact]
    public void ACallInACheck_NamesEveryRejectionOwner()
    {
        const string app = """
            module G.App
            import G.Lib
            pure Host(n: Integer): Integer
              rejects E | Late
              check Two(n) > 0 rejects E.Zero
              verify "doubles" {
                (2) == 4
                (0) rejects E.Zero
              }
            { return n * 2; }
            """;
        var modules = new[] { TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app) };
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).ToList();
        Assert.Equal(2, errors.RemoveAll(d => d.Code == "TRULIC3003"));
        var error = Assert.Single(errors);
        Assert.Equal("TRULIC2141", error.Code);
        Assert.Equal("Function 'Host' calls 'Two' (which rejects 'E | Late') in a `check` clause, "
            + "which is a precondition and cannot carry the call's effect; bind the call in the body and test its value there", error.Message);
    }

    /// <summary>
    /// A refused pattern under a call that is no handling form says the
    /// rejection propagates only when it names a member of one of the callee's
    /// rejection owners. A pattern that names a variant of another union keeps
    /// the advice for the position's type, at the top and nested.
    /// </summary>
    [Theory]
    [InlineData("Two(n)", "Color.Blue",
        "Pattern 'Color.Blue' is not a variant of the match subject 'Two(n)', whose type 'Integer' has no variants. "
        + "A pattern over a value of type 'Integer' is a literal, a comparison or `_`; compare with a value in an "
        + "`if` instead.")]
    [InlineData("Two(n)", "Blue",
        "Pattern 'Blue' is a variant of 'Color', and match subject 'Two(n)' has type 'Integer', which declares no "
        + "variants. The arm can never match; write `_`, a literal, a comparison, or a lowercase name such as "
        + "`blue` to bind the value.")]
    [InlineData("TwoMaybe(n)", "Some(Color.Blue)",
        "Pattern 'Color.Blue' is not a variant of the pattern position 'Some(…)', whose type 'Integer' has no "
        + "variants. A pattern over a value of type 'Integer' is a name that binds it, a literal, a comparison or "
        + "`_`; compare with a value in an `if` instead.")]
    [InlineData("TwoMaybe(n)", "Some(Blue)",
        "Pattern 'Blue' is a variant of 'Color', and the payload of match subject 'TwoMaybe(n)' has type "
        + "'Integer', which declares no variants. The arm can never match; write `_`, a literal, a comparison, or "
        + "a lowercase name such as `blue` to bind the value.")]
    [InlineData("TwoColor(n)", "Ping.Pinged(p)",
        "Pattern 'Pinged' is a variant of 'Ping', not of 'Color' — the declared union of match subject "
        + "'TwoColor(n)'. The arm can never match; name a variant of 'Color' or remove it.")]
    public void ARefusalOfAPatternThatNamesNoRejection_KeepsTheTypeAdvice(
        string subject, string pattern, string message)
    {
        var app = $$"""
            module G.App

            import G.Lib

            /// The host.
            pure Host(n: Integer): Integer
              rejects E | Late
              verify "answers" {
                (2) == 1
              }
            {
              return match {{subject}} {
                {{pattern}} => 0
                _ => 1
              };
            }
            """;
        var modules = new[] { TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app) };
        var error = Assert.Single(SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(message, error.Message);
    }

    /// <summary>
    /// A success-value arm over a call that is no handling form is legal: the
    /// call is typed by its success type, read in the callee's module, so a
    /// caller's own union of the success union's name does not answer it.
    /// Each program analyses clean, compiles and answers.
    /// </summary>
    [Theory]
    [InlineData("literal", "import G.Lib", "", "Two(n)", "4 => 1", 2, 3)]
    [InlineData("bare-case-of-the-success-union", "import G.Lib", "", "TwoColor(n)", "Blue => 1", 60, 2)]
    [InlineData("qualified-case-of-the-success-union", "import G.Lib", "", "TwoColor(n)", "Color.Blue => 1", 60, 2)]
    [InlineData("destructure-of-the-success-shape", "import G.Lib", "", "TwoR(n)", "R { N: 4 } => 1", 2, 3)]
    [InlineData("option-case", "import G.Lib", "", "TwoMaybe(n)", "Some(3) => 1", 3, 2)]
    [InlineData("a-local-union-named-like-the-success-union", "import G.Lib { TwoColor, E, Late }",
        "\n/// A colour of this module.\nunion Color {\n  Red\n  Green\n}\n", "TwoColor(n)", "Blue => 1", 60, 2)]
    public void ASuccessValueArm_OverACallWithNoHandlingForm_IsCleanAndAnswers(
        string id, string import, string declarations, string subject, string arm, long matched, long other)
    {
        var app = $$"""
            module G.App

            {{import}}
            {{declarations}}
            /// The host.
            pure Host(n: Integer): Integer
              rejects E | Late
              verify "answers" {
                ({{matched}}) == 1
                ({{other}}) == 0
              }
            {
              return match {{subject}} {
                {{arm}}
                _ => 0
              };
            }
            """;
        var modules = new[] { TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app) };
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0, $"{id}: semantic analysis reported errors:\n" + string.Join(
            Environment.NewLine, errors.Select(d => $"  {d.Code} {d.Location}: {d.Message}")));
        var host = Load(modules, id);
        Assert.Equal([1L, 0L], new[] { matched, other }.Select(input => Unwrap(host.Invoke(null, [input]))).ToArray());
    }

    /// <summary>
    /// A match over a call that is no handling form reads the same in a module
    /// whatever else the module holds: an unrelated function with a handling
    /// form beside it changes none of its diagnostics.
    /// </summary>
    [Theory]
    [InlineData("Color.Red => 1\n    Color.Blue => 2", "")]
    [InlineData("E.Zero => 0\n    Color.Red => 1\n    Color.Blue => 2", "TRULIC2098")]
    public void AMatchOverACallWithNoHandlingForm_ReadsTheSameBesideAHandlingForm(string arms, string error)
    {
        var host = $$"""
            module G.App

            import G.Lib

            /// Matches a several-owner call.
            pure C(x: Integer): Integer
              rejects E | Late
              verify "reads" {
                (2) == 1
                (100) rejects Late.Slow
              }
            {
              return match TwoColor(x) {
                {{arms}}
              };
            }
            """;
        const string HandlingForm = """


            /// Marks the module with a handling form.
            pure M(x: Integer): Integer
              verify "handles" {
                (2) == 4
                (0) == 0
                (-1) == 1
              }
            {
              return match One(x) {
                Zero => 0
                Bad(w) => 1
                v => v
              };
            }
            """;
        var cutoff = host.Split('\n').Length;
        string[] Read(string source) => SemanticAnalyzer
            .Analyze([TrulicParser.Parse(LibrarySource), TrulicParser.Parse(source)])
            .ModuleDiagnostics
            .Where(d => d.ModuleName == "G.App" && d.Diagnostic.Location is { } at && at.Line <= cutoff)
            .Select(d => $"{d.Diagnostic.Code} {d.Diagnostic.Location}: {d.Diagnostic.Message}")
            .OrderBy(text => text, StringComparer.Ordinal)
            .ToArray();
        var alone = Read(host);
        Assert.Equal(alone, Read(host + HandlingForm));
        Assert.Equal(error.Length == 0 ? [] : [error], alone.Select(text => text.Split(' ')[0]).ToArray());
    }

    /// <summary>
    /// TRULIC2028 tells the author to handle the rejection in a match only
    /// where a match can: over a call that is no handling form, it names the
    /// limit and the caller's clause as the remedy.
    /// </summary>
    [Theory]
    [InlineData("Two",
        "Function 'Host' rejects 'Late' but calls 'Two' which rejects 'E | Late'; a match does not handle a call whose rejects clause names more than one owner, so 'Host' must declare each rejection of 'Two'",
        "'Host' does not declare E.Zero, E.Bad. Add each to the rejects clause.")]
    [InlineData("Both",
        "Function 'Host' rejects 'Late' but calls 'Both' which rejects 'E'; a match does not handle a call that also emits, so 'Host' must declare each rejection of 'Both'",
        "'Host' does not declare E.Zero, E.Bad. Add each to the rejects clause.")]
    [InlineData("One",
        "Function 'Host' rejects 'Late' but calls 'One' which rejects 'E'; use match to handle the rejection",
        "'Host' does not declare E.Zero, E.Bad. Handle each in a match, or add it to the rejects clause.")]
    public void AnIncompatibleCall_NamesTheRemedyThatApplies(string callee, string message, string help)
    {
        var app = $$"""
            module G.App

            import G.Lib

            /// The host.
            pure Host(n: Integer): Integer
              rejects Late
              verify "answers" {
                (2) == 4
              }
            {
              return {{callee}}(n) + 0;
            }
            """;
        var modules = new[] { TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app) };
        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze(modules).Diagnostics, d => d.Code == "TRULIC2028");
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(help, diagnostic.Help);
    }

    /// <summary>The success value of a host that returns a <c>Result</c>.</summary>
    private static long Unwrap(object? result) => result switch
    {
        long value => value,
        not null when result.GetType().GetProperty("IsOk") is { } isOk && (bool)isOk.GetValue(result)! =>
            (long)result.GetType().GetProperty("Value")!.GetValue(result)!,
        _ => throw new InvalidOperationException($"the host did not answer with a value: {result}"),
    };

    private static MethodInfo Load(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules, string what)
    {
        var emitted = CodeGenPipeline.EmitProject(modules, ["Lib.trulic", "App.trulic"], config: null).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        var roslyn = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(roslyn.Count == 0, $"{what}: the emitted project does not compile:\n" + string.Join(
            Environment.NewLine, roslyn.Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));
        using var pe = new MemoryStream();
        Assert.True(compilation.Emit(pe).Success, $"{what}: emit failed");
        return Assembly.Load(pe.ToArray()).GetType("G.App.AppFunctions")!
            .GetMethod("Host", BindingFlags.Public | BindingFlags.Static)!;
    }
}
