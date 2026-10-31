using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The pattern grammar (#1241, D16) crossed with every kind of subject, at the
/// top of an arm and in a payload. Every arm form the grammar has (the
/// wildcard, a literal, a comparison, a name that binds, a case, a case that
/// binds, a case with a payload, a destructure with no head, and a guard) is
/// written over every subject kind (a scalar, an alias, a shape, a union, an
/// enum, an <c>Option</c>, a union of types and a call that rejects). Each
/// cell compiles and runs: the arm returns 1 for the value it matches and the
/// fallback returns 0 for the other, or 1 for both where the form matches
/// every value.
/// <para>
/// The cells are the cross of the three axes. <see cref="GrammarOmissionOf"/>
/// names each cell the language cannot write, with the reason; nothing is left
/// out in silence. A payload cell matches the subject's value inside a
/// <c>Some</c>: the subject is an <c>Option</c> of the kind, and the form is
/// written as <c>Some(form)</c>.
/// </para>
/// </summary>
public sealed partial class PatternPositionGridTests
{
    /// <summary>The arm forms of the pattern grammar (§4.7.6).</summary>
    [AxisWithNoOwner(
        "the forms are the productions of the pattern grammar the language reference writes in "
        + "§4.7.6, and no compiler type lists them: a form is a node kind AND a spelling (a name "
        + "that binds and a case are both a bare name, told apart by case; a guard is any form "
        + "with `when`), so the AST's node kinds would hand back a different population")]
    private enum ArmForm
    {
        Wildcard,
        Literal,
        Comparison,
        Binding,
        Case,
        CaseWithBinding,
        CaseWithPayload,
        Destructure,
        Guard,
    }

    /// <summary>Where a form is written: the top of an arm, or a payload.</summary>
    [AxisWithNoOwner(
        "the two places a form can stand are the grammar's, top of arm and inside a payload; the "
        + "per-position walk (PatternPositionGridTests.Position) crosses the payload positions "
        + "one by one, and this grid asks only whether each form reads the same at either place")]
    private enum GrammarPosition
    {
        Top,
        Payload,
    }

    /// <summary>One subject kind: the type of the subject, the subject
    /// expression over the parameter <c>n</c>, and the spelling of each form
    /// it can take with an input the form matches, an input it does not, and
    /// what the arm gives for the second (1 where the form matches every
    /// value, else the fallback's 0).</summary>
    private sealed record GrammarKind(
        string Name,
        string Type,
        string Subject,
        IReadOnlyDictionary<ArmForm, GrammarForm> Forms,
        bool CallSubject = false);

    private sealed record GrammarForm(string Pattern, string Match, string Miss, int MissResult = 0, string? Guard = null);

    private const string GrammarDeclarations = """
        type Cents: Integer

        shape Point {
          X: Integer
          Y: Integer
        }

        union Status {
          Online
          Gone(Since: Integer)
        }

        enum Color {
          Red
          Blue
        }

        shape Card {
          Number: Integer
        }

        shape Invoice {
          Total: Integer
        }

        union Pay(Card, Invoice)

        error MathError {
          DivideByZero
          Bad(Why: String)
        }

        pure Predecessor(n: Integer): Integer
          rejects MathError
          check n != 0 rejects MathError.DivideByZero
          check n >= 0 rejects MathError.Bad("negative")
          verify "counts down" {
            (4) == 3
            (0) rejects MathError.DivideByZero
            (-2) rejects MathError.Bad
          }
        {
          return n - 1;
        }
        """;

    private static Dictionary<ArmForm, GrammarForm> Ordered(string match, string miss) => new()
    {
        [ArmForm.Wildcard] = new("_", match, miss, 1),
        [ArmForm.Literal] = new("5", match, miss),
        [ArmForm.Comparison] = new("> 0", match, miss),
        [ArmForm.Binding] = new("x", match, miss, 1),
        [ArmForm.Guard] = new("x", match, miss, Guard: "x > 0"),
    };

    private static readonly GrammarKind[] GrammarKinds =
    [
        new("scalar", "Integer", "n", Ordered("5", "-1")),
        new("alias", "Cents", "n", Ordered("5", "-1")),
        new("shape", "Point", "n", new Dictionary<ArmForm, GrammarForm>
        {
            [ArmForm.Wildcard] = new("_", "Point { X: 5, Y: 1 }", "Point { X: -1, Y: 1 }", 1),
            [ArmForm.Binding] = new("p", "Point { X: 5, Y: 1 }", "Point { X: -1, Y: 1 }", 1),
            [ArmForm.Destructure] = new("{ X: 5, Y: _ }", "Point { X: 5, Y: 1 }", "Point { X: -1, Y: 1 }"),
            [ArmForm.Guard] = new("p", "Point { X: 5, Y: 1 }", "Point { X: -1, Y: 1 }", Guard: "p.X > 0"),
        }),
        new("union", "Status", "n", new Dictionary<ArmForm, GrammarForm>
        {
            [ArmForm.Wildcard] = new("_", "Status.Gone(5)", "Status.Online", 1),
            [ArmForm.Binding] = new("s", "Status.Gone(5)", "Status.Online", 1),
            [ArmForm.Case] = new("Gone", "Status.Gone(5)", "Status.Online"),
            [ArmForm.CaseWithBinding] = new("Gone a", "Status.Gone(5)", "Status.Online"),
            [ArmForm.CaseWithPayload] = new("Gone(5)", "Status.Gone(5)", "Status.Gone(4)"),
            [ArmForm.Guard] = new("s", "Status.Gone(5)", "Status.Online", Guard: "s != Status.Online"),
        }),
        new("enum", "Color", "n", new Dictionary<ArmForm, GrammarForm>
        {
            [ArmForm.Wildcard] = new("_", "Color.Red", "Color.Blue", 1),
            [ArmForm.Binding] = new("c", "Color.Red", "Color.Blue", 1),
            [ArmForm.Case] = new("Red", "Color.Red", "Color.Blue"),
            [ArmForm.CaseWithBinding] = new("Red c", "Color.Red", "Color.Blue"),
            [ArmForm.Guard] = new("c", "Color.Red", "Color.Blue", Guard: "c == Color.Red"),
        }),
        new("option", "Option<Integer>", "n", new Dictionary<ArmForm, GrammarForm>
        {
            [ArmForm.Wildcard] = new("_", "Some(5)", "None", 1),
            [ArmForm.Binding] = new("o", "Some(5)", "None", 1),
            [ArmForm.Case] = new("None", "None", "Some(5)"),
            [ArmForm.CaseWithBinding] = new("Some s", "Some(5)", "None"),
            [ArmForm.CaseWithPayload] = new("Some(5)", "Some(5)", "Some(4)"),
            [ArmForm.Guard] = new("o", "Some(5)", "None", Guard: "o != None"),
        }),
        new("type union", "Pay", "n", new Dictionary<ArmForm, GrammarForm>
        {
            [ArmForm.Wildcard] = new("_", "Card { Number: 5 }", "Invoice { Total: 1 }", 1),
            [ArmForm.Binding] = new("p", "Card { Number: 5 }", "Invoice { Total: 1 }", 1),
            [ArmForm.Case] = new("Card", "Card { Number: 5 }", "Invoice { Total: 1 }"),
            [ArmForm.CaseWithBinding] = new("Card c", "Card { Number: 5 }", "Invoice { Total: 1 }"),
            [ArmForm.CaseWithPayload] = new("Card { Number: 5 }", "Card { Number: 5 }", "Card { Number: 4 }"),
            [ArmForm.Guard] = new("p", "Card { Number: 5 }", "Invoice { Total: 1 }", Guard: "p != Pay.Invoice(Invoice { Total: 1 })"),
        }),
        new("rejecting call", "Integer", "Predecessor(n)", new Dictionary<ArmForm, GrammarForm>
        {
            [ArmForm.Wildcard] = new("_", "4", "0", 1),
            [ArmForm.Literal] = new("3", "4", "5"),
            [ArmForm.Comparison] = new("> 2", "4", "2"),
            [ArmForm.Binding] = new("v", "4", "0"),
            [ArmForm.Case] = new("DivideByZero", "0", "4"),
            [ArmForm.CaseWithBinding] = new("DivideByZero d", "0", "4"),
            [ArmForm.CaseWithPayload] = new("Bad(why)", "-2", "4"),
            [ArmForm.Guard] = new("v", "4", "2", Guard: "v > 2"),
        },
            CallSubject: true),
    ];

    /// <summary>Why a cell cannot be written, or null when it can.</summary>
    private static string? GrammarOmissionOf(GrammarKind kind, ArmForm form, GrammarPosition position)
    {
        if (position == GrammarPosition.Payload && kind.CallSubject)
            return "a call is no value a payload holds";
        if (kind.Forms.ContainsKey(form))
            return null;
        return form switch
        {
            ArmForm.Literal or ArmForm.Comparison => $"a {kind.Name} is no ordered scalar",
            ArmForm.Case or ArmForm.CaseWithBinding => $"a {kind.Name} declares no cases",
            ArmForm.CaseWithPayload when kind.Name == "enum" => "an enum member carries no payload",
            ArmForm.CaseWithPayload => $"a {kind.Name} declares no cases",
            ArmForm.Destructure => $"a {kind.Name} is no shape to destructure",
            _ => throw new InvalidOperationException($"no reason for {kind.Name} {form}"),
        };
    }

    public static TheoryData<string, string, string> GrammarCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var kind in GrammarKinds)
            foreach (var form in Enum.GetValues<ArmForm>())
                foreach (var position in Enum.GetValues<GrammarPosition>())
                    if (GrammarOmissionOf(kind, form, position) is null)
                        data.Add(kind.Name, form.ToString(), position.ToString());
        return data;
    }

    /// <summary>The axes are complete: every form is written over at least
    /// one kind at each position, every kind takes the wildcard and a binding
    /// at the top, and the cells are the cross less the named omissions.</summary>
    [Fact]
    public void TheGrammarGrid_IsTheCrossOfItsAxesLessTheNamedOmissions()
    {
        var all = GrammarKinds.Length * Enum.GetValues<ArmForm>().Length * Enum.GetValues<GrammarPosition>().Length;
        var omitted = GrammarKinds.Sum(kind => Enum.GetValues<ArmForm>().Sum(form =>
            Enum.GetValues<GrammarPosition>().Count(position => GrammarOmissionOf(kind, form, position) is not null)));
        Assert.Equal(all - omitted, GrammarCells().Count);
        foreach (var form in Enum.GetValues<ArmForm>())
            foreach (var position in Enum.GetValues<GrammarPosition>())
                Assert.Contains(GrammarKinds, kind => GrammarOmissionOf(kind, form, position) is null);
        Assert.All(GrammarKinds, kind => Assert.True(
            kind.Forms.ContainsKey(ArmForm.Wildcard) && kind.Forms.ContainsKey(ArmForm.Binding)));
        Assert.Equal(
            ["alias", "enum", "option", "rejecting call", "scalar", "shape", "type union", "union"],
            GrammarKinds.Select(kind => kind.Name).OrderBy(name => name, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(GrammarCells))]
    public void EveryArmForm_OverEveryKind_CompilesAndRuns(string kindName, string formName, string positionName)
    {
        var kind = GrammarKinds.Single(k => k.Name == kindName);
        var form = Enum.Parse<ArmForm>(formName);
        var payload = Enum.Parse<GrammarPosition>(positionName) == GrammarPosition.Payload;
        var cell = kind.Forms[form];

        var type = payload ? $"Option<{kind.Type}>" : kind.Type;
        var arm = (payload ? $"Some({cell.Pattern})" : cell.Pattern)
            + (cell.Guard is null ? "" : $" when {cell.Guard}");
        // A form that matches every value at the top closes the match: no
        // fallback follows it, which would be unreachable. In a payload it
        // leaves `None` to the fallback.
        var fallback = cell.MissResult == 1 && !payload ? "" : "\n    _ => 0";
        string Input(string value) => payload ? $"Some({value})" : value;
        var verify =
            $"({Input(cell.Match)}) == 1\n    "
            + $"({Input(cell.Miss)}) == {cell.MissResult}";
        // A form that matches every payload leaves the fallback only `None`,
        // whose arm owes a row of its own (#302).
        var noneRow = payload && cell.MissResult == 1;
        if (noneRow)
            verify += "\n    (None) == 0";
        var source = $$"""
            module Test.Grammar

            {{GrammarDeclarations}}

            pure F(n: {{type}}): Integer
              verify "matches" {
                {{verify}}
              }
            {
              return match {{kind.Subject}} {
                {{arm}} => 1{{fallback}}
              };
            }
            """;

        File.WriteAllText(Path.Combine(_root, "Grammar.trulic"), source.ReplaceLineEndings("\n"));
        var run = VerifyRunner.Run(_root);

        Assert.True(run.Diagnostics.Count == 0,
            source + "\n" + string.Join("\n", run.Diagnostics.Select(d => $"{d.Code} {d.Message}")));
        var rows = run.Results.Where(row => row.Claim == ModuleVcClaim.None && row.EntryName.StartsWith("F_", StringComparison.Ordinal)).ToList();
        Assert.Equal(noneRow ? 3 : 2, rows.Count);
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
    }
}
