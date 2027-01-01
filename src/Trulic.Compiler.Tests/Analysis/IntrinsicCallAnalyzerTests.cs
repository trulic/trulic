using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public sealed class IntrinsicCallAnalyzerTests
{
    [Theory]
    [InlineData("List<Integer>", "xs.add(9223372036854775808)", "List<Integer>", "[1]")]
    [InlineData("List<Integer>", "xs.add(9223372036854775808).add(0)", "List<Integer>", "[1, 0]")]
    [InlineData("List<Integer>", "[1].add(9223372036854775808).add(0)", "List<Integer>", "[1, 2, 0]")]
    [InlineData("List<Option<Integer>>", "xs.contains(Some(9223372036854775808))", "Boolean", "false")]
    [InlineData("List<List<Integer>>", "xs.contains([1].add(9223372036854775808))", "Boolean", "false")]
    [InlineData("List<Integer>", "xs.concat([9223372036854775808])", "List<Integer>", "[1]")]
    [InlineData("List<Integer>", "xs.concat([1].add(9223372036854775808))", "List<Integer>", "[1, 2]")]
    [InlineData("List<Integer>", "xs.add(9223372036854775808)", "Two", "[1]")]
    public void ListOperationsReportOneErrorAtTheOutOfRangeLiteral(string input, string expression, string result, string expected)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module App
            union Two(List<Integer>, String)
            pure Check(xs: {{input}}): {{result}} {
              return {{expression}}
              verify "empty" { ([]) == {{expected}} }
            }
            """));
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code);
        Assert.Equal((4, 10 + expression.IndexOf("9223", StringComparison.Ordinal)), (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    [Theory]
    [InlineData("xs.add(9223372036854775808)")]
    [InlineData("xs.remove(9223372036854775808)")]
    [InlineData("xs.contains(9223372036854775808)")]
    [InlineData("[1].add(9223372036854775808).Length")]
    [InlineData("xs.Values.indexOf(9223372036854775808)")]
    [InlineData("xs.Values.contains(9223372036854775808)")]
    [InlineData("List.Range(9223372036854775808, 1)")]
    [InlineData("List.Range(0, 9223372036854775808)")]
    public void CollectionOperationsCheckTheIntegerArgumentRange(string expression)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module App
            pure Check(xs: Set<Integer>): Integer {
              let _result = {{expression}}
              return xs.Length

              verify "empty" { (Set<Integer> { }) == 0 }
            }
            """));
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code);
        Assert.Equal("integer literal `9223372036854775808` is outside the runtime range [-9223372036854775808, 9223372036854775807] of the `Integer` slot required here", diagnostic.Message);
    }

    [Theory]
    [InlineData("Set<Mixed> { }.contains(9223372036854775808)", "Integer", 1)]
    [InlineData("Set<Mixed> { 9223372036854775808 }.Length == 0", "Integer", 1)]
    [InlineData("Set<Mixed> { }.add(9223372036854775808).Length == 0", "Count", 1)]
    [InlineData("Set<Mixed> { }.add(9223372036854775808).Length == 0", "Decimal", 0)]
    [InlineData("xs.contains(9223372036854775808)", "Integer", 1)]
    public void CollectionItemRangeFollowsTheSelectedTypeCase(string expression, string number, int errors)
    {
        var actual = Errors($$"""
            module App
            type Count: Integer
            union Mixed({{number}}, String)
            pure Check(xs: List<Mixed>): Boolean {
              return {{expression}}
              verify "empty" { ([]) == false }
            }
            """);
        Assert.Equal(errors, actual.Count);
        Assert.All(actual, diagnostic => Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code));
    }

    [Theory]
    [InlineData("x: Option<Integer>", "Boolean", "x == Some(9223372036854775808)", "(None) == false", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("x: Option<Integer>", "Boolean", "Some(9223372036854775808) != x", "(None) == true", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("x: Integer", "Option<Integer>", "Some(x)", "(1) == Some(9223372036854775808)", DiagnosticCodes.OptionPayloadOutsideElementRange)]
    [InlineData("x: Integer", "Bytes", "[9223372036854775808]", "(1) == [0]", DiagnosticCodes.WholeNumberConstantOutsideSlotRange)]
    [InlineData("xs: List<Integer>", "List<Integer>", "xs.fold([], (a, x) => a.add(9223372036854775808))", "([]) == []", DiagnosticCodes.IntegerCheckOutOfRange)]
    public void ALiteralWithASpecificRangeErrorGetsOnlyThatError(string input, string result, string expression, string row, string code)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module App
            pure Check({{input}}): {{result}} {
              return {{expression}}
              verify "one" { {{row}} }
            }
            """));
        Assert.Equal(code, diagnostic.Code);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("contains")]
    public void SetMethodsCheckTheOwnerOfABareCase(string method)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module App
            union Status { Open, Closed(Why: String) }
            union Other { Gone }
            pure Pick(xs: Set<Status>): Integer {
              let _result = xs.{{method}}(Gone)
              return xs.Length

              verify "empty" { (Set<Status> { }) == 0 }
            }
            """));
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantValue, diagnostic.Code);
        Assert.Equal((5, 21 + method.Length), (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    [Theory]
    [InlineData("Set<Status> { Gone }", "Set<Status>", "Set<Status> { Open }")]
    [InlineData("Set<Status> { Gone }.Length", "Integer", "1")]
    public void ASetChecksTheOwnerOfABareCase(string expression, string result, string expected)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module App
            union Status { Open, Closed(Why: String) }
            union Other { Gone }
            pure Pick(): {{result}} {
              return {{expression}}
              verify "sample" { () == {{expected}} }
            }
            """));
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantValue, diagnostic.Code);
        Assert.Equal((5, 24), (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    [Fact]
    public void SetConstant_AllowsAPathAcrossLines() =>
        Assert.Empty(Errors("""
            module Test.Grants
            private const Grants: Set<String> = Set<String> { "read" }
            pure CountText(): String {
              return Grants.Values
                .Length.Text
              verify "count" { () == "1" }
            }
            """));

    [Theory]
    [InlineData("Set<Integer> { 9223372036854775808 }", "TRULIC2054", "integer literal `9223372036854775808` is outside the runtime range [-9223372036854775808, 9223372036854775807] of the `Integer` slot required here")]
    [InlineData("Set<List<Integer>> { [1] }", "TRULIC2125", "Set element `List<Integer>` is not orderable: `List` is not orderable.")]
    [InlineData("Set<Integer> { true }", "TRULIC2115", "a `Boolean` cannot fill the `Integer` slot required here: a `Boolean` is not an `Integer`, and this language defines no conversion between them.")]
    [InlineData("Set<Integer> { 1 }.add(true)", "TRULIC2132", "`add` on a value of type `Set` takes an element of type `Integer`, and `true` has type `Boolean`.")]
    [InlineData("Set<Integer> { 1 }.union([2])", "TRULIC2132", "`union` on a value of type `Set` takes a set of type `Set<Integer>`, and `[2]` has type `List<Integer>`.")]
    [InlineData("List.Range(2)", "TRULIC2120", "`Range` on a value of type `List` takes 2 arguments, and this call passes 1.")]
    [InlineData("Integer.tryParse(23)", "TRULIC2132", "`tryParse` on an `Integer` takes a `String` argument, and `23` has type `Integer`.")]
    [InlineData("xs.zip(2, (x, y) => x)", "TRULIC2120", "`zip` takes a list as its first argument, and `2` has type `Integer`.")]
    [InlineData("xs.zip([1], x => x)", "TRULIC2120", "`zip` calls its callback with 2 values, and this lambda takes 1; write `(a, b) => ...`")]
    [InlineData("xs.groupBy(x => [x])", "TRULIC2125", "`groupBy` key `List<Integer>` is not orderable: `List` is not orderable.")]
    [InlineData("xs.concat([true])", "TRULIC2132", "`concat` on a value of type `List` takes a list of type `List<Integer>`, and `[true]` has type `List<Boolean>`.")]
    [InlineData("xs.indexOf(true)", "TRULIC2132", "`indexOf` on a value of type `List` takes an element of type `Integer`, and `true` has type `Boolean`.")]
    public void CollectionAndParseCalls_CheckTheirInputs(string expression, string code, string message)
    {
        var refusal = Assert.Single(Errors($$"""
            module Test.Items
            pure Check(xs: List<Integer>): Integer {
              let _result = {{expression}}
              return xs.Length

              verify "empty" { ([]) == 0 }
            }
            """));
        Assert.Equal((code, message), (refusal.Code, refusal.Message));
    }

    [Fact]
    public void CollatedSort_UsesTheDeclaredCapabilityAndAStringSelector()
    {
        var diagnostics = Errors("""
            module Test.CollatedSort

            contextual Sort(values: List<String>): List<String>
              using [Collation]
            {
              return values.sort(value => value, Collation)

              verify "Swedish" { (["Åke", "Zed"], Collation: "sv-SE") == ["Zed", "Åke"] }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void CollatedSort_RefusesANonStringSelector()
    {
        var diagnostic = Assert.Single(Errors("""
            module Test.BadCollatedSort

            contextual Sort(values: List<Integer>): List<Integer>
              using [Collation]
            {
              return values.sort(value => value, Collation)

              verify "sample" { ([2, 1], Collation: "sv-SE") == [1, 2] }
            }
            """));

        Assert.Equal("TRULIC2120", diagnostic.Code);
        Assert.Equal("`sort` with a collation requires a selector that returns `String`.", diagnostic.Message);
        Assert.Equal(new SourceLocation(6, 10), diagnostic.Location);
    }

    [Fact]
    public void CollatedSort_OnAKindThatDoesNotCarrySort_IsTheReceiverRuleAlone()
    {
        var diagnostics = Errors("""
            module Test.IntegerCollatedSort

            contextual Sort(n: Integer): Integer
              using [Collation]
            {
              return n.sort(value => value, Collation)

              verify "sample" { (1, Collation: "sv-SE") == 1 }
            }
            """);

        var atCall = diagnostics.Where(d => d.Location.Line == 6).ToList();
        var diagnostic = Assert.Single(atCall);
        Assert.Equal("TRULIC2122", diagnostic.Code);
        Assert.Contains("'sort' is not a member of 'Integer'", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(diagnostics, d => d.Code == "TRULIC2120");
    }

    [Fact]
    public void CollatedSort_OnAMap_JudgesTheEntrySelector()
    {
        var diagnostic = Assert.Single(Errors("""
            module Test.MapCollatedSort

            contextual Sort(values: Map<String, String>): List<String>
              using [Collation]
            {
              return values.sort(value => value, Collation).map(value => value.Key)

              verify "sample" { (Map<String, String> { }, Collation: "sv-SE") == [] }
            }
            """));

        Assert.Equal("TRULIC2120", diagnostic.Code);
        Assert.Equal("`sort` with a collation requires a selector that returns `String`.", diagnostic.Message);
        Assert.Equal(new SourceLocation(6, 10), diagnostic.Location);
    }

    [Fact]
    public void CollatedSort_OnAMap_ByAStringField_IsClean() =>
        Assert.Empty(Errors("""
            module Test.MapCollatedSortClean

            contextual Sort(values: Map<String, String>): List<String>
              using [Collation]
            {
              return values.sort(value => value.Value, Collation).map(value => value.Key)

              verify "sample" { (Map<String, String> { }, Collation: "sv-SE") == [] }
            }
            """));

    /// <summary>The program of #1110: a <c>String</c> does not carry
    /// <c>FirstOrNone</c>, so the receiver rule refuses it (TRULIC2122, #1133).
    /// <see cref="ACallResultReceiver_IsNamedAsWrittenOnEachShape"/> pins the
    /// receiver text where TRULIC2120 names it.</summary>
    [Fact]
    public void ACallResultReceiver_IsNamedAsWritten()
    {
        var diagnostic = Assert.Single(ReceiverErrors("""
            module Probe.Col

            pure F(xs: List<String>): Integer
            {
              let y = xs.map(x => x.toLower(Locale.Invariant)).FirstOrNone.Value.FirstOrNone
              return 0

              verify "row" { (["Ab"]) == 0 }
            }
            """));

        Assert.Equal("TRULIC2122", diagnostic.Code);
        Assert.Equal(
            "'FirstOrNone' is not a member of 'String'. 'String' carries IsAsciiDigit, IsAsciiHexDigit, IsAsciiLetter, IsAsciiLetterOrDigit, Length, Reverse and 19 more (the reference lists them).",
            diagnostic.Message);
        Assert.Equal(new SourceLocation(5, 11), diagnostic.Location);
    }

    /// <summary>
    /// A call-result receiver is named as written on each shape: a call with
    /// no argument, a path, a nested call, a call on a path and a call on a
    /// conditional (#1110).
    /// </summary>
    [Theory]
    [InlineData("xs.FirstOrNone.Value.FirstOrNone", "xs.FirstOrNone.Value")]
    [InlineData("Holder.Sample.Xs.get(0).Value.FirstOrNone", "Holder.Sample.Xs.get(…).Value")]
    [InlineData("xs.map(x => x).Reverse.FirstOrNone.Value.FirstOrNone", "xs.map(…).Reverse.FirstOrNone.Value")]
    [InlineData("Holder.Sample.Xs.map(x => x).FirstOrNone.Value.FirstOrNone", "Holder.Sample.Xs.map(…).FirstOrNone.Value")]
    [InlineData("(b ? xs : xs).FirstOrNone.Value.FirstOrNone", "(… ? … : …).FirstOrNone.Value")]
    public void ACallResultReceiver_IsNamedAsWrittenOnEachShape(string expression, string described)
    {
        var diagnostic = Assert.Single(ReceiverErrors($$"""
            module Probe.Shapes

            shape Order {
              Id: Integer

              example One {
                Id: 1
              }
            }

            shape Holder {
              Xs: List<Order>

              example Sample {
                Xs: [Order.One]
              }
            }

            pure F(xs: List<Order>, b: Boolean): Integer
            {
              let y = {{expression}}
              return 0

              verify "u" { ([Order.One], true) == 0 }
            }
            """));

        Assert.Equal(
            ("TRULIC2120", $"`FirstOrNone` requires a `List<T>` receiver, and `{described}` has type `Order`."),
            (diagnostic.Code, diagnostic.Message));
    }

    /// <summary>The message shows a receiver as it is written, and a union's case as its name.</summary>
    [Theory]
    [InlineData("Color.Wide", "Color.Wide", "Color")]
    [InlineData("p.Shade", "p.Shade", "Color")]
    [InlineData("(p with { A: 2 })", "p with { A: 2 }", "Paint")]
    [InlineData("Paint { A: 1, Shade: Color.Red }", "Paint { A: 1, Shade: Color.Red }", "Paint")]
    public void AReceiverThatIsNoCollection_IsNamedAsWritten(string receiver, string described, string type)
    {
        var diagnostic = Assert.Single(ReceiverErrors($$"""
            module Probe.Paint
            union Color { Red, Wide }
            shape Paint { A: Integer, Shade: Color }
            pure F(p: Paint): Integer {
              return {{receiver}}.fold(0, (sum, x) => sum + x)

              verify "v" { (Paint { A: 1, Shade: Color.Red }) == 1 }
            }
            """));

        Assert.Equal($"`fold` requires a `List<T>`, `Map<K, V>` or `String` receiver, and `{described}` has type `{type}`.", diagnostic.Message);
    }

    /// <summary>A collection operation on a declared type that is not a collection names the receivers it takes, as
    /// `FirstOrNone` does; before, `map` reached the emitted C# untyped.</summary>
    [Theory]
    [InlineData("xs.map(a => a).Length", "`map` requires a `List<T>` or `Map<K, V>` receiver, and `xs` has type `Box`.")]
    [InlineData("xs.count(a => true)", "`count` requires a `List<T>`, `Map<K, V>` or `String` receiver, and `xs` has type `Box`.")]
    [InlineData("xs.fold(0, (acc, a) => acc)", "`fold` requires a `List<T>`, `Map<K, V>` or `String` receiver, and `xs` has type `Box`.")]
    public void ACollectionOperationOnADeclaredType_NamesTheReceiversItTakes(string call, string message)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module Probe.Box

            entity Box {
              Id: Integer
              Values: List<Integer>
            }

            pure F(xs: Box): Integer
            {
              return {{call}}

              verify "v" { (Box { Id: 1, Values: [1] }) == 1 }
            }
            """));

        Assert.Equal(("TRULIC2120", message, 10, 10), (diagnostic.Code, diagnostic.Message, diagnostic.Location.Line, diagnostic.Location.Column));
    }

    /// <summary>A built-in receiver keeps its own members: `add` on a temporal value is no collection operation.</summary>
    [Theory]
    [InlineData("Instant")]
    [InlineData("LocalDateTime")]
    [InlineData("Time")]
    [InlineData("Duration")]
    public void ATemporalAdd_IsNotACollectionOperation(string type)
    {
        Assert.Empty(Errors($$"""
            module Probe.Add

            pure F(t: {{type}}): {{type}}
            {
              return t.add(Duration("PT1H"))
            }
            """).Where(e => e.Code != "TRULIC3001"));
    }

    /// <summary>An item added to a list that is written at a slot is judged at the slot's element type. A type that a
    /// peer field infers is no target for sibling aliases, and a stored list keeps its own element type.</summary>
    [Theory]
    [InlineData("pure F(n: Integer): List<Decimal> { return [n].add(\"a\") }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `Decimal`, and `\"a\"` has type `String`.",
        "TRULIC2115 a `String` cannot fill the `Decimal` slot required here: a `String` is not a `Decimal`, and this language defines no conversion between them.")]
    [InlineData("pure F(xs: List<Integer>): List<Decimal> { return xs.add(1.5) }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `Integer`, and `1.5` has type `Rational`.")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [1.5], B: [u].add(o) }; return p.B.Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `UserId`, and `o` has type `OrderId`.")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [1.5], B: [u].add(u).add(o) }; return p.B.Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `UserId`, and `o` has type `OrderId`.")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [1.5], B: [u].add(o).add(u) }; return p.B.Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `UserId`, and `o` has type `OrderId`.")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [1.5], B: [u, o].add(u) }; return p.B.Length }",
        "TRULIC2093 sibling aliases `UserId` and `OrderId` have no common type; widen each source with a base-annotated `let` before joining them")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [[1.5]], B: [[u].add(o)].add([u]) }; return p.B.Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `UserId`, and `o` has type `OrderId`.")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [[1.5]], B: [[u]].add([o].add(o)) }; return p.B.Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `List<UserId>`, and `[o].add(o)` has type `List<OrderId>`.")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [1.5], B: u > 1 ? [u].add(u) : [o] }; return p.B.Length }",
        "TRULIC2093 sibling aliases `UserId` and `OrderId` have no common type; widen each source with a base-annotated `let` before joining them")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [1.5], B: [1].fold([u].add(u), (acc, x) => [o].add(o)) }; return p.B.Length }",
        "TRULIC2093 sibling aliases `UserId` and `OrderId` have no common type; widen each source with a base-annotated `let` before joining them")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [[1.5]], B: [[u]].add([].add(o)) }; return p.B.Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `UserId`, and `o` has type `OrderId`.")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [[1.5]], B: [[u]].add(u > 1 ? [].add(o) : [u]) }; return p.B.Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `UserId`, and `o` has type `OrderId`.")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [[1.5]], B: List.Repeat([].add(u), 1).add([o]) }; return p.B.Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `List<Rational>`, and `[o]` has type `List<OrderId>`.")]
    [InlineData("pure F(u: UserId, o: OrderId): Integer { let p = Pair { A: [[1.5]], B: [[1].map(x => u)].add([o]) }; return p.B.Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `List<UserId>`, and `[o]` has type `List<OrderId>`.")]
    [InlineData("pure F(n: Integer, d: Decimal): Integer { let p = Pair { A: [1.5], B: [n].add(d) }; return p.B.Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `Integer`, and `d` has type `Decimal`.")]
    [InlineData("pure F(u: UserId, o: OrderId): Boolean { let p = Pair { A: Map { \"x\": [[1.5]] }, B: Map { \"x\": List.Repeat([].add(u), 1).add([o]) }.set(\"y\", [[1.5]]) }; return p == p }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `List<Rational>`, and `[o]` has type `List<OrderId>`.")]
    [InlineData("pure F(u: UserId, o: OrderId): Boolean { let p = Pair { A: Some([1.5]), B: Some([1].fold([1.5], (acc, x) => [u].add(o))) }; return p == p }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `UserId`, and `o` has type `OrderId`.")]
    [InlineData("pure F(n: Integer): Boolean { let p = Pair { A: Some([[1.5]]), B: Some([1].fold([[1.5]], (acc, x) => [[1.5]].add([n]))) }; return p == p }")]
    [InlineData("pure G(xs: List<Decimal>): List<Decimal> { return xs }\npure F(u: UserId, o: OrderId): Boolean { let p = Pair { A: [[1.5]], B: [G([u].add(o))] }; return p == p }")]
    [InlineData("pure F(u: UserId, o: OrderId): List<Decimal> { return [u].add(o) }")]
    public void AnAddedItem_IsJudgedAtTheElementOfTheWrittenList(string function, params string[] expected) =>
        AssertErrorsBesideAliases(function, expected);

    /// <summary>An argument converts what it holds to the receiver's element type, key type or value type, and nothing
    /// narrows or turns one alias into another there.</summary>
    [Theory]
    [InlineData("pure F(rows: List<List<Decimal>>, s: String): Integer { return rows.add([s]).Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `List<Decimal>`, and `[s]` has type `List<String>`.")]
    [InlineData("pure F(rows: List<List<Integer>>, ds: List<Decimal>): Integer { return rows.add(ds).Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `List<Integer>`, and `ds` has type `List<Decimal>`.")]
    [InlineData("pure F(rows: List<List<Integer>>, ds: List<Decimal>): Boolean { return rows.contains(ds) }",
        "TRULIC2132 `contains` on a value of type `List` takes an element of type `List<Integer>`, and `ds` has type `List<Decimal>`.")]
    [InlineData("pure F(m: Map<String, List<Integer>>, ds: List<Decimal>): Integer { return m.set(\"a\", ds).Length }",
        "TRULIC2132 `set` on a value of type `Map` takes a value of type `List<Integer>` at position 2, and `ds` has type `List<Decimal>`.")]
    [InlineData("pure F(rows: List<List<Integer>>, n: Integer, ds: List<Decimal>): Integer { return rows.add(n > 1 ? [n] : ds).Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `List<Integer>`, and the result `ds` of its argument has type `List<Decimal>`.")]
    [InlineData("pure F(rows: List<List<UserId>>, os: List<OrderId>): Integer { return rows.add(os).Length }",
        "TRULIC2147 `os` cannot land at `List<UserId>`: sibling aliases `OrderId` and `UserId` never coerce to each other")]
    [InlineData("pure F(us: List<Option<UserId>>, o: Option<OrderId>): Integer { return us.add(o).Length }",
        "TRULIC2147 `o` cannot land at `Option<UserId>`: sibling aliases `OrderId` and `UserId` never coerce to each other")]
    [InlineData("type Rate: Decimal\npure F(rs: List<Option<Rate>>, u: Option<UserId>): Integer { return rs.add(u).Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `Option<Rate>`, and `u` has type `Option<UserId>`.")]
    [InlineData("type Rate: Decimal\npure F(rs: List<Option<Rate>>, u: UserId): Boolean { return rs.contains(Some(u)) }",
        "TRULIC2132 `contains` on a value of type `List` takes an element of type `Option<Rate>`, and `Some(u)` has type `Option<UserId>`.")]
    [InlineData("type Rate: Decimal\npure F(m: Map<String, Option<Rate>>, f: Boolean, u: Option<UserId>): Integer { return m.set(\"a\", f ? u : None).Length }",
        "TRULIC2132 `set` on a value of type `Map` takes a `Option<Rate>` argument, and the result `u` of its argument has type `Option<UserId>`.")]
    [InlineData("type Rate: Decimal\npure F(rs: List<Option<Rate>>, n: Option<Integer>): Integer { return rs.add(n).Length }")]
    [InlineData("pure F(bs: List<Box<UserId>>, b: Box<Integer>): Integer { return bs.add(b).Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `Box<UserId>`, and `b` has type `Box<Integer>`.")]
    [InlineData("pure F(u: UserId, o: OrderId, n: Integer): Integer { let p = Pair { A: [[1.5]], B: [[u]].add([n, o]) }; return p.B.Length }",
        "TRULIC2132 `add` on a value of type `List` takes an element of type `List<UserId>`, and `[n, o]` has type `List<Integer>`.")]
    [InlineData("pure F(rows: List<List<UserId>>, ns: List<Integer>): Integer { return rows.add(ns).Length }")]
    public void AnArgumentThatHoldsValues_ConvertsAsAtADeclaredSlot(string function, params string[] expected) =>
        AssertErrorsBesideAliases(function, expected);

    private static void AssertErrorsBesideAliases(string function, string[] expected) =>
        Assert.Equal(expected,
            Errors("module Probe.Added\ntype UserId: Integer\ntype OrderId: Integer\nshape Pair<T> { A: T, B: T }\nshape Box<T> { V: T }\n" + function)
                .Where(e => e.Code != "TRULIC3001").Select(e => $"{e.Code} {e.Message}"));

    /// <summary>
    /// A receiver that the declared reading cannot type is judged by its bound
    /// type: an <c>Option</c>'s <c>Value</c>, a call result's <c>Value</c>
    /// and a conditional (#1133, review of #1137).
    /// </summary>
    [Fact]
    public void AReceiverWithOnlyABoundType_IsJudged()
    {
        var errors = ReceiverErrors("""
            module Probe.BoundReceivers

            pure F(s: String, xs: List<String>, o: Option<String>): Integer
            {
              let e = xs.map(x => x).FirstOrNone.Value.Keys
              let h = xs.FirstOrNone.Value.Keys
              let i = o.Value.Keys
              let g = (s == "a" ? s : s).Keys
              return 0

              verify "u" { ("a", ["a"], None) == 0 }
            }
            """).Select(d => $"{d.Code}|{d.Location.Line}:{d.Location.Column}|{d.Message}");

        const string NotOnString = "'Keys' is not a member of 'String'. 'String' carries IsAsciiDigit, IsAsciiHexDigit, IsAsciiLetter, IsAsciiLetterOrDigit, Length, Reverse and 19 more (the reference lists them).";
        Assert.Equal(
            [
                $"TRULIC2122|5:11|{NotOnString}",
                $"TRULIC2122|6:11|{NotOnString}",
                $"TRULIC2122|7:11|{NotOnString}",
                $"TRULIC2122|8:12|{NotOnString}",
            ],
            errors);
    }

    /// <summary>
    /// A member after a call result is judged as after its value: the call
    /// form of a zero-argument member (#1105), a call the policy types by
    /// receiver kind (#1105), a call on a path from an example (#1106), and an
    /// intrinsic on an entry's field (#1133).
    /// </summary>
    [Fact]
    public void AMemberAfterACallResult_IsJudgedOnEverySpelling()
    {
        var errors = Errors("""
            module Probe.CallResult

            shape Holder {
              Value: Date

              example Sample {
                Value: "2026-01-01"
              }
            }

            pure Use(r: Integer, xs: List<Integer>, s: String, m: Map<String, Integer>): Integer {
              let a = r.Text.Keys
              let b = xs.Length.Keys
              let c = xs.get(0).Keys
              let d = s.contains("a").Keys
              let e = Holder.Sample.Value.plusClamping(CalendarDuration.Months(1)).Keys
              let f = m.count(kv => kv.Value.Length == 1)
              return 0
            }
            """).Where(d => d.Code != "TRULIC3001")
            .Select(d => $"{d.Code}|{d.Location.Line}:{d.Location.Column}|{d.Message}");

        Assert.Equal(
            [
                "TRULIC2122|12:11|'Keys' is not a member of 'String'. 'String' carries IsAsciiDigit, IsAsciiHexDigit, IsAsciiLetter, IsAsciiLetterOrDigit, Length, Reverse and 19 more (the reference lists them).",
                "TRULIC2122|13:11|'Keys' is not a member of 'Integer'. 'Integer' carries mod, rem, toDecimalExact, toIntegerExact.",
                "TRULIC2122|14:11|'Keys' is not a member of 'Option'. 'Option' carries no intrinsic member; every value carries 'Text'.",
                "TRULIC2122|15:11|'Keys' is not a member of 'Boolean'. 'Boolean' carries no intrinsic member; every value carries 'Text'.",
                "TRULIC2122|16:11|'Keys' is not a member of 'Date'. 'Date' carries Day, DayOfWeek, DayOfYear, DaysInMonth, EndOfMonth, Month and 6 more (the reference lists them).",
                "TRULIC2122|17:25|'Length' is not a member of 'Integer'. 'Integer' carries mod, rem, toDecimalExact, toIntegerExact.",
            ],
            errors);
    }

    [Fact]
    public void Collation_CannotBeAnOrdinaryParameter()
    {
        var diagnostic = Assert.Single(Errors("""
            module Test.CollationParameter

            pure Wrong(value: Collation): String
            {
              return "x"

              verify "sample" { ("sv-SE") == "x" }
            }
            """));

        Assert.Equal("TRULIC2004", diagnostic.Code);
        Assert.Contains("contextual capability", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(new SourceLocation(3, 19), diagnostic.Location);
    }

    [Fact]
    public void Collation_CannotBeAnExplicitContextualParameter()
    {
        var diagnostic = Assert.Single(Errors("""
            module Test.ContextualCollationParameter

            contextual Wrong(value: Collation): String
              using [Collation]
            {
              return "x"

              verify "sample" { ("sv-SE", Collation: "sv-SE") == "x" }
            }
            """));

        Assert.Equal("TRULIC2004", diagnostic.Code);
        Assert.Equal("Type 'Collation' is a contextual capability and cannot be declared as domain data", diagnostic.Message);
        Assert.Equal(new SourceLocation(3, 25), diagnostic.Location);
    }

    [Theory]
    [InlineData("xx-XX", "locale is unavailable")]
    [InlineData("sv-u-co-fake", "keyword 'fake' is unavailable")]
    [InlineData("sv-SE-!", "identifier is malformed")]
    public void CollationRow_RejectsAnIdentifierTheHostCannotResolve(
        string identifier,
        string reason)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module Test.BadCollationRow

            contextual Sort(values: List<String>): List<String>
              using [Collation]
            {
              return values.sort(value => value, Collation)

              verify "bad" { (["a"], Collation: "{{identifier}}") == ["a"] }
            }
            """));

        Assert.Equal("TRULIC2114", diagnostic.Code);
        Assert.Contains(reason, diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(new SourceLocation(8, 37), diagnostic.Location);
    }

    [Fact]
    public void QualifiedValuePath_DoesNotRebindAnUntypedPatternBinderAsAnExample()
    {
        var diagnostics = Errors("""
            module Test.QualifiedBinder

            shape SampleShape { Items: Map<String, String> }
            shape Bag { Sample: SampleShape }
            shape Subject {
              Items: Map<Integer, String>
              example Sample { Items: Map<Integer, String> { 1: "x" } }
            }
            union Inner { Bagged(Value: Bag) }
            union Outer { Holds(Value: Inner) }

            pure Check(value: Outer): Boolean
            {
              return match value {
                Holds(Bagged(subject)) => subject.Sample.Items.remove("a").containsKey("a")
                _ => false
              }

              verify "payload path" {
                (Outer.Holds(Inner.Bagged(Bag {
                  Sample: SampleShape { Items: Map<String, String> { "a": "x" } },
                }))) == false
              }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void QualifiedExampleField_ReportsItsOwnedGenericReceiverType()
    {
        var diagnostics = Errors("""
            module Test.QualifiedExampleReceiver

            shape Subject {
              Items: List<Integer>

              example Sample {
                Items: [1]
              }
            }

            pure Wrong(): Boolean
            {
              return Subject.Sample.Items.startsWith("a")

              verify "sample" { () == false }
            }
            """);

        // The path from the example is typed, so the receiver rule answers, as
        // it does for the same member on a value (#823).
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2122", diagnostic.Code);
        Assert.Equal(
            "'startsWith' is not a member of 'List'. 'List' carries Distinct, FirstOrNone, Flatten, LastOrNone, Length, Reverse and 22 more (the reference lists them).",
            diagnostic.Message);
        Assert.Equal(new SourceLocation(13, 10), diagnostic.Location);
        Assert.Equal(1, diagnostic.Length);
    }

    [Fact]
    public void MatchAndTableArguments_ReportExactKnownTypeMismatches()
    {
        var diagnostics = Errors("""
            module Test.BranchArguments

            pure WrongMatch(flag: Boolean): Boolean
            {
              return "alpha".startsWith(match flag {
                true => 1
                false => 2
              })

              verify "sample" { (true) == false }
            }
            pure WrongTable(flag: Boolean): Boolean
            {
              return "alpha".startsWith(match (flag, flag) {
                (true, _) => 1
                (false, _) => 2
              })

              verify "sample" {
                (true) == false
                (false) == false
              }
            }
            """);

        Assert.Collection(
            diagnostics,
            match =>
            {
                Assert.Equal("TRULIC2132", match.Code);
                Assert.Equal(
                    "`startsWith` on a `String` takes a `String` argument, and `match …` has type `Integer`.",
                    match.Message);
                Assert.Equal(new SourceLocation(5, 29), match.Location);
                Assert.Equal(1, match.Length);
            },
            table =>
            {
                Assert.Equal("TRULIC2132", table.Code);
                Assert.Equal(
                    "`startsWith` on a `String` takes a `String` argument, and `match (…)` has type `Integer`.",
                    table.Message);
                Assert.Equal(new SourceLocation(14, 29), table.Location);
                Assert.Equal(1, table.Length);
            });
    }

    [Fact]
    public void ConditionalReceiverAndArgument_ReportExactKnownTypeMismatches()
    {
        var diagnostics = Errors("""
            module Test.ConditionalIntrinsics

            pure WrongReceiver(flag: Boolean): Boolean
            {
              return (flag ? 1 : 2).startsWith("1")

              verify "sample" { (true) == false }
            }

            pure WrongArgument(flag: Boolean): Boolean
            {
              return "alpha".startsWith(flag ? 1 : 2)

              verify "sample" { (true) == false }
            }

            pure UnknownBranch(flag: Boolean): Boolean
            {
              let ignored = (flag ? "alpha" : []).startsWith("a")
              return false

              verify "sample" { (true) == false }
            }

            pure DifferentBranches(flag: Boolean): Boolean
            {
              let ignored = (flag ? "alpha" : 2).startsWith("a")
              return false

              verify "sample" { (true) == false }
            }
            """);

        Assert.Collection(
            diagnostics,
            receiver =>
            {
                // The receiver rule owns a kind that does not carry the
                // member, so the fault is TRULIC2122 alone (#1133).
                Assert.Equal("TRULIC2122", receiver.Code);
                Assert.Equal(
                    "'startsWith' is not a member of 'Integer'. 'Integer' carries mod, rem, toDecimalExact, toIntegerExact.",
                    receiver.Message);
                Assert.Equal(new SourceLocation(5, 11), receiver.Location);
                Assert.Equal(1, receiver.Length);
            },
            argument =>
            {
                Assert.Equal("TRULIC2132", argument.Code);
                Assert.Equal(
                    "`startsWith` on a `String` takes a `String` argument, and `… ? … : …` has type `Integer`.",
                    argument.Message);
                Assert.Equal(new SourceLocation(12, 29), argument.Location);
                Assert.Equal(12, argument.Length);
            },
            branches =>
            {
                // A receiver no slot types whose branches give two built-in
                // kinds has no type at all; the host refused it (#1216).
                Assert.Equal("TRULIC2115", branches.Code);
                Assert.Equal(
                    "The branches of this `? :` give `String` and `Integer`, which have no common type: "
                    + "`String` and `Integer` are different types, and neither converts to the other. "
                    + "Nothing here states the type the value fills. "
                    + "Make every branch give one type, or state the type, as `let v: T = …` does.",
                    branches.Message);
                Assert.Equal(new SourceLocation(27, 35), branches.Location);
            },
            hole =>
            {
                // An empty list that no slot and no other branch types has
                // no element type, so the typing pass refuses it (#1241).
                Assert.Equal("TRULIC2157", hole.Code);
                Assert.Equal("the type of `[]` cannot be inferred here", hole.Message);
                Assert.Equal(new SourceLocation(19, 35), hole.Location);
            });
    }

    [Fact]
    public void StringPredicates_RefuseWrongReceiverAndArgumentTypes()
    {
        var diagnostics = Errors("""
            module Test.Intrinsics

            pure WrongReceiver(n: Integer): Boolean
            {
              return n.startsWith("1")

              verify "sample" { (1) == false }
            }

            pure WrongArgument(s: String): Boolean
            {
              return s.endsWith(1)

              verify "sample" { ("x") == false }
            }
            """);

        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal("TRULIC2122", diagnostic.Code);
                Assert.Equal(
                    "'startsWith' is not a member of 'Integer'. 'Integer' carries mod, rem, toDecimalExact, toIntegerExact.",
                    diagnostic.Message);
                Assert.Equal(5, diagnostic.Location.Line);
                Assert.Equal(10, diagnostic.Location.Column);
                Assert.Equal(1, diagnostic.Length);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2132", diagnostic.Code);
                Assert.Equal("`endsWith` on a `String` takes a `String` argument, and `1` has type `Integer`.", diagnostic.Message);
                Assert.Equal(12, diagnostic.Location.Line);
                Assert.Equal(21, diagnostic.Location.Column);
                Assert.Equal(1, diagnostic.Length);
            });
    }

    /// <summary>
    /// The #792 members refuse in their own vocabulary: `join` over a list of
    /// another element names the rendering, `replace` names its count, an
    /// argument names its type, `Trim` is a value (#1249), and a receiver that
    /// does not carry a member stays TRULIC2122's.
    /// </summary>
    [Fact]
    public void StringBuildingMembers_RefuseReceiverArityArgumentAndCallForm()
    {
        var diagnostics = Errors("""
            module Test.Intrinsics

            pure Numbers(xs: List<Integer>): String
            {
              return xs.join(",")

              verify "sample" { ([1]) == "1" }
            }

            pure Separator(xs: List<String>): String
            {
              return xs.join(1)

              verify "sample" { (["a"]) == "a" }
            }

            pure Replaced(s: String): String
            {
              return s.replace("a")

              verify "sample" { ("a") == "a" }
            }

            pure Same(s: String): Boolean
            {
              return s.equalsIgnoringCase(1)

              verify "sample" { ("a") == true }
            }

            pure Trimmed(s: String): String
            {
              return s.Trim()

              verify "sample" { (" a") == "a" }
            }

            pure TrimmedNumber(n: Integer): Integer
            {
              return n.Trim

              verify "sample" { (1) == 1 }
            }
            """);

        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal("TRULIC2122", diagnostic.Code);
                Assert.Equal(
                    "'Trim' is not a member of 'Integer'. 'Integer' carries mod, rem, toDecimalExact, toIntegerExact. Did you mean 'rem'?",
                    diagnostic.Message);
                Assert.Equal(40, diagnostic.Location.Line);
                Assert.Equal(10, diagnostic.Location.Column);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2120", diagnostic.Code);
                Assert.Equal(
                    "`join` requires a `List<String>` receiver, and `xs` has type `List<Integer>`. "
                    + "Render each element as text first, such as with `map(e => e.Text)`.",
                    diagnostic.Message);
                Assert.Equal(5, diagnostic.Location.Line);
                Assert.Equal(10, diagnostic.Location.Column);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2132", diagnostic.Code);
                Assert.Equal("`join` on a value of type `List` takes a `String` argument, and `1` has type `Integer`.", diagnostic.Message);
                Assert.Equal(12, diagnostic.Location.Line);
                Assert.Equal(18, diagnostic.Location.Column);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2120", diagnostic.Code);
                Assert.Equal("`replace` on a `String` takes 2 arguments, and this call passes 1.", diagnostic.Message);
                Assert.Equal(19, diagnostic.Location.Line);
                Assert.Equal(10, diagnostic.Location.Column);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2132", diagnostic.Code);
                Assert.Equal("`equalsIgnoringCase` on a `String` takes a `String` argument, and `1` has type `Integer`.", diagnostic.Message);
                Assert.Equal(26, diagnostic.Location.Line);
                Assert.Equal(31, diagnostic.Location.Column);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2175", diagnostic.Code);
                Assert.Equal(
                    "`Trim` is a value, not a call: write `.Trim` without parentheses. `trulic compile fix` drops them.",
                    diagnostic.Message);
                Assert.Equal(33, diagnostic.Location.Line);
                Assert.Equal(12, diagnostic.Location.Column);
            });
    }

    [Fact]
    public void StringLiteralIdentity_RejectsWrongReceiverFamily()
    {
        var diagnostics = Errors("""
            module Test.StringIdentity

            pure WrongFamily(): List<String>
            {
              return "a".Distinct

              verify "sample" { () == [] }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2122", diagnostic.Code);
        Assert.Contains("'Distinct' is not a member of 'String'", diagnostic.Message);
        Assert.Equal(new SourceLocation(5, 10), diagnostic.Location);
        Assert.Equal(1, diagnostic.Length);
    }

    [Fact]
    public void Slice_RefusesWrongArityAndBothWrongArgumentTypes()
    {
        var diagnostics = Errors("""
            module Test.Intrinsics

            pure WrongArity(s: String): String
            {
              return s.slice(1)

              verify "sample" { ("abc") == "abc" }
            }

            pure WrongTypes(s: String): String
            {
              return s.slice("one", false)

              verify "sample" { ("abc") == "abc" }
            }
            """);

        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal("TRULIC2120", diagnostic.Code);
                Assert.Equal("`slice` on a `String` takes 2 arguments, and this call passes 1.", diagnostic.Message);
                Assert.Equal(new SourceLocation(5, 10), diagnostic.Location);
                Assert.Equal(10, diagnostic.Length);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2132", diagnostic.Code);
                Assert.Equal("`slice` on a `String` takes an `Integer` argument at position 1, and `\"one\"` has type `String`.", diagnostic.Message);
                Assert.Equal(new SourceLocation(12, 18), diagnostic.Location);
                Assert.Equal(5, diagnostic.Length);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2132", diagnostic.Code);
                Assert.Equal("`slice` on a `String` takes an `Integer` argument at position 2, and `false` has type `Boolean`.", diagnostic.Message);
                Assert.Equal(new SourceLocation(12, 25), diagnostic.Location);
                Assert.Equal(5, diagnostic.Length);
            });
    }

    [Fact]
    public void CollectionIntrinsics_RefuseInvalidReceiverShapesAndKeyTypes()
    {
        var diagnostics = Errors("""
            module Test.Intrinsics

            trait Auditable {
              Key: String
            }

            pure LastArity(items: List<Integer>): Option<Integer>
            {
              return items.LastOrNone(1)

              verify "sample" { ([1]) == Some(1) }
            }

            pure DistinctTrait(items: List<Auditable>): Integer
            {
              return items.Distinct.Length

              verify "sample" { ([]) == 0 }
            }

            pure FlatIntegers(items: List<Integer>): List<Integer>
            {
              return items.Flatten

              verify "sample" { ([]) == [] }
            }

            pure RemoveFromList(items: List<Integer>): List<Integer>
            {
              return items.remove(1)

              verify "sample" { ([1]) == [1] }
            }

            pure WrongMapKey(items: Map<String, Integer>): Map<String, Integer>
            {
              return items.remove(1)

              verify "sample" { (Map<String, Integer> { }) == Map<String, Integer> { } }
            }
            """);

        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal("TRULIC2122", diagnostic.Code);
                Assert.Equal(
                    "'remove' is not a member of 'List'. 'List' carries Distinct, FirstOrNone, Flatten, LastOrNone, Length, Reverse and 22 more (the reference lists them).",
                    diagnostic.Message);
                Assert.Equal(30, diagnostic.Location.Line);
                Assert.Equal(10, diagnostic.Location.Column);
                Assert.Equal(1, diagnostic.Length);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2175", diagnostic.Code);
                Assert.Equal(
                    "`LastOrNone` is a value, not a call: write `.LastOrNone` without parentheses. It takes no argument.",
                    diagnostic.Message);
                Assert.Equal(9, diagnostic.Location.Line);
                Assert.Equal(16, diagnostic.Location.Column);
                Assert.Equal(10, diagnostic.Length);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2120", diagnostic.Code);
                Assert.Equal(
                    "`Distinct` requires an element type with declared equality, and `Auditable` has none.",
                    diagnostic.Message);
                Assert.Equal(16, diagnostic.Location.Line);
                Assert.Equal(10, diagnostic.Location.Column);
                Assert.Equal(14, diagnostic.Length);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2120", diagnostic.Code);
                Assert.Equal(
                    "`Flatten` requires a `List<List<T>>` receiver, and `items` has type `List<Integer>`.",
                    diagnostic.Message);
                Assert.Equal(23, diagnostic.Location.Line);
                Assert.Equal(10, diagnostic.Location.Column);
                Assert.Equal(13, diagnostic.Length);
            },
            diagnostic =>
            {
                Assert.Equal("TRULIC2132", diagnostic.Code);
                Assert.Equal("`remove` on a value of type `Map` takes a key of type `String`, and `1` has type `Integer`.", diagnostic.Message);
                Assert.Equal(37, diagnostic.Location.Line);
                Assert.Equal(23, diagnostic.Location.Column);
                Assert.Equal(1, diagnostic.Length);
            });
    }

    /// <summary>
    /// <c>Distinct</c> takes no argument, so it is a value like every other
    /// such member (#1249): the parenless spelling is legal and the call
    /// spelling is refused, with the fix.
    /// </summary>
    [Fact]
    public void Distinct_IsAValue()
    {
        Assert.Empty(Errors("""
            module Test.Intrinsics

            pure Unique(items: List<Integer>): List<Integer>
            {
              return items.Distinct

              verify "sample" { ([1]) == [1] }
            }
            """));

        var diagnostic = Assert.Single(Errors("""
            module Test.Intrinsics

            pure Unique(items: List<Integer>): List<Integer>
            {
              return items.Distinct()

              verify "sample" { ([1]) == [1] }
            }
            """));
        Assert.Equal("TRULIC2175", diagnostic.Code);
        Assert.Equal(
            "`Distinct` is a value, not a call: write `.Distinct` without parentheses. `trulic compile fix` drops them.",
            diagnostic.Message);
        Assert.Equal(new SourceLocation(5, 16), diagnostic.Location);
        Assert.Equal(8, diagnostic.Length);
    }

    [Fact]
    public void ExampleValuePath_UsesTheDeclaredFieldType()
    {
        var diagnostics = Errors("""
            module Test.Intrinsics

            shape Subject {
              Label: String
              example Sample { Label: "abc" }
            }

            pure LastLabel(): String
            {
              return Subject.Sample.Label.LastOrNone

              verify "sample" { () == "abc" }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2122", diagnostic.Code);
        Assert.Equal(
            "'LastOrNone' is not a member of 'String'. 'String' carries IsAsciiDigit, IsAsciiHexDigit, IsAsciiLetter, IsAsciiLetterOrDigit, Length, Reverse and 19 more (the reference lists them).",
            diagnostic.Message);
        Assert.Equal(new SourceLocation(10, 10), diagnostic.Location);
        Assert.Equal(1, diagnostic.Length);
    }

    [Fact]
    public void GenericFunctionResults_ComposeWithCollectionIntrinsics()
    {
        var diagnostics = Errors("""
            module Test.Intrinsics

            pure Items(): List<Integer> {
              return [1, 2, 1]

              verify "items" { () == [1, 2, 1] }
            }
            pure Index(): Map<String, Integer>
            {
              return Map<String, Integer> { "x": 1 }

              verify "index" { () == Map<String, Integer> { "x": 1 } }
            }
            pure Final(): Option<Integer> {
              return Items().LastOrNone

              verify "final" { () == Some(1) }
            }
            pure Unique(): List<Integer> {
              return Items().Distinct

              verify "unique" { () == [1, 2] }
            }
            pure Without(): Map<String, Integer>
            {
              return Index().remove("x")

              verify "without" { () == Map<String, Integer> { } }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Arguments_UseSlotCompatibilityAndKeepSiblingAliasesNominal()
    {
        var diagnostics = Errors("""
            module Test.Intrinsics

            type CustomerId: String
            type OrderId: String
            type Count: Integer

            pure WideSlice(value: String, start: Count): String
            {
              return value.slice(start, 1)

              verify "slice" { ("abc", 1) == "b" }
            }
            pure WideRemove(values: Map<Integer, String>, key: Count): Map<Integer, String>
            {
              return values.remove(key)

              verify "remove" { (Map<Integer, String> { 1: "x" }, 1) == Map<Integer, String> { } }
            }
            pure WrongAlias(values: Map<CustomerId, String>, key: OrderId): Map<CustomerId, String>
            {
              return values.remove(key)

              verify "sample" { (Map<CustomerId, String> { }, "x") == Map<CustomerId, String> { } }
            }
            """);

        Assert.Equal([new Diagnostic(DiagnosticCodes.DeclaredTypeMismatch,
            "`key` cannot land at `CustomerId`: sibling aliases `OrderId` and `CustomerId` never coerce to each other",
            DiagnosticSeverity.Error, new SourceLocation(21, 24))], diagnostics);
    }

    [Fact]
    public void CollectionAliases_KeepReceiverShapeAndDeclaredEquality()
    {
        var diagnostics = Errors("""
            module Test.Intrinsics

            trait Auditable { Key: String }
            type AuditRows: List<Auditable>
            type Numbers: List<Integer>
            type Batches: List<Numbers>
            type Index: Map<String, Integer>

            pure Final(values: Numbers): Option<Integer>
            {
              return values.LastOrNone

              verify "final" { ([1]) == Some(1) }
            }
            pure Flat(values: Batches): List<Integer>
            {
              return values.Flatten

              verify "flat" { ([]) == [] }
            }
            pure Without(values: Index): Map<String, Integer>
            {
              return values.remove("x")

              verify "without" { (Map<String, Integer> { }) == Map<String, Integer> { } }
            }
            pure Unique(values: AuditRows): List<Auditable>
            {
              return values.Distinct

              verify "unique" { ([]) == [] }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2120", diagnostic.Code);
        Assert.Equal("`Distinct` requires an element type with declared equality, and `Auditable` has none.", diagnostic.Message);
        Assert.Equal(new SourceLocation(29, 10), diagnostic.Location);
        Assert.Equal(15, diagnostic.Length);
    }

    [Fact]
    public void LookupAndCollectionLambdaReceivers_UseTheirElementTypes()
    {
        var diagnostics = Errors("""
            module Test.IntrinsicElements

            pure Indexed(rows: List<Integer>): Option<Integer>
            {
              return match rows.get(0) { Some(n) => n.LastOrNone, None => None }

              verify "sample" { ([1]) == Some(1) }
            }

            pure Lambda(values: List<Bytes>): List<String>
            {
              return values.map(value => value.slice(0, 1))

              verify "sample" { ([Bytes.Empty]) == [""] }
            }
            """);

        Assert.Collection(
            diagnostics,
            lambda =>
            {
                Assert.Equal("TRULIC2118", lambda.Code);
                Assert.Equal("'slice' is not a member of 'Bytes'. A byte string is a binary value, not a sequence to work through; it carries Length, Reverse, contains, drop, get, take.", lambda.Message);
                Assert.Equal(new SourceLocation(12, 30), lambda.Location);
                Assert.Equal(1, lambda.Length);
            },
            indexed =>
            {
                // The receiver rule owns a kind that does not carry the
                // member, so the fault is TRULIC2122 alone (#1133).
                Assert.Equal("TRULIC2122", indexed.Code);
                Assert.Equal("'LastOrNone' is not a member of 'Integer'. 'Integer' carries mod, rem, toDecimalExact, toIntegerExact.", indexed.Message);
                Assert.Equal(new SourceLocation(5, 41), indexed.Location);
                Assert.Equal(1, indexed.Length);
            });
    }

    [Fact]
    public void ImportedAliasParts_KeepDeclaredEqualityAndNominalIdentity()
    {
        var diagnostics = Errors(
            """
            module Test.Equality

            trait Auditable { Key: String }
            """,
            """
            module Test.Library
            import Test.Equality { Auditable }

            type AuditRows: List<Auditable>
            type Key: String
            type Store: Map<Key, Integer>

            pure Empty(): Store
            {
              return Map<Key, Integer> { }

              verify "empty" { () == Map<Key, Integer> { } }
            }
            """,
            """
            module Test.Consumer
            import Test.Library { AuditRows, Store, Empty }

            type Key: Integer

            pure Unique(rows: AuditRows): AuditRows
            {
              return rows.Distinct

              verify "empty" { ([]) == [] }
            }

            pure Remove(values: Store, key: Key): Store
            {
              return values.remove(key)

              verify "empty" { (Empty(), 1) == Empty() }
            }
            """);

        Assert.Equal([
            new Diagnostic("TRULIC2120",
                "`Distinct` requires an element type with declared equality, and `Auditable` has none.",
                DiagnosticSeverity.Error, new SourceLocation(8, 10)) { Length = 13 },
            new Diagnostic(DiagnosticCodes.IntrinsicArgumentType,
                "`remove` on a value of type `Map` takes a key of type `Test.Library.Key`, and `key` has type `Test.Consumer.Key`.",
                DiagnosticSeverity.Error, new SourceLocation(15, 24)) { Length = 3 }], diagnostics);
    }

    [Fact]
    public void ImportedAliasContinuation_IgnoresAHiddenLocalNamesake()
    {
        var diagnostics = Errors(
            """
            module Shared

            shape Order { Name: String }
            type ItemList: List<Order>
            type Orders: ItemList
            """,
            """
            module Consumer

            import Shared { Order, Orders }
            type ItemList: Bytes

            pure Count(items: Orders): Integer
            {
              return items.fold(0, (count, _) => count + 1)

              verify "empty" { ([]) == 0 }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AggregateLambdaParameters_UseSeedAndElementTypes()
    {
        var diagnostics = Errors("""
            module Test.AggregateIntrinsics

            pure Fold(values: List<Bytes>): Bytes
            {
              return values.fold(Bytes.Empty, (acc, item) => acc.slice(0, 1) + item.slice(0, 1))

              verify "empty" { ([]) == Bytes.Empty }
            }
            pure Reduce(values: List<Bytes>): Bytes
            {
              return values.reduce((left, right) => left.slice(0, 1) + right.slice(0, 1))

              verify "one" { ([Bytes.Empty]) == Bytes.Empty }
            }
            """);

        Assert.Collection(
            diagnostics,
            diagnostic => AssertBytesSliceDiagnostic(diagnostic, 5, 50),
            diagnostic => AssertBytesSliceDiagnostic(diagnostic, 5, 68),
            diagnostic => AssertBytesSliceDiagnostic(diagnostic, 11, 41),
            diagnostic => AssertBytesSliceDiagnostic(diagnostic, 11, 60));
    }

    [Fact]
    public void Reduce_RefusesAdditionOfNestedListElements()
    {
        var diagnostic = Assert.Single(Errors("""
            module Probe
            shape Pair<T> { A: T, B: T }
            pure Broken(): List<Pair<Integer>>
            {
              return [[Pair { A: 1, B: 1 }]].reduce((a, b) => a + b)

              verify "row" { () == [Pair { A: 1, B: 1 }] }
            }
            """));

        Assert.Equal("TRULIC2117", diagnostic.Code);
        Assert.Equal(new SourceLocation(5, 51), diagnostic.Location);
        Assert.Equal(
            "`List<Pair<Integer>> + List<Pair<Integer>>` is not an operation this language defines. "
            + "`+` takes scalar operands, and `List<Pair<Integer>>` is not one.",
            diagnostic.Message);
    }

    [Fact]
    public void MapValues_PropertyAndCallBindTheValueType()
    {
        var diagnostics = Errors("""
            module Test.MapValueIntrinsics

            pure Property(values: Map<String, Bytes>): List<String>
            {
              return values.Values.map(value => value.slice(0, 1))

              verify "empty" { (Map<String, Bytes> { }) == [] }
            }
            pure Call(values: Map<String, Bytes>): List<String>
            {
              return values.Values.map(value => value.slice(0, 1))

              verify "empty" { (Map<String, Bytes> { }) == [] }
            }
            """);

        Assert.Collection(
            diagnostics,
            diagnostic => AssertBytesSliceDiagnostic(diagnostic, 5, 37),
            diagnostic => AssertBytesSliceDiagnostic(diagnostic, 11, 37));
    }

    private static void AssertBytesSliceDiagnostic(
        Trulic.Compiler.Diagnostics.Diagnostic diagnostic, int line, int column)
    {
        Assert.Equal("TRULIC2118", diagnostic.Code);
        Assert.Equal("'slice' is not a member of 'Bytes'. A byte string is a binary value, not a sequence to work through; it carries Length, Reverse, contains, drop, get, take.", diagnostic.Message);
        Assert.Equal(new SourceLocation(line, column), diagnostic.Location);
        Assert.Equal(1, diagnostic.Length);
    }

    // -------------------------------------------------------------------------
    // A parenless spelling of an intrinsic that takes an argument names no
    // complete operation (#834, #830). The refusal names the member and what
    // it takes. Every receiver shape is refused, because the call form is
    // syntactic.
    // -------------------------------------------------------------------------

    private const string ParenlessFixture = """
        module Test.Parenless

        shape Subject {
          Label: String

          example Sample { Label: "abc" }
        }

        pure Use(xs: List<Integer>, a: Date, at: Instant, s: String, m: Map<String, Integer>): String
        {
          let x = {EXPRESSION};
          return "ok";

          verify "smoke" {
            ([1], Date("2026-01-01"), Instant("2026-01-01T00:00:00Z"), "abc", Map<String, Integer> {}) == "ok"
          }
        }
        """;

    [Theory]
    [InlineData("xs.take", "`take` must be called with parentheses: it takes 1 argument, such as `take(1)`.")]
    [InlineData("xs.map", "`map` must be called with parentheses: it takes 1 argument, such as `map(e => e)`.")]
    [InlineData("xs.fold", "`fold` must be called with parentheses: it takes 2 arguments, such as `fold(0, (acc, e) => acc)`.")]
    [InlineData("a.daysUntil", "`daysUntil` must be called with parentheses: it takes a `Date`.")]
    [InlineData("at.in", "`in` must be called with parentheses: it takes a `Zone`.")]
    [InlineData("s.split", "`split` must be called with parentheses: it takes 1 argument, such as `split(\",\")`.")]
    [InlineData("s.toLower", "`toLower` must be called with parentheses: it takes 1 argument, such as `toLower(Locale.Invariant)`.")]
    [InlineData("m.containsKey", "`containsKey` must be called with parentheses: it takes 1 argument, such as `containsKey(\"a\")`.")]
    [InlineData("Subject.Sample.Label.take", "`take` must be called with parentheses: it takes 1 argument, such as `take(1)`.")]
    [InlineData("Subject.Sample.Label.split", "`split` must be called with parentheses: it takes 1 argument, such as `split(\",\")`.")]
    [InlineData("xs.take.Length", "`take` must be called with parentheses: it takes 1 argument, such as `take(1)`.")]
    [InlineData("Zone.Utc.Text.take", "`take` must be called with parentheses: it takes 1 argument, such as `take(1)`.")]
    [InlineData("Zone.Of(\"UTC\").Text.take", "`take` must be called with parentheses: it takes 1 argument, such as `take(1)`.")]
    [InlineData("CalendarDuration.Days(1).Text.split", "`split` must be called with parentheses: it takes 1 argument, such as `split(\",\")`.")]
    [InlineData("Zone.Utc.Text.Reverse.take", "`take` must be called with parentheses: it takes 1 argument, such as `take(1)`.")]
    public void AParenlessIntrinsicThatTakesAnArgument_IsRefused(string expression, string message)
    {
        var diagnostic = Assert.Single(Errors(ParenlessFixture.Replace("{EXPRESSION}", expression)));

        Assert.Equal("TRULIC2120", diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(new SourceLocation(11, 11), diagnostic.Location);
    }

    [Theory]
    [InlineData("xs.FirstOrNone")]
    [InlineData("xs.Length")]
    [InlineData("xs.Reverse")]
    [InlineData("xs.Text")]
    [InlineData("s.Text")]
    [InlineData("m.Keys")]
    [InlineData("m.Values")]
    [InlineData("xs.take(1)")]
    [InlineData("xs.take(1).Length")]
    [InlineData("a.daysUntil(a)")]
    [InlineData("at.in(Zone.Utc)")]
    [InlineData("Subject.Sample.Label.Length")]
    [InlineData("Subject.Sample.Label.split(\",\")")]
    public void AParenlessZeroArityIntrinsicOrACall_IsSilent(string expression)
    {
        Assert.Empty(Errors(ParenlessFixture.Replace("{EXPRESSION}", expression)));
    }

    /// <summary>
    /// A path from a declaration name, or past a rendering, is judged like a
    /// member access on a value (#823, #809): a member the path's type does not
    /// carry is TRULIC2122, and a carried one is silent.
    /// </summary>
    [Theory]
    [InlineData("Subject.Sample.Label.Keys", "'Keys' is not a member of 'String'. 'String' carries IsAsciiDigit, IsAsciiHexDigit, IsAsciiLetter, IsAsciiLetterOrDigit, Length, Reverse and 19 more (the reference lists them).")]
    [InlineData("Zone.Utc.Text.Keys", "'Keys' is not a member of 'String'. 'String' carries IsAsciiDigit, IsAsciiHexDigit, IsAsciiLetter, IsAsciiLetterOrDigit, Length, Reverse and 19 more (the reference lists them).")]
    [InlineData("Subject.Sample.Label.Values.Length", "'Values' is not a member of 'String'. 'String' carries IsAsciiDigit, IsAsciiHexDigit, IsAsciiLetter, IsAsciiLetterOrDigit, Length, Reverse and 19 more (the reference lists them).")]
    [InlineData("Subject.Sample.Label.FirstOrNone", "'FirstOrNone' is not a member of 'String'. 'String' carries IsAsciiDigit, IsAsciiHexDigit, IsAsciiLetter, IsAsciiLetterOrDigit, Length, Reverse and 19 more (the reference lists them).")]
    [InlineData("Zone.Utc.Text.Length", null)]
    public void APathFromADeclarationOrARendering_IsJudgedLikeAValue(string expression, string? message)
    {
        var errors = Errors(ParenlessFixture.Replace("{EXPRESSION}", expression));
        if (message is null)
        {
            Assert.Empty(errors);
            return;
        }
        var diagnostic = Assert.Single(errors);
        Assert.Equal("TRULIC2122", diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(new SourceLocation(11, 11), diagnostic.Location);
    }

    /// <summary>
    /// A receiver that ends in a zero-arity intrinsic is typed by the result the
    /// shared binder gives that intrinsic, on a value and on a path alike
    /// (#1036). So the member after it is judged against that result:
    /// <c>LastOrNone</c> gives an <c>Option</c>, which carries no <c>Keys</c>.
    /// </summary>
    [Theory]
    [InlineData("xs.LastOrNone.Keys")]
    [InlineData("Holder.Sample.Items.LastOrNone.Keys")]
    [InlineData("Holder.Sample.Items.Reverse.LastOrNone.Keys")]
    public void AMemberAfterAZeroArityIntrinsic_IsJudgedOnItsResult(string expression)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module Test.SecondHop

            shape Holder {
              Items: List<Integer>

              example Sample { Items: [1] }
            }

            pure Use(xs: List<Integer>): Integer {
              let x = {{expression}}
              return 0
            }
            """), d => d.Code != "TRULIC3001");

        Assert.Equal("TRULIC2122", diagnostic.Code);
        Assert.StartsWith("'Keys' is not a member of 'Option", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(new SourceLocation(10, 11), diagnostic.Location);
    }

    /// <summary>
    /// The segments of a called path before the called one are member accesses,
    /// judged as on a value (#1036): a member the receiver does not carry is
    /// TRULIC2122, and a parenless one that takes an argument is TRULIC2120.
    /// The called member is judged once, as the call.
    /// </summary>
    [Theory]
    [InlineData("Subject.Sample.Label.Keys.Length", "TRULIC2122", "'Keys' is not a member of 'String'")]
    [InlineData("Subject.Sample.Label.split.Length", "TRULIC2120", "`split` must be called with parentheses")]
    [InlineData("Zone.Utc.Text.Keys.Length", "TRULIC2122", "'Keys' is not a member of 'String'")]
    [InlineData("Subject.Sample.Label.Keys", "TRULIC2122", "'Keys' is not a member of 'String'")]
    public void AMemberBeforeTheCalledOne_IsJudged(string expression, string code, string message)
    {
        var diagnostic = Assert.Single(Errors(ParenlessFixture.Replace("{EXPRESSION}", expression)));

        Assert.Equal(code, diagnostic.Code);
        Assert.StartsWith(message, diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every segment after the rendering of a built-in constructor is a member
    /// of that <c>String</c>, so a name the <c>String</c> does not declare is
    /// the member-surface refusal, as on a value (#1036).
    /// </summary>
    [Theory]
    [InlineData("s.Text.Unknown", "Unknown")]
    [InlineData("Zone.Utc.Text.Unknown", "Unknown")]
    [InlineData("Zone.Utc.Text.Length.Unknown", "Unknown")]
    public void AnUndeclaredNameAfterARendering_IsTheMemberSurfaceRefusal(string expression, string member)
    {
        var diagnostic = Assert.Single(Errors(ParenlessFixture.Replace("{EXPRESSION}", expression)));

        Assert.Equal("TRULIC2123", diagnostic.Code);
        Assert.Contains($"'{member}'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Zone.Utc.Text.Reverse.Length")]
    public void ADeclaredMemberAfterARendering_IsSilent(string expression)
    {
        Assert.Empty(Errors(ParenlessFixture.Replace("{EXPRESSION}", expression)));
    }

    /// <summary>
    /// One mistake earns one report. A byte string's parenless member stays
    /// TRULIC2118's, in both spellings, and a member read off a built-in
    /// constructor path stays TRULIC2110's.
    /// </summary>
    [Theory]
    [InlineData("module Test.OneReport\n\nerror E {\n  Bad\n}\n\nshape H {\n  Data: Bytes\n  check Data.take == Data rejects E.Bad\n}\n",
        "TRULIC2118", "'take' on a 'Bytes' takes 1 argument; this spelling passes 0 arguments.", 9)]
    [InlineData("module Test.OneReport\n\npure F(b: Bytes): Integer {\n  let x = b.take\n  return 0\n}\n",
        "TRULIC2118", "'take' on a 'Bytes' takes 1 argument; this spelling passes 0 arguments.", 4)]
    [InlineData("module Test.OneReport\n\npure F(n: Integer): Integer {\n  let a = Zone.Utc.in\n  return 0\n}\n",
        "TRULIC2110", null, 4)]
    public void AParenlessMemberAnotherRuleOwns_IsReportedOnce(
        string source, string code, string? message, int line)
    {
        var diagnostic = Assert.Single(Errors(source), d => d.Code != "TRULIC3001");

        Assert.Equal(code, diagnostic.Code);
        if (message is not null) Assert.Equal(message, diagnostic.Message);
        Assert.Equal(line, diagnostic.Location.Line);
    }

    /// <summary>
    /// A declaration cannot claim an intrinsic name: a field name, a payload
    /// field name and a function name start with an upper-case letter, and
    /// every intrinsic name starts with a lower-case letter. So no declaration
    /// competes with the parenless refusal.
    /// </summary>
    [Fact]
    public void AFieldNamedLikeAnIntrinsic_IsNotADeclaration()
    {
        var error = Assert.Throws<ParseException>(() => TrulicParser.Parse("""
            module Test.Claim

            shape S {
              take: Integer
            }
            """));

        Assert.Contains("expected a name for the field name, found `take`", error.Message, StringComparison.Ordinal);
        Assert.Equal(4, error.Line);

        var function = Assert.Throws<ParseException>(() => TrulicParser.Parse("""
            module Test.Claim

            pure take(n: Integer): Integer {
              return n;
            }
            """));
        Assert.Contains("found `take`", function.Message, StringComparison.Ordinal);

        var payload = Assert.Throws<ParseException>(() => TrulicParser.Parse("""
            module Test.Claim

            union U {
              V(take: Integer)
            }
            """));
        Assert.Contains("found `take`", payload.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Sum_RefusesASelectorThatIsNotANumber()
    {
        var diagnostic = Assert.Single(Errors("""
            module Test.BadSum

            pure Total(names: List<String>): Integer
            {
              return names.sum(name => name)

              verify "sample" { (["a"]) == 1 }
            }
            """));

        Assert.Equal("TRULIC2120", diagnostic.Code);
        Assert.Equal("`sum` requires a selector that returns a number, and `name => name` returns `String`.", diagnostic.Message);
        Assert.Equal(new SourceLocation(5, 10), diagnostic.Location);
    }

    [Theory]
    [InlineData("sum", "")]
    [InlineData("sum", "e => e, e => e")]
    [InlineData("count", "")]
    [InlineData("min", "")]
    [InlineData("max", "")]
    [InlineData("map", "")]
    [InlineData("filter", "e => true, e => true")]
    public void ACollectionOperation_RefusesTheWrongNumberOfArguments(string member, string arguments)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module Test.Arity

            pure F(xs: List<Integer>): Integer
            {
              return xs.{{member}}({{arguments}}).Length

              verify "sample" { ([1]) == 1 }
            }
            """));

        var passed = arguments.Length == 0 ? 0 : 2;
        Assert.Equal("TRULIC2120", diagnostic.Code);
        Assert.Equal($"`{member}` takes 1 argument, and this call passes {passed}.", diagnostic.Message);
        Assert.Equal(new SourceLocation(5, 10), diagnostic.Location);
    }

    [Theory]
    [InlineData("count")]
    [InlineData("filter")]
    [InlineData("any")]
    [InlineData("all")]
    public void APredicateMember_RefusesACallbackThatIsNotBoolean(string member)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module Test.BadPredicate

            shape Row { Name: String }

            pure F(rows: List<Row>): Integer
            {
              let x = rows.{{member}}(row => row.Name)
              return 0

              verify "sample" { ([]) == 0 }
            }
            """));

        Assert.Equal("TRULIC2120", diagnostic.Code);
        Assert.Equal($"`{member}` requires a predicate that returns `Boolean`, and `row => row.Name` returns `String`.", diagnostic.Message);
        Assert.Equal(new SourceLocation(7, 11), diagnostic.Location);
    }

    /// <summary>
    /// <c>filter</c> keeps its receiver's type when its callback is wrong, so
    /// a member after it is still judged, and the TRULIC2120 refusal is the
    /// only error: it does not cascade into the typed tail.
    /// </summary>
    [Fact]
    public void AFilterWithABadPredicate_DoesNotCascadeIntoItsTail()
    {
        var diagnostic = Assert.Single(Errors("""
            module Test.BadPredicate

            shape Row { Name: String }

            pure F(rows: List<Row>): Integer
            {
              return rows.filter(row => row.Name).Length

              verify "sample" { ([]) == 0 }
            }
            """));

        Assert.Equal("TRULIC2120", diagnostic.Code);
        Assert.Equal("`filter` requires a predicate that returns `Boolean`, and `row => row.Name` returns `String`.", diagnostic.Message);
        Assert.Equal(new SourceLocation(7, 10), diagnostic.Location);
    }

    [Fact]
    public void APredicateMember_AcceptsAnAliasOfBoolean()
    {
        var diagnostics = Errors("""
            module Test.AliasPredicate

            type Flag: Boolean

            shape Row { Live: Flag }

            pure Live(rows: List<Row>): Integer
            {
              return rows.count(row => row.Live)

              verify "sample" { ([]) == 0 }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Sum_AcceptsANumericSelector_AndItsResultIsTheSelectorWidth()
    {
        var diagnostics = Errors("""
            module Test.GoodSum

            shape Line { Qty: Integer, Amount: Decimal }

            pure Quantity(lines: List<Line>): Integer
            {
              return lines.sum(line => line.Qty)

              verify "sample" { ([Line { Qty: 2, Amount: 1.5 }]) == 2 }
            }

            pure Total(lines: List<Line>): Rational
            {
              return lines.sum(line => line.Amount)

              verify "sample" { ([Line { Qty: 2, Amount: 1.5 }]) == 1.5 }
            }
            """);

        Assert.Empty(diagnostics);
    }

    /// <summary>The result of each call has a type whatever the receiver is, so only the receiver shows the error.</summary>
    [Theory]
    [InlineData("Twice.fold(n, (a, b) => a + b) > 0", "TRULIC2157 16:10 `Twice.fold` names nothing callable here")]
    [InlineData("Twice.any(x => x > n)", "TRULIC2157 16:10 `Twice.any` names nothing callable here")]
    [InlineData("Color.Red.Shade.any(x => x > n)", "TRULIC2123 16:20 Member 'Shade' is not declared for this value")]
    [InlineData("Limit.Next.any(x => x > n)", "TRULIC2157 16:10 the type of `Limit.Next` cannot be inferred here")]
    [InlineData("Limit.any(x => x > n)",
        "TRULIC2122 16:10 'any' is not a member of 'Integer'. 'Integer' carries mod, rem, toDecimalExact, toIntegerExact.")]
    [InlineData("Many.any(x => x > n)", null)]
    [InlineData("Color.Red.Text.any(c => c == n.Text)", null)]
    public void AReceiverNamedByADeclaration_IsRefusedOnce_WhenItCarriesNoElements(string value, string? expected)
    {
        var errors = Errors($$"""
            module Test.Named

            const Limit: Integer = 4
            const Many: List<Integer> = [1]

            union Color {
              Red
            }

            private pure Twice(n: Integer): Integer {
              return n * 2
              verify "row" { (1) == 2 }
            }

            pure Use(n: Integer): Boolean {
              return {{value}}
              verify "row" { (9) == false }
            }
            """);

        Assert.Equal(expected is null ? [] : [expected],
            errors.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    /// <summary>The errors less TRULIC2186, which refuses each unguarded
    /// <c>.Value</c> on an <c>Option</c> beside the receiver rule (#1360).</summary>
    private static List<Trulic.Compiler.Diagnostics.Diagnostic> ReceiverErrors(params string[] sources) =>
        Errors(sources).Where(d => d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.UnwrapRefused).ToList();

    private static List<Trulic.Compiler.Diagnostics.Diagnostic> Errors(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        return SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                // Example-isolation tests own TRULIC2199 (#1762); these fixtures test intrinsic typing on example paths.
                && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.ExampleReferencedInProduction)
            .ToList();
    }
}
