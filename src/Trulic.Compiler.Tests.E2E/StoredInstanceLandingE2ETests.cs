using System.Collections;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A stored instance of a generic shape, entity or union lands at another
/// instance of its declaration when each type argument is the same, an alias
/// at its base, the type of a case of a union it lands at, or a number that
/// widens: it is rebuilt field by field at the slot's instance (§3.9). A
/// stored <c>Two&lt;UserId&gt;</c> returned as a <c>Two&lt;Integer&gt;</c> was
/// the host's CS1503 before (#1480), and a <c>Pair&lt;UserId&gt;</c> there
/// was <c>TRULIC2146</c>. An argument that does not convert so, by
/// narrowing, into an alias, or across kinds, is one <c>TRULIC2146</c> at
/// the value, for a union as for a shape. <c>StoredInstanceGridTests</c>
/// crosses the declaration, the type-argument relation, the holder and the
/// position.
/// </summary>
public sealed class StoredInstanceLandingE2ETests
{
    /// <summary>The declarations: a value of the stored instance over
    /// <c>{0}</c> and the type over <c>{0}</c>.</summary>
    private static readonly Dictionary<string, (string Type, string Value)> Declarations = new(StringComparer.Ordinal)
    {
        ["union"] = ("Two<{0}>", "Two.Both {{ X: {0}, Y: {0} }}"),
        ["shape"] = ("Pair<{0}>", "Pair {{ A: {0}, B: {0} }}"),
        ["entity"] = ("Acct<{0}>", "Acct {{ Id: {0}, B: {0} }}"),
    };

    /// <summary>What holds the instance: the type and the value over the
    /// instance <c>{0}</c>.</summary>
    private static readonly Dictionary<string, (string Type, string Value)> Holders = new(StringComparer.Ordinal)
    {
        ["bare"] = ("{0}", "{0}"),
        ["list"] = ("List<{0}>", "[{0}]"),
        ["option"] = ("Option<{0}>", "Some({0})"),
    };

    /// <summary>The slots of criterion 2, each over the slot type <c>S</c>,
    /// the slot's spelling of the value <c>E</c>, and a source <c>Src()</c>
    /// of the stored type.</summary>
    private static readonly Dictionary<string, Func<string, string, string>> Positions = new(StringComparer.Ordinal)
    {
        ["return"] = (s, e) => $$"""
            pure F(): {{s}}
              verify "cell" { () == {{e}} }
            { return Src(); }
            """,
        ["argument"] = (s, e) => $$"""
            pure F(): {{s}}
              verify "cell" { () == {{e}} }
            { return Take(Src()); }
            """,
        ["field"] = (s, e) => $$"""
            pure F(): Box
              verify "cell" { () == Box { V: {{e}} } }
            { return Box { V: Src() }; }
            """,
        ["row-expectation"] = (s, e) => $$"""
            pure F(): {{s}}
              verify "cell" { () == Src() }
            { return {{e}}; }
            """,
        ["branch"] = (s, e) => $$"""
            pure F(n: Integer): {{s}}
              verify "cell" {
                (1) == {{e}}
                (0) == {{e}}
              }
            { return if (n > 0) { Src() } else { {{e}} }; }
            """,
    };

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var declaration in Declarations.Keys)
            foreach (var holder in Holders.Keys)
                foreach (var position in Positions.Keys)
                    data.Add(declaration, holder, position);
        return data;
    }

    private const string Declared = """
        type UserId: Integer
        union Two<T> {
          Both(X: T, Y: T)
          Nope
        }
        shape Pair<T> { A: T, B: T }
        entity Acct<T> { Id: T, B: T }
        """;

    /// <summary>
    /// A stored <c>Two&lt;UserId&gt;</c>, <c>Pair&lt;UserId&gt;</c> and
    /// <c>Acct&lt;UserId&gt;</c>, bare, in a <c>List</c> and in an
    /// <c>Option</c>, land at the same holder of the <c>Integer</c> instance
    /// at a return, an argument, a field, a row expectation and a branch
    /// result, and each row compares the rebuilt value.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void AStoredInstance_LandsAtTheWiderInstance(string declaration, string holder, string position)
    {
        var (instanceType, instanceValue) = Declarations[declaration];
        var (holderType, holderValue) = Holders[holder];
        string TypeAt(string argument) => string.Format(holderType, string.Format(instanceType, argument));
        string ValueAt(string argument) => string.Format(holderValue, string.Format(instanceValue, argument));
        var slot = TypeAt("Integer");
        var expected = ValueAt("2");
        var module = $$"""
            module Instance.Lands
            {{Declared}}
            shape Box { V: {{slot}} }
            private pure U(): UserId { return 2; }
            pure Take(v: {{slot}}): {{slot}}
              verify "take" { ({{expected}}) == {{expected}} }
            { return v; }
            private pure Src(): {{TypeAt("UserId")}} { return {{ValueAt("U()")}}; }
            {{Positions[position](slot, expected)}}
            """;
        // A block of two rows names each by its case.
        string[] rows = position == "branch" ? ["take: Pass", "Case1: Pass", "Case2: Pass"] : ["take: Pass", "cell: Pass"];
        Assert.Equal(rows, ListSlotElementGridTests.RunRows([module], withActual: true));
    }

    /// <summary>Each module, and the rows it runs.</summary>
    private static readonly Dictionary<string, (string Module, string[] Rows)> Modules = new(StringComparer.Ordinal)
    {
        // #1480, verbatim: a `let` over a variant of the narrower instance.
        ["i1480"] = ("""
            module V
            type UserId: Integer
            union Two<T> {
             Both(X: T, Y: T)
             Nope
            }
            private pure U(): UserId { return 1; }
            private pure Expected(): Two<Integer> { return Two.Both { X: 1, Y: 1 }; }
            pure Same(): Two<Integer> verify "cell" { () == Expected() } { let x = Two.Both { X: U(), Y: U() }; return x; }
            """, ["cell"]),
        // The issue's direct form, with an expectation the value equals.
        ["d1480-variant-direct"] = ("""
            module VD
            type UserId: Integer
            union Two<T> {
             Both(X: T, Y: T)
             Nope
            }
            private pure U(): UserId { return 1; }
            private pure Stored(): Two<UserId> { return Two.Both { X: U(), Y: U() }; }
            private pure E(): Two<Integer> { return Two.Both { X: 1, Y: 1 }; }
            pure Same(): Two<Integer> verify "c" { () == E() } { return Stored(); }
            """, ["c"]),
        // The issue comment's shape forms: a `let` over a list of the
        // narrower instance, and a `let` over the instance itself.
        ["i1480c-shape-let"] = ("""
            module VS
            type UserId: Integer
            shape Pair<T> { A: T, B: T }
            private pure U(): UserId { return 1; }
            private pure Expected(): List<Pair<Integer>> { return [Pair { A: 1, B: 1 }]; }
            pure Same(): List<Pair<Integer>> verify "cell" { () == Expected() } { let x = [Pair { A: U(), B: U() }]; return x; }
            """, ["cell"]),
        ["i1480d-shape-letp"] = ("""
            module VS
            type UserId: Integer
            shape Pair<T> { A: T, B: T }
            private pure U(): UserId { return 1; }
            private pure Expected(): Pair<Integer> { return Pair { A: 1, B: 1 }; }
            pure Same(): Pair<Integer> verify "cell" { () == Expected() } { let x = Pair { A: U(), B: U() }; return x; }
            """, ["cell"]),
        // A type argument enters the case of its own type: the `match` takes
        // the `UserId` arm of the rebuilt value.
        ["argument-enters-a-case"] = ("""
            module Instance.Case
            type UserId: Integer
            union Choice(UserId, Integer)
            shape Box<T> { V: T }
            private pure Src(): Box<UserId> { return Box { V: 2 }; }
            pure F(): Box<Choice> verify "cell" { () == Box { V: UserId(2) } } { return Src(); }
            private pure Kind(c: Choice): Integer {
              return match c {
                UserId u => 10
                Integer n => 1
              };
            }
            pure Arm(): Integer verify "arm" { () == 10 } { return Kind(F().V); }
            """, ["cell", "arm"]),
        // A number widens, alone and through its alias's base.
        ["argument-widens"] = ("""
            module Instance.Widen
            type Count: Integer
            shape Box<T> { V: T }
            private pure Ints(): Box<Integer> { return Box { V: 2 }; }
            private pure Counts(): Box<Count> { return Box { V: 3 }; }
            pure F(): Box<Decimal> verify "int" { () == Box { V: 2 } } { return Ints(); }
            pure G(): Box<Decimal> verify "count" { () == Box { V: 3 } } { return Counts(); }
            """, ["int", "count"]),
        // An alias over the instance on either side reads through its hops.
        ["alias-over-an-instance"] = ("""
            module Instance.Alias
            type UserId: Integer
            shape Box<T> { V: T }
            type UB: Box<UserId>
            type IB: Box<Integer>
            private pure Ub(): UB { return UB(Box { V: 2 }); }
            private pure Ids(): Box<UserId> { return Box { V: 3 }; }
            pure F(): Box<Integer> verify "from" { () == Box { V: 2 } } { return Ub(); }
            pure G(): IB verify "to" { () == IB(Box { V: 3 }) } { return Ids(); }
            """, ["from", "to"]),
        // A type argument that is a container, or another instance, converts
        // layer by layer, and so does each field that holds one.
        ["nested-arguments-and-fields"] = ("""
            module Instance.Nested
            type UserId: Integer
            shape Box<T> { V: T }
            shape Pair<T> { A: T, B: T }
            shape Holds<T> { Xs: List<T>, M: Option<T>, D: Map<String, T> }
            union Bag<T> {
              Full(Xs: List<T>)
              Empty
            }
            shape Duo<K, W> { K1: K, W1: W }
            private pure Lists(): Box<List<UserId>> { return Box { V: [1, 2] }; }
            private pure Pairs(): Box<Pair<UserId>> { return Box { V: Pair { A: 1, B: 2 } }; }
            private pure Held(): Holds<UserId> { return Holds { Xs: [1], M: Some(2), D: Map { "a": 3 } }; }
            private pure Ids(): List<UserId> { return [4, 5]; }
            private pure Bagged(): Bag<UserId> { return Bag.Full { Xs: Ids() }; }
            private pure Duos(): Duo<UserId, Integer> { return Duo { K1: 6, W1: 7 }; }
            pure L(): Box<List<Integer>> verify "list" { () == Box { V: [1, 2] } } { return Lists(); }
            pure P(): Box<Pair<Integer>> verify "pair" { () == Box { V: Pair { A: 1, B: 2 } } } { return Pairs(); }
            pure H(): Holds<Integer> verify "fields" { () == Holds { Xs: [1], M: Some(2), D: Map { "a": 3 } } } { return Held(); }
            pure B(): Bag<Integer> verify "bag" { () == Bag.Full { Xs: [4, 5] } } { return Bagged(); }
            pure D(): Duo<Integer, Decimal> verify "duo" { () == Duo { K1: 6, W1: 7 } } { return Duos(); }
            """, ["list", "pair", "fields", "bag", "duo"]),
        // A `let` that states the slot, and a `match` over the rebuilt
        // value's variants.
        ["typed-let-and-match"] = ("""
            module Instance.Let
            type UserId: Integer
            union Two<T> {
              Both(X: T, Y: T)
              Nope
            }
            private pure Src(n: Integer): Two<UserId> {
              return if (n > 0) { Two.Both { X: 1, Y: 2 } } else { Two.Nope };
            }
            pure Sum(n: Integer): Integer
              verify "sum" {
                (1) == 3
                (0) == 0
              }
            {
              let t: Two<Integer> = Src(n);
              return match t {
                Two.Both { X: x, Y: y } => x + y
                Two.Nope => 0
              };
            }
            """, ["Case1", "Case2"]),
        // A union that lists types as its cases is rebuilt by the case it
        // holds, each case converted as a field is.
        ["type-case-union"] = ("""
            module Instance.Cases
            type UserId: Integer
            union Lo<T>(List<T>, String)
            private pure Ids(n: Integer): Lo<UserId> {
              let xs: List<UserId> = [1, 2];
              let text: Lo<UserId> = "none";
              return if (n > 0) { xs } else { text };
            }
            private pure Ints(n: Integer): Lo<Integer> {
              let xs: List<Integer> = [1, 2];
              let text: Lo<Integer> = "none";
              return if (n > 0) { xs } else { text };
            }
            pure F(n: Integer): Lo<Integer>
              verify "case" {
                (1) == Ints(1)
                (0) == Ints(0)
              }
            { return Ids(n); }
            pure G(): List<Lo<Integer>> verify "held" { () == [Ints(1), Ints(0)] } { return [Ids(1), Ids(0)]; }
            """, ["Case1", "Case2", "held"]),
        // A union of type cases with inline variants beside them is rebuilt
        // by whichever it holds.
        ["type-cases-and-variants"] = ("""
            module Instance.Mixed
            type UserId: Integer
            union Mx<T>(List<T>, String) {
              Gone
              Kept(N: T)
            }
            private pure Ids(n: Integer): Mx<UserId> {
              let xs: List<UserId> = [1, 2];
              let k: UserId = 4;
              return if (n > 1) { xs } else { if (n > 0) { Mx.Kept { N: k } } else { Mx.Gone } };
            }
            private pure Ints(n: Integer): Mx<Integer> {
              let xs: List<Integer> = [1, 2];
              return if (n > 1) { xs } else { if (n > 0) { Mx.Kept { N: 4 } } else { Mx.Gone } };
            }
            pure F(n: Integer): Mx<Integer>
              verify "case" {
                (2) == Ints(2)
                (1) == Ints(1)
                (0) == Ints(0)
              }
            { return Ids(n); }
            """, ["Case1", "Case2", "Case3"]),
        // Criterion 6: a recursive generic union and shape convert by a
        // conversion that calls itself, and end.
        ["recursive-tree"] = ("""
            module Instance.Tree
            type UserId: Integer
            union Tree<T> {
              Node(V: T, Kids: List<Tree<T>>)
              Leaf
            }
            shape Rose<T> { V: T, Kids: List<Rose<T>> }
            private pure Stored(): Tree<UserId> {
              return Tree.Node { V: 1, Kids: [Tree.Node { V: 2, Kids: [Tree.Leaf] }, Tree.Leaf] };
            }
            private pure Roses(): Rose<UserId> { return Rose { V: 1, Kids: [Rose { V: 2, Kids: [] }] }; }
            pure Same(): Tree<Integer>
              verify "tree" { () == Tree.Node { V: 1, Kids: [Tree.Node { V: 2, Kids: [Tree.Leaf] }, Tree.Leaf] } }
            { return Stored(); }
            pure Rosy(): Rose<Integer>
              verify "rose" { () == Rose { V: 1, Kids: [Rose { V: 2, Kids: [] }] } }
            { return Roses(); }
            """, ["tree", "rose"]),
    };

    public static TheoryData<string> Forms() => [.. Modules.Keys];

    [Theory]
    [MemberData(nameof(Forms))]
    public void AStoredInstance_LandsAndItsRowsPass(string form)
    {
        var (module, rows) = Modules[form];
        Assert.Equal(rows.Select(row => $"{row}: Pass"), ListSlotElementGridTests.RunRows([module], withActual: true));
    }

    private const string Reason =
        ", and a type argument converts only to its base, to a union it is a case of, or to a wider number";

    private const string AliasReason = ": an alias converts to its base, never to another alias";

    /// <summary>
    /// An instance whose type argument does not convert as a stored element
    /// would, or would only by narrowing or by entering an alias, is one
    /// <c>TRULIC2146</c> at the value, for a union as for a shape, bare or
    /// in a container, and for a union that lists types as its cases. The
    /// message names the instance and the argument pair. Each union form was
    /// the host's error before.
    /// </summary>
    [Theory]
    [InlineData("Two<Integer>", "Two<String>", "Two<Integer>", "Integer", "String", Reason)]
    [InlineData("Two<Integer>", "Two<UserId>", "Two<Integer>", "Integer", "UserId", Reason)]
    [InlineData("Two<Decimal>", "Two<Integer>", "Two<Decimal>", "Decimal", "Integer", Reason)]
    [InlineData("Box<Count>", "Box<Money>", "Box<Count>", "Count", "Money", AliasReason)]
    [InlineData("Box<Integer>", "Box<Money>", "Box<Integer>", "Integer", "Money", Reason)]
    [InlineData("Box<Item>", "Box<Named>", "Box<Item>", "Item", "Named", Reason)]
    [InlineData("Box<String>", "Box<Choice>", "Box<String>", "String", "Choice", Reason)]
    [InlineData("Box<List<Integer>>", "Box<List<UserId>>", "Box<List<Integer>>", "List<Integer>", "List<UserId>", Reason)]
    [InlineData("List<Two<Integer>>", "List<Two<String>>", "Two<Integer>", "Integer", "String", Reason)]
    [InlineData("Option<Pair<Integer>>", "Option<Pair<UserId>>", "Pair<Integer>", "Integer", "UserId", Reason)]
    [InlineData("Box<Pair<Count>>", "Box<Pair<Money>>", "Pair<Count>", "Count", "Money", AliasReason)]
    [InlineData("Lo<Integer>", "Lo<UserId>", "Lo<Integer>", "Integer", "UserId", Reason)]
    [InlineData("List<Lo<Integer>>", "List<Lo<String>>", "Lo<Integer>", "Integer", "String", Reason)]
    public void AnInstanceWhoseArgumentDoesNotWiden_IsRefusedAtTheValue(
        string value, string slot, string instance, string argument, string slotArgument, string reason)
    {
        var (at, _, module) = StoredContainerScalarGridTests.Unmark($$"""
            module Instance.Refused
            type UserId: Integer
            type Count: Integer
            type Money: Decimal
            trait Named { Name: String }
            shape Item : Named { Name: String }
            union Choice(UserId, Integer)
            union Two<T> {
              Both(X: T, Y: T)
              Nope
            }
            shape Pair<T> { A: T, B: T }
            shape Box<T> { V: T }
            union Lo<T>(List<T>, Boolean)
            private pure F(x: {{value}}): {{slot}} { return @x; }
            """);
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.GenericTypeArgumentMismatch, refusal.Code);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(
            $"A value of type `{value}` cannot fill the `{slot}` slot required here: the type argument `{argument}` of "
            + $"`{instance}` does not convert to `{slotArgument}`{reason}. Build the value as a `{slot}`, or declare the slot as `{value}`.",
            refusal.Message);
    }

    /// <summary>A row whose expected value is a stored instance that does
    /// not convert to the result's instance is refused at the expected
    /// value, as a returned one is.</summary>
    [Fact]
    public void ARowExpectationOfAnotherInstance_IsRefusedAsAReturn()
    {
        var (at, _, module) = StoredContainerScalarGridTests.Unmark("""
            module Instance.Row
            union Two<T> {
              Both(X: T, Y: T)
              Nope
            }
            private pure Ints(): Two<Integer> { return Two.Both { X: 1, Y: 1 }; }
            pure F(): Two<String>
              verify "row" { () == @Ints() }
            { return Two.Nope; }
            """);
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.GenericTypeArgumentMismatch, refusal.Code);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(
            "A value of type `Two<Integer>` cannot fill the `Two<String>` slot required here: the type argument `Integer` of "
            + $"`Two<Integer>` does not convert to `String`{Reason}. Build the value as a `Two<String>`, or declare the slot as `Two<Integer>`.",
            refusal.Message);
    }

    private const string Unequal =
        " is not an equality this language defines: their type arguments differ, and two instances of one declaration "
        + "compare only at the same type arguments. Compare two values of one instantiation.";

    private const string NoJoin =
        ", which have no common type: their type arguments differ, and branches join no two instances of one declaration. "
        + "Nothing here states the type the value fills. Make every branch give one type, or state the type, as "
        + "`let v: T = …` does.";

    /// <summary>
    /// Two instances of one declaration compare only at the same type
    /// arguments, and branches with no slot join no two instances of one
    /// declaration (#1493 keeps the sibling rule there): both stay one
    /// refusal for a union as for a shape, where the union join was
    /// TRULIC2115 and the union equality the host's error before. A builder
    /// beside a stored operand, two builders and a map literal are judged so
    /// too, in either order, a widening argument included: an operand built
    /// at the other's type lands there, but an instance in it is compared,
    /// never converted.
    /// </summary>
    [Theory]
    [InlineData("return @Ids() == Ints();", "`Two<UserId> == Two<Integer>`" + Unequal)]
    [InlineData("return @Ints() == Ids();", "`Two<Integer> == Two<UserId>`" + Unequal)]
    [InlineData("return @Es() == [Ids()];", "`List<Two<Integer>> == List<Two<UserId>>`" + Unequal)]
    [InlineData("return @[Ids()] == Es();", "`List<Two<UserId>> == List<Two<Integer>>`" + Unequal)]
    [InlineData("return @Es() != [Ids()];", "`List<Two<Integer>> != List<Two<UserId>>`" + Unequal)]
    [InlineData("return @[Ids()] != Es();", "`List<Two<UserId>> != List<Two<Integer>>`" + Unequal)]
    [InlineData("return @Eo() == Some(Ids());", "`Option<Two<Integer>> == Option<Two<UserId>>`" + Unequal)]
    [InlineData("return @Some(Ids()) == Eo();", "`Option<Two<UserId>> == Option<Two<Integer>>`" + Unequal)]
    [InlineData("return @Pe() == [Ps()];", "`List<Pair<Integer>> == List<Pair<UserId>>`" + Unequal)]
    [InlineData("return @[Ps()] == Pe();", "`List<Pair<UserId>> == List<Pair<Integer>>`" + Unequal)]
    [InlineData("return @Pe() == [Pair { A: U(), B: U() }];", "`List<Pair<Integer>> == List<Pair<UserId>>`" + Unequal)]
    [InlineData("return @[Pair { A: U(), B: U() }] == Pe();", "`List<Pair<UserId>> == List<Pair<Integer>>`" + Unequal)]
    [InlineData("return @Ds() == [Bi()];", "`List<Box<Decimal>> == List<Box<Integer>>`" + Unequal)]
    [InlineData("return @[Bi()] == Ds();", "`List<Box<Integer>> == List<Box<Decimal>>`" + Unequal)]
    [InlineData("return @Ds() == [Box { V: 1.0 }];", "`List<Box<Decimal>> == List<Box<Rational>>`" + Unequal)]
    [InlineData("return @[Box { V: 1.0 }] == Ds();", "`List<Box<Rational>> == List<Box<Decimal>>`" + Unequal)]
    [InlineData("return @Do() == Some(Bi());", "`Option<Box<Decimal>> == Option<Box<Integer>>`" + Unequal)]
    [InlineData("return @Some(Bi()) == Do();", "`Option<Box<Integer>> == Option<Box<Decimal>>`" + Unequal)]
    [InlineData("return @[Ints()] == [Ids()];", "`List<Two<Integer>> == List<Two<UserId>>`" + Unequal)]
    [InlineData("return @[Ids()] == [Ints()];", "`List<Two<UserId>> == List<Two<Integer>>`" + Unequal)]
    [InlineData("return @[Two.Both { X: 1, Y: 1 }] == [Ids()];", "`List<Two<Integer>> == List<Two<UserId>>`" + Unequal)]
    [InlineData("return @[Ids()] == [Two.Both { X: 1, Y: 1 }];", "`List<Two<UserId>> == List<Two<Integer>>`" + Unequal)]
    [InlineData("return @Em() == Map { \"a\": Ids() };", "`Map<String, Two<Integer>> == Map<String, Two<UserId>>`" + Unequal)]
    [InlineData("return @Map { \"a\": Ids() } == Em();", "`Map<String, Two<UserId>> == Map<String, Two<Integer>>`" + Unequal)]
    [InlineData("let t = if (n > 0) { Ids() } else { @Ints() };\n  return t == t;",
        "The branches of this `if` give `Two<UserId>` and `Two<Integer>`" + NoJoin)]
    [InlineData("let t = if (n > 0) { Ints() } else { @Ids() };\n  return t == t;",
        "The branches of this `if` give `Two<Integer>` and `Two<UserId>`" + NoJoin)]
    public void AnEqualityOrAJoinOfTwoInstances_StaysRefused(string body, string message)
    {
        var (at, _, module) = StoredContainerScalarGridTests.Unmark($$"""
            module Instance.Kept
            type UserId: Integer
            union Two<T> {
              Both(X: T, Y: T)
              Nope
            }
            shape Pair<T> { A: T, B: T }
            shape Box<T> { V: T }
            private pure U(): UserId { return 1; }
            private pure Ids(): Two<UserId> { return Two.Nope; }
            private pure Ints(): Two<Integer> { return Two.Nope; }
            private pure Es(): List<Two<Integer>> { return [Ints()]; }
            private pure Eo(): Option<Two<Integer>> { return Some(Ints()); }
            private pure Em(): Map<String, Two<Integer>> { return Map { "a": Ints() }; }
            private pure Ps(): Pair<UserId> { return Pair { A: U(), B: U() }; }
            private pure Pe(): List<Pair<Integer>> { return [Pair { A: 1, B: 1 }]; }
            private pure Bi(): Box<Integer> { return Box { V: 1 }; }
            private pure Ds(): List<Box<Decimal>> { return [Box { V: 1.0 }]; }
            private pure Do(): Option<Box<Decimal>> { return Some(Box { V: 1.0 }); }
            private pure F(n: Integer): Boolean {
              {{body}}
            }
            """);
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.GenericTypeArgumentMismatch, refusal.Code);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(message, refusal.Message);
    }

    /// <summary>A builder beside a stored operand of the same instance, or
    /// two of them, is no instance pair: it is built at that instance, and
    /// the equality compiles and holds (the controls of the refusals
    /// above).</summary>
    [Theory]
    [InlineData("Es() == [Ints()]")]
    [InlineData("Es() == [Two.Both { X: 1, Y: 1 }]")]
    [InlineData("[Two.Both { X: 1, Y: 1 }] == Es()")]
    [InlineData("Eo() == Some(Ints())")]
    [InlineData("Em() == Map { \"a\": Ints() }")]
    [InlineData("Pe() == [Pair { A: 1, B: 1 }]")]
    [InlineData("[Pair { A: 1, B: 1 }] == Pe()")]
    [InlineData("[Ints()] == [Two.Both { X: 1, Y: 1 }]")]
    public void AnEqualityOfOneInstance_Holds(string comparison)
    {
        var module = $$"""
            module Instance.Same
            union Two<T> {
              Both(X: T, Y: T)
              Nope
            }
            shape Pair<T> { A: T, B: T }
            shape Box<T> { V: T }
            private pure Ints(): Two<Integer> { return Two.Both { X: 1, Y: 1 }; }
            private pure Es(): List<Two<Integer>> { return [Ints()]; }
            private pure Eo(): Option<Two<Integer>> { return Some(Ints()); }
            private pure Em(): Map<String, Two<Integer>> { return Map { "a": Ints() }; }
            private pure Pe(): List<Pair<Integer>> { return [Pair { A: 1, B: 1 }]; }
            pure F(): Boolean verify "same" { () == true } { return {{comparison}}; }
            """;
        Assert.Equal(["same: Pass"], ListSlotElementGridTests.RunRows([module], withActual: true));
    }

    /// <summary>
    /// A branch join of two instances of one generic union with no slot is
    /// the instance rule's refusal, as a shape's is, in an <c>if</c> and a
    /// <c>match</c>: it was TRULIC2115 before, when a
    /// union's instances were read as two unions.
    /// </summary>
    [Theory]
    [InlineData("let t = if (n > 0) { Ids() } else { Ints() };\n  return t == t;")]
    [InlineData("let t = match n {\n    0 => Ids()\n    _ => Ints()\n  };\n  return t == t;")]
    public void ABranchJoinOfTwoUnionInstances_IsTheInstanceRefusal(string body)
    {
        var module = $$"""
            module Instance.UnionJoin
            type UserId: Integer
            union Two<T> {
              Both(X: T, Y: T)
              Nope
            }
            private pure Ids(): Two<UserId> { return Two.Nope; }
            private pure Ints(): Two<Integer> { return Two.Nope; }
            private pure F(n: Integer): Boolean {
              {{body}}
            }
            """;
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.GenericTypeArgumentMismatch, refusal.Code);
    }

    /// <summary>Two recursive aliases through a generic shape meet only as
    /// one alias at another, and the judgment ends.</summary>
    [Fact]
    public void TwoRecursiveAliasesThroughAnInstance_AreRefusedAndTheJudgmentEnds()
    {
        var (at, _, module) = StoredContainerScalarGridTests.Unmark("""
            module Instance.Recursive
            shape Box<T> { V: Option<T> }
            type A: Box<A>
            type B: Box<B>
            private pure F(m: A): B { return @m; }
            """);
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.GenericTypeArgumentMismatch, refusal.Code);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(
            "A value of type `A` cannot fill the `B` slot required here: the type argument `A` of `Box<A>` does not convert "
            + $"to `B`{AliasReason}. Build the value as a `B`, or declare the slot as `A`.",
            refusal.Message);
    }

    /// <summary>A row's expected value that is a stored instance, where the
    /// result is an alias with a check over the slot's instance, is rebuilt
    /// and compared as written: the alias's check does not run on it, so an
    /// expected value the check refuses fails the row with its own value, as
    /// one of the alias's own instance does.</summary>
    [Theory]
    [InlineData("Held<Free>")]
    [InlineData("Held<Integer>")]
    public void ARowExpectationAtACheckedAliasOverTheInstance_ComparesAsWritten(string stored)
    {
        var module = $$"""
            module Instance.RowAlias
            error E { Bad }
            type Free: Integer
            shape Held<T> { V: T }
            type GoodHeld: Held<Integer>
              check value.V > 0 rejects E.Bad
            private pure Src(): {{stored}} { return Held { V: 0 }; }
            pure F(n: Integer): GoodHeld
              rejects E
              verify "f" {
                (1) == Src()
                (0) rejects E.Bad
              }
            { return GoodHeld(Held { V: n }); }
            """;
        Assert.Equal(["Case1: Fail Held { V = 1 }", "Case2: Pass"], ListSlotElementGridTests.RunRows([module], withActual: true));
    }

    /// <summary>A value of the slot's own instance is passed as it is: the
    /// emitted return reads the call, with no rebuild of the record.</summary>
    [Fact]
    public void AStoredInstanceOfTheSlotsOwnInstance_IsNotRebuilt()
    {
        const string module = """
            module Instance.Same
            union Two<T> {
              Both(X: T, Y: T)
              Nope
            }
            private pure Src(): Two<Integer> { return Two.Nope; }
            pure F(): Two<Integer> verify "same" { () == Two.Nope } { return Src(); }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]);
        var functions = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .Single(e => e.HintName.EndsWith("Functions.g.cs", StringComparison.Ordinal)).SourceText;
        Assert.Contains("__line, Src());", functions, StringComparison.Ordinal);
        Assert.DoesNotContain(".Variants.Both", functions, StringComparison.Ordinal);
    }

    /// <summary>
    /// A field that passes its declaration's own type parameter to a generic
    /// declaration (<c>Kids: List&lt;Rose&lt;T&gt;&gt;</c>) has a boundary
    /// parser (criterion 6): the declaration's parser hands the field its own
    /// element parser, so a recursive tree parses from boundary input at
    /// every depth, and a bad leaf fails at its path.
    /// </summary>
    [Theory]
    [InlineData(2L, "")]
    [InlineData("x", "Root.Kids[0].V:InvalidFormat")]
    public void ARecursiveGeneric_ParsesFromBoundaryInput(object leaf, string error)
    {
        const string module = """
            module Instance.Grove
            union Tree<T> {
              Node(V: T, Kids: List<Tree<T>>)
              Leaf
            }
            shape Rose<T> { V: T, Kids: List<Rose<T>> }
            shape Grove { Root: Rose<Integer>, Trunk: Tree<Integer> }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Instance.Grove.trulic"], config: null).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "The grove did not compile");
        var input = new Dictionary<string, object?>
        {
            ["Root"] = new Dictionary<string, object?>
            {
                ["V"] = 1L,
                ["Kids"] = new List<object?> { new Dictionary<string, object?> { ["V"] = leaf, ["Kids"] = new List<object?>() } },
            },
            ["Trunk"] = new Dictionary<string, object?>
            {
                ["$type"] = "Node",
                ["V"] = 1L,
                ["Kids"] = new List<object?>
                {
                    new Dictionary<string, object?> { ["$type"] = "Node", ["V"] = 2L, ["Kids"] = new List<object?> { new Dictionary<string, object?> { ["$type"] = "Leaf" } } },
                    new Dictionary<string, object?> { ["$type"] = "Leaf" },
                },
            },
        };
        var (ok, errors, text) = RoslynReferences.RunInCollectible(peStream, assembly =>
        {
            var result = assembly.GetType("Instance.Grove.Grove")!.GetMethod("Parse")!.Invoke(null, [input])!;
            var ok = (bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!;
            var errors = ((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!).Cast<ParseError>()
                .Select(e => $"{e.Path}:{e.Code}").ToList();
            return (ok, errors, ok ? result.GetType().GetProperty("Value")!.GetValue(result)!.ToString() : "");
        });
        Assert.Equal(error.Length == 0, ok);
        Assert.Equal(error.Length == 0 ? [] : [error], errors);
        if (ok)
            Assert.Equal(
                "Grove { Root = Rose { V = 1, Kids = [Rose { V = 2, Kids = [] }] }, "
                + "Trunk = Node { V: 1, Kids: [Node { V: 2, Kids: [Leaf] }, Leaf] } }",
                text);
    }

    /// <summary>A shape over a recursive generic shape reads and writes JSON
    /// through its field's converter, which reads each kid with the element
    /// parser of <c>T</c> it now takes (criterion 6).</summary>
    [Fact]
    public void ARecursiveGenericField_ReadsAndWritesJson()
    {
        const string module = """
            module Instance.Orchard
            shape Rose<T> { V: T, Kids: List<Rose<T>> }
            shape Orchard { Root: Rose<Integer> }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Instance.Orchard.trulic"], config: null).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "The orchard did not compile");
        const string json = """{"Root":{"V":1,"Kids":[{"V":2,"Kids":[{"V":3,"Kids":[]}]}]}}""";
        var (text, written) = RoslynReferences.RunInCollectible(peStream, assembly =>
        {
            var orchard = assembly.GetType("Instance.Orchard.Orchard")!;
            var read = System.Text.Json.JsonSerializer.Deserialize(json, orchard)!;
            return (read.ToString(), System.Text.Json.JsonSerializer.Serialize(read, orchard));
        });
        Assert.Equal("Orchard { Root = Rose { V = 1, Kids = [Rose { V = 2, Kids = [Rose { V = 3, Kids = [] }] }] } }", text);
        Assert.Equal(json, written);
    }
}
