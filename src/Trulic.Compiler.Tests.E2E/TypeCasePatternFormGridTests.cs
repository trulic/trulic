using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A type case holds one value of its type (language reference §3.5.3). A
/// pattern names it as it names every case: <c>Box b</c> binds the value,
/// <c>Box { … }</c> and the qualified <c>Hold.Box { … }</c> match its fields,
/// and <c>Box b when …</c> tests it. A type case has no positional pattern, so
/// <c>Box(…)</c> is <c>TRULIC2096</c> at the pattern, wherever the pattern
/// stands. The emitter wrote such a pattern as the bare case and dropped its
/// payload, so <c>Box(Inner { A: 1 })</c> matched every box.
/// <para>
/// The FORM axis is every spelling of a case pattern over a type case: four
/// positional ones and five legal ones. The POSITION axis is where the
/// pattern stands: the top of an arm, a variant payload, a record field, an
/// <c>Option</c> payload and a table cell. The UNION axis is a union of type
/// cases, one that mixes them with an inline case, and one that another module
/// declares. A positional cell is one <c>TRULIC2096</c> with its exact
/// message. A legal cell compiles and answers each input: a box whose
/// <c>In.A</c> is 1, a box whose <c>In.A</c> is 7, and the other case. The
/// box with 7 is the control a dropped payload fails: every form that tests
/// <c>In.A</c> answers 0 for it.
/// </para>
/// <para>
/// The three axes are hand-kept: nothing enumerates the positions a pattern
/// holds or the spellings of a case, so a missing one is a cell no test runs.
/// A guard is no table cell's (a row has no <c>when</c>), so the table
/// position takes the four other legal forms.
/// </para>
/// </summary>
public class TypeCasePatternFormGridTests
{
    /// <summary>A pattern form: its spelling (<c>{0}</c> is the qualifier the
    /// union takes), whether it is refused, and the answer for a box whose
    /// <c>In.A</c> is 7.</summary>
    public sealed record Form(
        string Id, string Pattern, bool Positional, int AnswerFor7 = 0, string Binder = "b", string? Guard = null);

    /// <summary>A position: the parameter type, the arm around the pattern,
    /// and the input around a value of the union.</summary>
    public sealed record Position(string Id, string Parameter, string Arm, string Input, bool Table = false);

    /// <summary>A union kind: its declaration, the module that holds it, and
    /// the qualifier a case takes.</summary>
    public sealed record UnionKind(string Id, string Union, bool Imported);

    private static readonly Form[] Forms =
    [
        new("positional-record", "Box(Inner { A: 1 })", Positional: true),
        new("positional-binder", "Box(i)", Positional: true, Binder: "i"),
        new("qualified-positional", "Hold.Box(i)", Positional: true, Binder: "i"),
        new("positional-two", "Box(i, j)", Positional: true),
        new("bound", "Box b", Positional: false, AnswerFor7: 1),
        new("record-path", "Box { In.A: 1 }", Positional: false),
        new("qualified-record", "Hold.Box { In.A: 1 }", Positional: false),
        new("qualified-bound-record", "Hold.Box b { In: { A: 1 } }", Positional: false),
        new("guard", "Box b", Positional: false, Guard: "b.In.A == 1"),
    ];

    private static readonly Position[] Positions =
    [
        new("top", "Hold", "{0}", "{0}"),
        new("payload", "Wrap", "Held({0})", "Wrap.Held({0})"),
        new("field", "Rec", "Rec {{ H: {0} }}", "Rec {{ H: {0} }}"),
        new("option", "Option<Hold>", "Some({0})", "Some({0})"),
        new("table", "Hold", "{0}", "{0}", Table: true),
    ];

    private static readonly UnionKind[] Unions =
    [
        new("type-cases", "union Hold(Box, Other)", Imported: false),
        new("mixed", "union Hold(Box, Other) {\n  Cash(Amount: Integer)\n}", Imported: false),
        new("imported", "union Hold(Box, Other)", Imported: true),
    ];

    private const string Records = """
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
        """;

    private static IReadOnlyList<string> Sources(UnionKind union, string functions)
    {
        var holders = """
            /// Wrap.
            union Wrap {
              Held(H: Hold)
              Empty
            }

            /// Rec.
            shape Rec {
              H: Hold
            }
            """;
        if (!union.Imported)
            return [$"module K.Forms\n\n{Records}\n\n/// Hold.\n{union.Union}\n\n{holders}\n\n{functions}\n"];
        return
        [
            $"module K.Lib\n\n{Records}\n\n/// Hold.\n{union.Union}\n",
            $"module K.Forms\n\nimport K.Lib\n\n{holders}\n\n{functions}\n",
        ];
    }

    private static string Function(string name, Position position, string pattern, string rows, string? guard = null)
    {
        var arm = string.Format(position.Arm, pattern) + (guard is null ? "" : $" when {guard}");
        var body = position.Table
            ? $"table (x) {{\n    ({arm}) => 1\n    (_) => 0\n  }}"
            : $"match x {{\n    {arm} => 1\n    _ => 0\n  }}";
        return $$"""
            /// {{name}}.
            pure {{name}}(x: {{position.Parameter}}): Integer{{rows}}
            {
              return {{body}};
            }
            """;
    }

    private static string Input(Position position, string value) => string.Format(position.Input, value);

    /// <summary>The message a positional pattern on a type case takes.</summary>
    private static string Refusal(Form form)
    {
        var head = form.Pattern[..form.Pattern.IndexOf('(')];
        return $"`{head}` is a type case of `Hold`, and a type case has no positional pattern; "
            + $"write `{head} {form.Binder}` to bind its value, `{head} {{ … }}` to match its fields, "
            + $"or `{head} {form.Binder} when …` to test it";
    }

    public static IEnumerable<object[]> RefusedCells() =>
        from form in Forms
        where form.Positional
        from position in Positions
        from union in Unions
        select new object[] { form.Id, position.Id, union.Id };

    public static IEnumerable<object[]> LegalCells() =>
        from position in Positions
        from union in Unions
        select new object[] { position.Id, union.Id };

    [Theory]
    [MemberData(nameof(RefusedCells))]
    public void APositionalPatternOnATypeCase_IsOneRefusal(string formId, string positionId, string unionId)
    {
        var form = Forms.Single(f => f.Id == formId);
        var position = Positions.Single(p => p.Id == positionId);
        var union = Unions.Single(u => u.Id == unionId);
        var analysis = SemanticAnalyzer.Analyze(
            [.. Sources(union, Function("F", position, form.Pattern, "")).Select(TrulicParser.Parse)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code} {d.Message}")
            .ToList();
        Assert.Equal([$"TRULIC2096 {Refusal(form)}"], errors);
    }

    /// <summary>
    /// The arm is read as the <c>Box i</c> the refusal names, so its body is
    /// checked as that: a field of the box and the box as a value add
    /// nothing, and a field the box does not declare is refused as it would
    /// be under <c>Box i</c>. The refusal stands beside that error, which
    /// cannot hide it.
    /// </summary>
    [Theory]
    [InlineData("i.In.A", "")]
    [InlineData("Take(i)", "")]
    [InlineData("i.A", "TRULIC2123 Member 'A' is not declared for this value")]
    public void ABodyReadOfAPositionalName_IsReadAsTheBoundCase(string body, string alsoReported)
    {
        var functions = $$"""
            /// Take.
            pure Take(b: Box): Integer {
              return b.In.A;
            }

            /// F.
            pure F(x: Hold): Integer {
              return match x {
                Box(i) => {{body}}
                _ => 0
              };
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([.. Sources(Unions[0], functions).Select(TrulicParser.Parse)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code} {d.Message}")
            .ToList();
        string[] expected = alsoReported.Length == 0
            ? [$"TRULIC2096 {Refusal(Forms.Single(f => f.Id == "positional-binder"))}"]
            : [$"TRULIC2096 {Refusal(Forms.Single(f => f.Id == "positional-binder"))}", alsoReported];
        Assert.Equal(expected.Order(StringComparer.Ordinal), errors.Order(StringComparer.Ordinal));
    }

    /// <summary>Every legal form at one position over one union kind, one
    /// function each, compiled together; each row's name carries its
    /// form.</summary>
    [Theory]
    [MemberData(nameof(LegalCells))]
    public void ALegalForm_CompilesAndAnswersEachInput(string positionId, string unionId)
    {
        var position = Positions.Single(p => p.Id == positionId);
        var union = Unions.Single(u => u.Id == unionId);
        var forms = Forms.Where(f => !f.Positional && !(position.Table && f.Id == "guard")).ToList();
        static string NameOf(Form form) =>
            "F" + string.Concat(form.Id.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
        var functions = string.Join("\n\n", forms.Select(form =>
        {
            var name = NameOf(form);
            var rows = $$"""

                  verify "rows" {
                    ({{Input(position, "Box { In: Inner { A: 1 } }")}}) == 1
                    ({{Input(position, "Box { In: Inner { A: 7 } }")}}) == {{form.AnswerFor7}}
                    ({{Input(position, "Other { Z: 3 }")}}) == 0
                  }
                """;
            return Function(name, position, form.Pattern, rows, form.Guard);
        }));
        Assert.Equal(
            forms.SelectMany(form => Enumerable.Range(1, 3).Select(row => $"{NameOf(form)}_rows_Case{row}: Pass")),
            ListSlotElementGridTests.RunRows(Sources(union, functions), withActual: true, fullNames: true));
    }

    /// <summary>
    /// A construction builds a type case from a value of its type, bare or
    /// as <c>Hold.Box(value)</c> (§3.5.3). The case declares no field of its
    /// own, so <c>Hold.Box { In: i }</c> is <c>TRULIC2070</c>, once, with a
    /// message that names the case's type and both spellings that build it.
    /// Each position holds the value at a slot of the union.
    /// </summary>
    [Theory]
    [InlineData("return", "Hold", "return {0};")]
    [InlineData("let", "Hold", "let h: Hold = {0};\n  return h;")]
    [InlineData("argument", "Hold", "return Take({0});")]
    [InlineData("field", "Rec", "return Rec {{ H: {0} }};")]
    [InlineData("payload", "Wrap", "return Wrap.Held({0});")]
    public void ATypeCaseBuiltByFields_IsOneRefusal(string id, string result, string body)
    {
        var functions = $$"""
            /// Take.
            pure Take(h: Hold): Hold {
              return h;
            }

            /// Build.
            pure Build(i: Inner): {{result}} {
              {{string.Format(body, "Hold.Box { In: i }")}}
            }
            """;
        var analysis = SemanticAnalyzer.Analyze(
            [.. Sources(Unions[0], functions).Select(TrulicParser.Parse)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code} {d.Message}")
            .ToList();
        Assert.True(errors.SequenceEqual(
            ["TRULIC2070 `Hold.Box` is a type case, which holds one value of type `Box` and declares no field of its own; "
             + "build that value and write it alone, or as `Hold.Box(value)`"]),
            $"{id}: {string.Join("\n", errors)}");
    }

    /// <summary>The two spellings the refusal names build the case, and a
    /// pattern over the result reads its fields.</summary>
    [Fact]
    public void TheSpellingsTheConstructionRefusalNames_Compile()
    {
        var functions = """
            /// Qualified.
            pure Qualified(i: Inner): Integer
              verify "qualified" {
                (Inner { A: 1 }) == 1
                (Inner { A: 7 }) == 0
              }
            {
              let h: Hold = Hold.Box(Box { In: i });
              return match h {
                Hold.Box { In.A: 1 } => 1
                _ => 0
              };
            }

            /// Bare.
            pure Bare(i: Inner): Integer
              verify "bare" {
                (Inner { A: 1 }) == 1
                (Inner { A: 7 }) == 0
              }
            {
              let h: Hold = Box { In: i };
              return match h {
                Box { In.A: 1 } => 1
                _ => 0
              };
            }
            """;
        Assert.Equal(
            ["Qualified_qualified_Case1: Pass", "Qualified_qualified_Case2: Pass", "Bare_bare_Case1: Pass", "Bare_bare_Case2: Pass"],
            ListSlotElementGridTests.RunRows(Sources(Unions[0], functions), withActual: true, fullNames: true));
    }
}
