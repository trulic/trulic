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
/// analysis and failed the host; each legal cell compiles and its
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
              return xs.Length;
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
              return b == Box<Integer> { Payload: 1 };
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
    /// the slot of its own declaration, and the rows of both modules run.</summary>
    [Fact]
    public void ASameNamedShapeOfEachModuleAtItsOwnSlot_Runs() =>
        AssertRowsPass(Lib, """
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
        "A value of type `A` cannot fill the `B` slot required here: `A` and `B` are different "
        + "declarations, and a declared type converts to no other. Pass a value of type `B`, or declare the slot as `A`.",
        18, 15)]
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
            "A value of type `Box<Integer>` cannot fill the `Box<String>` slot required here: "
            + "its type arguments differ, and a generic type converts to no other instantiation of itself. "
            + "Build the value as a `Box<String>`, or declare the slot as `Box<Integer>`.",
            (8, 15));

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
              return [t].add(b).Length;
            }
            pure Has(t: Totalled, b: Bill): Boolean
              verify "has" { (Bill.Ex, Bill.Ex) == true }
            {
              return [t].contains(b);
            }
            pure Set(t: Totalled, b: Bill): Integer
              verify "set" { (Bill.Ex, Bill.Ex) == 1 }
            {
              return [t].set(0, b).Length;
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
              return [t].add(b).Length;
            }
            """,
            DiagnosticCodes.IntrinsicArgumentType,
            "`add` on a value of type `List` takes an element of type `Totalled`, and `b` has type `Bill`.",
            (16, 18));


    // ------------------------------------------- Copilot round 1 (#1214)

    private static string SlotMessage(string by) =>
        $"A value of type `A` cannot fill the `B` slot required here{by}: `A` and `B` are different declarations, "
        + "and a declared type converts to no other. Pass a value of type `B`, or declare the slot as `A`.";

    /// <summary>An alias that names itself through a list, directly or
    /// through another alias, is judged once per pair and ends.</summary>
    [Fact]
    public void ASelfReferentialAliasAtItsOwnSlot_Runs() =>
        AssertRowsPass("""
            module P.Cyc
            type A: List<A>
            pure Echo(a: A): A
              verify "a" { ([]) == [] }
            {
              return a;
            }
            """);

    [Fact]
    public void TwoMutuallyReferentialAliasesAtTheirOwnSlots_AreQuiet()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module P.Cyc
            type C: List<D>
            type D: List<C>
            pure Echo(c: C, d: D): C
              verify "c" { ([], []) == [] }
            {
              return c;
            }
            """)]).Diagnostics;
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>A literal seed takes the targeted slot's element type, so a
    /// step that gives a list of the trait fits a trait list return.</summary>
    [Fact]
    public void AListSeedOfADeclaringShapeAtATraitListReturn_Runs() =>
        AssertRowsPass("""
            module P.Seed
            trait Totalled {
              Total: Integer
            }
            shape Bill : Totalled {
              Total: Integer
              example Ex { Total: 3 }
            }
            pure F(xs: List<Integer>, bill: Bill, totals: List<Totalled>): List<Totalled>
              verify "f" { ([1], Bill.Ex, [Bill.Ex]) == [Bill.Ex] }
            {
              return xs.fold([bill], acc => x => totals);
            }
            """);

    /// <summary>Every leaf of a branching step is judged at the seed.</summary>
    [Theory]
    [InlineData("pure F(xs: List<Integer>, a: A, b: B): B\n  verify \"v\" { ([], A.Ex, B.Ex) == B.Ex }\n{\n  return xs.fold(b, acc => x => if (x > 0) { a } else { acc });\n}", 18, 46)]
    [InlineData("pure F(xs: List<Integer>, a: A, b: B): B\n  verify \"v\" { ([], A.Ex, B.Ex) == B.Ex }\n{\n  return xs.fold(b, acc => x => match x {\n    0 => acc\n    _ => a\n  });\n}", 20, 10)]
    [InlineData("pure F(xs: List<Boolean>, a: A, b: B): B\n  verify \"v\" { ([], A.Ex, B.Ex) == B.Ex }\n  verify \"w\" { ([true, false], A.Ex, B.Ex) == B.Ex }\n{\n  return xs.fold(b, acc => x => table (x) {\n    (true) => a\n    (false) => acc\n  });\n}", 20, 15)]
    [InlineData("pure F(xs: List<Option<A>>, b: B): B\n  verify \"v\" { ([], B.Ex) == B.Ex }\n  verify \"w\" { ([Some(A.Ex), None], B.Ex) == B.Ex }\n{\n  return xs.fold(b, acc => x => match x {\n    Some(p) => p\n    None => acc\n  });\n}", 20, 16)]
    public void ABranchOfAFoldStepOfAnotherDeclaration_IsRefused(string declarations, int line, int column) =>
        AssertRefused($"module App\n{TwoShapes}\n{declarations}\n", DiagnosticCodes.DeclaredTypeMismatch,
            SlotMessage(" by the seed of 'fold'"), (line, column));

    /// <summary>Every leaf of a payload is judged at the payload slot,
    /// through each <c>Option</c> layer.</summary>
    [Theory]
    [InlineData("pure F(flag: Boolean, a: A, b: B): Option<B>\n  verify \"v\" { (true, A.Ex, B.Ex) == None }\n{\n  return Some(if (flag) { a } else { b });\n}", 18, 27)]
    [InlineData("pure F(flag: Boolean, a: A, b: B): Option<Option<B>>\n  verify \"v\" { (true, A.Ex, B.Ex) == None }\n{\n  return Some(Some(if (flag) { a } else { b }));\n}", 18, 32)]
    [InlineData("pure F(flag: Boolean, a: A, b: B): Option<List<B>>\n  verify \"v\" { (true, A.Ex, B.Ex) == None }\n{\n  return Some([if (flag) { a } else { b }]);\n}", 18, 28)]
    public void ABranchOfAPayloadOfAnotherDeclaration_IsRefused(string declarations, int line, int column) =>
        AssertRefused($"module App\n{TwoShapes}\n{declarations}\n", DiagnosticCodes.DeclaredTypeMismatch,
            SlotMessage(""), (line, column));

    /// <summary>A qualified spelling is the foreign-variant rule's only when
    /// the slot has variants: an enum member at a shape slot, and a call
    /// through an import qualifier, take this judgement.</summary>
    [Fact]
    public void AnEnumMemberAtAShapeSlot_IsRefused() =>
        AssertRefused($$"""
            module App
            {{TwoShapes}}
            enum Color {
              Red
            }
            pure G(): Integer
              verify "g" { () == 6 }
            {
              return Echo(Color.Red);
            }
            """,
            DiagnosticCodes.DeclaredTypeMismatch,
            "A value of type `Color` cannot fill the `B` slot required here by parameter 'b' of function 'Echo': "
            + "`Color` and `B` are different declarations, and a declared type converts to no other. "
            + "Pass a value of type `B`, or declare the slot as `Color`.",
            (21, 15));

    [Fact]
    public void AnImportedEnumCallAtAShapeSlot_IsRefused() =>
        AssertRefused(["""
            module Lib.Colors
            enum Color {
              Red
            }
            pure Pick(): Color
              verify "p" { () == Color.Red }
            {
              return Color.Red;
            }
            """, $$"""
            module App
            import Lib.Colors as L
            {{TwoShapes}}
            pure G(): Integer
              verify "g" { () == 6 }
            {
              return Echo(L.Pick());
            }
            """],
            DiagnosticCodes.DeclaredTypeMismatch,
            "A value of type `Color` cannot fill the `B` slot required here by parameter 'b' of function 'Echo': "
            + "`Color` and `B` are different declarations, and a declared type converts to no other. "
            + "Pass a value of type `B`, or declare the slot as `Color`.",
            (19, 15));


    // ------------------------------------------- Copilot round 2 (#1214)

    /// <summary>An alias over a declaring shape lands at a trait list's
    /// element as at any trait slot, through each member that takes one.</summary>
    [Fact]
    public void AnAliasOverADeclaringShapeAtATraitListsElementSlot_Runs() =>
        AssertRowsPass("""
            module App
            trait Totalled {
              Total: Integer
            }
            shape Bill : Totalled {
              Total: Integer
              example Ex { Total: 3 }
            }
            type Billed: Bill
            pure Added(xs: List<Totalled>, b: Billed): Integer
              verify "a" { ([Bill.Ex], Billed(Bill.Ex)) == 2 }
            {
              return xs.add(b).Length;
            }
            pure Has(xs: List<Totalled>, b: Billed): Boolean
              verify "h" { ([Bill.Ex], Billed(Bill.Ex)) == true }
            {
              return xs.contains(b);
            }
            pure Put(xs: List<Totalled>, b: Billed): Integer
              verify "p" { ([Bill.Ex], Billed(Bill.Ex)) == 1 }
            {
              return xs.set(0, b).Length;
            }
            """);

    /// <summary>A match-arm binder in a fold step types as the arm binds
    /// it, so a payload that shadows an outer name of another declaration
    /// runs.</summary>
    [Fact]
    public void AFoldStepArmBinderThatShadowsAnOuterName_Runs() =>
        AssertRowsPass($$"""
            module App
            {{TwoShapes}}
            pure F(xs: List<Option<B>>, a: A, b: B): Integer
              verify "v" { ([], A.Ex, B.Ex) == 6 }
              verify "w" { ([Some(B.Ex), None], A.Ex, B.Ex) == 6 }
            {
              let r = xs.fold(b, acc => x => match x {
                Some(a) => a
                None => acc
              });
              return r.Total + 0 * a.Total;
            }
            """);

    /// <summary>A qualified call of a function that shares a variant's name
    /// is a call, not the variant: at an unrelated enum it is this rule's.</summary>
    [Fact]
    public void AnImportedCallNamedLikeAVariantAtAnotherEnum_IsRefused() =>
        AssertRefused(["""
            module Lib.Colors
            enum Color {
              Pick
            }
            pure Pick(): Color
              verify "p" { () == Color.Pick }
            {
              return Color.Pick;
            }
            """, """
            module App
            import Lib.Colors as L
            enum Shade {
              Dark
            }
            pure G(): Shade
              verify "g" { () == Shade.Dark }
            {
              return L.Pick();
            }
            """],
            DiagnosticCodes.DeclaredTypeMismatch,
            "A value of type `Color` cannot fill the `Shade` slot required here: `Color` and `Shade` are different "
            + "declarations, and a declared type converts to no other. "
            + "Pass a value of type `Shade`, or declare the slot as `Color`.",
            (9, 10));


    // ------------------------------------------- Copilot round 3 (#1214)

    private const string EqualityOperands =
        "pure F(flag: Boolean, a: A, b: B, o: Option<Box<String>>, i: Box<Integer>, s: Box<String>): Boolean\n"
        + "  verify \"v\" { (true, A.Ex, B.Ex, None, Box<Integer> { Payload: 1 }, Box<String> { Payload: \"s\" }) == false }\n"
        + "  verify \"w\" { (false, A.Ex, B.Ex, None, Box<Integer> { Payload: 1 }, Box<String> { Payload: \"s\" }) == false }\n"
        + "{\n  return ";

    /// <summary>An operand of <c>==</c> or <c>!=</c> that types as nothing
    /// as a whole is each of its results, through a <c>Some</c>, against the
    /// operand that types, in either order.</summary>
    [Theory]
    [InlineData("a == (if (flag) { a } else { b })", "`A == B`", 39)]
    [InlineData("(if (flag) { a } else { b }) != b", "`A != B`", 23)]
    [InlineData("Some(if (flag) { a } else { b }) == Some(b)", "`A == B`", 27)]
    [InlineData("o == Some(if (flag) { i } else { s })", "`Box<String> == Box<Integer>`", 32)]
    [InlineData("Some(if (flag) { i } else { s }) != o", "`Box<Integer> != Box<String>`", 27)]
    [InlineData("s == (if (flag) { s } else { i })", "`Box<String> == Box<Integer>`", 39)]
    public void ABranchOfAnEqualityOperandOfAnotherType_IsRefused(string comparison, string pair, int column)
    {
        var generic = pair.StartsWith("`Box", StringComparison.Ordinal);
        AssertRefused($"module App\n{TwoShapes}\n{Box}\n{EqualityOperands}{comparison};\n}}\n",
            generic ? DiagnosticCodes.GenericTypeArgumentMismatch : DiagnosticCodes.DeclaredTypeMismatch,
            pair + " is not an equality this language defines: "
            + (generic
                ? "their type arguments differ, and a generic type converts to no other instantiation of itself. "
                  + "Compare two values of one instantiation."
                : "`A` and `B` are different declarations, and a declared type converts to no other. "
                  + "Compare two values of one type."),
            (22, column));
    }

    /// <summary>A fold nested in a targeted fold's step accumulates at the
    /// slot too: the outer accumulator is the slot's list, not the seed's.</summary>
    [Fact]
    public void AFoldNestedInATargetedFoldsStep_Runs() =>
        AssertRowsPass("""
            module P.Seed
            trait Totalled {
              Total: Integer
            }
            shape Bill : Totalled {
              Total: Integer
              example Ex { Total: 3 }
            }
            pure F(xs: List<Integer>, bill: Bill, totals: List<Totalled>): List<Totalled>
              verify "f" { ([1], Bill.Ex, [Bill.Ex]) == [Bill.Ex] }
            {
              return xs.fold([bill], acc => x => xs.fold(acc, inner => y => totals));
            }
            """);

    /// <summary>A <c>map</c> callback that branches lands each result at the
    /// element, at a return, inside a <c>Some</c> and in a fold step.</summary>
    [Theory]
    [InlineData("List<B>", "xs.map(x => if (x > 0) { a } else { b })", "", 19, 35)]
    [InlineData("List<B>", "xs.map(x => match x {\n    0 => b\n    _ => a\n  })", "", 21, 10)]
    [InlineData("Option<List<B>>", "Some(xs.map(x => if (x > 0) { a } else { b }))", "", 19, 40)]
    [InlineData("List<B>", "xs.fold([b], acc => x => acc.map(y => if (x > 0) { y } else { a }))", " by the seed of 'fold'", 19, 72)]
    public void ABranchOfAMapCallbackOfAnotherDeclaration_IsRefused(
        string returns, string value, string by, int line, int column) =>
        AssertRefused(
            $"module App\n{TwoShapes}\npure F(xs: List<Integer>, a: A, b: B): {returns}\n"
            + "  verify \"v\" { ([], A.Ex, B.Ex) == " + (returns.StartsWith("Option", StringComparison.Ordinal) ? "None" : "[]") + " }\n"
            + "  verify \"w\" { ([1], A.Ex, B.Ex) == " + (returns.StartsWith("Option", StringComparison.Ordinal) ? "None" : "[]") + " }\n"
            + $"{{\n  return {value};\n}}\n",
            DiagnosticCodes.DeclaredTypeMismatch, SlotMessage(by), (line, column));

    /// <summary>Two shapes of one trait in a branching <c>map</c> callback
    /// join at a trait list's element.</summary>
    [Fact]
    public void ABranchingMapCallbackOfTwoShapesOfATrait_Runs() =>
        AssertRowsPass("""
            module App
            trait Totalled {
              Total: Integer
            }
            shape Bill : Totalled {
              Total: Integer
              example Ex { Total: 3 }
            }
            shape Card : Totalled {
              Total: Integer
              example Ex { Total: 4 }
            }
            pure F(xs: List<Integer>, bill: Bill, card: Card): Integer
              verify "v" { ([0, 1], Bill.Ex, Card.Ex) == 7 }
              verify "w" { ([], Bill.Ex, Card.Ex) == 0 }
            {
              let totals: List<Totalled> = xs.map(x => if (x > 0) { bill } else { card });
              return totals.fold(0, acc => t => acc + t.Total);
            }
            """);


    // ------------------------------------------- Copilot round 4 (#1214)

    /// <summary>Retyping a targeted fold's step keeps the <c>let</c>
    /// equations above it, so a constant <c>let</c> still reads as its
    /// initializer inside the step.</summary>
    [Fact]
    public void ALetConstantInATargetedFoldsStep_Runs() =>
        AssertRowsPass("""
            module App
            pure Id(v: Integer): Integer
              verify "i" { (1) == 1 }
            {
              return v;
            }
            pure F(xs: List<Integer>): List<Integer>
              verify "f" { ([7]) == [1] }
              verify "e" { ([]) == [] }
            {
              let n = 1;
              return xs.fold([], acc => x => [Id(n)]);
            }
            """);

    /// <summary>A branching <c>map</c> callback lands at its element under
    /// a cast, so results of a narrower number, an alias, a <c>Decimal</c>
    /// or an <c>Option</c> fill a list of the element.</summary>
    [Theory]
    [InlineData("type Unused: Integer", "xs: List<Integer>, a: Integer, b: Integer", "List<Decimal>",
        "([1, 0], 2, 3) == [2, 3]", "xs.map(x => if (x > 0) { a } else { b })")]
    [InlineData("type Unused: Integer", "xs: List<Integer>, a: Integer, b: Integer", "List<Decimal>",
        "([1, 0], 2, 3) == [3, 2]", "xs.map(x => match x {\n    0 => a\n    _ => b\n  })")]
    [InlineData("type Unused: Integer", "xs: List<Integer>", "List<Decimal>",
        "([2, 0]) == [2.0, 0.0]", "xs.map(x => if (x > 0) { x } else { 0 })")]
    [InlineData("type Unused: Integer", "xs: List<Integer>", "List<Option<Integer>>",
        "([2, 0]) == [Some(2), None]", "xs.map(x => if (x > 0) { Some(x) } else { None })")]
    [InlineData("type Count: Integer", "xs: List<Integer>, a: Count, b: Count", "List<Count>",
        "([1, 0], Count(1), Count(2)) == [Count(1), Count(2)]", "xs.map(x => if (x > 0) { a } else { b })")]
    public void ABranchingMapCallbackAtItsElement_Runs(
        string declarations, string parameters, string returns, string row, string value) =>
        AssertRowsPass($"module App\n{declarations}\npure F({parameters}): {returns}\n"
            + $"  verify \"v\" {{ {row} }}\n{{\n  return {value};\n}}\n");

    private const string BothBranch =
        "module App\nshape A {\n  Total: Integer\n  example Ex { Total: 5 }\n}\n"
        + "shape B {\n  Total: Integer\n  example Ex { Total: 6 }\n}\ntype BA: B\n"
        + "pure F(p: Boolean, q: Boolean, a: A, b: B, ba: BA): Boolean\n"
        + "  verify \"v\" { (true, false, A.Ex, B.Ex, BA(B.Ex)) == false }\n"
        + "  verify \"w\" { (false, true, A.Ex, B.Ex, BA(B.Ex)) == false }\n"
        + "{\n  return ";

    /// <summary>When neither operand of <c>==</c> or <c>!=</c> types as a
    /// whole, each result of the right is judged against the left's.</summary>
    [Theory]
    [InlineData("(if (p) { b } else { ba }) == (if (q) { b } else { a })", "`B == A`", 61)]
    [InlineData("(if (p) { b } else { ba }) != (if (q) { b } else { a })", "`B != A`", 61)]
    public void ABranchOfAnEqualityWhereBothOperandsBranch_IsRefused(string comparison, string pair, int column) =>
        AssertRefused($"{BothBranch}{comparison};\n}}\n", DiagnosticCodes.DeclaredTypeMismatch,
            pair + " is not an equality this language defines: `B` and `A` are different declarations, "
            + "and a declared type converts to no other. Compare two values of one type.",
            (15, column));

    /// <summary>Two operands whose own branches give no common type are
    /// each refused at the result that disagrees (#1216), and the pair is
    /// not judged again.</summary>
    [Fact]
    public void EachMismatchedResultOfTwoBranchingOperands_IsRefused()
    {
        var diagnostics = SemanticAnalyzer.Analyze(
            [TrulicParser.Parse($"{BothBranch}(if (p) {{ a }} else {{ b }}) == (if (q) {{ b }} else {{ a }});\n}}\n")]).Diagnostics;
        var refusals = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.All(refusals, d => Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, d.Code));
        Assert.All(refusals, d => Assert.StartsWith("The branches of this `if` give ", d.Message, StringComparison.Ordinal));
        Assert.Equal([(15, 31), (15, 60)], refusals.Select(d => (d.Location.Line, d.Location.Column)).Order());
    }


    // --------------------------------------------- results no slot types (#1216)

    private const string NoSlot =
        "module App\nshape A {\n  Total: Integer\n  example Ex { Total: 5 }\n}\n"
        + "shape B {\n  Total: Integer\n  example Ex { Total: 6 }\n}\ntype BA: B\n"
        + "shape Box<T> {\n  Payload: T\n}\n"
        + "union U {\n  Has(Item: B)\n  Not\n}\n"
        + "trait Totalled {\n  Total: Integer\n}\n"
        + "shape Bill : Totalled {\n  Total: Integer\n  example Ex { Total: 3 }\n}\n"
        + "shape Card : Totalled {\n  Total: Integer\n  example Ex { Total: 4 }\n}\n"
        + "pure F(p: Boolean, q: Boolean, n: Integer, a: A, b: B, ba: BA, dec: Decimal, i: Box<Integer>, i2: Box<Integer>, "
        + "s: Box<String>, bill: Bill, card: Card, t: Totalled, ob: Option<B>, xs: List<Integer>): Integer\n"
        + "  verify \"v\" { (true, false, 0, A.Ex, B.Ex, BA(B.Ex), 1, Box<Integer> { Payload: 1 }, Box<Integer> { Payload: 2 }, "
        + "Box<String> { Payload: \"s\" }, Bill.Ex, Card.Ex, Bill.Ex, None, [1]) == 0 }\n"
        + "  verify \"w\" { (false, true, 1, A.Ex, B.Ex, BA(B.Ex), 1, Box<Integer> { Payload: 1 }, Box<Integer> { Payload: 2 }, "
        + "Box<String> { Payload: \"s\" }, Bill.Ex, Card.Ex, Bill.Ex, None, [1]) == 0 }\n"
        + "{\n";

    /// <summary>A branch no slot types whose results share a type runs: one
    /// type, an alias and its base in either order (also inside a list
    /// literal, a <c>Some</c>, a <c>map</c> callback and a <c>match</c>), the
    /// variants of one union, <c>None</c> beside <c>Some</c>, an
    /// <c>Option</c> variable beside a <c>Some</c>, one instantiation, two
    /// numbers, a shape beside a trait it declares, two shapes of one
    /// trait, which join at it (#1241, D4), and a builder of one type.</summary>
    [Theory]
    [InlineData("let v = if (p) { b } else { b };\n  return v.Total - 6;")]
    [InlineData("let v = if (p) { ba } else { b };\n  return v.Total - 6;")]
    [InlineData("let v = if (p) { b } else { ba };\n  return v.Total - 6;")]
    [InlineData("return [if (p) { b } else { ba }].Length - 1;")]
    [InlineData("let v = Some(if (p) { b } else { ba });\n  return 0;")]
    [InlineData("let v = xs.map(x => if (p) { b } else { ba });\n  return v.Length - 1;")]
    [InlineData("let v = match n {\n    0 => b\n    _ => ba\n  };\n  return v.Total - 6;")]
    [InlineData("let v = if (p) { U.Has(b) } else { U.Not };\n  return 0;")]
    [InlineData("let v = if (p) { None } else { Some(b) };\n  return 0;")]
    [InlineData("let v = if (p) { ob } else { Some(b) };\n  return 0;")]
    [InlineData("let v = if (p) { i } else { i2 };\n  return 0;")]
    [InlineData("let v = if (p) { dec } else { n };\n  return 0;")]
    [InlineData("let v = if (p) { n } else { dec };\n  return 0;")]
    [InlineData("let v = if (p) { bill } else { t };\n  return 0;")]
    [InlineData("let v = if (p) { t } else { bill };\n  return 0;")]
    [InlineData("let v = if (p) { bill } else { card };\n  return v.Total - v.Total;")]
    [InlineData("let v = [if (p) { bill } else { card }].Length;\n  return v - 1;")]
    [InlineData("let v = match n {\n    0 => bill\n    1 => card\n    _ => card\n  };\n  return v.Total - v.Total;")]
    [InlineData("let v = List.Repeat(if (p) { b } else { b }, 1);\n  return v.Length - 1;")]
    [InlineData("let v = [b].add(if (p) { b } else { b });\n  return v.Length - 2;")]
    [InlineData("return if ((if (p) { b } else { ba }) == (if (q) { ba } else { b })) { 0 } else { 0 };")]
    [InlineData("let v = if (p) { [b] } else { [ba] };\n  return v.Length - 1;")]
    [InlineData("let v = if (p) { Some(b) } else { Some(ba) };\n  return 0;")]
    [InlineData("let v = table (p) {\n    (true) => b\n    (false) => ba\n  };\n  return v.Total - 6;")]
    [InlineData("let v = match ob {\n    Some(x) => x\n    None => ba\n  };\n  return v.Total - 6;")]
    [InlineData("let v = if (p) { [] } else { [b] };\n  return v.Length * 0;")]
    [InlineData("let v = if (p) { [b] } else { [] };\n  return v.Length * 0;")]
    [InlineData("return (if (p) { [] } else { [b] }).Length * 0;")]
    [InlineData("let seed = if (xs.Length > 0) { [] } else { [0] };\n  return xs.fold(seed, acc => x => acc.add(x)).Length - 1;")]
    [InlineData("return (if (p) { [b] } else { [ba] }).Length - 1;")]
    public void ABranchNoSlotTypesWhoseResultsAgree_Runs(string body) =>
        AssertRowsPass($"{NoSlot}  {body}\n}}\n");

    /// <summary>The declaration a type names inside its <c>Option</c> and
    /// <c>List</c> layers.</summary>
    private static string Declaration(string type) =>
        System.Text.RegularExpressions.Regex.Replace(type, "^((Option|List)<)+|>+$", "");

    private static string BranchMessage(string kind, string first, string other, bool generic) =>
        $"The branches of this {kind} give `{first}` and `{other}`, which have no common type: "
        + (generic
            ? "their type arguments differ, and a generic type converts to no other instantiation of itself"
            : $"`{Declaration(first)}` and `{Declaration(other)}` are different declarations, and a declared type converts to no other")
        + ". Nothing here states the type the value fills. "
        + "Make every branch give one type, or state the type, as `let v: T = …` does.";

    /// <summary>A branch no slot types whose results have no common type is
    /// refused at the first result that disagrees, wherever it stands: an
    /// unannotated <c>let</c>, a list literal, a <c>Some</c> payload, a
    /// <c>List.Repeat</c> item, an added item, a <c>map</c> callback, a
    /// receiver, a nested branch and two instantiations. The host found no
    /// type for the branch.</summary>
    [Theory]
    [InlineData("let v = if (p) { a } else { b };", "`if`", "A", "B", 33, 31)]
    [InlineData("let v = match n {\n    0 => a\n    _ => b\n  };", "`match`", "A", "B", 35, 10)]
    [InlineData("let v = table (p) {\n    (true) => a\n    (false) => b\n  };", "`table`", "A", "B", 35, 16)]
    [InlineData("let v = [if (p) { a } else { b }];", "`if`", "A", "B", 33, 32)]
    [InlineData("let v = Some(if (p) { a } else { b });", "`if`", "A", "B", 33, 36)]
    [InlineData("let v = List.Repeat(if (p) { a } else { b }, 1);", "`if`", "A", "B", 33, 43)]
    [InlineData("let v = xs.map(x => if (p) { a } else { b });", "`if`", "A", "B", 33, 43)]
    [InlineData("let v = if (p) { [a] } else { [b] };", "`if`", "List<A>", "List<B>", 33, 33)]
    [InlineData("let v = if (p) { Some(a) } else { Some(b) };", "`if`", "Option<A>", "Option<B>", 33, 37)]
    [InlineData("let v = if (p) { if (p) { a } else { a } } else { b };", "`if`", "A", "B", 33, 53)]
    [InlineData("let v = if (p) { i } else { s };", "`if`", "Box<Integer>", "Box<String>", 33, 31)]
    [InlineData("let v = (if (p) { [a] } else { [b] }).Length;", "`if`", "List<A>", "List<B>", 33, 34)]
    public void ABranchNoSlotTypesWhoseResultsDisagree_IsRefused(
        string body, string kind, string first, string other, int line, int column)
    {
        var generic = first.StartsWith("Box", StringComparison.Ordinal);
        AssertRefused($"{NoSlot}  {body}\n  return 0;\n}}\n",
            generic ? DiagnosticCodes.GenericTypeArgumentMismatch : DiagnosticCodes.DeclaredTypeMismatch,
            BranchMessage(kind, first, other, generic), (line, column));
    }

    /// <summary>Two operands of <c>==</c> that type as nothing, where a
    /// branch of either gives results of no common type (Copilot round 5):
    /// each such branch is refused, a <c>Some</c> beside a branch of
    /// <c>Some</c>s or of an <c>Option</c> variable, and two
    /// <c>List.Repeat</c>s.</summary>
    [Theory]
    [InlineData("Some(if (p) { a } else { b }) == (if (q) { Some(b) } else { Some(a) })", 33, 39)]
    [InlineData("Some(if (p) { a } else { b }) == (if (q) { ob } else { Some(a) })", 33, 39)]
    [InlineData("List.Repeat(if (p) { a } else { b }, 1) == List.Repeat(if (q) { b } else { a }, 1)", 33, 46)]
    public void ABranchOfTwoUntypedEqualityOperandsWithNoCommonType_IsRefused(string comparison, int line, int column)
    {
        var diagnostics = SemanticAnalyzer.Analyze(
            [TrulicParser.Parse($"{NoSlot}  return if ({comparison}) {{ 0 }} else {{ 0 }};\n}}\n")]).Diagnostics;
        var refusals = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.NotEmpty(refusals);
        Assert.All(refusals, d => Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, d.Code));
        Assert.All(refusals, d => Assert.StartsWith("The branches of this `if` give ", d.Message, StringComparison.Ordinal));
        Assert.Equal((line, column), (refusals[0].Location.Line, refusals[0].Location.Column));
    }

    /// <summary>A branch beside a <c>Some</c> of a branch is typed as a
    /// whole (#1241: <c>None</c> takes the other result's type), so the
    /// <c>Some(Some(b))</c> side meets the <c>Some(a)</c> side one
    /// <c>Some</c> deeper and the equality is refused where it stands.</summary>
    [Fact]
    public void AResultOfAnUntypedOperandIsJudgedInsideItsContainers() =>
        AssertRefused($"{NoSlot}  return if ((if (p) {{ Some(Some(b)) }} else {{ None }}) == Some(if (q) {{ Some(a) }} else {{ None }})) {{ 0 }} else {{ 0 }};\n}}\n",
            DiagnosticCodes.DeclaredTypeMismatch,
            "`Option<Option<B>> == Option<Option<A>>` is not an equality this language defines: `B` and `A` are different declarations, "
            + "and a declared type converts to no other. Compare two values of one type.",
            (33, 15));

    /// <summary>An item added to a list that types is the list's element,
    /// so each result of a branching item is judged there (<c>TRULIC2132</c>)
    /// and a declaring shape fills a trait list; two builders of different
    /// lists compare as their lists (Copilot round 5).</summary>
    [Fact]
    public void ABranchingItemAddedToATypedList_IsJudgedAtTheElement()
    {
        AssertRefused($"{NoSlot}  let v = [a].add(if (p) {{ a }} else {{ b }});\n  return 0;\n}}\n",
            DiagnosticCodes.IntrinsicArgumentType,
            "`add` on a value of type `List` takes an element of type `A`, and the result `b` of its argument has type `B`.",
            (33, 39));
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(
            $"{NoSlot}  return if ([b].add(if (p) {{ a }} else {{ b }}) == [a].add(if (q) {{ b }} else {{ a }})) {{ 0 }} else {{ 0 }};\n}}\n")]).Diagnostics;
        Assert.Equal(
            [(DiagnosticCodes.DeclaredTypeMismatch, 33, 14),
             (DiagnosticCodes.IntrinsicArgumentType, 33, 31), (DiagnosticCodes.IntrinsicArgumentType, 33, 67)],
            diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => (d.Code, d.Location.Line, d.Location.Column)).OrderByDescending(d => d.Code).ThenBy(d => d.Column));
    }

    [Fact]
    public void ABranchingItemOfTwoShapesAddedToATraitList_Runs() =>
        AssertRowsPass($"{NoSlot}  return [t].add(if (p) {{ bill }} else {{ card }}).Length - 2;\n}}\n");

    // ------------------------------------------- Copilot round 6 (#1214)

    private static readonly string Stored = NoSlot
        .Replace("xs: List<Integer>): Integer", "xs: List<Integer>, xba: List<BA>, xb: List<B>, oba: Option<BA>, ints: List<Integer>, texts: List<String>): Integer", StringComparison.Ordinal)
        .Replace("None, [1]) == 0 }", "None, [1], [BA(B.Ex)], [B.Ex], Some(BA(B.Ex)), [1], [\"s\"]) == 0 }", StringComparison.Ordinal);

    /// <summary>Results that clash in pairs still share a type when one of
    /// them is a trait every other result declares, judged over the whole
    /// set: a nested <c>if</c> in either order, a three-arm <c>match</c>, a
    /// <c>table</c>, a list literal and a member read of the join, which the
    /// binder types and the emitter lands at the trait.</summary>
    [Theory]
    [InlineData("let v = if (p) { bill } else { if (q) { card } else { t } };\n  return v.Total * 0;")]
    [InlineData("let v = if (p) { t } else { if (q) { card } else { bill } };\n  return v.Total * 0;")]
    [InlineData("let v = match n {\n    0 => bill\n    1 => card\n    _ => t\n  };\n  return v.Total * 0;")]
    [InlineData("let v = table (p) {\n    (true) => card\n    (false) => t\n  };\n  return v.Total * 0;")]
    [InlineData("return [if (p) { bill } else { if (q) { card } else { t } }].Length - 1;")]
    [InlineData("return (match n {\n    0 => bill\n    1 => card\n    _ => t\n  }).Total * 0;")]
    public void ResultsThatJoinAtATraitOneOfThemIs_Run(string body) =>
        AssertRowsPass($"{NoSlot}  {body}\n}}\n");

    /// <summary>A list of a shape beside a list of its trait has no common
    /// type: the host converts no container to one of another
    /// element.</summary>
    [Theory]
    [InlineData("let v = if (p) { [bill] } else { [t] };", "`if`", "List<Bill>", "List<Totalled>", 33, 36)]
    public void ResultsWithNoTraitResult_AreRefused(string body, string kind, string first, string other, int line, int column) =>
        AssertRefused($"{NoSlot}  {body}\n  return 0;\n}}\n", DiagnosticCodes.DeclaredTypeMismatch,
            BranchMessage(kind, first, other, generic: false), (line, column));

    /// <summary>A constant result of a branching intrinsic argument fits
    /// only a slot it spells, so a <c>Boolean</c> or a number at a shape
    /// element, a <c>Boolean</c> or a <c>String</c> at an <c>Integer</c>
    /// element and a <c>Some(true)</c> at an <c>Option&lt;B&gt;</c> are
    /// refused where they stand; an integer literal at a <c>Decimal</c>
    /// element still fits.</summary>
    [Theory]
    [InlineData("[b].add(if (p) { b } else { true })", "an element of type `B`", "true", "Boolean", "", 39)]
    [InlineData("[b].add(if (p) { b } else { 1 })", "an element of type `B`", "1", "Integer", "", 39)]
    [InlineData("ints.add(if (p) { n } else { true })", "an element of type `Integer`", "true", "Boolean", "", 40)]
    [InlineData("ints.add(if (p) { n } else { \"s\" })", "an element of type `Integer`", "\"s\"", "String", "", 40)]
    [InlineData("[ob].add(if (p) { ob } else { Some(true) })", "an element of type `Option<B>`", "true", "Boolean", " (a `B` inside its `Some`)", 46)]
    public void AConstantResultOfABranchingArgumentThatDoesNotSpellItsSlot_IsRefused(
        string call, string requirement, string written, string type, string inside, int column) =>
        AssertRefused($"{Stored}  let v = {call};\n  return 0;\n}}\n", DiagnosticCodes.IntrinsicArgumentType,
            $"`add` on a value of type `List` takes {requirement}{inside}, and the result `{written}` of its argument has type `{type}`.",
            (33, column));

    [Fact]
    public void AnIntegerLiteralResultAtADecimalElement_Runs() =>
        AssertRowsPass($"{NoSlot}  let v = [dec].add(if (p) {{ 1 }} else {{ dec }});\n  return v.Length - 2;\n}}\n");

    private const string TraitList = """
        module App
        trait Totalled {
          Total: Integer
        }
        shape Bill : Totalled {
          Total: Integer
          example Ex { Total: 3 }
        }
        shape Card : Totalled {
          Total: Integer
          example Ex { Total: 4 }
        }
        pure H(ts: List<Totalled>): Integer
          verify "h" { ([Bill.Ex]) == 1 }
        {
          return ts.Length;
        }
        """;

    /// <summary>A receiver a slot types is not one nothing types: a list of
    /// two shapes, a branching receiver and a chain of builders that a
    /// <c>List&lt;Totalled&gt;</c> return, argument or annotated
    /// <c>let</c> reaches take the trait.</summary>
    [Theory]
    [InlineData("return H([if (p) { bill } else { card }].add(t));")]
    [InlineData("return H((if (p) { [bill] } else { [card] }).add(t));")]
    [InlineData("return H([if (p) { bill } else { card }].add(t).add(bill)) - 1;")]
    [InlineData("let v: List<Totalled> = [if (p) { bill } else { card }].add(t);\n  return v.Length;")]
    public void AReceiverASlotTypes_Runs(string body) =>
        AssertRowsPass($"{TraitList}\npure F(p: Boolean, bill: Bill, card: Card, t: Totalled): Integer\n"
            + "  verify \"v\" { (true, Bill.Ex, Card.Ex, Bill.Ex) == 2 }\n  verify \"w\" { (false, Bill.Ex, Card.Ex, Bill.Ex) == 2 }\n"
            + $"{{\n  {body}\n}}\n");

    [Fact]
    public void ATraitListReturnBuiltFromABranchingReceiver_Runs() =>
        AssertRowsPass($"{TraitList}\npure F(p: Boolean, bill: Bill, card: Card, t: Totalled): List<Totalled>\n"
            + "  verify \"v\" { (true, Bill.Ex, Card.Ex, Bill.Ex) == [Bill.Ex, Bill.Ex] }\n"
            + "{\n  return [if (p) { bill } else { card }].add(t);\n}\n");

    /// <summary>An empty list beside lists of no common type stays
    /// refused.</summary>
    [Fact]
    public void AnEmptyListBesideListsOfNoCommonType_IsRefused() =>
        AssertRefused($"{Stored}  let v = match n {{\n    0 => []\n    1 => ints\n    _ => texts\n  }};\n  return 0;\n}}\n",
            DiagnosticCodes.ListLiteralNeedsElementType,
            "An empty list literal here is the value of a `let` that states no type, so it has no element type. "
            + "Write the typed empty list `List<T> { }`, or declare the type the value fills.",
            (34, 10));

    /// <summary>Stored lists and options whose element differs by an alias
    /// over one declaration join at the declaration and convert element by
    /// element: two variables, a variable beside a literal, nested, in a
    /// <c>match</c>, a <c>table</c>, a list, a <c>Some</c>, a receiver and
    /// an operand of <c>==</c>.</summary>
    [Theory]
    [InlineData("let v = if (p) { xba } else { xb };\n  return v.Length - 1;")]
    [InlineData("let v = if (p) { oba } else { ob };\n  return 0;")]
    [InlineData("let v = if (p) { xba } else { [b] };\n  return v.Length - 1;")]
    [InlineData("let v = if (p) { [ba] } else { xb };\n  return v.Length - 1;")]
    [InlineData("let v = if (p) { xba } else { if (q) { xb } else { [ba] } };\n  return v.Length - 1;")]
    [InlineData("let v = match n {\n    0 => xba\n    _ => xb\n  };\n  return v.Length - 1;")]
    [InlineData("let v = table (p) {\n    (true) => oba\n    (false) => ob\n  };\n  return 0;")]
    [InlineData("return [if (p) { xba } else { xb }].Length - 1;")]
    [InlineData("let v = if (p) { Some(xba) } else { Some(xb) };\n  return 0;")]
    [InlineData("return (if (p) { xba } else { xb }).Length - 1;")]
    [InlineData("return if ((if (p) { xba } else { xb }) == xb) { 0 } else { 0 };")]
    [InlineData("let v = match n {\n    0 => []\n    1 => xba\n    _ => xb\n  };\n  return v.Length * 0;")]
    public void StoredContainersOfAnAliasAndItsBase_Run(string body) =>
        AssertRowsPass($"{Stored}  {body}\n}}\n");

    /// <summary>A stored container of an alias fills a slot of its base's
    /// container: a return, an argument and a field.</summary>
    [Theory]
    [InlineData("List<B>", "[B.Ex]", "return xba;")]
    [InlineData("Option<List<B>>", "Some([B.Ex])", "return Some(xba);")]
    [InlineData("Integer", "1", "return G(xba);")]
    [InlineData("Integer", "1", "let h = Holder { Items: xba };\n  return h.Items.Length;")]
    public void AStoredContainerOfAnAliasAtItsBasesSlot_Runs(string returns, string expected, string body) =>
        AssertRowsPass("module App\nshape B {\n  Total: Integer\n  example Ex { Total: 6 }\n}\ntype BA: B\n"
            + "shape Holder {\n  Items: List<B>\n}\n"
            + "pure G(ys: List<B>): Integer\n  verify \"g\" { ([B.Ex]) == 1 }\n{\n  return ys.Length;\n}\n"
            + $"pure F(xba: List<BA>): {returns}\n  verify \"v\" {{ ([BA(B.Ex)]) == {expected} }}\n{{\n  {body}\n}}\n");

    /// <summary>The containers of the grid below: a <c>Map</c> whose key or
    /// value differs by an alias, over a shape or over a built-in, nested in
    /// a <c>List</c> or an <c>Option</c> or holding one, or named by an alias
    /// over the map itself, each as
    /// (alias-side type, its value, base-side type, its value).</summary>
    private static readonly (string Alias, string AliasValue, string Base, string BaseValue)[] MapAliasContainers =
    [
        ("Map<String, BA>", "Map<String, BA> { \"k\": BA(B.Ex) }", "Map<String, B>", "Map<String, B> { \"k\": B.Ex }"),
        ("Map<BA, Integer>", "Map<BA, Integer> { BA(B.Ex): 1 }", "Map<B, Integer>", "Map<B, Integer> { B.Ex: 1 }"),
        ("Map<K, Integer>", "Map<K, Integer> { K(\"k\"): 1 }", "Map<String, Integer>", "Map<String, Integer> { \"k\": 1 }"),
        ("Map<String, List<BA>>", "Map<String, List<BA>> { \"k\": [BA(B.Ex)] }", "Map<String, List<B>>", "Map<String, List<B>> { \"k\": [B.Ex] }"),
        ("Option<Map<String, BA>>", "Some(Map<String, BA> { \"k\": BA(B.Ex) })", "Option<Map<String, B>>", "Some(Map<String, B> { \"k\": B.Ex })"),
        ("List<Map<String, BA>>", "[Map<String, BA> { \"k\": BA(B.Ex) }]", "List<Map<String, B>>", "[Map<String, B> { \"k\": B.Ex }]"),
        ("Prices", "Prices(Map<String, BA> { \"k\": BA(B.Ex) })", "Map<String, B>", "Map<String, B> { \"k\": B.Ex }"),
    ];

    /// <summary>Each container above in both directions (alias to base,
    /// base to alias), and a map of a shape at a map of a trait it declares,
    /// which converts in that direction only (§3.8).</summary>
    public static TheoryData<string, string, string, string> MapAliasCells()
    {
        var cells = new TheoryData<string, string, string, string>();
        foreach (var (alias, aliasValue, @base, baseValue) in MapAliasContainers)
        {
            cells.Add(alias, aliasValue, @base, baseValue);
            cells.Add(@base, baseValue, alias, aliasValue);
        }
        cells.Add("Map<String, Bill>", "Map<String, Bill> { \"k\": Bill.Ex }", "Map<String, Totalled>", "Map<String, Totalled> { \"k\": Bill.Ex }");
        return cells;
    }

    /// <summary>A stored map whose key or value is an alias fills a slot
    /// whose map holds the alias's base, and the reverse, as a list and an
    /// option do: the emitter converts it entry by entry. Each cell holds
    /// one function per position (a return, an argument, a field, an
    /// annotated <c>let</c>, a verify row's input and its expected value,
    /// a <c>Some</c> payload, a list element and a map entry), and each
    /// one's row passes.</summary>
    [Theory]
    [MemberData(nameof(MapAliasCells))]
    public void AStoredMapOfAnAliasAtItsBasesSlot_Runs(string from, string fromValue, string to, string toValue) =>
        AssertRowsPass("module App\nshape B {\n  N: Integer\n  example Ex { N: 1 }\n}\ntype BA: B\ntype K: String\ntype Prices: Map<String, BA>\n"
            + "trait Totalled {\n  Total: Integer\n}\nshape Bill : Totalled {\n  Total: Integer\n  example Ex { Total: 3 }\n}\n"
            + $"shape Holder {{\n  Items: {to}\n}}\n"
            + $"pure G(m: {to}): {to}\n  verify \"g\" {{ ({toValue}) == {toValue} }}\n{{\n  return m;\n}}\n"
            + $"pure Ret(m: {from}): {to}\n  verify \"ret\" {{ ({fromValue}) == {toValue} }}\n{{\n  return m;\n}}\n"
            + $"pure Arg(m: {from}): {to}\n  verify \"arg\" {{ ({fromValue}) == {toValue} }}\n{{\n  return G(m);\n}}\n"
            + $"pure Field(m: {from}): {to}\n  verify \"field\" {{ ({fromValue}) == {toValue} }}\n{{\n  let h = Holder {{ Items: m }};\n  return h.Items;\n}}\n"
            + $"pure Let(m: {from}): {to}\n  verify \"let\" {{ ({fromValue}) == {toValue} }}\n{{\n  let v: {to} = m;\n  return v;\n}}\n"
            + $"pure Input(m: {to}): {to}\n  verify \"input\" {{ ({fromValue}) == {toValue} }}\n{{\n  return m;\n}}\n"
            + $"pure Expected(m: {to}): {to}\n  verify \"expected\" {{ ({toValue}) == {fromValue} }}\n{{\n  return m;\n}}\n"
            + $"pure InSome(m: {from}): Option<{to}>\n  verify \"some\" {{ ({fromValue}) == Some({toValue}) }}\n{{\n  return Some(m);\n}}\n"
            + $"pure InList(m: {from}): List<{to}>\n  verify \"list\" {{ ({fromValue}) == [{toValue}] }}\n{{\n  return [m];\n}}\n"
            + $"pure InEntry(m: {from}): Map<String, {to}>\n  verify \"entry\" {{ ({fromValue}) == Map<String, {to}> {{ \"o\": {toValue} }} }}\n"
            + $"{{\n  return Map<String, {to}> {{ \"o\": m }};\n}}\n");

    /// <summary>A stored map of an alias beside one of its base joins at the
    /// base, in either order, as a list does, whether the alias is over a
    /// shape or a built-in, in an <c>if</c>, a <c>match</c>, a <c>table</c>,
    /// beside a literal of the base, as a receiver (where the outer
    /// container has a <c>Length</c>) and as an operand of <c>==</c>. The
    /// alias checks what the base value fails, so a join at the alias throws
    /// in the row that takes the base branch.</summary>
    [Theory]
    [InlineData("Map<String, BA>", "Map<String, BA> { \"k\": BA(B { N: 1 }) }", "Map<String, B>", "Map<String, B> { \"k\": B { N: 0 } }")]
    [InlineData("Map<BA, Integer>", "Map<BA, Integer> { BA(B { N: 1 }): 1 }", "Map<B, Integer>", "Map<B, Integer> { B { N: 0 }: 1 }")]
    [InlineData("Map<String, List<BA>>", "Map<String, List<BA>> { \"k\": [BA(B { N: 1 })] }", "Map<String, List<B>>", "Map<String, List<B>> { \"k\": [B { N: 0 }] }")]
    [InlineData("Option<Map<String, BA>>", "Some(Map<String, BA> { \"k\": BA(B { N: 1 }) })", "Option<Map<String, B>>", "Some(Map<String, B> { \"k\": B { N: 0 } })")]
    [InlineData("List<Map<String, BA>>", "[Map<String, BA> { \"k\": BA(B { N: 1 }) }]", "List<Map<String, B>>", "[Map<String, B> { \"k\": B { N: 0 } }]")]
    [InlineData("Map<K, Integer>", "Map<K, Integer> { K(\"kk\"): 1 }", "Map<String, Integer>", "Map<String, Integer> { \"k\": 1 }")]
    public void StoredMapsOfAnAliasAndItsBase_JoinAtTheBase(string alias, string aliasValue, string @base, string baseValue)
    {
        string Rows(string name, string aliasRow, string baseRow) =>
            $"pure {name}(p: Boolean, n: Integer, a: {alias}, b: {@base}): Boolean\n"
            + $"  verify \"alias\" {{ ({aliasRow}, {aliasValue}, {baseValue}) == true }}\n"
            + $"  verify \"base\" {{ ({baseRow}, {aliasValue}, {baseValue}) == true }}\n";
        var receiver = alias.StartsWith("Option<", StringComparison.Ordinal)
            ? ""
            : Rows("Receiver", "true, 0", "false, 0") + "{\n  return (if (p) { a } else { b }).Length == 1;\n}\n";
        AssertRowsPass("module App\nerror E {\n  Bad\n}\nshape B {\n  N: Integer\n}\n"
            + "type BA: B\n  check value.N > 0 rejects E.Bad\ntype K: String\n  check value.Length > 1 rejects E.Bad\n"
            + Rows("F", "true, 0", "false, 0") + "{\n  let v = if (p) { a } else { b };\n  return v == v;\n}\n"
            + Rows("G", "false, 0", "true, 0") + "{\n  let v = if (p) { b } else { a };\n  return v == v;\n}\n"
            + Rows("M", "true, 0", "true, 1") + "{\n  let v = match n {\n    0 => a\n    _ => b\n  };\n  return v == v;\n}\n"
            + Rows("T", "true, 0", "false, 0") + "{\n  let v = table (p) {\n    (true) => a\n    (false) => b\n  };\n  return v == v;\n}\n"
            + Rows("Literal", "true, 0", "false, 0") + $"{{\n  let v = if (p) {{ a }} else {{ {baseValue} }};\n  return v == v;\n}}\n"
            + Rows("Operand", "true, 0", "false, 0") + "{\n  return (if (p) { a } else { b }) == (if (p) { a } else { b });\n}\n"
            + receiver);
    }

    /// <summary>Explicit base maps join in either order. A source value that
    /// fails the other alias's check stays valid at the base.</summary>
    [Fact]
    public void StoredMapsOfSiblingShapeAliases_WidenExplicitlyBeforeJoining()
    {
        const string values = "Map<String, BA> { \"k\": BA(B { N: 1 }) }, Map<String, BB> { \"k\": BB(B { N: 0 }) }";
        AssertRowsPass("module App\nerror E {\n  Bad\n}\nshape B {\n  N: Integer\n}\n"
            + "type BA: B\n  check value.N > 0 rejects E.Bad\ntype BB: B\n"
            + "pure F(p: Boolean, a: Map<String, BA>, b: Map<String, BB>): Boolean\n"
            + $"  verify \"a\" {{ (true, {values}) == true }}\n  verify \"b\" {{ (false, {values}) == true }}\n"
            + "{\n  let left: Map<String, B> = a;\n  let right: Map<String, B> = b;\n  let v = if (p) { left } else { right };\n  return v == v;\n}\n"
            + "pure G(p: Boolean, a: Map<String, BA>, b: Map<String, BB>): Boolean\n"
            + $"  verify \"a\" {{ (false, {values}) == true }}\n  verify \"b\" {{ (true, {values}) == true }}\n"
            + "{\n  let left: Map<String, B> = a;\n  let right: Map<String, B> = b;\n  let v = if (p) { right } else { left };\n  return v == v;\n}\n");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StoredMapsOfSiblingShapeAliases_HaveNoCommonType(bool reverse)
    {
        var first = reverse ? "b" : "a";
        var other = reverse ? "a" : "b";
        var firstType = reverse ? "BB" : "BA";
        var otherType = reverse ? "BA" : "BB";
        var source = "module App\nshape B { N: Integer }\ntype BA: B\ntype BB: B\n"
            + "private pure F(p: Boolean, a: Map<String, BA>, b: Map<String, BB>): Integer "
            + $"{{ let v = if (p) {{ {first} }} else {{ {other} }}; return 1; }}";
        var at = source.LastIndexOf(other + " }", StringComparison.Ordinal);
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            $"sibling aliases `{firstType}` and `{otherType}` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, new Ast.SourceLocation(5, at - source.LastIndexOf('\n', at)))],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    /// <summary>A map of a shape beside a map of a trait the shape declares
    /// has no common type, as a list of each has none: no container converts
    /// to one of another element (§3.6). The refusal is at the second result,
    /// in either order, for a map, a map in an <c>Option</c> or a
    /// <c>List</c>, and a map of a list. <c>X</c> stands for the element.
    /// An untyped map literal of the shape is a map of it too
    /// (<paramref name="literal"/>, the shape's branch), also as the
    /// receiver of <c>Length</c> (<paramref name="receiver"/>). In an
    /// <c>if</c> it built before this rule reached maps, and stating the
    /// type keeps it building.</summary>
    [Theory]
    [InlineData("Map<String, X>", "Map<String, X> { \"k\": Bill.Ex }", null, false)]
    [InlineData("Option<Map<String, X>>", "Some(Map<String, X> { \"k\": Bill.Ex })", null, false)]
    [InlineData("List<Map<String, X>>", "[Map<String, X> { \"k\": Bill.Ex }]", null, false)]
    [InlineData("Map<String, List<X>>", "Map<String, List<X>> { \"k\": [Bill.Ex] }", null, false)]
    [InlineData("Map<String, X>", "Map<String, X> { \"k\": Bill.Ex }", "Map { \"k\": Bill.Ex }", false)]
    [InlineData("Map<String, X>", "Map<String, X> { \"k\": Bill.Ex }", "Map { \"k\": Bill.Ex }", true)]
    public void StoredMapsOfAShapeAndOfItsTrait_AreRefused(string container, string value, string? literal, bool receiver)
    {
        foreach (var (first, other) in new[] { ("Bill", "Totalled"), ("Totalled", "Bill") })
        {
            var (firstType, otherType) = (container.Replace("X", first, StringComparison.Ordinal), container.Replace("X", other, StringComparison.Ordinal));
            var (firstBranch, otherBranch) = literal is null ? ("a", "b") : first == "Bill" ? (literal, "b") : ("a", literal);
            var join = $"if (p) {{ {firstBranch} }} else {{ {otherBranch} }}";
            AssertRefused("module App\ntrait Totalled {\n  Total: Integer\n}\n"
                + "shape Bill : Totalled {\n  Total: Integer\n  example Ex { Total: 3 }\n}\n"
                + $"pure F(p: Boolean, a: {firstType}, b: {otherType}): Integer\n"
                + $"  verify \"v\" {{ (true, {value.Replace("X", first, StringComparison.Ordinal)}, {value.Replace("X", other, StringComparison.Ordinal)}) == 0 }}\n"
                + (receiver ? $"{{\n  let n = ({join}).Length;\n" : $"{{\n  let v = {join};\n") + "  return 0;\n}\n",
                DiagnosticCodes.DeclaredTypeMismatch,
                $"The branches of this `if` give `{firstType}` and `{otherType}`, which have no common type: "
                + (first == "Totalled"
                    ? "`Totalled` is a trait, and a trait value converts to no type that declares it. "
                    : "`Bill` and `Totalled` are different declarations, and a declared type converts to no other. ")
                + "Nothing here states the type the value fills. Make every branch give one type, or state the type, as `let v: T = …` does.",
                (12, 30 + firstBranch.Length + (receiver ? 1 : 0)));
        }
    }

    /// <summary>The literal form refused above builds where a <c>let</c>
    /// states the trait map: each result lands at that slot.</summary>
    [Fact]
    public void AnUntypedMapLiteralOfAShapeAtAStatedMapOfItsTrait_Runs() =>
        AssertRowsPass("module App\ntrait Totalled {\n  Total: Integer\n}\n"
            + "shape Bill : Totalled {\n  Total: Integer\n  example Ex { Total: 3 }\n}\n"
            + "pure F(p: Boolean, t: Map<String, Totalled>): Integer\n"
            + "  verify \"literal\" { (true, Map<String, Totalled> { }) == 1 }\n"
            + "  verify \"stored\" { (false, Map<String, Totalled> { }) == 0 }\n"
            + "{\n  let v: Map<String, Totalled> = if (p) { Map { \"k\": Bill.Ex } } else { t };\n  return v.Length;\n}\n");

    /// <summary>Two stored maps of built-ins that join at no type name the
    /// layer where they part, as two lists do: the value where the keys
    /// agree, else the key, read through aliases.</summary>
    [Theory]
    [InlineData("Map<String, Count>", "Map<String, Decimal>", "Integer", "Decimal", true)]
    [InlineData("Map<String, Integer>", "Map<String, String>", "Integer", "String", false)]
    [InlineData("Map<K, Integer>", "Map<Integer, Integer>", "String", "Integer", false)]
    [InlineData("Map<String, List<Count>>", "Map<String, List<Decimal>>", "Integer", "Decimal", true)]
    public void StoredMapsOfBuiltInsWithNoCommonType_NameTheLayerWhereTheyPart(
        string first, string other, string left, string right, bool numeric) =>
        AssertRefused("module App\ntype Count: Integer\ntype K: String\n"
            + $"pure F(p: Boolean, a: {first}, b: {other}): Integer\n"
            + $"  verify \"v\" {{ (true, {first} {{ }}, {other} {{ }}) == 0 }}\n"
            + "{\n  let v = if (p) { a } else { b };\n  return 0;\n}\n",
            DiagnosticCodes.ScalarSlotTypeMismatch,
            BuiltInMessage("`if`", first, other, left, right, numeric), (7, 31));

    // ------------------------------------- built-in results no slot types (#1216)

    private static readonly string BuiltIns = Stored
        .Replace("texts: List<String>): Integer", "texts: List<String>, oi: Option<Integer>, os: Option<String>, d: Decimal, s1: String, big: Integer, flag: Boolean, decs: List<Decimal>): Integer", StringComparison.Ordinal)
        .Replace("[\"s\"]) == 0 }", "[\"s\"], Some(1), Some(\"s\"), 1.5, \"s\", 2, true, [1]) == 0 }", StringComparison.Ordinal);

    private const string AliasesOverBuiltIns =
        "module App\ntype Money: Decimal\ntype Count: Integer\ntype Code: String\n"
        + "pure F(p: Boolean, m: Money, d: Decimal, c: Count, n: Integer, k: Code, s: String, ms: List<Money>, ds: List<Decimal>): Integer\n"
        + "  verify \"v\" { (true, Money(1.0), 2.0, Count(1), 2, Code(\"a\"), \"b\", [Money(1.0)], [2.0]) == 0 }\n"
        + "  verify \"w\" { (false, Money(1.0), 2.0, Count(1), 2, Code(\"a\"), \"b\", [Money(1.0)], [2.0]) == 0 }\n"
        + "{\n";

    private static string BuiltInMessage(string kind, string first, string other, string left, string right, bool numeric) =>
        $"The branches of this {kind} give `{first}` and `{other}`, which have no common type: "
        + (numeric
            ? $"a container of `{left}` converts to no container of `{right}`, though the two numbers widen one at a time"
            : $"`{left}` and `{right}` are different types, and neither converts to the other")
        + ". Nothing here states the type the value fills. "
        + "Make every branch give one type, or state the type, as `let v: T = …` does.";

    /// <summary>Built-in results no slot types that the host joins still
    /// run: a whole number beside a <c>Decimal</c>, a literal beside a
    /// number, one text type, a container beside a builder of a number it
    /// converts element by element, <c>None</c> or a <c>Some</c> of a literal
    /// beside an option, two <c>Some</c> of literals that widen to one number,
    /// and a <c>match</c> of three numbers.</summary>
    [Theory]
    [InlineData("let v = if (p) { big } else { n };")]
    [InlineData("let v = if (p) { n } else { d };")]
    [InlineData("let v = if (p) { d } else { big };")]
    [InlineData("let v = if (p) { 1 } else { d };")]
    [InlineData("let v = if (p) { s1 } else { \"t\" };")]
    [InlineData("let v = if (p) { ints } else { [2] };")]
    [InlineData("let v = if (p) { [big] } else { ints };")]
    [InlineData("let v = if (p) { [1] } else { [d] };")]
    [InlineData("let v = if (p) { oi } else { None };")]
    [InlineData("let v = if (p) { oi } else { Some(2) };")]
    [InlineData("let v = if (p) { Some(big) } else { oi };")]
    [InlineData("let v = if (p) { Some(1) } else { Some(d) };")]
    [InlineData("let v = if (p) { Some(1) } else { Some(2) };")]
    [InlineData("let v = if (p) { Some(\"a\") } else { Some(s1) };")]
    [InlineData("let v = if (p) { Some(1) } else { None };")]
    [InlineData("let v = if (p) { Some(1) } else { Some(big) };")]
    [InlineData("let v = match n {\n    0 => big\n    1 => n\n    _ => d\n  };")]
    public void BuiltInResultsNoSlotTypesThatTheHostJoins_Run(string body) =>
        AssertRowsPass($"{BuiltIns}  {body}\n  return 0;\n}}\n");

    /// <summary>Built-in results no slot types with no common type are
    /// refused at the first result that disagrees (TRULIC2115), wherever
    /// the branch stands: two scalar kinds, literals, a <c>match</c>, lists
    /// and options of two kinds, nested, in a <c>Some</c>, a
    /// <c>List.Repeat</c>, a branching receiver of <c>add</c>, a receiver, a
    /// list literal, a <c>map</c> callback, list and <c>Some</c> literals,
    /// and two stored lists of numbers the host widens only one at a time.
    /// Each passed check and failed in the host.</summary>
    [Theory]
    [InlineData("let v = if (p) { n } else { s1 };", "`if`", "Integer", "String", "Integer", "String", false, 33, 31)]
    [InlineData("let v = if (p) { 1 } else { \"s\" };", "`if`", "Integer", "String", "Integer", "String", false, 33, 31)]
    [InlineData("let v = if (p) { flag } else { n };", "`if`", "Boolean", "Integer", "Boolean", "Integer", false, 33, 34)]
    [InlineData("let v = match n {\n    0 => n\n    _ => s1\n  };", "`match`", "Integer", "String", "Integer", "String", false, 35, 10)]
    [InlineData("let v = if (p) { ints } else { texts };", "`if`", "List<Integer>", "List<String>", "Integer", "String", false, 33, 34)]
    [InlineData("let v = if (p) { oi } else { os };", "`if`", "Option<Integer>", "Option<String>", "Integer", "String", false, 33, 32)]
    [InlineData("let v = if (p) { ints } else { if (q) { ints } else { texts } };", "`if`", "List<Integer>", "List<String>", "Integer", "String", false, 33, 57)]
    [InlineData("let v = Some(if (p) { ints } else { texts });", "`if`", "List<Integer>", "List<String>", "Integer", "String", false, 33, 39)]
    [InlineData("let v = List.Repeat(if (p) { oi } else { os }, 1);", "`if`", "Option<Integer>", "Option<String>", "Integer", "String", false, 33, 44)]
    [InlineData("let v = (if (p) { ints } else { texts }).add(1);", "`if`", "List<Integer>", "List<String>", "Integer", "String", false, 33, 35)]
    [InlineData("let v = (if (p) { ints } else { texts }).Length;", "`if`", "List<Integer>", "List<String>", "Integer", "String", false, 33, 35)]
    [InlineData("let v = [if (p) { ints } else { texts }];", "`if`", "List<Integer>", "List<String>", "Integer", "String", false, 33, 35)]
    [InlineData("let v = xs.map(x => if (p) { ints } else { texts });", "`if`", "List<Integer>", "List<String>", "Integer", "String", false, 33, 46)]
    [InlineData("let v = if (p) { [1] } else { [\"s\"] };", "`if`", "List<Integer>", "List<String>", "Integer", "String", false, 33, 33)]
    [InlineData("let v = if (p) { Some(1) } else { Some(\"s\") };", "`if`", "Option<Integer>", "Option<String>", "Integer", "String", false, 33, 37)]
    [InlineData("let v = if (p) { Some(true) } else { Some(1) };", "`if`", "Option<Boolean>", "Option<Integer>", "Boolean", "Integer", false, 33, 40)]
    [InlineData("let v = if (p) { ints } else { decs };", "`if`", "List<Integer>", "List<Decimal>", "Integer", "Decimal", true, 33, 34)]
    public void BuiltInResultsNoSlotTypesWithNoCommonType_AreRefused(
        string body, string kind, string first, string other, string left, string right, bool numeric, int line, int column) =>
        AssertRefused($"{BuiltIns}  {body}\n  return 0;\n}}\n", DiagnosticCodes.ScalarSlotTypeMismatch,
            BuiltInMessage(kind, first, other, left, right, numeric), (line, column));

    /// <summary>An operand of <c>==</c> or <c>!=</c> that types as nothing
    /// as a whole, beside one that types, is each of its built-in results
    /// against that operand: a result of another kind, such as a
    /// <c>String</c> beside an <c>Integer</c>, is refused where it stands.
    /// The host lands each result at the typed operand and converts no text
    /// to a number. A rounded result or a quotient among the results, or as
    /// the typed operand, changes nothing (#749). Each passed check and
    /// failed in the host.</summary>
    [Theory]
    [InlineData("n == (if (p) { n } else { s1 })", "`Integer == String`", "An `Integer` is not a `String`", 40)]
    [InlineData("(if (p) { n } else { s1 }) != n", "`String != Integer`", "A `String` is not an `Integer`", 35)]
    [InlineData("flag == (if (p) { flag } else { n })", "`Boolean == Integer`", "A `Boolean` is not an `Integer`", 46)]
    [InlineData("oi == Some(if (p) { n } else { s1 })", "`Integer == String`", "An `Integer` is not a `String`", 45)]
    [InlineData("n == (if (p) { n / 2 } else { s1 })", "`Integer == String`", "An `Integer` is not a `String`", 44)]
    [InlineData("n == (match n {\n    0 => n / 2\n    _ => s1\n  })", "`Integer == String`", "An `Integer` is not a `String`", 10)]
    [InlineData("(if (p) { n } else { s1 }) == d rounded HalfUp to 0", "`String == Rational`", "A `String` is not a `Rational`", 35)]
    [InlineData("d == (if (p) { n rounded HalfUp by 10 } else { s1 })", "`Decimal == String`", "A `Decimal` is not a `String`", 61)]
    public void ABuiltInResultOfAnEqualityOperandOfAnotherKind_IsRefused(
        string comparison, string pair, string reason, int column) =>
        AssertRefused($"{BuiltIns}  return if ({comparison}) {{ 0 }} else {{ 0 }};\n}}\n",
            DiagnosticCodes.MismatchedScalarEquality,
            $"{pair} is not an equality this language defines. {reason}, and this language defines no conversion between them.",
            (comparison.Contains('\n') ? 35 : 33, column));

    /// <summary>Numbers of the other type among the results beside a number
    /// still run, as each did before: the host joins the results and
    /// compares the join.</summary>
    [Theory]
    [InlineData("d == (if (p) { d } else { big })")]
    [InlineData("d == (if (p) { d } else { n / 2 })")]
    [InlineData("n == (if (p) { n / 2 rounded Floor to 0 } else { d rounded HalfUp to 0 })")]
    [InlineData("(if (p) { big } else { n / 2 }) != d")]
    public void NumberResultsOfAnEqualityOperandBesideANumber_Run(string comparison) =>
        AssertRowsPass($"{BuiltIns}  return if ({comparison}) {{ 0 }} else {{ 0 }};\n}}\n");

    /// <summary>Each branching operand of <c>==</c> whose built-in results
    /// have no common type is refused at its own disagreeing result.</summary>
    [Fact]
    public void EachBranchingEqualityOperandOfTwoBuiltInKinds_IsRefused()
    {
        var diagnostics = SemanticAnalyzer.Analyze(
            [TrulicParser.Parse($"{BuiltIns}  return if ((if (p) {{ ints }} else {{ texts }}) == (if (q) {{ texts }} else {{ ints }})) {{ 0 }} else {{ 0 }};\n}}\n")]).Diagnostics;
        var refusals = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.All(refusals, d => Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, d.Code));
        Assert.Equal(
            [BuiltInMessage("`if`", "List<Integer>", "List<String>", "Integer", "String", numeric: false),
             BuiltInMessage("`if`", "List<String>", "List<Integer>", "String", "Integer", numeric: false)],
            refusals.OrderBy(d => d.Location.Column).Select(d => d.Message));
        Assert.Equal([(33, 38), (33, 75)], refusals.Select(d => (d.Location.Line, d.Location.Column)).Order());
    }

    /// <summary>An alias over a built-in joins its base with no slot, as a
    /// scalar and inside a list, and widens through it to a wider
    /// number.</summary>
    [Theory]
    [InlineData("let v = if (p) { m } else { d };")]
    [InlineData("let v = if (p) { c } else { n };")]
    [InlineData("let v = if (p) { k } else { s };")]
    [InlineData("let v = if (p) { ms } else { ds };")]
    [InlineData("let v = if (p) { c } else { d };")]
    [InlineData("let v = if (p) { d } else { c };")]
    public void AnAliasOverABuiltInBesideItsBase_Runs(string body) =>
        AssertRowsPass($"{AliasesOverBuiltIns}  {body}\n  return 0;\n}}\n");

    /// <summary>An alias over one built-in beside another built-in is
    /// refused, naming the bases that differ.</summary>
    [Theory]
    [InlineData("let v = if (p) { c } else { s };", "Count", "String", "Integer", "String", 31)]
    [InlineData("let v = if (p) { k } else { n };", "Code", "Integer", "String", "Integer", 31)]
    public void AnAliasOverABuiltInBesideAnotherBuiltIn_IsRefused(
        string body, string first, string other, string left, string right, int column) =>
        AssertRefused($"{AliasesOverBuiltIns}  {body}\n  return 0;\n}}\n", DiagnosticCodes.ScalarSlotTypeMismatch,
            BuiltInMessage("`if`", first, other, left, right, numeric: false), (9, column));

    // --------------------------------------------- Copilot round 7 (#1214)

    private const string Joins =
        "module App\nshape B {\n  Total: Integer\n  example Ex { Total: 6 }\n}\ntype BA: B\nshape Box<T> {\n  Payload: T\n}\n"
        + "type IB: Box<Integer>\ntype Bs: List<BA>\ntype Bl: List<B>\ntype Ob: Option<BA>\n";

    private static string JoinCell(string parameters, string values, string returns, string expectedTrue, string expectedFalse, string body) =>
        $"{Joins}pure F(p: Boolean, {parameters}): {returns}\n"
        + $"  verify \"v\" {{ (true, {values}) == {expectedTrue} }}\n"
        + $"  verify \"w\" {{ (false, {values}) == {expectedFalse} }}\n"
        + $"{{\n  {body}\n}}\n";

    /// <summary>Results no slot types that the shared join lands, each row
    /// asserting the value it gives: an alias over an instantiation beside
    /// it, alone and inside a list or an option; a stored alias over a list
    /// or an option, and a list of one, beside its base's container;
    /// constant payloads that take part in the join, so a fraction is not
    /// cut; and a stored option of a whole number beside one of a
    /// <c>Decimal</c>, which widens its payload, alone and in a list
    /// literal.</summary>
    [Theory]
    [InlineData("x: IB, y: Box<Integer>", "IB(Box<Integer> { Payload: 1 }), Box<Integer> { Payload: 2 }", "Integer", "1", "2",
        "let v = if (p) { x } else { y };\n  return v.Payload;")]
    [InlineData("xs: List<IB>, ys: List<Box<Integer>>", "[IB(Box<Integer> { Payload: 1 })], [Box<Integer> { Payload: 2 }, Box<Integer> { Payload: 3 }]", "Integer", "1", "2",
        "let v = if (p) { xs } else { ys };\n  return v.Length;")]
    [InlineData("xs: Option<IB>, ys: Option<Box<Integer>>", "Some(IB(Box<Integer> { Payload: 1 })), None", "Integer", "1", "0",
        "let v = if (p) { xs } else { ys };\n  return match v {\n    Some(x) => x.Payload\n    None => 0\n  };")]
    [InlineData("xs: Bs, ys: List<B>", "Bs([BA(B.Ex)]), [B.Ex, B.Ex]", "Integer", "1", "2",
        "let v = if (p) { xs } else { ys };\n  return v.Length;")]
    [InlineData("xs: Bl, ys: List<B>", "Bl([B.Ex]), [B.Ex, B.Ex]", "Integer", "1", "2",
        "let v = if (p) { xs } else { ys };\n  return v.Length;")]
    [InlineData("xs: List<B>, ys: Bs", "[B.Ex, B.Ex], Bs([BA(B.Ex)])", "Integer", "2", "1",
        "let v = if (p) { xs } else { ys };\n  return v.Length;")]
    [InlineData("xs: List<Bs>, ys: List<List<B>>", "[Bs([BA(B.Ex)])], [[B.Ex], [B.Ex]]", "Integer", "1", "2",
        "let v = if (p) { xs } else { ys };\n  return v.Length;")]
    [InlineData("xs: Ob, ys: Option<B>", "Ob(Some(BA(B.Ex))), None", "Integer", "6", "0",
        "let v = if (p) { xs } else { ys };\n  return match v {\n    Some(x) => x.Total\n    None => 0\n  };")]
    [InlineData("num: Integer", "7", "Rational", "1.5", "7.0",
        "let v = if (p) { Some(1.5) } else { Some(num) };\n  return match v {\n    Some(x) => x\n    None => 0.0\n  };")]
    [InlineData("num: Integer", "7", "Rational", "7.0", "1.5",
        "let v = if (p) { Some(num) } else { Some(1.5) };\n  return match v {\n    Some(x) => x\n    None => 0.0\n  };")]
    [InlineData("num: Integer", "7", "Integer", "1", "1",
        "let v = if (p) { [Some(1.5)] } else { [Some(num)] };\n  return v.Length;")]
    [InlineData("whole: Option<Integer>, wide: Option<Decimal>", "Some(1), Some(2)", "Decimal", "1", "2",
        "let v = if (p) { whole } else { wide };\n  return match v {\n    Some(x) => x\n    None => 0\n  };")]
    [InlineData("whole: Option<Integer>, wide: Option<Decimal>", "Some(1), Some(2)", "Integer", "0", "0",
        "let v = if (p) { Some(whole) } else { Some(wide) };\n  return 0;")]
    [InlineData("whole: Option<Integer>, wide: Option<Decimal>", "Some(1), Some(2)", "Integer", "1", "1",
        "let v = if (p) { [whole] } else { [wide] };\n  return v.Length;")]
    [InlineData("whole: Option<Integer>, d: Decimal", "Some(1), 2", "Integer", "1", "1",
        "let v = if (p) { [whole] } else { [Some(d)] };\n  return v.Length;")]
    public void AJoinEveryResultLandsAt_RunsWithItsValues(
        string parameters, string values, string returns, string expectedTrue, string expectedFalse, string body) =>
        AssertRowsPass(JoinCell(parameters, values, returns, expectedTrue, expectedFalse, body));

    /// <summary>A builder of a stored list of whole numbers beside one of
    /// <c>Decimal</c>s lands at no one type: the builder lands its parts,
    /// but a stored list inside it widens no element, at any depth of
    /// <c>Some</c> and list literal.</summary>
    [Theory]
    [InlineData("small: List<Integer>, wide: List<Decimal>", "[1], [2]", "let v = if (p) { Some(small) } else { Some(wide) };", "Option<List<Integer>>", "Option<List<Decimal>>", "Integer", "Decimal", 41)]
    [InlineData("small: List<Integer>, wide: List<Decimal>", "[1], [2]", "let v = if (p) { [small] } else { [wide] };", "List<List<Integer>>", "List<List<Decimal>>", "Integer", "Decimal", 37)]
    [InlineData("small: List<Integer>, wide: List<Decimal>", "[1], [2]", "let v = if (p) { Some([small]) } else { Some([wide]) };", "Option<List<List<Integer>>>", "Option<List<List<Decimal>>>", "Integer", "Decimal", 43)]
    public void ABuilderOfAStoredContainerOfANarrowerNumber_IsRefused(
        string parameters, string values, string body, string first, string other, string left, string right, int column) =>
        AssertRefused(JoinCell(parameters, values, "Integer", "0", "0", $"{body}\n  return 0;"),
            DiagnosticCodes.ScalarSlotTypeMismatch,
            BuiltInMessage("`if`", first, other, left, right, numeric: true), (18, column));

    /// <summary>An alias that names itself through a list judges, and runs,
    /// as a branching initializer of one type: the walk to its innermost
    /// type stops at the layer it repeats.</summary>
    [Fact]
    public void ABranchOfAnAliasThatNamesItselfThroughAList_Runs() =>
        AssertRowsPass("module App\ntype A: List<A>\npure F(p: Boolean, a: A, b: A): Integer\n"
            + "  verify \"v\" { (true, A([]), A([A([])])) == 0 }\n  verify \"w\" { (false, A([]), A([A([])])) == 1 }\n"
            + "{\n  let v = if (p) { a } else { b };\n  return v.Length;\n}\n");

    // --------------------------------------------------------------- #1208

    private static string CrossCaller(string body) => $$"""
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
          return {{body}};
        }
        """;

    /// <summary>A slot of another module is judged against the declaration
    /// it names there, so a caller's own same-named shape fills no imported
    /// parameter, and an imported return fills none of the caller's; both
    /// names are qualified by module. The host refused both (CS1503).</summary>
    [Theory]
    [InlineData("Own(Item.Ex) + L.LibTotal(Item.Ex)", 36, "App.Cross.Item", "Lib.Items.Item", "parameter 'i' of function 'L.LibTotal'")]
    [InlineData("Own(L.MakeItem()) + L.LibTotal(L.MakeItem())", 14, "Lib.Items.Item", "App.Cross.Item", "parameter 'i' of function 'Own'")]
    public void ASameNamedShapeOfAnotherModule_IsRefused(
        string body, int column, string value, string slot, string source) =>
        AssertRefused([Lib, CrossCaller(body)],
            DiagnosticCodes.DeclaredTypeMismatch,
            $"A value of type `{value}` cannot fill the `{slot}` slot required here by {source}: `{value}` and `{slot}` "
            + $"are different declarations, and a declared type converts to no other. Pass a value of type `{slot}`, "
            + $"or declare the slot as `{value}`.",
            (15, column));

    // --------------------------------------------------------------- #1209

    /// <summary>A member read through an alias over a shape or an entity
    /// reads the base's field, at any depth of aliases, through a nested
    /// field, in a callback and through a generic instantiation.</summary>
    [Fact]
    public void AMemberReadThroughAnAlias_ReadsTheBasesField() =>
        AssertRowsPass("""
            module P.AliasRead
            shape Box<T> {
              Payload: T
            }
            shape Inner {
              X: Integer
            }
            shape Bill {
              Total: Integer
              In: Inner
            }
            entity Acct {
              Id: Integer
            }
            type IntBox: Box<Integer>
            type B2: Bill
            type B3: B2
            type A2: Acct
            pure Get(b: IntBox): Integer
              verify "a" { (IntBox(Box<Integer> { Payload: 1 })) == 1 }
            {
              return b.Payload;
            }
            pure Deep(b: B3): Integer
              verify "a" { (B3(B2(Bill { Total: 1, In: Inner { X: 7 } }))) == 8 }
            {
              return b.Total + b.In.X;
            }
            pure Ent(a: A2): Integer
              verify "a" { (A2(Acct { Id: 3 })) == 3 }
            {
              return a.Id;
            }
            pure Lam(bs: List<B2>): Integer
              verify "a" { ([B2(Bill { Total: 1, In: Inner { X: 7 } })]) == 1 }
            {
              return bs.sum(b => b.Total);
            }
            pure Bound(b: IntBox): Integer
              verify "a" { (IntBox(Box<Integer> { Payload: 2 })) == 2 }
            {
              let c = b;
              return c.Payload + 0;
            }
            """);

    // --------------------------------------------------------------- #1217

    /// <summary>A <c>fold</c> a trait list targets accumulates at that list,
    /// so its step adds another shape of the trait; and a list literal a
    /// verify row expects takes the return's element.</summary>
    [Fact]
    public void AFoldATraitListTargets_AccumulatesAtTheTrait() =>
        AssertRowsPass("""
            module P.FoldTrait
            trait Totalled {
              Total: Integer
            }
            shape Bill : Totalled {
              Total: Integer
              example B { Total: 1 }
            }
            shape Card : Totalled {
              Total: Integer
              example C { Total: 2 }
            }
            pure Returned(xs: List<Integer>, bill: Bill, card: Card): List<Totalled>
              verify "v" { ([1], Bill.B, Card.C) == [Bill.B, Card.C] }
            {
              return xs.fold([bill], acc => x => acc.add(card));
            }
            pure Annotated(xs: List<Integer>, bill: Bill, card: Card): Integer
              verify "v" { ([1], Bill.B, Card.C) == 2 }
            {
              let r: List<Totalled> = xs.fold([bill], acc => x => acc.add(card));
              return r.Length;
            }
            """);

    /// <summary>An imported function's <c>List</c> or <c>Option</c> of its
    /// <c>Item</c> fills no slot of the caller's own <c>Item</c> inside the same
    /// layers, and each layer is named by module.</summary>
    [Theory]
    [InlineData("pure OwnCount(xs: List<Item>): Integer\n  verify \"oc\" { ([Item.Ex]) == 1 }\n{\n  return xs.Length;\n}",
        "OwnCount(L.MakeItems())", "List<Lib.Containers.Item>", "List<App.Cross.Item>", "parameter 'xs' of function 'OwnCount'")]
    [InlineData("pure OwnMaybe(o: Option<Item>): Integer\n  verify \"om\" { (None) == 0 }\n{\n  return match o { Some(i) => i.Total, None => 0 };\n}",
        "OwnMaybe(L.MaybeItem())", "Option<Lib.Containers.Item>", "Option<App.Cross.Item>", "parameter 'o' of function 'OwnMaybe'")]
    public void AContainerOfASameNamedShapeOfAnotherModule_IsRefused(
        string own, string call, string value, string slot, string source) =>
        AssertRefused([LibContainers, $$"""
            module App.Cross
            import Lib.Containers as L { MakeItems, MaybeItem }
            shape Item {
              Total: Integer
              example Ex { Total: 9 }
            }
            {{own}}
            pure Both(): Integer
              verify "both" { () == 1 }
            {
              return {{call}};
            }
            """],
            DiagnosticCodes.DeclaredTypeMismatch,
            $"A value of type `{value}` cannot fill the `{slot}` slot required here by {source}: `Lib.Containers.Item` "
            + "and `App.Cross.Item` are different declarations, and a declared type converts to no other. "
            + $"Pass a value of type `{slot}`, or declare the slot as `{value}`.",
            (15, 19));

    /// <summary>A constant at a parameter of an alias declared in another
    /// module is judged at the base that alias is, where the caller sees
    /// no name for it and where the caller declares another alias of that
    /// name, over a base that would hold it; an in-range constant runs.</summary>
    [Theory]
    [InlineData("", "9223372036854775807 + 1", true)]
    [InlineData("type Count: Decimal", "9223372036854775807 + 1", true)]
    [InlineData("", "3", false)]
    [InlineData("type Count: Decimal", "3", false)]
    public void AConstantAtAnAliasOfAnotherModule_IsJudgedAtItsBase(string own, string argument, bool refused)
    {
        var app = $$"""
            module App.Use
            import Lib.Counts as L { Take }
            {{own}}
            pure Use(): Integer
              verify "u" { () == 1 }
            {
              return L.Take({{argument}});
            }
            """;
        if (!refused)
        {
            AssertRowsPass(LibCounts, app);
            return;
        }
        AssertRefused([LibCounts, app],
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`9223372036854775807 + 1` (its value is 9223372036854775808) cannot fill the `Count` slot required here by "
            + "parameter 'c' of function 'L.Take': `Count` is an `Integer`, which holds -9223372036854775808 to "
            + "9223372036854775807. Use a `Rational` operand before arithmetic, then choose a destination that represents the result exactly.",
            (7, 17));
    }

    private const string LibCounts = """
        module Lib.Counts
        type Count: Integer
        pure Take(c: Count): Integer
          verify "t" { (Count(1)) == 1 }
        {
          return 1;
        }
        """;

    private const string LibContainers = """
        module Lib.Containers
        shape Item {
          Total: Integer
          example Ex { Total: 4 }
        }
        pure MakeItems(): List<Item>
          verify "make" { () == [Item.Ex] }
        {
          return [Item.Ex];
        }
        pure MaybeItem(): Option<Item>
          verify "maybe" { () == Some(Item.Ex) }
        {
          return Some(Item.Ex);
        }
        """;

    /// <summary>A field named <c>Value</c> read through an alias over a shape
    /// is the shape's field (#1209).</summary>
    [Fact]
    public void AValueFieldReadThroughAnAlias_IsTheShapesField() =>
        AssertRowsPass("""
            module P.ValueField
            shape S {
              Value: Integer
            }
            type A: S
            pure F(a: A): Integer
              verify "v" { (A(S { Value: 3 })) == 3 }
            {
              return a.Value;
            }
            """);
}
