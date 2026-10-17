using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A value of a generic shape or entity spells its type arguments where it is
/// built (#700): an example after its name, a construction after its type.
/// An unspelled one is <c>TRULIC2145</c>, a spelled example's fields are judged
/// at the substituted types, and <c>Box.One</c> is the instantiation it spells,
/// so a slot of another instantiation is <c>TRULIC2146</c>. A legal cell
/// compiles and its rows pass; a refused cell pins the one Trulic diagnostic.
/// </summary>
public class GenericTypeArgumentSpellingE2ETests
{
    private const string Box = """
        shape Box<T> {
          Payload: T
          Label: String

          example One: Box<Integer> {
            Payload: 1
            Label: "one"
          }
        }
        """;

    /// <summary>Every verify row the sources write runs and passes.</summary>
    private static void AssertRowsPass(params string[] sources)
    {
        var rows = ListSlotElementGridTests.RunRows(sources, withActual: true);
        var written = sources.Sum(source => System.Text.RegularExpressions.Regex.Count(
            source, "^\\s*verify \"", System.Text.RegularExpressions.RegexOptions.Multiline));
        Assert.True(written > 0, "the cell writes no verify row");
        Assert.Equal(written, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    /// <summary>The refusal is the only error, with <paramref name="message"/>
    /// whole, at <paramref name="at"/> (line, column).</summary>
    private static void AssertRefused(string source, string code, string message, (int Line, int Column) at)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        var refusal = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(code, refusal.Code);
        Assert.Equal(message, refusal.Message);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
    }

    // ------------------------------------------------------------ refusals

    [Fact]
    public void AnExampleOfAGenericShapeWithoutItsType_IsRefused() =>
        AssertRefused("""
            module Test.Spelling
            shape Box<T> {
              Payload: T
              Label: String

              example One {
                Payload: 1
                Label: "one"
              }
            }
            """,
            DiagnosticCodes.GenericTypeArgumentsNotSpelled,
            "Example `One` on the generic shape `Box<T>` does not spell its type arguments. "
            + "Write `example One: Box<...> { ... }`, with one type argument for each type parameter.",
            (6, 3));

    [Fact]
    public void AnExampleOfAGenericEntityWithoutItsType_IsRefused() =>
        AssertRefused("""
            module Test.Spelling
            entity Page<T> {
              Id: String
              Item: T

              example First {
                Id: "p"
                Item: "x"
              }
            }
            """,
            DiagnosticCodes.GenericTypeArgumentsNotSpelled,
            "Example `First` on the generic entity `Page<T>` does not spell its type arguments. "
            + "Write `example First: Page<...> { ... }`, with one type argument for each type parameter.",
            (6, 3));

    /// <summary>The annotation names the declaration with its own arity; a
    /// non-generic declaration's names it bare.</summary>
    [Theory]
    [InlineData("shape Box<T> {\n  Payload: T\n\n  example One: Other<Integer> {\n    Payload: 1\n  }\n}\nshape Other<T> {\n  Payload: T\n}",
        "Example `One` names the type `Other<Integer>`, but it is an example of the shape `Box<T>`. "
        + "Write `example One: Box<...> { ... }`, with one type argument for each type parameter.")]
    [InlineData("shape Box<T> {\n  Payload: T\n\n  example One: Box<Integer, String> {\n    Payload: 1\n  }\n}",
        "Example `One` spells 2 type arguments for the shape `Box<T>`, which declares 1 type parameter. "
        + "Write `example One: Box<...> { ... }`, with one type argument for each type parameter.")]
    [InlineData("shape Box {\n  Payload: Integer\n\n  example One: Box<Integer> {\n    Payload: 1\n  }\n}",
        "Example `One` spells 1 type argument for the shape `Box`, which declares no type parameters. "
        + "Write `example One: Box { ... }`, or leave the type out.")]
    public void AnExampleAnnotationOfAnotherTypeOrArity_IsRefused(string declarations, string message) =>
        AssertRefused("module Test.Spelling\n" + declarations, DiagnosticCodes.GenericTypeArgumentsNotSpelled, message, (5, 16));

    private const string UnspelledConstruction =
        "A construction of the generic shape `Box<T>` does not spell its type arguments. "
        + "Write `Box<...> { ... }`, with one type argument for each type parameter.";

    [Fact]
    public void AConstructionWithoutTypeArgumentsInABody_IsRefused() =>
        AssertRefused($$"""
            module Test.Spelling
            {{Box}}
            pure Make(): Box<Integer>
              verify "made" { () is { Label: "b" } }
            {
              return Box { Payload: 2, Label: "b" };
            }
            """,
            DiagnosticCodes.GenericTypeArgumentsNotSpelled, UnspelledConstruction, (14, 10));

    [Fact]
    public void AConstructionWithoutTypeArgumentsInAVerifyRow_IsRefused() =>
        AssertRefused($$"""
            module Test.Spelling
            {{Box}}
            pure Lab(b: Box<Integer>): String
              verify "a row" { (Box { Payload: 2, Label: "b" }) == "b" }
            {
              return b.Label;
            }
            """,
            DiagnosticCodes.GenericTypeArgumentsNotSpelled, UnspelledConstruction, (12, 21));

    /// <summary>Nested inside another construction, in an example value.</summary>
    [Fact]
    public void AConstructionWithoutTypeArgumentsInsideAnExample_IsRefused() =>
        AssertRefused($$"""
            module Test.Spelling
            {{Box}}
            shape Holder {
              Inner: Box<Integer>

              example Held {
                Inner: Box { Payload: 1, Label: "n" }
              }
            }
            """,
            DiagnosticCodes.GenericTypeArgumentsNotSpelled, UnspelledConstruction, (15, 12));

    /// <summary>A spelled example's field takes the substituted type, as the
    /// spelled construction's does.</summary>
    [Fact]
    public void ASpelledExampleWithAWrongPayload_IsRefused() =>
        AssertRefused("""
            module Test.Spelling
            shape Box<T> {
              Payload: T
              Label: String

              example One: Box<Integer> {
                Payload: "x"
                Label: "one"
              }
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "a `String` cannot fill the `Integer` slot required here: a `String` is not an `Integer`, "
            + "and this language defines no conversion between them.",
            (7, 14));

    /// <summary>A member of a spelled example is read at the instantiation:
    /// <c>Box.Text.Payload</c> is a <c>String</c>, not the declaration's
    /// <c>T</c>, so returning it from an <c>Integer</c> function is refused
    /// rather than handed to the host as a string.</summary>
    [Fact]
    public void AMemberOfASpelledExampleAtASlotOfAnotherType_IsRefused() =>
        AssertRefused("""
            module Test.Spelling
            shape Box<T> {
              Payload: T

              example Text: Box<String> {
                Payload: "x"
              }
            }
            pure Read(): Integer
              verify "a row" { () == 1 }
            {
              return Box.Text.Payload;
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "a `String` cannot fill the `Integer` slot required here: a `String` is not an `Integer`, "
            + "and this language defines no conversion between them.",
            (12, 10));

    private const string MismatchedInstantiation =
        "A value of type `Box<Integer>` cannot fill the `Box<String>` slot required here by parameter 'b' of "
        + "function 'Lab': its type arguments differ, and a generic type converts to no other instantiation of "
        + "itself. Build the value as a `Box<String>`, or declare the slot as `Box<Integer>`.";

    [Fact]
    public void TheExampleAtASlotOfAnotherInstantiationInAVerifyRow_IsRefused() =>
        AssertRefused($$"""
            module Test.Spelling
            {{Box}}
            pure Lab(b: Box<String>): String
              verify "a row" { (Box.One) == "one" }
            {
              return b.Label;
            }
            """,
            DiagnosticCodes.GenericTypeArgumentMismatch, MismatchedInstantiation, (12, 21));

    [Fact]
    public void TheExampleAtASlotOfAnotherInstantiationInABody_IsRefused() =>
        AssertRefused($$"""
            module Test.Spelling
            {{Box}}
            pure Lab(b: Box<String>): String
              verify "a row" { (Box<String> { Payload: "s", Label: "s" }) == "s" }
            {
              return b.Label;
            }
            pure Use(): String
              verify "used" { () == "one" }
            {
              return Lab(Box.One);
            }
            """,
            DiagnosticCodes.GenericTypeArgumentMismatch, MismatchedInstantiation, (19, 14));

    /// <summary>Each <c>type X: Base</c> emits its own host type, so an alias
    /// argument and its base are two instantiations, in both directions.</summary>
    [Fact]
    public void AnAliasArgumentExampleAtASlotOfItsBase_IsRefused() =>
        AssertRefused("""
            module Test.Spelling
            type Qty: Integer
            shape Box<T> {
              Payload: T

              example One: Box<Qty> {
                Payload: 1
              }
            }
            pure Read(b: Box<Integer>): Integer
              verify "a row" { (Box.One) == 1 }
            {
              return b.Payload;
            }
            """,
            DiagnosticCodes.GenericTypeArgumentMismatch,
            "A value of type `Box<Qty>` cannot fill the `Box<Integer>` slot required here by parameter 'b' of "
            + "function 'Read': its type arguments differ, and a generic type converts to no other instantiation of "
            + "itself. Build the value as a `Box<Integer>`, or declare the slot as `Box<Qty>`.",
            (11, 21));

    [Fact]
    public void ABaseArgumentExampleAtASlotOfAnAlias_IsRefused() =>
        AssertRefused("""
            module Test.Spelling
            type Qty: Integer
            shape Box<T> {
              Payload: T

              example One: Box<Integer> {
                Payload: 1
              }
            }
            pure Read(b: Box<Qty>): Qty
              verify "a row" { (Box.One) == 1 }
            {
              return b.Payload;
            }
            """,
            DiagnosticCodes.GenericTypeArgumentMismatch,
            "A value of type `Box<Integer>` cannot fill the `Box<Qty>` slot required here by parameter 'b' of "
            + "function 'Read': its type arguments differ, and a generic type converts to no other instantiation of "
            + "itself. Build the value as a `Box<Qty>`, or declare the slot as `Box<Integer>`.",
            (11, 21));

    /// <summary>Distinct built-in arguments are two instantiations unless they
    /// emit one C# type, compared through nested arguments too.</summary>
    [Theory]
    [InlineData("List<Integer>", "[1]", "Option<Integer>")]
    [InlineData("List<Integer>", "[1]", "String")]
    [InlineData("String", "\"s\"", "List<Integer>")]
    [InlineData("Byte", "1", "Integer")]
    [InlineData("List<Integer>", "[1]", "List<String>")]
    public void ABuiltInArgumentExampleAtASlotOfAnotherHostType_IsRefused(string value, string payload, string slot) =>
        AssertRefused($$"""
            module Test.Spelling
            shape Box<T> {
              Payload: T

              example One: Box<{{value}}> {
                Payload: {{payload}}
              }
            }
            pure Read(b: Box<{{slot}}>): Integer
              verify "a row" { (Box.One) == 1 }
            {
              return 1;
            }
            """,
            DiagnosticCodes.GenericTypeArgumentMismatch,
            $"A value of type `Box<{value}>` cannot fill the `Box<{slot}>` slot required here by parameter 'b' of "
            + "function 'Read': its type arguments differ, and a generic type converts to no other instantiation of "
            + $"itself. Build the value as a `Box<{slot}>`, or declare the slot as `Box<{value}>`.",
            (10, 21));

    /// <summary>A spelled example's literal is read at the substituted field
    /// type, so text that names no <c>Uuid</c> is refused at check rather
    /// than thrown when the example class initializes.</summary>
    [Fact]
    public void ASpelledExampleWithALiteralItsArgumentCannotRead_IsRefused() =>
        AssertRefused("""
            module Test.Spelling
            shape Box<T> {
              Payload: T

              example Bad: Box<Uuid> {
                Payload: "bad"
              }
            }
            """,
            DiagnosticCodes.ScalarLiteralNamesNoValue,
            "Literal \"bad\" cannot be a `Uuid` — the declared type of field 'Payload' of 'Box'. A `Uuid` names "
            + "thirty-two hexadecimal digits, as in '11111111-1111-1111-1111-111111111111': this text names no such "
            + "value, and reading it at run time would throw out of a function that declares no rejection.",
            (6, 14));

    // ------------------------------------------------------------ clean

    /// <summary>A spelled example and a spelled construction of a shape,
    /// in a verify row and in a body. A <c>Decimal</c> argument takes its
    /// literal at the substituted field type.</summary>
    [Fact]
    public void ASpelledShapeExampleAndConstruction_RunInARowAndABody() =>
        AssertRowsPass($$"""
            module Test.Spelling
            {{Box}}
            shape Priced<T> {
              Amount: T

              example Half: Priced<Decimal> {
                Amount: 0.5
              }
            }
            pure Lab(b: Box<Integer>): String
              verify "the example" { (Box.One) == "one" }
              verify "a construction" { (Box<Integer> { Payload: 2, Label: "two" }) == "two" }
            {
              return b.Label;
            }
            pure Use(): Integer
              verify "in a body" { () == 3 }
            {
              let made = Box<Integer> { Payload: 2, Label: Lab(Box.One) };
              return Box.One.Payload + made.Payload;
            }
            pure Amount(p: Priced<Decimal>): Decimal
              verify "a decimal example" { (Priced.Half) == 0.5 }
            {
              return p.Amount;
            }
            """);

    [Fact]
    public void ASpelledEntityExampleAndConstruction_RunInARowAndABody() =>
        AssertRowsPass("""
            module Test.Spelling
            entity Page<T> {
              Id: String
              Item: T

              example First: Page<String> {
                Id: "p"
                Item: "x"
              }
            }
            pure ItemOf(p: Page<String>): String
              verify "the example" { (Page.First) == "x" }
              verify "a construction" { (Page<String> { Id: "q", Item: "y" }) == "y" }
            {
              return p.Item;
            }
            pure Use(): String
              verify "in a body" { () == "x" }
            {
              return ItemOf(Page.First);
            }
            """);

    [Fact]
    public void TheExampleOfAnImportedGenericShape_RunsInARowAndABody() =>
        AssertRowsPass(
            $$"""
            module Test.Lib
            {{Box}}
            """,
            """
            module Test.Use
            import Test.Lib
            pure Lab(b: Box<Integer>): Integer
              verify "the imported example" { (Box.One) == 1 }
            {
              return b.Payload;
            }
            pure Twice(): Integer
              verify "in a body" { () == 2 }
            {
              return Lab(Box.One) * 2;
            }
            """);

    /// <summary>Type arguments that lower to one host type agree.</summary>
    [Fact]
    public void AnInt64ExampleAtAnIntegerSlot_Runs() =>
        AssertRowsPass("""
            module Test.Spelling
            shape Box<T> {
              Payload: T

              example Wide: Box<Int64> {
                Payload: 7
              }
            }
            pure Read(b: Box<Integer>): Integer
              verify "the example" { (Box.Wide) == 7 }
            {
              return b.Payload;
            }
            """);

    [Fact]
    public void AnAliasArgumentExampleAtASlotOfTheSameAlias_Runs() =>
        AssertRowsPass("""
            module Test.Spelling
            type Qty: Integer
            shape Box<T> {
              Payload: T

              example One: Box<Qty> {
                Payload: 1
              }
            }
            pure Read(b: Box<Qty>): Qty
              verify "the example" { (Box.One) == 1 }
            {
              return b.Payload;
            }
            """);

    /// <summary>A bare variant fills a field its example's argument types as
    /// a union, as it would in a spelled construction.</summary>
    [Fact]
    public void ASpelledExampleWithABareVariantOfItsArgument_Runs() =>
        AssertRowsPass("""
            module Test.Spelling
            union Flag {
              On
              Off
            }
            shape Box<T> {
              Payload: T

              example Ok: Box<Flag> {
                Payload: On
              }
            }
            pure Read(b: Box<Flag>): Flag
              verify "the example" { (Box.Ok) == On }
            {
              return b.Payload;
            }
            """);

    private const string FlagBox = """
        union Flag {
          On
          Off
        }
        shape Box<T> {
          Payload: T

          example Ok: Box<Flag> {
            Payload: On
          }
        }
        """;

    /// <summary>A <c>let</c> bound to a spelled example's member carries the
    /// argument's union, so a <c>match</c> over it qualifies its bare arms.</summary>
    [Fact]
    public void AMatchOverALetOfASpelledExampleMember_Runs() =>
        AssertRowsPass($$"""
            module Test.Spelling
            {{FlagBox}}
            pure Read(): Integer
              verify "the example" { () == 1 }
            {
              let flag = Box.Ok.Payload;
              return match flag {
                On => 1
                Off => 0
              };
            }
            """);

    /// <summary>A table column read from a spelled example's member takes
    /// the argument's union for its bare patterns.</summary>
    [Fact]
    public void ATableColumnOfASpelledExampleMember_Runs() =>
        AssertRowsPass($$"""
            module Test.Spelling
            {{FlagBox}}
            pure Read(n: Integer): Integer
              verify "the matching row" { (1) == 1 }
              verify "the fallback" { (2) == 0 }
            {
              let flag = Box.Ok.Payload;
              return table (flag, n) {
                (On, 1) => 1
                (_, _) => 0
              };
            }
            """);

    /// <summary>A parameter of one instantiation reads its members at the
    /// argument too, by the same field walk.</summary>
    [Fact]
    public void AMatchOverAMemberOfAnInstantiatedParameter_Runs() =>
        AssertRowsPass($$"""
            module Test.Spelling
            {{FlagBox}}
            pure Read(b: Box<Flag>): Integer
              verify "on" { (Box<Flag> { Payload: Flag.On }) == 1 }
              verify "off" { (Box<Flag> { Payload: Flag.Off }) == 0 }
            {
              let flag = b.Payload;
              return match flag {
                On => 1
                Off => 0
              };
            }
            """);

    /// <summary>A non-generic example may name its own declaration, and the
    /// annotation changes no emitted text: the example stays a member of the
    /// record.</summary>
    [Fact]
    public void ANonGenericExampleAnnotation_EmitsWhatTheBareExampleEmits()
    {
        const string template = """
            module Test.Spelling
            shape Point {
              X: Integer

              example Origin{{annotation}} {
                X: 0
              }
            }
            pure Read(p: Point): Integer
              verify "the example" { (Point.Origin) == 0 }
            {
              return p.X;
            }
            """;
        var annotated = template.Replace("{{annotation}}", ": Point", StringComparison.Ordinal);
        var bare = template.Replace("{{annotation}}", "", StringComparison.Ordinal);

        AssertRowsPass(annotated);
        Assert.Equal(Emitted(bare), Emitted(annotated));
    }

    private static string Emitted(string source)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        return string.Join("\n", CodeGenPipeline
            .EmitProject(analysis.Modules, ["Cell.trulic"], config: null)
            .Select(e => e.HintName + "\n" + e.SourceText));
    }
}
