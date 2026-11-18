using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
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
/// The FORM axis is every spelling of a case pattern over a type case: six
/// positional ones (a name before the payload, <c>Box b(i)</c>, and a generic
/// case's <c>Pair&lt;Integer&gt; p(i)</c> among them) and thirteen legal ones.
/// A case written with its type arguments matches its fields as any type case
/// does, qualified or not (<c>Pair&lt;Integer&gt; { V: 4 }</c>,
/// <c>Hold.Pair&lt;Integer&gt; { V: 4 }</c>), and what it binds is typed at the
/// case's instantiation: <c>Pair&lt;Integer&gt; { V: v } =&gt; v</c> answers the
/// number, <c>Pair&lt;String&gt; { V: s } =&gt; s.Length</c> the text's
/// length. The POSITION axis is where the
/// pattern stands: the top of an arm, a variant payload, a record field, an
/// <c>Option</c> payload and a table cell. The UNION axis is a union of type
/// cases, one that mixes them with an inline case, and one that another module
/// declares. A positional cell is one <c>TRULIC2096</c> with its exact
/// message. A legal cell compiles and answers each input: a box whose
/// <c>In.A</c> is 1, a box whose <c>In.A</c> is 7, the other case, a pair
/// whose <c>V</c> is 4, a pair whose <c>V</c> is 5 and a text pair whose
/// <c>V</c> is <c>"abc"</c>. The box with 7 and the pair with 5 are the
/// controls a dropped field pattern fails: every form that tests <c>In.A</c>
/// or <c>V</c> answers 0 for them. A form that reads what it binds answers
/// with it, and the other instantiation's pair is its non-matching control. <c>Pair&lt;Integer&gt; p</c>
/// is the legal control of the generic positional form.
/// </para>
/// <para>
/// The refusal is a rule of the pattern's form, not a misfit of its position,
/// so it stands in an arm or a table row that an earlier one makes
/// unreachable, beside the reachability warning.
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
        string Id, string Pattern, bool Positional, int AnswerFor7 = 0, string Binder = "b", string? Guard = null,
        string? Head = null, int AnswerFor1 = 1, int AnswerForPair = 0, int AnswerForPair5 = 0,
        string Body = "1", int AnswerForText = 0)
    {
        /// <summary>The case the pattern names, as written.</summary>
        public string CaseHead => Head ?? Pattern[..Pattern.IndexOf('(')];

        /// <summary>The pattern that binds the case whole: an arm after it is
        /// unreachable.</summary>
        public string Bound => CaseHead == "Box" ? "Box b" : $"{CaseHead} p";
    }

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
        new("bound-positional", "Box b(i)", Positional: true, Head: "Box"),
        new("generic-bound-positional", "Pair<Integer> p(i)", Positional: true, Binder: "p", Head: "Pair<Integer>"),
        new("bound", "Box b", Positional: false, AnswerFor7: 1),
        new("record-path", "Box { In.A: 1 }", Positional: false),
        new("qualified-record", "Hold.Box { In.A: 1 }", Positional: false),
        new("qualified-bound-record", "Hold.Box b { In: { A: 1 } }", Positional: false),
        new("guard", "Box b", Positional: false, Guard: "b.In.A == 1"),
        new("generic-bound", "Pair<Integer> p", Positional: false, AnswerFor1: 0, Head: "Pair<Integer>",
            AnswerForPair: 1, AnswerForPair5: 1),
        new("generic-record", "Pair<Integer> { V: 4 }", Positional: false, AnswerFor1: 0, Head: "Pair<Integer>",
            AnswerForPair: 1),
        new("generic-bound-record", "Pair<Integer> p { V: 4 }", Positional: false, AnswerFor1: 0,
            Head: "Pair<Integer>", AnswerForPair: 1),
        new("generic-field-binder", "Pair<Integer> { V: v }", Positional: false, AnswerFor1: 0,
            Head: "Pair<Integer>", Body: "v", AnswerForPair: 4, AnswerForPair5: 5),
        new("generic-bound-record-read", "Pair<Integer> p { V: 4 }", Positional: false, AnswerFor1: 0,
            Head: "Pair<Integer>", Body: "p.V", AnswerForPair: 4),
        new("generic-text-binder", "Pair<String> { V: s }", Positional: false, AnswerFor1: 0,
            Head: "Pair<String>", Body: "s.Length", AnswerForText: 3),
        new("qualified-generic-record", "Hold.Pair<Integer> { V: 4 }", Positional: false, AnswerFor1: 0,
            Head: "Hold.Pair<Integer>", AnswerForPair: 1),
        new("qualified-generic-field-binder", "Hold.Pair<Integer> { V: v }", Positional: false, AnswerFor1: 0,
            Head: "Hold.Pair<Integer>", Body: "v", AnswerForPair: 4, AnswerForPair5: 5),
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
        new("type-cases", "union Hold(Box, Other, Pair<Integer>, Pair<String>)", Imported: false),
        new("mixed", "union Hold(Box, Other, Pair<Integer>, Pair<String>) {\n  Cash(Amount: Integer)\n}", Imported: false),
        new("imported", "union Hold(Box, Other, Pair<Integer>, Pair<String>)", Imported: true),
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

        /// Pair.
        shape Pair<T> {
          V: T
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

    private static string Function(
        string name, Position position, string pattern, string rows, string? guard = null, string result = "1")
    {
        var arm = string.Format(position.Arm, pattern) + (guard is null ? "" : $" when {guard}");
        var body = position.Table
            ? $"table (x) {{\n    ({arm}) => {result}\n    (_) => 0\n  }}"
            : $"match x {{\n    {arm} => {result}\n    _ => 0\n  }}";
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
    private static string Refusal(Form form) => Refusal(form.CaseHead, form.Binder);

    private static string Refusal(string head, string binder) =>
        $"`{head}` is a type case of `Hold`, and a type case has no positional pattern; "
        + $"write `{head} {binder}` to bind its value, `{head} {{ … }}` to match its fields, "
        + $"or `{head} {binder} when …` to test it";

    private static List<string> Errors(IReadOnlyList<Diagnostic> diagnostics) =>
        [.. diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code} {d.Message}")];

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
        Assert.Equal([$"TRULIC2096 {Refusal(form)}"], Errors(analysis.Diagnostics));
    }

    /// <summary>A context that makes the positional arm unreachable, and the
    /// warning that says so.</summary>
    private static readonly (string Id, string Body, string Warning)[] DeadContexts =
    [
        ("after-bound", "match x {{\n    {1} => 1\n    {0} => 2\n    _ => 0\n  }}", "TRULIC2086"),
        ("after-wildcard", "match x {{\n    _ => 0\n    {0} => 1\n  }}", "TRULIC2049"),
        ("dead-row", "table (x) {{\n    (_) => 1\n    ({0}) => 2\n  }}", "TRULIC2013"),
        // The body of a dropped arm is checked as any other code is
        // (§3.15.12), so a match in it refuses its own positional arm.
        ("nested-in-dead-arm",
            "match x {{\n    _ => 0\n    Other o => match x {{\n      {0} => 1\n      _ => 0\n    }}\n  }}",
            "TRULIC2049"),
    ];

    public static IEnumerable<object[]> DeadCells() =>
        from form in Forms
        where form.Positional
        from context in DeadContexts
        select new object[] { form.Id, context.Id };

    /// <summary>A positional pattern in an arm or a row an earlier one makes
    /// unreachable, or in a match inside such an arm's body, is the same one
    /// refusal, beside the reachability warning: the emitter drops the arm,
    /// but the form is no less refused (§3.15.12 exempts only TRULIC2101,
    /// TRULIC2147 and TRULIC2158).</summary>
    [Theory]
    [MemberData(nameof(DeadCells))]
    public void APositionalPatternInAnUnreachableArm_IsStillOneRefusal(string formId, string contextId)
    {
        var form = Forms.Single(f => f.Id == formId);
        var context = DeadContexts.Single(c => c.Id == contextId);
        var function = $$"""
            /// F.
            pure F(x: Hold): Integer {
              return {{string.Format(context.Body, form.Pattern, form.Bound)}};
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([.. Sources(Unions[0], function).Select(TrulicParser.Parse)]);
        Assert.Equal([$"TRULIC2096 {Refusal(form)}"], Errors(analysis.Diagnostics));
        Assert.Contains(analysis.Diagnostics, d => d.Code == context.Warning);
    }

    /// <summary>
    /// The arm is read as the <c>Box i</c> the refusal names, so its body is
    /// checked as that: a field of the box and the box as a value add
    /// nothing, and a field the box does not declare is refused as it would
    /// be under <c>Box i</c>. The refusal stands beside that error, which
    /// cannot hide it. A name the refusal gives no reading (a second
    /// positional name, a name inside a nested pattern) follows from the
    /// refusal, so a body that reads it adds nothing.
    /// </summary>
    [Theory]
    [InlineData("positional-binder", "i.In.A", "")]
    [InlineData("positional-binder", "Take(i)", "")]
    [InlineData("positional-binder", "i.A", "TRULIC2123 Member 'A' is not declared for this value")]
    [InlineData("positional-two", "i.In.A + j", "")]
    [InlineData("positional-two", "j.Z", "")]
    [InlineData("bound-positional", "b.In.A", "")]
    [InlineData("generic-bound-positional", "p.V", "")]
    public void ABodyReadOfAPositionalName_IsReadAsTheBoundCase(string formId, string body, string alsoReported)
    {
        var form = Forms.Single(f => f.Id == formId);
        var functions = $$"""
            /// Take.
            pure Take(b: Box): Integer {
              return b.In.A;
            }

            /// F.
            pure F(x: Hold): Integer {
              return match x {
                {{form.Pattern}} => {{body}}
                _ => 0
              };
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([.. Sources(Unions[0], functions).Select(TrulicParser.Parse)]);
        var errors = Errors(analysis.Diagnostics);
        string[] expected = alsoReported.Length == 0
            ? [$"TRULIC2096 {Refusal(form)}"]
            : [$"TRULIC2096 {Refusal(form)}", alsoReported];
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
                    ({{Input(position, "Box { In: Inner { A: 1 } }")}}) == {{form.AnswerFor1}}
                    ({{Input(position, "Box { In: Inner { A: 7 } }")}}) == {{form.AnswerFor7}}
                    ({{Input(position, "Other { Z: 3 }")}}) == 0
                    ({{Input(position, "Pair<Integer> { V: 4 }")}}) == {{form.AnswerForPair}}
                    ({{Input(position, "Pair<Integer> { V: 5 }")}}) == {{form.AnswerForPair5}}
                    ({{Input(position, "Pair<String> { V: \"abc\" }")}}) == {{form.AnswerForText}}
                  }
                """;
            return Function(name, position, form.Pattern, rows, form.Guard, form.Body);
        }));
        Assert.Equal(
            forms.SelectMany(form => Enumerable.Range(1, 6).Select(row => $"{NameOf(form)}_rows_Case{row}: Pass")),
            ListSlotElementGridTests.RunRows(Sources(union, functions), withActual: true, fullNames: true));
    }

    /// <summary>A record pattern on a type case whose type is an alias of a
    /// record, bare or qualified by the union: its form, the row that reads
    /// what it binds, and the answers for a box whose <c>In.A</c> is 1, one
    /// whose <c>In.A</c> is 7, and the other case.</summary>
    private static readonly (string Id, string Pattern, string Body, int For1, int For7)[] AliasForms =
    [
        ("bare-binder", "BoxA { In: i }", "i.A", 1, 7),
        ("bare-path", "BoxA { In.A: 1 }", "1", 1, 0),
        ("bare-nested", "BoxA { In: { A: 1 } }", "1", 1, 0),
        ("qualified-binder", "Hold.BoxA { In: i }", "i.A", 1, 7),
        ("qualified-path", "Hold.BoxA { In.A: 1 }", "1", 1, 0),
        ("qualified-nested", "Hold.BoxA { In: { A: 1 } }", "1", 1, 0),
    ];

    /// <summary>A union whose type case is an alias of a record, declared
    /// beside the function or in another module.</summary>
    private static readonly UnionKind[] AliasUnions =
    [
        new("alias-local", "union Hold(BoxA, Other)", Imported: false),
        new("alias-imported", "union Hold(BoxA, Other)", Imported: true),
    ];

    public static IEnumerable<object[]> AliasCells() =>
        from position in Positions
        from union in AliasUnions
        select new object[] { position.Id, union.Id };

    /// <summary>
    /// A type case whose type is an alias of a record matches through the
    /// record's fields as any type case does (§3.5.3), bare or through its
    /// union: the alias holds its record, and the pattern reads the fields of
    /// that record. Each form compiles and runs; the box whose <c>In.A</c> is
    /// 7 and the other case are its non-matching controls.
    /// </summary>
    [Theory]
    [MemberData(nameof(AliasCells))]
    public void ARecordPatternOnAnAliasTypeCase_MatchesTheRecordItHolds(string positionId, string unionId)
    {
        var position = Positions.Single(p => p.Id == positionId);
        var union = AliasUnions.Single(u => u.Id == unionId);
        static string NameOf(string id) =>
            "A" + string.Concat(id.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
        var functions = string.Join("\n\n", AliasForms.Select(form =>
        {
            var rows = $$"""

                  verify "rows" {
                    ({{Input(position, "BoxA(Box { In: Inner { A: 1 } })")}}) == {{form.For1}}
                    ({{Input(position, "BoxA(Box { In: Inner { A: 7 } })")}}) == {{form.For7}}
                    ({{Input(position, "Other { Z: 3 }")}}) == 0
                  }
                """;
            return Function(NameOf(form.Id), position, form.Pattern, rows, null, form.Body);
        }));
        Assert.Equal(
            AliasForms.SelectMany(form => Enumerable.Range(1, 3).Select(row => $"{NameOf(form.Id)}_rows_Case{row}: Pass")),
            ListSlotElementGridTests.RunRows(AliasSources(union, functions), withActual: true, fullNames: true));
    }

    /// <summary>The sources of an alias cell: the records, the alias of
    /// <c>Box</c>, and the union over it, beside the functions or in a
    /// library module.</summary>
    private static IReadOnlyList<string> AliasSources(UnionKind union, string functions) =>
        Sources(union with { Union = "type BoxA: Box\n\n/// Hold.\n" + union.Union }, functions);

    /// <summary>A generic type case written through its module and its
    /// union, <c>Lib.Hold.Pair&lt;String&gt; { V: s }</c>, reads as the
    /// unqualified form does; <c>Lib.Hold.Box { In.A: 1 }</c> is its
    /// non-generic control. Each runs the legal rows.</summary>
    private static readonly Form[] ModuleQualifiedForms =
    [
        new("module-box", "Lib.Hold.Box { In.A: 1 }", Positional: false),
        new("module-text-binder", "Lib.Hold.Pair<String> { V: s }", Positional: false, AnswerFor1: 0,
            Head: "Lib.Hold.Pair<String>", Body: "s.Length", AnswerForText: 3),
        new("module-field-binder", "Lib.Hold.Pair<Integer> { V: v }", Positional: false, AnswerFor1: 0,
            Head: "Lib.Hold.Pair<Integer>", Body: "v", AnswerForPair: 4, AnswerForPair5: 5),
    ];

    public static IEnumerable<object[]> ModuleQualifiedCells() =>
        Positions.Select(position => new object[] { position.Id });

    [Theory]
    [MemberData(nameof(ModuleQualifiedCells))]
    public void AGenericCaseThroughItsModuleAndUnion_ReadsAsTheBareForm(string positionId)
    {
        var position = Positions.Single(p => p.Id == positionId);
        var union = Unions.Single(u => u.Id == "imported");
        static string NameOf(Form form) =>
            "M" + string.Concat(form.Id.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
        var functions = string.Join("\n\n", ModuleQualifiedForms.Select(form =>
        {
            var rows = $$"""

                  verify "rows" {
                    ({{Input(position, "Box { In: Inner { A: 1 } }")}}) == {{form.AnswerFor1}}
                    ({{Input(position, "Box { In: Inner { A: 7 } }")}}) == {{form.AnswerFor7}}
                    ({{Input(position, "Other { Z: 3 }")}}) == 0
                    ({{Input(position, "Pair<Integer> { V: 4 }")}}) == {{form.AnswerForPair}}
                    ({{Input(position, "Pair<Integer> { V: 5 }")}}) == {{form.AnswerForPair5}}
                    ({{Input(position, "Pair<String> { V: \"abc\" }")}}) == {{form.AnswerForText}}
                  }
                """;
            return Function(NameOf(form), position, form.Pattern, rows, form.Guard, form.Body);
        }));
        Assert.Equal(
            ModuleQualifiedForms.SelectMany(form => Enumerable.Range(1, 6).Select(row => $"{NameOf(form)}_rows_Case{row}: Pass")),
            ListSlotElementGridTests.RunRows(Sources(union, functions), withActual: true, fullNames: true));
    }

    /// <summary>A positional pattern on a type case inside another case's
    /// payload names its own name, not the outer case's: <c>Held w(Box(i))</c>
    /// names <c>Box i</c>, since <c>w</c> already binds the holder.</summary>
    [Fact]
    public void ANestedPositionalPattern_NamesItsOwnBinder_NotTheHolders()
    {
        var functions = $$"""
            /// F.
            pure F(x: Wrap): Integer {
              return match x {
                Held w(Box(i)) => 1
                _ => 0
              };
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([.. Sources(Unions[0], functions).Select(TrulicParser.Parse)]);
        Assert.Equal([$"TRULIC2096 {Refusal("Box", "i")}"], Errors(analysis.Diagnostics));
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
        var errors = Errors(analysis.Diagnostics);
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
