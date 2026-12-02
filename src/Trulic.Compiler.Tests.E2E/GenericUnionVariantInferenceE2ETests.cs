using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A variant of a generic union infers its type arguments (#1241, D2): from
/// the slot it fills (a return, a verify row's expected side, a row input at
/// a parameter, an equality operand), from its payload, or from the
/// arguments written on the union (<c>Box&lt;Integer&gt;.Empty</c>). The
/// emitted host spells the instance (<c>Box&lt;long&gt;.Full(1)</c>), so a
/// cell that passes check compiles and its rows run. A variant whose type
/// argument nothing pins is one hole at the variant that names the
/// parameter and the spelling to write.
/// </summary>
public class GenericUnionVariantInferenceE2ETests
{
    public static IEnumerable<object[]> TransitionArgumentCells()
    {
        foreach (var listArgument in new[] { false, true })
        foreach (var nestedSlot in new[] { false, true })
        foreach (var argument in new[] { "Other()", "Aliased()", "table() { () => Other() }" })
            yield return [listArgument, nestedSlot, argument];
    }

    [Theory]
    [MemberData(nameof(TransitionArgumentCells))]
    public void ATransitionRow_UsesTheInstantiatedParameter(bool listArgument, bool nestedSlot, string argument)
    {
        var target = listArgument ? "List<Integer>" : "Integer";
        var alias = listArgument ? "List<UserId>" : "UserId";
        var first = listArgument ? "[1]" : "1";
        var second = listArgument ? "[2]" : "2";
        var slot = nestedSlot ? "List<T>" : "T";
        var source = $$"""
            module Test.GenericTransitionArgument
            type UserId: Integer
            private pure Base(): {{Wrap(target)}} { return {{WrapValue(first)}}; }
            private pure Other(): {{Wrap(target)}} { return {{WrapValue(second)}}; }
            private pure Aliased(): {{Wrap(alias)}} { return {{WrapValue(second)}}; }

            union RowHost<T> {
              Empty
              Full(V: {{slot}})
              transitions {
                Fill(x: {{slot}}, y: {{slot}}): Empty => Full(y)
                verify "converted" { Fill(Empty, Base(), {{argument}}) == RowHost.Full(Other()) }
                verify "wrong" { Fill(Empty, Base(), {{argument}}) == RowHost.Full(Base()) }
              }
            }
            """;

        Assert.Equal(["converted: Pass", "wrong: Fail"], ListSlotElementGridTests.RunRows([source], withActual: false));

        string Wrap(string type) => nestedSlot ? $"List<{type}>" : type;
        string WrapValue(string value) => nestedSlot ? $"[{value}]" : value;
    }

    private const string Box = """
        union Box<T> {
          Empty
          Full(V: T)
        }
        """;

    private const string Pair = """
        union Pair<A, B> {
          Neither
          Both(X: A, Y: B)
        }

        shape Item {
          Name: String
        }
        """;

    /// <summary>A variant written in the call form and in the brace form,
    /// of one payload field and of two, at a slot of
    /// <c>Box&lt;Integer&gt;</c> or <c>Pair&lt;Integer, String&gt;</c>. A
    /// payload of two fields is written by name only (TRULIC2067).</summary>
    public static TheoryData<string> Constructions() => new()
    {
        "Box.Full(1)",
        "Full { V: 1 }",
        "Box.Full { V: 1 }",
        "Pair.Both { X: 1, Y: \"x\" }",
    };

    private static (string Slot, string Empty) SlotOf(string construction) =>
        construction.Contains("Both", StringComparison.Ordinal)
            ? ("Pair<Integer, String>", "Pair.Neither")
            : ("Box<Integer>", "Box.Empty");

    /// <summary>The construction at a return, a verify row's argument, the
    /// expected side of a verify row, and a <c>let</c> with an annotation.</summary>
    private static IEnumerable<(string Position, string Source)> AtEachPosition(string value, string expectedSide)
    {
        var (slot, empty) = SlotOf(value);
        yield return ("a return", $$"""
            module Test.GenericVariant
            {{Box}}
            {{Pair}}
            pure Make(): {{slot}}
              verify "makes" { () == {{expectedSide}} }
            {
              return {{value}};
            }
            """);
        yield return ("a row argument", $$"""
            module Test.GenericVariant
            {{Box}}
            {{Pair}}
            pure Size(b: {{slot}}): Integer
              verify "sizes" { ({{value}}) == 1 }
            {
              return 1;
            }
            """);
        yield return ("the expected side", $$"""
            module Test.GenericVariant
            {{Box}}
            {{Pair}}
            pure Make(): {{slot}}
              verify "makes" { () != {{value}} }
            {
              return {{empty}};
            }
            """);
        yield return ("an annotated let", $$"""
            module Test.GenericVariant
            {{Box}}
            {{Pair}}
            pure Make(): Boolean
              verify "makes" { () == true }
            {
              let b: {{slot}} = {{value}};
              return b != {{empty}};
            }
            """);
    }

    /// <summary>Every verify row the source writes runs and passes.</summary>
    private static void AssertRowsPass(string source)
    {
        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        var written = System.Text.RegularExpressions.Regex.Count(
            source, "^\\s*verify \"", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.True(written > 0, "the cell writes no verify row");
        Assert.Equal(written, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    [Fact]
    public void AVariantAtTheReturn_TakesTheReturnTypesArguments() =>
        AssertRowsPass($$"""
            module Test.GenericVariant
            {{Box}}
            pure Filled(): Box<Integer>
              verify "filled" { () == Box.Full(1) }
            {
              return Box.Full(1);
            }
            pure Emptied(): Box<Integer>
              verify "emptied" { () == Box.Empty }
            {
              return Box.Empty;
            }
            """);

    [Fact]
    public void AVariantOnTheExpectedSideOfARow_TakesTheResultType() =>
        AssertRowsPass($$"""
            module Test.GenericVariant
            {{Box}}
            pure Wrap(n: Integer): Box<Integer>
              verify "a payload" { (3) == Box.Full(3) }
              verify "an empty one" { (0) == Box.Empty }
            {
              return if (n == 0) { Box.Empty } else { Box.Full(n) };
            }
            """);

    [Fact]
    public void AVariantAsARowInput_TakesTheParameterType() =>
        AssertRowsPass($$"""
            module Test.GenericVariant
            {{Box}}
            pure Read(b: Box<Integer>): Integer
              verify "empty" { (Box.Empty) == 0 }
              verify "full" { (Box.Full(4)) == 5 }
            {
              return match b {
                Box.Empty => 0
                Box.Full(v) => v + 1
              };
            }
            """);

    [Fact]
    public void AVariantWithItsArgumentsWritten_IsThatInstance() =>
        AssertRowsPass($$"""
            module Test.GenericVariant
            {{Box}}
            pure Spelled(): Box<Integer>
              verify "spelled" { () == Box<Integer>.Full(2) }
              verify "spelled empty" { () != Box<Integer>.Empty }
            {
              return Box<Integer>.Full(2);
            }
            """);

    [Fact]
    public void AVariantWithNoSlot_TakesItsPayloadsType() =>
        AssertRowsPass($$"""
            module Test.GenericVariant
            {{Box}}
            pure Same(n: Integer): Boolean
              verify "same" { (1) == true }
              verify "other" { (2) == false }
            {
              let b = Box.Full(n);
              return b == Box.Full(1) && b != Box.Empty;
            }
            """);

    [Fact]
    public void AVariantNothingPins_IsOneHoleThatNamesTheSpelling()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.GenericVariant
            {{Box}}
            pure Unpinned(): Integer
              verify "zero" { () == 0 }
            {
              let e = Box.Empty;
              return 0;
            }
            """)]).Diagnostics;
        var hole = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, hole.Code);
        Assert.Equal(
            "cannot infer `T` of `Box` for `Box.Empty`: nothing here pins it. Write `Box<…>.Empty`, "
            + "or use the value where a slot states its type",
            hole.Message);
        Assert.Equal((9, 11), (hole.Location.Line, hole.Location.Column));
    }

    [Fact]
    public void WrittenArgumentsTheUnionDoesNotTake_NameNothing()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.GenericVariant
            {{Box}}
            pure Two(): Box<Integer>
              verify "two" { () == Box.Empty }
            {
              return Box<Integer, String>.Empty;
            }
            """)]).Diagnostics;
        var refusal = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, refusal.Code);
        Assert.Equal("`Box<Integer, String>.Empty` names nothing here", refusal.Message);
    }

    [Theory]
    [MemberData(nameof(Constructions))]
    public void AVariantInEitherForm_TakesItsSlotsArgumentsAtEachPosition(string construction)
    {
        foreach (var (_, source) in AtEachPosition(construction, construction))
            AssertRowsPass(source);
    }

    /// <summary>With no slot, the payload pins the type arguments, by
    /// position in the call form and by field name in the brace form.</summary>
    [Theory]
    [InlineData("Box.Full(n)", "Box<Integer>")]
    [InlineData("Full { V: n }", "Box<Integer>")]
    [InlineData("Box.Full { V: n }", "Box<Integer>")]
    [InlineData("Pair.Both { Y: \"x\", X: n }", "Pair<Integer, String>")]
    public void AVariantInEitherFormWithNoSlot_TakesItsPayloadsTypes(string construction, string instance)
    {
        var read = instance.StartsWith("Box", StringComparison.Ordinal)
            ? "Box.Empty => 0\n    Box.Full(v) => v"
            : "Pair.Neither => 0\n    Pair.Both { X: x, Y: y } => x";
        var source = $$"""
            module Test.GenericVariant
            {{Box}}
            {{Pair}}
            pure Read(n: Integer): Integer
              verify "reads" { (3) == 3 }
            {
              let made = {{construction}};
              return match made {
                {{read}}
              };
            }
            """;
        AssertRowsPass(source);
        var module = TrulicParser.Parse(source);
        var typed = ModuleAnalysis.Build(module, [module]).Typed;
        var let = module.Declarations.OfType<FunctionDecl>().Single().Body!.Statements.OfType<LetStatement>().Single();
        var type = typed.TypeOf(let.Value);
        Assert.Equal(
            instance,
            type is null ? "Error" : $"{type.Type.Name}<{string.Join(", ", type.TypeArguments.Select(a => a.Type.Name))}>");
    }

    /// <summary>A payload value the instance's field refuses is the refusal
    /// a variant of a union that is not generic reaches: TRULIC2115 for a
    /// built-in scalar of another kind, TRULIC2147 for a declared value at a
    /// built-in field. <c>marker</c> is the refused value's text.</summary>
    [Theory]
    [InlineData("Box.Full(Item { Name: \"a\" })", "Item {", DiagnosticCodes.DeclaredTypeMismatch)]
    [InlineData("Box.Full(\"x\")", "\"x\"", DiagnosticCodes.ScalarSlotTypeMismatch)]
    [InlineData("Full { V: \"x\" }", "\"x\"", DiagnosticCodes.ScalarSlotTypeMismatch)]
    [InlineData("Box.Full { V: Item { Name: \"a\" } }", "Item {", DiagnosticCodes.DeclaredTypeMismatch)]
    [InlineData("Pair.Both { X: 1, Y: true }", "true", DiagnosticCodes.ScalarSlotTypeMismatch)]
    public void APayloadTheInstanceRefuses_IsRefusedAtEachPosition(string construction, string marker, string code)
    {
        var fits = construction.Contains("Both", StringComparison.Ordinal) ? "Pair.Neither" : "Box.Empty";
        foreach (var (position, source) in AtEachPosition(construction, fits))
        {
            var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
                .ToList();
            var lines = source.Split('\n');
            var line = Array.FindIndex(lines, text => text.Contains(construction, StringComparison.Ordinal));
            var column = lines[line].IndexOf(construction, StringComparison.Ordinal)
                + construction.IndexOf(marker, StringComparison.Ordinal) + 1;
            var error = Assert.Single(errors);
            Assert.True(
                (code, line + 1, column) == (error.Code, error.Location.Line, error.Location.Column),
                $"at {position}: expected {code} at {line + 1}:{column}, got {error.Code} at "
                + $"{error.Location.Line}:{error.Location.Column}: {error.Message}");
        }
    }

    private const string Holders = """
        union Bag<T> {
          Empty
          Items(Xs: List<T>)
        }

        union Slot<T> {
          Nothing
          Maybe(O: Option<T>)
          Keyed(M: Map<String, T>)
        }

        shape Page<T> {
          Item: T
        }

        shape Sheet<T> {
          Rows: List<T>
          Note: Option<T>
        }
        """;

    /// <summary>
    /// A hole inside a generic variant's payload, or inside a generic shape's
    /// field, takes the instance's type argument (#1241, D2): the list literal
    /// in <c>Bag.Items([1])</c> at a <c>Bag&lt;Integer&gt;</c> is a
    /// <c>List&lt;Integer&gt;</c>, never a list of the open <c>T</c>. One cell
    /// per hole kind (<c>[]</c>, <c>[1]</c>, <c>None</c>, <c>Some(…)</c>,
    /// <c>Map { }</c>, a nested generic construction, a bare <c>{ … }</c>), in
    /// the call form and the brace form, at a return and on the expected side
    /// of a row; each row runs and passes. A payload field typed by another
    /// generic declaration over <c>T</c> (<c>B: Box&lt;T&gt;</c>) is refused
    /// at the declaration (TRULIC2052), so a nested construction is reached
    /// through the instance's argument (<c>Bag&lt;Box&lt;Integer&gt;&gt;</c>).
    /// </summary>
    [Theory]
    [InlineData("Bag<Integer>", "Bag.Items([1])")]
    [InlineData("Bag<Integer>", "Bag.Items([])")]
    [InlineData("Bag<Integer>", "Bag.Items { Xs: [1] }")]
    [InlineData("Bag<Integer>", "Bag.Items { Xs: [] }")]
    [InlineData("Slot<Integer>", "Slot.Maybe(None)")]
    [InlineData("Slot<Integer>", "Slot.Maybe(Some(1))")]
    [InlineData("Slot<Integer>", "Slot.Maybe { O: None }")]
    [InlineData("Slot<Integer>", "Slot.Keyed(Map { })")]
    [InlineData("Slot<Integer>", "Slot.Keyed(Map { \"a\": 1 })")]
    [InlineData("Slot<Integer>", "Slot.Keyed { M: Map { } }")]
    [InlineData("Bag<Box<Integer>>", "Bag.Items([Box.Full(1)])")]
    [InlineData("Bag<Box<Integer>>", "Bag.Items([Box.Empty])")]
    [InlineData("Bag<Box<Integer>>", "Bag.Items { Xs: [Box.Empty] }")]
    [InlineData("Slot<Box<Integer>>", "Slot.Maybe(Some(Box.Empty))")]
    [InlineData("Bag<Page<Integer>>", "Bag.Items([{ Item: 1 }])")]
    [InlineData("Bag<Page<Integer>>", "Bag.Items { Xs: [Page { Item: 1 }] }")]
    [InlineData("Sheet<Integer>", "Sheet { Rows: [], Note: None }")]
    [InlineData("Sheet<Integer>", "Sheet { Rows: [1], Note: Some(1) }")]
    public void AHoleInAGenericPayload_TakesTheInstancesTypeArgument(string slot, string value) =>
        AssertRowsPass($$"""
            module Test.GenericVariant
            {{Box}}
            {{Holders}}
            pure Make(): {{slot}}
              verify "the same value" { () == {{value}} }
            {
              return {{value}};
            }
            """);

    /// <summary>A value inside a generic payload's hole that the instance's
    /// argument refuses is one error at that value.</summary>
    [Theory]
    [InlineData("Bag<Integer>", "Bag.Items([\"x\"])", "\"x\"")]
    [InlineData("Bag<Integer>", "Bag.Items { Xs: [\"x\"] }", "\"x\"")]
    [InlineData("Slot<Integer>", "Slot.Maybe(Some(\"x\"))", "\"x\"")]
    [InlineData("Slot<Integer>", "Slot.Keyed(Map { \"a\": \"x\" })", "\"x\"")]
    [InlineData("Sheet<Integer>", "Sheet { Rows: [\"x\"], Note: None }", "\"x\"")]
    public void AValueInAGenericPayloadsHole_IsCheckedAtTheInstancesArgument(string slot, string value, string marker)
    {
        var source = $$"""
            module Test.GenericVariant
            {{Box}}
            {{Holders}}
            pure Make(): {{slot}}
              verify "empty" { () != {{value}} }
            {
              return {{value.Replace(marker, "1", StringComparison.Ordinal)}};
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        var error = Assert.Single(errors);
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, text => text.Contains(value, StringComparison.Ordinal));
        var column = lines[line].IndexOf(value, StringComparison.Ordinal) + value.IndexOf(marker, StringComparison.Ordinal) + 1;
        Assert.True((line + 1, column) == (error.Location.Line, error.Location.Column),
            $"expected the error at {line + 1}:{column}, got {error.Code} at {error.Location.Line}:{error.Location.Column}: {error.Message}");
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
    }

    /// <summary>A call-form variant with no slot pins its type parameter
    /// from its argument; where the argument gives the parameter two types
    /// (a map of <c>Integer</c> to <c>String</c> at a <c>Map&lt;T, T&gt;</c>),
    /// it is refused at the argument, naming both types (Codex P1). A literal
    /// and a stored value are judged alike. A call form takes one payload
    /// field (TRULIC2067), so one field that names the parameter twice is the
    /// only place two types meet. A bare type parameter as a map key is also
    /// refused at the declaration (TRULIC2125), an error of its own that this
    /// one does not hide.</summary>
    [Theory]
    [InlineData("Box.Full(Map { 1: \"x\" })", "Map { 1: \"x\" }", "Map<Integer, String>", "Map<Integer, Integer>")]
    [InlineData("Box.Full(m)", "m", "Map<Integer, String>", "Map<Integer, Integer>")]
    public void ACallFormVariantsArgument_ThatDisagreesWithTheInstanceItPins_IsRefusedThere(
        string construction, string argument, string given, string slot)
    {
        var source = $$"""
            module Test.GenericVariant
            union Box<T> {
              Full(M: Map<T, T>)
            }
            pure Make(m: Map<Integer, String>): Integer
              verify "zero" { (Map { 1: "x" }) == 0 }
            {
              let b = {{construction}};
              return 0;
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.Contains(errors, d => d.Code == DiagnosticCodes.UnorderableKey && d.Location.Line == 3);
        var error = Assert.Single(errors, d => d.Code != DiagnosticCodes.UnorderableKey);
        Assert.Equal(DiagnosticCodes.GenericTypeArgumentMismatch, error.Code);
        Assert.Contains($"A value of type `{given}` cannot fill the `{slot}` slot", error.Message);
        Assert.Contains("at `Box<Integer>`, the instance its arguments pin", error.Message);
        var line = source.Split('\n')[7];
        Assert.Equal((8, line.IndexOf(construction, StringComparison.Ordinal) + construction.IndexOf(argument, StringComparison.Ordinal) + 1),
            (error.Location.Line, error.Location.Column));
    }

    /// <summary>Arguments that give the parameter one type build the
    /// instance they pin, and the rows run.</summary>
    [Fact]
    public void ACallFormVariantsArguments_ThatAgree_BuildTheInstance() =>
        AssertRowsPass("""
            module Test.GenericVariant
            union Box<T> {
              Full(M: Map<String, T>)
              Many(Xs: List<T>)
            }
            pure Make(n: Integer): Boolean
              verify "same" { (1) == true }
            {
              let b = Box.Many([n, 2]);
              let f = Box.Full(Map { "a": n });
              return b == Box.Many([1, 2]) && f != Box.Full(Map { "b": 2 });
            }
            """);
}
