using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A value of one declared type fills no slot of another (#1198,
/// <c>TRULIC2147</c>), an instantiation fills no slot of another instantiation
/// inside an <c>Option</c> or a <c>List</c> at any depth either (#1205,
/// <c>TRULIC2146</c>), and <c>==</c> between two such values is refused by
/// the same judgement. A member read through a value of a generic
/// instantiation is typed at its argument (#1206), a construction through an
/// alias is refused (<c>TRULIC2148</c>), and a shape that declares a trait is
/// an element of a list of that trait (#1200). Each refused program passed
/// <c>compile check</c> and failed the host; each legal cell compiles and its
/// rows pass.
/// </summary>
public class DeclaredTypeSlotE2ETests
{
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
    private static void AssertRefused(string[] sources, string code, string message, (int Line, int Column) at)
    {
        var diagnostics = SemanticAnalyzer.Analyze([.. sources.Select(source => TrulicParser.Parse(source))]).Diagnostics;
        var refusal = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(code, refusal.Code);
        Assert.Equal(message, refusal.Message);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
    }

    private static void AssertRefused(string source, string code, string message, (int Line, int Column) at) =>
        AssertRefused([source], code, message, at);

    private const string TwoShapes = """
        shape A {
          Total: Integer
          example Ex { Total: 5 }
        }
        shape B {
          Total: Integer
          example Ex { Total: 6 }
        }
        pure Echo(b: B): Integer
          verify "b" { (B.Ex) == 6 }
        {
          return b.Total;
        }
        """;

    // --------------------------------------------- silence (#1198 corpus)

    /// <summary>Every legal way a declared value reaches a declared slot:
    /// an alias over the slot's type in both directions, a variant at its
    /// union, an enum member at its enum, an <c>Option</c> and a <c>List</c>
    /// of the slot's type, an instantiation at the same instantiation, and a
    /// declaring shape at a trait slot.</summary>
    [Fact]
    public void EveryLegalDeclaredValueAtItsSlot_Runs() =>
        AssertRowsPass("""
            module Test.Quiet

            trait Totalled {
              Total: Integer
            }

            shape B : Totalled {
              Total: Integer
              example Ex { Total: 6 }
            }

            type BA: B

            union U {
              X(N: Integer)
              Y
            }

            enum Color {
              Red
              Blue
            }

            shape Box<T> {
              Payload: T
              example I: Box<Integer> { Payload: 1 }
            }

            pure TakeB(b: B): Integer
              verify "b" { (B.Ex) == 6 }
            {
              return b.Total;
            }

            pure TakeBA(b: BA): Integer
              verify "ba" { (B.Ex) == 6 }
            {
              return b.Value.Total;
            }

            pure AliasToBase(): Integer
              verify "alias at base" { () == 6 }
            {
              let a: BA = B.Ex;
              return TakeB(a);
            }

            pure BaseToAlias(): Integer
              verify "base at alias" { () == 6 }
            {
              return TakeBA(B.Ex);
            }

            pure TakeU(u: U): Integer
              verify "u" { (U.Y) == 0 }
            {
              return match u {
                X(n) => n
                Y => 0
              };
            }

            pure VariantAtUnion(): Integer
              verify "variant" { () == 2 }
            {
              return TakeU(U.X(2)) + TakeU(U.Y);
            }

            pure TakeColor(c: Color): Integer
              verify "c" { (Color.Red) == 1 }
            {
              return match c {
                Red => 1
                Blue => 2
              };
            }

            pure EnumAtEnum(): Integer
              verify "enum" { () == 2 }
            {
              return TakeColor(Color.Blue);
            }

            pure TakeOption(o: Option<B>): Integer
              verify "o" { (None) == 0 }
            {
              return match o {
                Some(b) => b.Total
                None => 0
              };
            }

            pure TakeList(xs: List<B>): Integer
              verify "xs" { ([B.Ex]) == 1 }
            {
              return xs.length;
            }

            pure Containers(): Integer
              verify "containers" { () == 7 }
            {
              let o: Option<B> = Some(B.Ex);
              return TakeOption(Some(B.Ex)) + TakeList([B.Ex]) + (if (o == Some(B.Ex)) { 0 } else { 1 });
            }

            pure TakeBox(b: Box<Integer>): Integer
              verify "box" { (Box.I) == 1 }
            {
              return b.Payload;
            }

            pure Generic(): Integer
              verify "generic" { () == 3 }
            {
              return TakeBox(Box<Integer> { Payload: 2 }) + TakeBox(Box.I);
            }

            pure SameInstantiation(b: Box<Integer>): Boolean
              verify "same" { (Box.I) == true }
            {
              return b == Box<Int64> { Payload: 1 };
            }

            pure TakeT(t: Totalled): Integer
              verify "t" { (B.Ex) == 6 }
            {
              return t.Total;
            }

            pure TraitSlot(): Integer
              verify "trait" { () == 6 }
            {
              return TakeT(B.Ex);
            }
            """);

    private const string Lib = """
        module Lib.Items

        shape Item {
          Total: Integer
          example Ex { Total: 4 }
        }

        pure LibTotal(i: Item): Integer
          verify "lib" { (Item.Ex) == 4 }
        {
          return i.Total;
        }

        pure MakeItem(): Item
          verify "make" { () == Item.Ex }
        {
          return Item { Total: 4 };
        }
        """;

    /// <summary>Two modules declare a shape of one name; each value fills
    /// the slot of its own declaration. The rows run from one module's
    /// manifest, so the library's own rows are left out.</summary>
    [Fact]
    public void ASameNamedShapeOfEachModuleAtItsOwnSlot_Runs() =>
        AssertRowsPass(System.Text.RegularExpressions.Regex.Replace(
            Lib, "^\\s*verify \".*\\n", "", System.Text.RegularExpressions.RegexOptions.Multiline), """
            module App.Cross

            import Lib.Items as L { LibTotal, MakeItem }

            shape Item {
              Total: Integer
              example Ex { Total: 9 }
            }

            pure Own(i: Item): Integer
              verify "own" { (Item.Ex) == 9 }
            {
              return i.Total;
            }

            pure Both(): Integer
              verify "both" { () == 13 }
            {
              return Own(Item.Ex) + L.LibTotal(L.MakeItem());
            }
            """);

    // ------------------------------------------------ refusals (#1198)

    [Fact]
    public void AShapeAtAnotherShapesArgumentInABody_IsRefused() =>
        AssertRefused($$"""
            module App
            {{TwoShapes}}
            pure Call(): Integer
              verify "a" { () == 5 }
            {
              return Echo(A.Ex);
            }
            """,
            DiagnosticCodes.DeclaredTypeMismatch,
            "A value of type `A` cannot fill the `B` slot required here by parameter 'b' of function 'Echo': "
            + "`A` and `B` are different declarations, and a declared type converts to no other. "
            + "Pass a value of type `B`, or declare the slot as `A`.",
            (18, 15));

    [Fact]
    public void AShapeAtAnotherShapesArgumentInAVerifyRow_IsRefused() =>
        AssertRefused("""
            module App
            shape A {
              Total: Integer
              example Ex { Total: 5 }
            }
            shape B {
              Total: Integer
            }
            pure Echo(b: B): Integer
              verify "b" { (A.Ex) == 5 }
            {
              return b.Total;
            }
            """,
            DiagnosticCodes.DeclaredTypeMismatch,
            "A value of type `A` cannot fill the `B` slot required here by parameter 'b' of function 'Echo': "
            + "`A` and `B` are different declarations, and a declared type converts to no other. "
            + "Pass a value of type `B`, or declare the slot as `A`.",
            (10, 17));

    /// <summary>The return slot, an alias over the slot's type, an entity and
    /// an enum take the same judgement.</summary>
    [Theory]
    [InlineData("pure R(a: A): B\n  verify \"r\" { (A.Ex) == B.Ex }\n{\n  return a;\n}",
        "A value of type `A` cannot fill the `B` slot required here: `A` and `B` are different declarations, "
        + "and a declared type converts to no other. Pass a value of type `B`, or declare the slot as `A`.",
        18, 10)]
    [InlineData("type BA: B\npure R(a: A): BA\n  verify \"r\" { (A.Ex) == BA(B.Ex) }\n{\n  return a;\n}",
        "A value of type `A` cannot fill the `BA` slot required here: `A` and `B` are different declarations, "
        + "and a declared type converts to no other. Pass a value of type `BA`, or declare the slot as `A`.",
        19, 10)]
    [InlineData("entity E {\n  Id: Integer\n  Total: Integer\n}\npure R(e: E): Integer\n  verify \"r\" { (E { Id: 1, Total: 2 }) == 6 }\n{\n  return Echo(e);\n}",
        "A value of type `E` cannot fill the `B` slot required here by parameter 'b' of function 'Echo': "
        + "`E` and `B` are different declarations, and a declared type converts to no other. "
        + "Pass a value of type `B`, or declare the slot as `E`.",
        22, 15)]
    [InlineData("enum C1 {\n  Red\n}\nenum C2 {\n  Red\n}\npure R(c: C1): C2\n  verify \"r\" { (C1.Red) == C2.Red }\n{\n  return c;\n}",
        "A value of type `C1` cannot fill the `C2` slot required here: `C1` and `C2` are different declarations, "
        + "and a declared type converts to no other. Pass a value of type `C2`, or declare the slot as `C1`.",
        24, 10)]
    public void AnotherDeclarationAtADeclaredSlot_IsRefused(string declarations, string message, int line, int column) =>
        AssertRefused($"module App\n{TwoShapes}\n{declarations}\n", DiagnosticCodes.DeclaredTypeMismatch, message, (line, column));

    /// <summary>A <c>fold</c> step's body is a slot of the seed it
    /// accumulates from, whether a slot targets the fold or not.</summary>
    [Theory]
    [InlineData("pure F(xs: List<Integer>, a: A, b: B): B\n  verify \"v\" { ([], A.Ex, B.Ex) == B.Ex }\n{\n  return xs.fold(b, acc => x => a);\n}", 18, 33)]
    [InlineData("pure F(xs: List<Integer>, a: A, b: B): Integer\n  verify \"v\" { ([], A.Ex, B.Ex) == 6 }\n{\n  let r = xs.fold(b, acc => x => a);\n  return r.Total;\n}", 18, 34)]
    public void AFoldStepOfAnotherDeclaration_IsRefused(string declarations, int line, int column) =>
        AssertRefused($"module App\n{TwoShapes}\n{declarations}\n", DiagnosticCodes.DeclaredTypeMismatch,
            "A value of type `A` cannot fill the `B` slot required here by the seed of 'fold': `A` and `B` are "
            + "different declarations, and a declared type converts to no other. "
            + "Pass a value of type `B`, or declare the slot as `A`.",
            (line, column));

    /// <summary>A step that gives the seed's own type runs.</summary>
    [Fact]
    public void AFoldStepOfTheSeedsDeclaration_Runs() =>
        AssertRowsPass($$"""
            module App
            {{TwoShapes}}
            pure F(xs: List<Integer>, b: B): Integer
              verify "v" { ([1, 2], B.Ex) == 6 }
            {
              let r = xs.fold(b, acc => x => acc);
              return r.Total;
            }
            """);

    /// <summary>A variant of another union inside <c>Some</c> is the type
    /// checker's <c>TRULIC2099</c> alone.</summary>
    [Fact]
    public void AForeignVariantInsideSome_IsReportedOnce() =>
        AssertRefused("""
            module App
            enum Color {
              Red
            }
            enum Shade {
              Red
            }
            pure F(): Option<Shade>
              verify "v" { () == None }
            {
              return Some(Color.Red);
            }
            """,
            DiagnosticCodes.ForeignUnionVariantValue,
            "Value 'Red' is a variant of 'Color', not of 'Shade' — the declared union of the element type of the "
            + "return type of function 'F'. The value can never be a 'Shade'; qualify it with 'Shade'.",
            (11, 15));

    /// <summary>A trait value is no value of a type that declares it.</summary>
    [Fact]
    public void ATraitValueAtASlotOfADeclaringShape_IsRefused() =>
        AssertRefused("""
            module App
            trait Totalled {
              Total: Integer
            }
            shape B : Totalled {
              Total: Integer
              example Ex { Total: 6 }
            }
            pure TakeB(b: B): Integer
              verify "b" { (B.Ex) == 6 }
            {
              return b.Total;
            }
            pure Down(t: Totalled): Integer
              verify "t" { (B.Ex) == 6 }
            {
              return TakeB(t);
            }
            """,
            DiagnosticCodes.DeclaredTypeMismatch,
            "A value of type `Totalled` cannot fill the `B` slot required here by parameter 'b' of function 'TakeB': "
            + "`Totalled` is a trait, and a trait value converts to no type that declares it. "
            + "Pass a value of type `B`, or declare the slot as `Totalled`.",
            (17, 16));

    /// <summary>One layer inside an <c>Option</c> or a <c>List</c> the
    /// declarations are judged the same way.</summary>
    [Theory]
    [InlineData("pure R(): Option<B>\n  verify \"r\" { () == None }\n{\n  return Some(A.Ex);\n}",
        "A value of type `Option<A>` cannot fill the `Option<B>` slot required here: `A` and `B` are different "
        + "declarations, and a declared type converts to no other. Pass a value of type `Option<B>`, or declare the slot as `Option<A>`.",
        18, 10)]
    [InlineData("pure R(xs: List<A>): List<B>\n  verify \"r\" { ([A.Ex]) == [] }\n{\n  return xs;\n}",
        "A value of type `List<A>` cannot fill the `List<B>` slot required here: `A` and `B` are different "
        + "declarations, and a declared type converts to no other. Pass a value of type `List<B>`, or declare the slot as `List<A>`.",
        18, 10)]
    public void AnotherDeclarationInsideAContainer_IsRefused(string declarations, string message, int line, int column) =>
        AssertRefused($"module App\n{TwoShapes}\n{declarations}\n", DiagnosticCodes.DeclaredTypeMismatch, message, (line, column));

    /// <summary><c>==</c> between two declarations was the host's failed
    /// inference of <c>TrulicEquality.AreEqual&lt;T&gt;</c>.</summary>
    [Fact]
    public void AnEqualityBetweenTwoDeclarations_IsRefused() =>
        AssertRefused("""
            module App
            shape A {
              Total: Integer
              example Ex { Total: 5 }
            }
            shape B {
              Total: Integer
              example Ex { Total: 5 }
            }
            pure Same(a: A, b: B): Boolean
              verify "s" { (A.Ex, B.Ex) == false }
            {
              return a == b;
            }
            """,
            DiagnosticCodes.DeclaredTypeMismatch,
            "`A == B` is not an equality this language defines: `A` and `B` are different declarations, "
            + "and a declared type converts to no other. Compare two values of one type.",
            (13, 10));

    // ------------------------------------------- generic instantiations

    private const string Box = """
        shape Box<T> {
          Payload: T
        }
        """;

    /// <summary>A member read through a local or a parameter of an
    /// instantiation is the argument, not the declaration's <c>T</c> (#1206).</summary>
    [Theory]
    [InlineData("pure P(): Integer\n  verify \"a\" { () == 1 }\n{\n  let b = Box<String> { Payload: \"x\" };\n  return b.Payload;\n}", 9, 10)]
    [InlineData("pure P(b: Box<String>): Integer\n  verify \"a\" { (Box<String> { Payload: \"x\" }) == 1 }\n{\n  return b.Payload;\n}", 8, 10)]
    public void AMemberOfAnInstantiatedValueAtASlotOfAnotherType_IsRefused(string function, int line, int column) =>
        AssertRefused($"module P.Loc\n{Box}\n{function}\n",
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "a `String` cannot fill the `Integer` slot required here: a `String` is not an `Integer`, "
            + "and this language defines no conversion between them.",
            (line, column));

    [Fact]
    public void ASomeOfAnotherInstantiation_IsRefused() =>
        AssertRefused($$"""
            module P.Somes
            {{Box}}
            pure P(): Option<Box<String>>
              verify "a" { () == None }
            {
              return Some(Box<Integer> { Payload: 1 });
            }
            """,
            DiagnosticCodes.GenericTypeArgumentMismatch,
            "A value of type `Option<Box<Integer>>` cannot fill the `Option<Box<String>>` slot required here: "
            + "its type arguments differ, and a generic type converts to no other instantiation of itself. "
            + "Build the value as a `Option<Box<String>>`, or declare the slot as `Option<Box<Integer>>`.",
            (8, 10));

    [Fact]
    public void AnEqualityBetweenTwoInstantiations_IsRefused() =>
        AssertRefused($$"""
            module P.Eq
            {{Box}}
            pure P(b: Box<Integer>): Boolean
              verify "a" { (Box<Integer> { Payload: 1 }) == false }
            {
              return b == Box<String> { Payload: "x" };
            }
            """,
            DiagnosticCodes.GenericTypeArgumentMismatch,
            "`Box<Integer> == Box<String>` is not an equality this language defines: their type arguments differ, "
            + "and a generic type converts to no other instantiation of itself. Compare two values of one instantiation.",
            (8, 10));

    /// <summary>A construction through an alias reached the host as a call
    /// of the alias wrapper with the base's fields, over a generic and a
    /// plain shape alike.</summary>
    [Theory]
    [InlineData("shape Box<T> {\n  Payload: T\n}\ntype IntBox: Box<Integer>", "IntBox", "Box<Integer>")]
    [InlineData("shape Plain {\n  Payload: Integer\n}\ntype IntBox: Plain", "IntBox", "Plain")]
    public void AConstructionThroughAnAlias_IsRefused(string declarations, string alias, string baseType) =>
        AssertRefused($$"""
            module P.Alias
            {{declarations}}
            pure P(n: Integer): {{alias}}
              verify "a" { (1) == {{alias}}({{baseType}} { Payload: 1 }) }
            {
              return {{alias}} { Payload: n };
            }
            """,
            DiagnosticCodes.ConstructionThroughAlias,
            $"`{alias}` is an alias of `{baseType}`, and a construction names the shape or entity it builds. "
            + $"Build the base and convert it: `{alias}({baseType} {{ ... }})`.",
            (9, 10));

    /// <summary>Over an alias chain the remedy builds the shape at its
    /// end, since a construction through the middle alias is refused too.</summary>
    [Fact]
    public void AConstructionThroughAnAliasChain_NamesTheShape() =>
        AssertRefused("""
            module P.Alias
            shape Bill {
              Total: Integer
            }
            type Billed: Bill
            type Outer: Billed
            pure P(n: Integer): Outer
              verify "a" { (1) == Outer(Bill { Total: 1 }) }
            {
              return Outer { Total: n };
            }
            """,
            DiagnosticCodes.ConstructionThroughAlias,
            "`Outer` is an alias of `Billed`, and a construction names the shape or entity it builds. "
            + "Build the base and convert it: `Outer(Bill { ... })`.",
            (10, 10));

    /// <summary>The remedy the refusal names runs.</summary>
    [Fact]
    public void AnAliasCallOverAConstruction_Runs() =>
        AssertRowsPass("""
            module P.AliasCall
            shape Box<T> {
              Payload: T
            }
            type IntBox: Box<Integer>
            pure P(n: Integer): IntBox
              verify "a" { (1) == IntBox(Box<Integer> { Payload: 1 }) }
            {
              return IntBox(Box<Integer> { Payload: n });
            }
            """);

    // ------------------------------------------------ trait lists (#1200)

    /// <summary>A shape that declares a trait is an element of a list of the
    /// trait, at <c>add</c>, <c>contains</c> and <c>set</c>.</summary>
    [Fact]
    public void ADeclaringShapeAtATraitListsElementSlot_Runs() =>
        AssertRowsPass("""
            module P.Tr
            trait Totalled {
              Total: Integer
            }
            shape Bill : Totalled {
              Total: Integer
              example Ex { Total: 3 }
            }
            pure Added(t: Totalled, b: Bill): Integer
              verify "added" { (Bill.Ex, Bill.Ex) == 2 }
            {
              return [t].add(b).length();
            }
            pure Has(t: Totalled, b: Bill): Boolean
              verify "has" { (Bill.Ex, Bill.Ex) == true }
            {
              return [t].contains(b);
            }
            pure Set(t: Totalled, b: Bill): Integer
              verify "set" { (Bill.Ex, Bill.Ex) == 1 }
            {
              return [t].set(0, b).length();
            }
            """);

    /// <summary>A shape that does not declare the trait stays refused.</summary>
    [Fact]
    public void AnUndeclaringShapeAtATraitListsElementSlot_IsRefused() =>
        AssertRefused("""
            module P.Tr
            trait Totalled {
              Total: Integer
            }
            shape Card : Totalled {
              Total: Integer
              example Ex { Total: 1 }
            }
            shape Bill {
              Total: Integer
              example Ex { Total: 3 }
            }
            pure Added(t: Totalled, b: Bill): Integer
              verify "added" { (Card.Ex, Bill.Ex) == 2 }
            {
              return [t].add(b).length();
            }
            """,
            DiagnosticCodes.IntrinsicArgumentType,
            "`add` on a value of type `List` takes an element of type `Totalled`, and `b` has type `Bill`.",
            (16, 18));
}
