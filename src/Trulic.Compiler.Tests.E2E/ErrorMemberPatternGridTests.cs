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
/// The SUBJECT axis holds the two calls that are no handling form (§4.2): a
/// callee whose clause names several owners and a callee that also emits.
/// Their rejection propagates, so the arms see the success value. Beside them
/// stand a plain number, a record, another union, and the positions nested in
/// a record field and an <c>Option</c> payload. Three controls hold the member:
/// an error value, the handling form of a one-owner callee, and a record field
/// of the error's type. The SPELLING axis is every way a pattern names a
/// member. A control cell analyses clean, compiles and answers; every other
/// cell is refused with one error at the pattern.
/// </para>
/// <para>
/// Both axes are hand-kept and nothing crosses them: no owner enumerates the
/// positions a pattern holds or the ways a member can be spelled, so a
/// position or a spelling missing here is a cell no test runs.
/// </para>
/// </summary>
public class ErrorMemberPatternGridTests
{
    /// <summary>A match subject. <c>Wrap</c> places the spelling at its
    /// position, <c>Clause</c> is the host's own rejects clause, and
    /// <c>Union</c> says whether the position is a union without the member
    /// (else it has no variants). A control's answers are for the inputs 0, -1
    /// and 2, as (names Zero, names Bad) pairs.</summary>
    public sealed record Subject(
        string Id,
        string Expression,
        string Wrap,
        string Clause,
        string Rows,
        bool Union = false,
        Func<bool, bool, int[]>? Answers = null);

    private static readonly Subject[] Subjects =
    [
        new("several-owner-call", "Two(n)", "{0}", "\n  rejects E | Late", "    (2) == 0"),
        new("several-owner-call-of-a-union", "TwoColor(n)", "{0}", "\n  rejects E | Late", "    (2) == 0", Union: true),
        new("emitting-call", "Both(n)", "{0}", "\n  rejects E", "    (2) == 0 emits [Ping.Pinged { N: 2 }]"),
        new("integer", "n", "{0}", "", "    (2) == 0"),
        new("record", "Box(n)", "{0}", "", "    (2) == 0"),
        new("union-without-the-member", "Paint(n)", "{0}", "", "    (2) == 0", Union: true),
        new("record-field", "Box(n)", "R {{ N: {0} }}", "", "    (2) == 0"),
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
        new("qualified-and-bound", "import G.Lib", "E.Zero z", NamesZero: true),
        new("bare-payload", "import G.Lib", "Bad(w)", NamesZero: false),
        new("qualified-payload", "import G.Lib", "E.Bad(w)", NamesZero: false),
        new("aliased-payload", "import G.Lib as L", "L.E.Bad(w)", NamesZero: false),
        new("qualified-named-payload", "import G.Lib", "E.Bad { Why: w }", NamesZero: false),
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
            (0) rejects E.Zero
            (-1) rejects E.Bad
            (100) rejects Late.Slow
          }
        {
          return Color.Red;
        }

        /// Pings and doubles a number.
        pure Both(a: Integer): Integer
          rejects E
          verify "pings" {
            (2) == 4 emits [Ping.Pinged { N: 2 }]
            (0) rejects E.Zero
          }
        {
          emit Ping.Pinged { N: a };
          if (a == 0) {
            reject E.Zero;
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
        var rows = subject.Answers is { } answers
            ? string.Join("\n", answers(spelling.NamesZero, !spelling.NamesZero)
                .Zip(["0", "-1", "2"], (answer, input) => $"    ({input}) == {answer}"))
            : subject.Rows;
        return $$"""
            module G.App

            {{spelling.Import}}

            /// The host.
            pure Host(n: Integer): Integer{{subject.Clause}}
              verify "answers" {
            {{rows}}
              }
            {
              return match {{subject.Expression}} {
                {{Pattern(subject, spelling)}} => 1
                _ => 0
              };
            }
            """;
    }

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

        var error = Assert.Single(errors);
        Assert.True(error.Code == expected, $"{what}: {error.Code} {error.Location}: {error.Message}");
        var lines = app.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(Pattern(subject, spelling) + " => 1", StringComparison.Ordinal));
        Assert.Equal(
            new SourceLocationText(line + 1, lines[line].IndexOf(spelling.Text, StringComparison.Ordinal) + 1),
            new SourceLocationText(error.Location!.Line, error.Location.Column));
        Assert.Contains(
            expected == "TRULIC2131" ? $"Pattern '{spelling.Head}' is not a variant of " : $"Pattern '{spelling.Member}' is a variant of 'E'",
            error.Message, StringComparison.Ordinal);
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
            new Dictionary<string, int> { ["clean"] = 30, ["TRULIC2098"] = 38, ["TRULIC2131"] = 42 },
            outcomes);
    }

    /// <summary>
    /// TRULIC2028 tells the author to handle the rejection in a match only
    /// where a match can: over a call that is no handling form, it names the
    /// limit and the caller's clause as the remedy.
    /// </summary>
    [Theory]
    [InlineData("Two",
        "Function 'Host' rejects 'Late' but calls 'Two' which rejects 'E | Late'; a match does not handle a call whose rejects clause names more than one owner, so 'Host' must declare each rejection the call can raise",
        "'Host' does not declare E.Zero, E.Bad. Add each to the rejects clause.")]
    [InlineData("Both",
        "Function 'Host' rejects 'Late' but calls 'Both' which rejects 'E'; a match does not handle a call that also emits, so 'Host' must declare each rejection the call can raise",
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

    private static MethodInfo Load(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules, string what)
    {
        var emitted = CodeGenPipeline.EmitProject(modules, ["Lib.trulic", "App.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "ErrorMemberPattern_" + Guid.NewGuid().ToString("N"),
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
        return Assembly.Load(pe.ToArray()).GetType("G.App.AppFunctions")!
            .GetMethod("Host", BindingFlags.Public | BindingFlags.Static)!;
    }
}
