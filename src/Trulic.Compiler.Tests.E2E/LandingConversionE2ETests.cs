using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A stored value lands through one conversion wherever analysis accepts it
/// (§3.3.1): inside a <c>List</c>, an <c>Option</c>, a <c>Map</c> and either
/// <c>Result</c> arm, at a declared slot, at the type a use gives an
/// unannotated <c>let</c> (§3.15.3), at a fold's accumulator, and on a row's
/// expected side at an alias. Each form compiled to a host error before: a
/// <c>Result</c> container (#1454), a <c>let</c> a use types (#1464), a fold
/// step's container (#1467), a <c>Some</c> at an alias over an option of a
/// list (#1469), and a whole-number literal at a union with an
/// <c>Integer</c> case beside an alias over <c>Integer</c> (#1479).
/// </summary>
public sealed class LandingConversionE2ETests
{
    /// <summary>Each module, and the rows it runs.</summary>
    private static readonly Dictionary<string, (string Module, string[] Rows)> Modules = new(StringComparer.Ordinal)
    {
        // #1454: a stored `List<Result<…>>` at another arm type.
        ["result-success-arm"] = ("""
            module Landing
            type UserId: Integer
            private pure Base(): List<Result<Integer, String>> { return [] }
            pure Same(): List<Result<UserId, String>>
            {
              return []

              verify "base" { () == Base() }
            }
            """, ["base"]),
        ["result-error-arm"] = ("""
            module Landing
            type Name: String
            private pure Base(): List<Result<Integer, String>> { return [] }
            pure Same(): List<Result<Integer, Name>>
            {
              return []

              verify "base" { () == Base() }
            }
            """, ["base"]),
        ["result-body-return"] = ("""
            module Landing
            type UserId: Integer
            private pure Base(): List<Result<Integer, String>> { return [] }
            pure Same(): List<Result<UserId, String>>
            {
              return Base()

              verify "base" { () == [] }
            }
            """, ["base"]),
        ["result-alias-to-base"] = ("""
            module Landing
            type UserId: Integer
            private pure Held(): List<Result<UserId, String>> { return [] }
            pure Same(): List<Result<Integer, String>>
            {
              return Held()

              verify "base" { () == Held() }
            }
            """, ["base"]),
        ["result-in-map"] = ("""
            module Landing
            type UserId: Integer
            private pure Base(): Map<String, Result<Integer, String>> { return Map { } }
            pure Same(): Map<String, Result<UserId, String>>
            {
              return Base()

              verify "base" { () == Base() }
            }
            """, ["base"]),

        // #1464: an unannotated `let` the `return` types.
        ["pinned-let"] = ("""
            module Claim
            type Id: Integer
            type UserId: Id
            private pure Other(): List<Integer> { return [1] }
            private pure Valid(): List<UserId> { return [1] }
            pure Same(): List<List<UserId>>
            {
              let x = [Other(), Valid()]
              return x

              verify "cell" { () == [[1], [1]] }
            }
            """, ["cell"]),
        ["pinned-let-reversed"] = ("""
            module Claim
            type UserId: Integer
            private pure Other(): List<Integer> { return [1] }
            private pure Valid(): List<UserId> { return [1] }
            pure Same(): List<List<UserId>>
            {
              let x = [Valid(), Other()]
              return x

              verify "cell" { () == [[1], [1]] }
            }
            """, ["cell"]),
        ["pinned-let-at-base"] = ("""
            module Claim
            type UserId: Integer
            private pure Other(): List<Integer> { return [1] }
            private pure Valid(): List<UserId> { return [1] }
            pure Same(): List<List<Integer>>
            {
              let x = [Other(), Valid()]
              return x

              verify "cell" { () == [[1], [1]] }
            }
            """, ["cell"]),
        ["pinned-let-control"] = ("""
            module Claim
            type UserId: Integer
            private pure Valid(): List<UserId> { return [1] }
            pure Same(): List<List<UserId>>
            {
              let x = [Valid(), Valid()]
              return x

              verify "cell" { () == [[1], [1]] }
            }
            """, ["cell"]),
        ["pinned-let-option-of-map"] = ("""
            module Claim
            type Count: Integer
            private pure Counted(): Option<Map<String, Count>> { return Some(Map { "a": 1 }) }
            private pure Plain(): Option<Map<String, Integer>> { return Some(Map { "a": 1 }) }
            pure Same(): List<Option<Map<String, Integer>>>
            {
              let x = [Counted(), Plain()]
              return x

              verify "cell" { () == [Some(Map { "a": 1 }), Some(Map { "a": 1 })] }
            }
            """, ["cell"]),

        // #1467: a fold step's container lands at the accumulator.
        ["fold-step"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Base(): List<Integer> { return [1] }
            private pure Alias(): List<UserId> { return [1] }
            pure Same(): List<Integer>
            {
              let xs = [1].fold(Base(), (acc, i) => Alias())
              return xs

              verify "one" { () == [1] }
            }
            """, ["one"]),
        ["fold-step-option"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Base(): Option<Integer> { return Some(1) }
            private pure Alias(): Option<UserId> { return Some(1) }
            pure Same(): Option<Integer>
            {
              let xs = [1].fold(Base(), (acc, i) => Alias())
              return xs

              verify "one" { () == Some(1) }
            }
            """, ["one"]),
        ["fold-step-nested"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Base(): List<List<Integer>> { return [[1]] }
            private pure Alias(): List<List<UserId>> { return [[2]] }
            pure Same(): List<List<Integer>>
            {
              let xs = [1].fold(Base(), (acc, i) => Alias())
              return xs

              verify "two" { () == [[2]] }
            }
            """, ["two"]),
        ["fold-step-at-return"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Base(): List<Integer> { return [1] }
            private pure Alias(): List<UserId> { return [2] }
            pure Same(): List<Integer>
            {
              return [1].fold(Base(), (acc, i) => Alias())

              verify "two" { () == [2] }
            }
            """, ["two"]),
        ["fold-step-into-alias"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Base(): List<Integer> { return [2] }
            private pure Alias(): List<UserId> { return [1] }
            pure Same(): List<UserId>
            {
              let xs = [1].fold(Alias(), (acc, i) => Base())
              return xs

              verify "two" { () == [2] }
            }
            """, ["two"]),
        ["fold-step-control"] = ("""
            module FoldLanding
            private pure Base(): List<Integer> { return [1] }
            pure Same(): List<Integer>
            {
              return [1].fold(Base(), (acc, i) => Base())

              verify "one" { () == [1] }
            }
            """, ["one"]),

        // A step that builds its value lands at the accumulator as a return
        // of it does: a list literal and a `Some` of another element.
        ["fold-step-literal-at-alias"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Seed(): List<UserId> { return [1] }
            pure Same(): List<UserId>
            {
              return [1].fold(Seed(), (acc, i) => [2])

              verify "two" { () == [2] }
            }
            """, ["two"]),
        ["fold-step-literal-at-decimal"] = ("""
            module FoldLanding
            private pure Decs(): List<Decimal> { return [1.5] }
            pure Same(): List<Decimal>
            {
              return [1].fold(Decs(), (acc, i) => [1])

              verify "one" { () == [1] }
            }
            """, ["one"]),
        ["fold-step-element-at-alias"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Seed(): List<UserId> { return [1] }
            pure Same(n: Integer): List<UserId>
            {
              return [1].fold(Seed(), (acc, i) => [n])

              verify "two" { (2) == [2] }
            }
            """, ["two"]),
        ["fold-step-some-at-decimal"] = ("""
            module FoldLanding
            private pure Half(): Option<Decimal> { return Some(1.5) }
            pure Same(n: Integer): Option<Decimal>
            {
              return [1].fold(Half(), (acc, i) => Some(n))

              verify "two" { (2) == Some(2) }
            }
            """, ["two"]),

        // #1469: a `Some` at an alias over an option of a list, and the
        // issue's other forms.
        ["alias-expectation"] = ("""
            module Probe
            type UserId: Integer
            type Landing: Option<List<UserId>>
            pure F(): Landing
            {
              return Landing(Some([1]))

              verify "cell" { () == Some([1]) }
            }
            """, ["cell"]),
        ["alias-expectation-no-alias"] = ("""
            module Probe
            type UserId: Integer
            pure F(): Option<List<UserId>>
            {
              return Some([1])

              verify "cell" { () == Some([1]) }
            }
            """, ["cell"]),
        ["alias-expectation-nested"] = ("""
            module Probe
            type UserId: Integer
            type Landing: Option<Option<List<UserId>>>
            pure F(): Landing
            {
              return Landing(Some(Some([1])))

              verify "cell" { () == Some(Some([1])) }
            }
            """, ["cell"]),
        ["alias-expectation-call"] = ("""
            module Probe
            type UserId: Integer
            type Landing: Option<List<UserId>>
            private pure Exp(): Option<List<Integer>> { return Some([1]) }
            pure F(): Landing
            {
              return Landing(Some([1]))

              verify "cell" { () == Exp() }
            }
            """, ["cell"]),

        // #1479: a whole-number literal takes the `Integer` case, not the
        // alias over `Integer` beside it.
        ["union-literal-return"] = ("""
            module U
            type UserId: Integer
            union Choice(UserId, Integer)
            private pure Expected(): Choice { return 2 }
            pure Same(): Integer
            {
              return match Expected() {
                UserId u => 0
                Integer i => i
              }

              verify "cell" { () == 2 }
            }
            """, ["cell"]),
        ["union-literal-let"] = ("""
            module U
            type UserId: Integer
            union Choice(UserId, Integer)
            pure Same(): Integer
            {
              let c: Choice = 2
              return match c {
                UserId u => 0
                Integer i => i
              }

              verify "cell" { () == 2 }
            }
            """, ["cell"]),
        ["union-literal-argument"] = ("""
            module U
            type UserId: Integer
            union Choice(UserId, Integer)
            private pure Take(c: Choice): Integer {
              return match c {
                UserId u => 0
                Integer i => i
              }
            }
            pure Same(): Integer
            {
              return Take(2)

              verify "cell" { () == 2 }
            }
            """, ["cell"]),
        ["union-literal-list-element"] = ("""
            module U
            type UserId: Integer
            union Choice(UserId, Integer)
            pure Same(): List<Choice>
            {
              return [2]

              verify "cell" { () == [2] }
            }
            """, ["cell"]),
        ["union-literal-negative"] = ("""
            module U
            type UserId: Integer
            union Choice(UserId, Integer)
            private pure Expected(): Choice { return -2 }
            pure Same(): Integer
            {
              return match Expected() {
                UserId u => 0
                Integer i => i
              }

              verify "cell" { () == -2 }
            }
            """, ["cell"]),
        ["union-literal-reversed"] = ("""
            module U
            type UserId: Integer
            union Choice(Integer, UserId)
            private pure Expected(): Choice { return 2 }
            pure Same(): Integer
            {
              return match Expected() {
                Integer i => i
                UserId u => 0
              }

              verify "cell" { () == 2 }
            }
            """, ["cell"]),
        ["union-literal-row-some"] = ("""
            module U
            type UserId: Integer
            union Choice(UserId, Integer)
            private pure Other(): Option<Integer> { return Some(2) }
            pure Same(): Option<Choice>
            {
              return Other()

              verify "cell" { () == Some(2) }
            }
            """, ["cell"]),

        // #1215: a conversion through a recursive alias ends.
        ["recursive-at-base"] = ("""
            module P
            type A: List<A>
            pure F(x: A): List<A>
            {
              return x

              verify "row" { (A([])) == [] }
            }
            """, ["row"]),
        ["recursive-into-alias"] = ("""
            module P
            type A: List<A>
            pure F(x: List<A>): A
            {
              return x

              verify "row" { ([]) == A([]) }
            }
            """, ["row"]),
        ["recursive-chain"] = ("""
            module P
            type A: List<A>
            type C: A
            pure F(x: List<C>): List<A>
            {
              return x

              verify "row" { ([]) == [] }
            }
            """, ["row"]),
        ["recursive-unrolled"] = ("""
            module P
            type A: List<A>
            pure F(x: A): List<List<A>>
            {
              return x

              verify "row" { (A([])) == [] }
            }
            """, ["row"]),
        ["recursive-map"] = ("""
            module P
            type A: Map<String, A>
            type C: A
            pure F(x: Option<C>): Option<A>
            {
              return x

              verify "row" { (None) == None }
            }
            """, ["row"]),
        // Two recursive aliases over one container: the conversion recurses.
        ["recursive-two-aliases"] = ("""
            module P
            type A: List<A>
            type B: List<B>
            pure F(x: List<A>): List<B>
            {
              return x

              verify "row" { ([A([A([])])]) == [B([B([])])] }
            }
            """, ["row"]),
        ["recursive-result-arm"] = ("""
            module P
            type Count: Integer
            type Pile: List<Result<Integer, Pile>>
            pure F(x: List<Result<Count, Pile>>): Pile
            {
              return x

              verify "row" { ([]) == Pile([]) }
            }
            """, ["row"]),
        // #1559: a base value enters an alias only through a conversion the emitter writes.
        ["fold-seed-of-an-alias-at-return"] = ("""
            module Landing
            type Total: Integer
              check value > 0 rejects NotPositive("positive")
            pure Last(xs: List<Integer>, seed: Integer): Total
            {
              let start: Total = seed
              return xs.fold(start, (acc, x) => x)

              verify "step" { ([2, 3], 1) == 3 }
              verify "seed" { ([], 1) == 1 }
            }
            """, ["step", "seed"]),
        // The seed's own values already have the alias of the accumulator, whatever holds or chooses them.
        ["fold-seed-built-from-an-alias"] = ("""
            module Landing
            type Total: Integer
              check value > 0 rejects NotPositive("positive")
            type Ids: List<Total>
            pure InSome(xs: List<Integer>, a: Total): Option<Total>
            {
              return xs.fold(Some(a), (acc, x) => x > 5 ? Some(Total(9)) : acc)

              verify "some" { ([2], 1) == Some(1) }
              verify "stepped" { ([6], 1) == Some(9) }
            }
            pure Chosen(xs: List<Integer>, c: Boolean, a: Total, b: Total): Total
            {
              return xs.fold(c ? a : b, (acc, x) => acc)

              verify "first" { ([2], true, 1, 4) == 1 }
              verify "second" { ([2], false, 1, 4) == 4 }
            }
            pure Matched(xs: List<Integer>, known: Option<Total>): Total
            {
              return xs.fold(match known { Some(k) => k, None => Total(7) }, (acc, x) => acc)

              verify "known" { ([2], Some(3)) == 3 }
              verify "unknown" { ([2], None) == 7 }
            }
            pure Annotated(xs: List<Integer>, a: Total): Integer
            {
              let held: Option<Total> = xs.fold(Some(a), (acc, x) => acc)
              return match held { Some(t) => t, None => 0 }

              verify "annotated" { ([2], 5) == 5 }
            }
            pure Nested(xs: List<Integer>, c: Boolean, a: Total): Option<List<Total>>
            {
              return xs.fold(Some(c ? [a] : [a, a]), (acc, x) => acc)

              verify "one" { ([2], true, 1) == Some([1]) }
              verify "two" { ([2], false, 1) == Some([1, 1]) }
            }
            pure Widened(xs: List<Integer>, c: Boolean, a: Total, b: Total): Decimal
            {
              return xs.fold(c ? a : b, (acc, x) => acc)

              verify "wide" { ([2], true, 1, 4) == 1.0 }
            }
            """, ["some", "stepped", "first", "second", "known", "unknown", "annotated", "one", "two", "wide"]),
        ["type-case-of-an-alias"] = ("""
            module Landing
            shape Pair<T> { V: T }
            type Text: Pair<String>
            type Count: Integer
            union Held(Text, Count)
            pure Size(h: Held): Integer
            {
              return match h {
                Text { V: v } => v.Length
                Count c => c
              }

              verify "shape" { (Pair { V: "hi" }) == 2 }
              verify "number" { (5) == 5 }
            }
            """, ["shape", "number"]),
        // Operations that build the list at the slot's own element type, so no element converts.
        ["built-list-at-an-alias"] = ("""
            module Landing
            type Line: List<Decimal>
            type Sub: Line
            pure Built(n: Integer): Sub
            {
              return n > 1 ? [n].add(n) : List.Repeat(n, 2)

              verify "added" { (2) == Sub(Line([2.0, 2.0])) }
              verify "repeated" { (1) == Sub(Line([1.0, 1.0])) }
            }
            pure Mapped(xs: List<Integer>): Line
            {
              return xs.map(x => x)

              verify "mapped" { ([3]) == Line([3.0]) }
            }
            """, ["added", "repeated", "mapped"]),
        ["built-list-at-an-alias-of-checked-elements"] = ("""
            module Landing
            type Count: Integer
              check value > 0 rejects NotPositive("positive")
            type Counts: List<Count>
            pure Repeated(n: Integer): Counts
              rejects Count.NotPositive
            {
              return List.Repeat(n, 2)

              verify "held" { (1) == Counts([1, 1]) }
              verify "element" { (0) rejects Count.NotPositive }
            }
            """, ["held", "element"]),
        ["bytes-literal-at-an-alias"] = ("""
            module Landing
            type Tag: Bytes
              check value.Length < 3 rejects TooLong("too long")
            type Sub: Tag
            pure Make(): Sub
            {
              return [0x01, 0x02]

              verify "bytes" { () == [0x01, 0x02] }
            }
            """, ["bytes"]),
    };

    public static TheoryData<string> Forms() => [.. Modules.Keys];

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task AStoredValue_LandsAndItsRowsPass(string form)
    {
        var (module, rows) = Modules[form];
        var run = Task.Run(() => ListSlotElementGridTests.RunRows([module], withActual: true));
        Assert.Same(run, await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(120))));
        Assert.Equal(rows.Select(row => $"{row}: Pass"), await run);
    }

    /// <summary>
    /// A stored list whose element is a container never fills a list of
    /// scalars, nor the reverse: the emitter converts no element across kinds,
    /// so the host refused it (CS1503). Each form is refused in analysis, the
    /// pinned <c>let</c> as the direct return, the argument, the annotated
    /// <c>let</c> and the fold seed are. An <c>Option</c> or a <c>Result</c> at
    /// the top converts no payload across kinds either: an
    /// <c>Option&lt;List&lt;Integer&gt;&gt;</c> at an <c>Option&lt;UserId&gt;</c>,
    /// either arm of a <c>Result</c>, and the same beneath further layers.
    /// </summary>
    [Theory]
    [InlineData("List<UserId>", "let held = [Other()]; return held;")]
    [InlineData("Integer", "let held = [Other()]; return Take(held);")]
    [InlineData("List<UserId>", "let held = Others(); return held;")]
    [InlineData("List<UserId>", "return Others();")]
    [InlineData("List<Integer>", "return Others();")]
    [InlineData("Integer", "return Take(Others());")]
    [InlineData("Integer", "let held: List<UserId> = Others(); return 1;")]
    [InlineData("List<UserId>", "return [Other()];")]
    [InlineData("Integer", "return Take([Other()]);")]
    [InlineData("Integer", "let held: List<UserId> = [Other()]; return 1;")]
    [InlineData("List<UserId>", "return xs.fold([Other()], (acc, x) => acc);")]
    [InlineData("List<List<Integer>>", "return Ids();")]
    [InlineData("Option<UserId>", "return Opt();")]
    [InlineData("Option<UserId>", "let held = Opt(); return held;")]
    [InlineData("Integer", "return TakeOpt(Opt());")]
    [InlineData("Integer", "let held: Option<UserId> = Opt(); return 1;")]
    [InlineData("Option<List<Integer>>", "return OptId();")]
    [InlineData("Option<Option<UserId>>", "return OptOpt();")]
    [InlineData("Integer", "return TakeRes(r);")]
    [InlineData("Integer", "let held = r; return TakeRes(held);")]
    [InlineData("Integer", "return TakeErr(e);")]
    [InlineData("Option<Result<UserId, String>>", "return OptRes();")]
    [InlineData("List<Option<UserId>>", "return [Opt()];")]
    [InlineData("Map<String, Option<UserId>>", "return Map { \"a\": Opt() };")]
    public void AContainerElement_AtAScalarElement_IsRefused(string returns, string body)
    {
        var module = TrulicParser.Parse($$"""
            module K
            type UserId: Integer
            private pure Other(): List<Integer> { return [1] }
            private pure Others(): List<List<Integer>> { return [[1]] }
            private pure Ids(): List<UserId> { return [1] }
            private pure Take(x: List<UserId>): Integer { return 1 }
            private pure Opt(): Option<List<Integer>> { return None }
            private pure OptId(): Option<UserId> { return None }
            private pure OptOpt(): Option<Option<List<Integer>>> { return None }
            private pure TakeOpt(x: Option<UserId>): Integer { return 1 }
            private pure OptRes(): Option<Result<List<Integer>, String>> { return None }
            private pure TakeRes(x: Result<UserId, String>): Integer { return 1 }
            private pure TakeErr(x: Result<Integer, UserId>): Integer { return 1 }
            private pure F(xs: List<Integer>, r: Result<List<Integer>, String>, e: Result<Integer, List<Integer>>): {{returns}} { {{body}} }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .ToList();
        Assert.Contains(Trulic.Compiler.Diagnostics.DiagnosticCodes.ScalarSlotTypeMismatch, errors);
    }

    /// <summary>
    /// The same values one layer down land, as a stored list of a number
    /// lands at a list of an alias over it, and their rows pass.
    /// </summary>
    [Theory]
    [InlineData("pure F(): List<List<UserId>>\n{\n  let held = [Other()]; return held\n\n  verify \"r\" { () == [[1]] }\n}")]
    [InlineData("pure F(): List<List<UserId>>\n{\n  return [Other()]\n\n  verify \"r\" { () == [[1]] }\n}")]
    [InlineData("pure F(): Integer\n{\n  let held = [Other()]; return Take(held)\n\n  verify \"r\" { () == 1 }\n}")]
    [InlineData("pure F(): Integer\n{\n  let held: List<List<UserId>> = [Other()]; return held.Length\n\n  verify \"r\" { () == 1 }\n}")]
    [InlineData("pure F(xs: List<Integer>): List<List<UserId>>\n{\n  return xs.fold([Other()], (acc, x) => acc)\n\n  verify \"r\" { ([1]) == [[1]] }\n}")]
    public void AContainerElement_AtAContainerElement_Lands(string function)
    {
        var source = $$"""
            module K
            type UserId: Integer
            private pure Other(): List<Integer> { return [1] }
            private pure Take(x: List<List<UserId>>): Integer { return x.Length }
            {{function}}
            """;
        Assert.Equal(["r: Pass"], ListSlotElementGridTests.RunRows([source], withActual: true));
    }

    /// <summary>
    /// A rejecting call's success value lands at the type it is returned or
    /// held at as any value does, a scalar as a stored container does: an
    /// <c>Integer</c> returned directly at <c>UserId</c>, at <c>Decimal</c> and
    /// at an alias over <c>Decimal</c>, a <c>UserId</c> returned at
    /// <c>Integer</c>, and an <c>Integer</c> held at an annotated
    /// <c>UserId</c>. The emitter passed the call's <c>Result</c> on as
    /// written, which the host refused (CS1503), and declared the annotated
    /// <c>let</c> at the call's own type. The rows run and pass, the error
    /// passing on, and the conversion is the one the typed table records.
    /// </summary>
    [Theory]
    [InlineData("Integer", "n", "UserId", "UserId(3)", "return Raw(n);")]
    [InlineData("Integer", "n", "Decimal", "3", "return Raw(n);")]
    [InlineData("Integer", "n", "Money", "Money(3)", "return Raw(n);")]
    [InlineData("UserId", "UserId(n)", "Integer", "3", "return Raw(n);")]
    [InlineData("Integer", "n", "Integer", "3", "let x: UserId = Raw(n); return x.Value;")]
    public void ARejectingCallsScalar_LandsWhereItIsReturnedOrHeld(
        string raw, string rawValue, string returns, string expected, string body)
    {
        var source = $$"""
            module R
            error E { Bad }
            type UserId: Integer
            type Money: Decimal
            private pure Raw(n: Integer): {{raw}}
              rejects E
            {
              if (n < 0) { reject E.Bad }
              return {{rawValue}}
            }
            pure F(n: Integer): {{returns}}
              rejects E
            {
              {{body}}

              verify "ok" { (3) == {{expected}} }
              verify "bad" { (-1) rejects E.Bad }
            }
            """;
        Assert.Equal(["ok: Pass", "bad: Pass"], ListSlotElementGridTests.RunRows([source], withActual: true));
    }

    /// <summary>
    /// A rejecting call's success value that lands at an alias with a check
    /// rejects as the check does where the function's clause names the
    /// check's error, returned directly or held at an annotated <c>let</c>:
    /// the host refused the first (CS1503), and the second threw at the
    /// landing (TRULIC3021).
    /// </summary>
    [Theory]
    [InlineData("return Raw(n);")]
    [InlineData("let x: UserId = Raw(n); return x;")]
    public void ARejectingCallsScalar_AtACheckedAlias_RejectsAsTheCheckDoes(string body)
    {
        var source = $$"""
            module R
            error E { Bad }
            type UserId: Integer
              check value > 0 rejects E.Bad
              verify "bad" { (0) rejects E.Bad }
              verify "ok" { (1) == UserId(1) }
            private pure Raw(n: Integer): Integer
              rejects E
            {
              if (n > 100) { reject E.Bad }
              return n
            }
            pure F(n: Integer): UserId
              rejects E
            {
              {{body}}

              verify "t" { (1) == UserId(1) }
              verify "r" { (101) rejects E.Bad }
              verify "z" { (0) rejects E.Bad }
            }
            """;
        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        Assert.Equal(["bad", "ok", "r", "t", "z"], rows.Select(row => row.Split(':')[0]).Order(StringComparer.Ordinal));
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    /// <summary>A whole-number literal at a union with an <c>Integer</c> case takes that case beside another case it could
    /// enter (#1479). A base value enters an alias only by a cast, so the host overload is never ambiguous.</summary>
    [Theory]
    [InlineData("String, Integer")]
    [InlineData("UserId, Integer")]
    [InlineData("Integer, Decimal")]
    [InlineData("Integer, Rational")]
    public void ALiteralAtAUnion_TakesItsIntegerCaseWithoutACast(string cases)
    {
        var module = TrulicParser.Parse($$"""
            module U
            type UserId: Integer
            union Choice({{cases}})
            pure F(): Choice { return 2 }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
            && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification);
        var functions = Assert.Single(
            CodeGenPipeline.EmitProject([module], ["U.trulic"], config: null), e => e.HintName == "UFunctions.g.cs");
        Assert.Contains("new global::U.Choice(2)", functions.SourceText);
        Assert.DoesNotContain("(long)(2)", functions.SourceText);
    }

    /// <summary>
    /// A union of two number cases at the host's own types emits a negative
    /// literal and an annotated let as it did, with no cast (m6).
    /// </summary>
    [Fact]
    public void ANegativeLiteralAndALet_AtTwoNumberCases_TakeNoCast()
    {
        var module = TrulicParser.Parse("""
            module U
            union Num(Integer, Decimal)
            union Frac(Integer, Rational)
            private pure Pick(): Num { return 2 }
            private pure Neg(): Frac { return -3 }
            pure Use(): Integer { let a = Pick(); let b = Neg(); let c: Num = 4; return 1 }
            """);
        var functions = Assert.Single(
            CodeGenPipeline.EmitProject([module], ["U.trulic"], config: null), e => e.HintName == "UFunctions.g.cs");
        Assert.Contains("new global::U.Num(2)", functions.SourceText);
        Assert.Contains("new global::U.Frac(checked(-(3)))", functions.SourceText);
        Assert.Contains("Num c = new global::U.Num(4);", functions.SourceText);
        Assert.DoesNotContain("(long)(", functions.SourceText);
    }

    /// <summary>
    /// A fold step that builds a container at the accumulator's own type is
    /// no landing, so it emits as it did (m5 D and F); a step whose source
    /// differs from the accumulator still lands (m5 C and G).
    /// </summary>
    [Theory]
    [InlineData("(xs: List<String>): List<Tag>", "xs.fold([], (acc, s) => [Tag(s)])",
        "global::Trulic.Runtime.TrulicList.Of<Tag>(((global::M5.Tag)(s)))")]
    [InlineData("(xs: List<Integer>): List<Integer>", "xs.fold([0], (acc, i) => List.Repeat(i, 2))",
        "(global::Trulic.Runtime.TrulicList<long> acc, long i) => global::Trulic.Runtime.TrulicList.Repeat<long>(i, 2))")]
    [InlineData("(xs: List<Integer>): List<Integer>", "xs.fold([0], (acc, i) => [i])",
        "(global::Trulic.Runtime.TrulicList<long> acc, long i) => global::Trulic.Runtime.TrulicList.Of<long>(i))")]
    [InlineData("(xs: List<Integer>): Option<Decimal>", "xs.fold(Some(0.5), (acc, i) => Some(i))",
        "global::Trulic.Runtime.Option.Some<decimal>(checked((decimal)(i)))")]
    [InlineData("(xs: List<Integer>, n: Integer): List<Decimal>",
        "xs.fold([0.5], (acc, i) => n > 0 ? [1.5] : [2])",
        "global::Trulic.Runtime.TrulicList.Of<decimal>(global::Trulic.Runtime.Rational.ParseExact(\"2\").ToDecimalExact())")]
    public void AFoldStep_LandsOnlyWhereItsSourceDiffersFromTheAccumulator(string signature, string body, string emitted)
    {
        var module = TrulicParser.Parse($$"""
            module M5
            type Tag: String
            pure F{{signature}} { return {{body}} }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
            && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification);
        var functions = Assert.Single(
            CodeGenPipeline.EmitProject([module], ["M5.trulic"], config: null), e => e.HintName == "M5Functions.g.cs");
        Assert.Contains(emitted, functions.SourceText);
    }

    private const string Host = """
        extern module Lc.Host impl "Host.impl.cs"

        /// Pairs a number with an error.
        public extern Pairs(n: Integer): List<Result<Integer, String>>

        /// Pairs two keys with a success and an error.
        public extern ResultMap(n: Integer): Map<Integer, Result<Integer, String>>

        /// Lists a number.
        public extern Numbers(n: Integer): List<Integer>

        /// Pairs a decimal, whole or with a half, with an error.
        public extern Decs(n: Integer, frac: Boolean): List<Result<Decimal, String>>
        """;

    private const string App = """
        module Lc.App

        import Lc.Host

        error IdError {
          NotPositive
        }

        type UserId: Integer
          check value > 0 rejects IdError.NotPositive

        union Box<T> { Full(V: T) }

        pure GenericIdentity(n: Integer): Map<UserId, Result<Integer, String>>
          rejects ExternFault
        {
          let m = ResultMap(n)
          let b: Box<Map<UserId, Result<Integer, String>>> = Box.Full(m)
          return match b { Box.Full(v) => v }
        }

        pure Landed(n: Integer): List<Result<UserId, String>>
          rejects ExternFault
        {
          let xs = Pairs(n)
          return xs
        }

        pure LandedList(n: Integer): List<UserId>
          rejects ExternFault
        {
          let xs = Numbers(n)
          return xs
        }

        private pure Seed(): List<UserId> { return [1] }

        private pure Raw(n: Integer): List<Integer> { return [n] }

        pure Folded(n: Integer): List<UserId> {
          return [1].fold(Seed(), (acc, i) => Raw(n))
        }

        pure Mapped(n: Integer): List<List<UserId>> {
          return [1].map(i => Raw(n))
        }

        pure Returned(n: Integer): List<Result<UserId, String>>
          rejects ExternFault
        {
          return Pairs(n)
        }

        pure ReturnedList(n: Integer): List<UserId>
          rejects ExternFault
        {
          return Numbers(n)
        }

        pure Annotated(n: Integer): List<Result<UserId, String>>
          rejects ExternFault
        {
          let xs: List<Result<UserId, String>> = Pairs(n)
          return xs
        }

        pure AnnotatedList(n: Integer): List<UserId>
          rejects ExternFault
        {
          let xs: List<UserId> = Numbers(n)
          return xs
        }

        pure SameWhole(n: Integer): Boolean
          rejects ExternFault
        {
          return Pairs(n) == Decs(n, false)
        }

        pure SameFrac(n: Integer): Boolean
          rejects ExternFault
        {
          return Pairs(n) == Decs(n, true)
        }
        """;

    private const string Implementation = """
        using Trulic.Runtime;
        namespace Lc.Host;
        public static partial class HostFunctions
        {
            private static partial TrulicList<Result<long, string>> Pairs__Impl(long n) =>
                TrulicList.Of(Result.Ok<long, string>(n), Result.Error<long, string>("bad"));

            private static partial TrulicMap<long, Result<long, string>> ResultMap__Impl(long n) =>
                default(TrulicMap<long, Result<long, string>>).Set(n, Result.Ok<long, string>(n)).Set(n + 1, Result.Error<long, string>("bad"));

            private static partial TrulicList<long> Numbers__Impl(long n) => TrulicList.Of(n);

            private static partial TrulicList<Result<decimal, string>> Decs__Impl(long n, bool frac) =>
                TrulicList.Of(Result.Ok<decimal, string>(frac ? n + 0.5m : n), Result.Error<decimal, string>("bad"));
        }
        """;

    private static readonly Lazy<Assembly> Loaded = new(Load);

    private static Assembly Load()
    {
        var modules = new[] { Host, App }.Select(TrulicParser.Parse).ToList();
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        Assert.True(errors.Count == 0, "semantic analysis reported errors:\n" + string.Join(
            Environment.NewLine, errors.Select(d => $"  {d.Code} {d.Location}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(modules, ["Host.trulic", "App.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "LandingConversion_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
                .Append(CSharpSyntaxTree.ParseText(Implementation, path: "Host.impl.cs")),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, "the emitted project does not compile:\n" + string.Join(
            Environment.NewLine,
            result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));
        return Assembly.Load(pe.ToArray());
    }

    [Fact]
    public void AGenericMapLanding_PreservesUnchangedResultArms()
    {
        var landed = Call("GenericIdentity", 7);
        Assert.True((bool)Read(landed, "IsOk"));
        var entries = ((System.Collections.IEnumerable)Read(landed, "Value")).Cast<object>()
            .OrderBy(entry => (long)Read(Read(entry, "Key"), "Value")).ToArray();
        Assert.Equal(2, entries.Length);
        Assert.All(entries, entry => Assert.Equal("Lc.App.UserId", Read(entry, "Key").GetType().FullName));
        Assert.Equal(new[] { 7L, 8L }, entries.Select(entry => (long)Read(Read(entry, "Key"), "Value")));
        Assert.True((bool)Read(Read(entries[0], "Value"), "IsOk"));
        Assert.Equal(7L, Read(Read(entries[0], "Value"), "Value"));
        Assert.True((bool)Read(Read(entries[1], "Value"), "IsError"));
        Assert.Equal("bad", Read(Read(entries[1], "Value"), "Error"));
    }

    private static object Call(string name, long n) =>
        Loaded.Value.GetType("Lc.App.AppFunctions")!
            .GetMethod(name, BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [n])!;

    private static object Read(object value, string member) =>
        value.GetType().GetProperty(member)!.GetValue(value)!;

    /// <summary>
    /// A populated <c>List&lt;Result&lt;Integer, String&gt;&gt;</c> from an
    /// extern lands at <c>List&lt;Result&lt;UserId, String&gt;&gt;</c>: the
    /// success holds a <c>UserId</c>, and the error keeps its arm and value.
    /// </summary>
    [Fact]
    public void APopulatedResultList_LandsEachArm()
    {
        var landed = Call("Landed", 7);
        Assert.True((bool)Read(landed, "IsOk"));
        var items = ((System.Collections.IEnumerable)Read(landed, "Value")).Cast<object>().ToList();
        Assert.Equal(2, items.Count);

        Assert.True((bool)Read(items[0], "IsOk"));
        var id = Read(items[0], "Value");
        Assert.Equal("Lc.App.UserId", id.GetType().FullName);
        Assert.Equal(7L, Read(id, "Value"));

        Assert.True((bool)Read(items[1], "IsError"));
        Assert.Equal("bad", Read(items[1], "Error"));
    }

    /// <summary>
    /// The direct return of a rejecting call and an annotated <c>let</c> over
    /// one land the value as the pinned <c>let</c> does: each arm keeps its
    /// value, and a payload that fails the check fails alike (§3.3.1).
    /// </summary>
    [Theory]
    [InlineData("Returned", "ReturnedList")]
    [InlineData("Annotated", "AnnotatedList")]
    public void ARejectingCallsValue_LandsAsAPinnedLetDoes(string result, string list)
    {
        Assert.Equal(Arms(Call("Landed", 7)), Arms(Call(result, 7)));
        Assert.Equal(Failure(() => Call("LandedList", 0)), Failure(() => Call(list, 0)));
        Assert.Equal(Failure(() => Call("Landed", 0)), Failure(() => Call(result, 0)));
    }

    /// <summary>The arms of a landed <c>List&lt;Result&lt;UserId, String&gt;&gt;</c>:
    /// each success's type and value, and each error.</summary>
    private static string[] Arms(object landed)
    {
        Assert.True((bool)Read(landed, "IsOk"));
        return [.. ((System.Collections.IEnumerable)Read(landed, "Value")).Cast<object>().Select(item =>
            (bool)Read(item, "IsOk")
                ? $"ok {Read(item, "Value").GetType().FullName} {Read(Read(item, "Value"), "Value")}"
                : $"error {Read(item, "Error")}")];
    }

    /// <summary>
    /// Two populated <c>Result</c> lists of two numbers compare after their
    /// numbers join, as two lists of them do: a whole decimal equals the
    /// integer, a half does not (C1-R2).
    /// </summary>
    [Theory]
    [InlineData("SameWhole", true)]
    [InlineData("SameFrac", false)]
    public void TwoResultListsOfTwoNumbers_CompareAtTheirJoin(string function, bool equal)
    {
        var compared = Call(function, 1);
        Assert.True((bool)Read(compared, "IsOk"));
        Assert.Equal(equal, (bool)Read(compared, "Value"));
    }

    /// <summary>A list written at a slot takes the slot's element type, so an item added to it lands there once,
    /// with the element's check.</summary>
    [Fact]
    public void AnItemAddedToAWrittenList_LandsAtTheElementOfTheSlot() =>
        BuiltInHeadE2ETests.AssertEveryRowPasses(21, """
            module Test.Added

            error E { Zero }

            type Id: Integer

            type Key: Integer
              check value > 0 rejects E.Zero
              verify "zero" { (0) rejects E.Zero }

            shape Bag { L: List<Decimal> }

            shape Pair<T> { A: T, B: T }

            trait Named { Name: String }

            shape Cat : Named { Name: String }

            shape Dog : Named { Name: String }

            pure Returned(n: Integer): List<Decimal> {
              return [n].add(n)
              verify "returned" { (1) == [1.0, 1.0] }
            }

            pure Wider(n: Integer): List<Decimal> {
              return [n].add(1.5)
              verify "wider" { (1) == [1.0, 1.5] }
            }

            pure Chained(n: Integer): List<Rational> {
              return [n].add(n).add(1.5)
              verify "chained" { (1) == [1, 1, 1.5] }
            }

            pure Repeated(n: Integer): List<Decimal> {
              return List.Repeat(n, 2).add(n)
              verify "repeated" { (1) == [1.0, 1.0, 1.0] }
            }

            pure Chosen(n: Integer): List<Decimal> {
              return (n > 1 ? [n] : [n, n]).add(n)
              verify "first" { (2) == [2.0, 2.0] }
              verify "second" { (1) == [1.0, 1.0, 1.0] }
            }

            pure Nested(n: Integer): List<List<Decimal>> {
              return [[n]].add([n])
              verify "nested" { (1) == [[1.0], [1.0]] }
            }

            pure Branch(n: Integer, d: Decimal): List<List<Decimal>> {
              return [[n]].add(n > 1 ? [n] : [d])
              verify "a narrower list" { (2, 0.5) == [[2.0], [2.0]] }
              verify "a list of the slot" { (1, 0.5) == [[1.0], [0.5]] }
            }

            pure Field(n: Integer): Bag {
              return Bag { L: [n].add(n) }
              verify "field" { (1) == Bag { L: [1.0, 1.0] } }
            }

            pure Peer(n: Integer): List<Rational> {
              let pair = Pair { A: [1.5], B: List.Repeat(1, 2).add(n) }
              return pair.B
              verify "peer" { (3) == [1.0, 1.0, 3.0] }
            }

            pure PeerBelow(n: Integer): List<Rational> {
              let pair = Pair { B: [].add(n), A: [1.5] }
              return pair.B
              verify "an empty list before its peer" { (2) == [2.0] }
            }

            pure PeerReceiver(n: Integer): Integer {
              let pair = Pair { A: [1.5], B: (n > 1 ? [n] : [n].add(n)).add(n) }
              return pair.B.Length
              verify "a list" { (2) == 2 }
              verify "a list with an added item" { (1) == 3 }
            }

            pure PeerItem(n: Integer, b: Id): Option<Integer> {
              let pair = Pair { A: [1], B: [b].add(n > 1 ? n : b) }
              return pair.B.get(1)
              verify "a base value" { (2, Id(7)) == Some(2) }
              verify "an alias value" { (1, Id(7)) == Some(7) }
            }

            pure Keys(n: Integer, m: Integer): List<Key> rejects E.Zero {
              return [n].add(m)
              verify "keys" { (1, 2) == [Key(1), Key(2)] }
              verify "the first item fails the check" { (0, 2) rejects E.Zero }
              verify "the added item fails the check" { (1, 0) rejects E.Zero }
            }

            pure Names(c: Cat, d: Dog): List<Named> {
              return [c].add(d)
              verify "names" { (Cat { Name: "a" }, Dog { Name: "b" }) == [Cat { Name: "a" }, Dog { Name: "b" }] }
            }
            """);

    /// <summary>A value of one instance of a generic declaration fills a slot of a wider instance as a case that a
    /// pattern binds and as a copied record, and a payload has the type that its instance gives it.</summary>
    [Fact]
    public void ACaseAndACopyOfAGenericInstance_FillAWiderInstance() =>
        BuiltInHeadE2ETests.AssertEveryRowPasses(17, """
            module Test.Instances

            shape Box<T> { V: T }

            shape Pair<T> { A: T, B: T }

            shape Bag<T> { Items: List<T>, N: Integer }

            shape Tree<T> { V: T, Next: Option<Box<T>> }

            union Slot<T> {
              Full(V: T)
              Both(A: T, B: T)
              Empty
            }

            pure Bound(s: Slot<Integer>): Slot<Decimal> {
              return match s {
                Both both => both with { A: 7 }
                Full full => full
                Empty => Slot.Empty
              }
              verify "an updated case" { (Slot.Both { A: 1, B: 2 }) == Slot.Both { A: 7.0, B: 2.0 } }
              verify "a case" { (Full(3)) == Full(3.0) }
              verify "no payload" { (Slot.Empty) == Slot.Empty }
            }

            pure Copied(box: Box<Integer>, n: Integer): Box<Decimal> {
              return box with { V: n }
              verify "copied" { (Box { V: 1 }, 5) == Box { V: 5.0 } }
            }

            pure Rest(bag: Bag<Integer>): Bag<Decimal> {
              return bag with { N: 3 }
              verify "the other fields" { (Bag { Items: [1, 2], N: 0 }) == Bag { Items: [1.0, 2.0], N: 3 } }
            }

            pure Indexed(bag: Bag<Integer>, n: Integer): Bag<Decimal> {
              return bag with { Items[0]: n }
              verify "indexed" { (Bag { Items: [1, 2], N: 0 }, 9) == Bag { Items: [9.0, 2.0], N: 0 } }
            }

            pure Built(n: Integer): Box<Decimal> {
              return Box { V: 1 } with { V: 0.5 }
              verify "a record built at the slot" { (1) == Box { V: 0.5 } }
            }

            pure Folded(ns: List<Integer>): Box<Decimal> {
              return ns.fold(Box { V: 1 }, (acc, n) => acc) with { V: 0.5 }
              verify "a fold that starts at a built record" { ([1]) == Box { V: 0.5 } }
            }

            pure Total(ns: List<Integer>): Pair<Rational> {
              return ns.fold(Pair { A: 1, B: 1 }, (acc, n) => acc with { B: acc.B + n }) with { A: 2 }
              verify "a total past the range of a whole number" { ([9223372036854775807]) == Pair { A: 2, B: 9223372036854775808 } }
            }

            pure LaterFold(first: Boolean, ns: List<Integer>, b: Pair<Decimal>): Decimal {
              let pair = first ? ns.fold(Pair { A: 1, B: 2 }, (acc, n) => acc) with { A: 4 } : b
              return FirstOf(pair)
              verify "a fold with a type from a later use" { (true, [1], Pair { A: 0.5, B: 0.5 }) == 4.0 }
            }

            pure Chosen(first: Boolean, a: Pair<Integer>, b: Pair<Decimal>): Pair<Decimal> {
              return (first ? a : b) with { A: 7 }
              verify "the narrower record" { (true, Pair { A: 1, B: 2 }, Pair { A: 0.5, B: 0.5 }) == Pair { A: 7.0, B: 2.0 } }
              verify "the record of the slot" { (false, Pair { A: 1, B: 2 }, Pair { A: 0.5, B: 0.5 }) == Pair { A: 7.0, B: 0.5 } }
            }

            pure FirstOf(pair: Pair<Decimal>): Decimal {
              return pair.A
              verify "first" { (Pair { A: 0.5, B: 1.5 }) == 0.5 }
            }

            pure Later(first: Boolean, n: Integer, b: Pair<Decimal>): Decimal {
              let pair = first ? Pair { A: 1, B: 2 } with { A: n } : b
              return FirstOf(pair)
              verify "a type from a later use" { (true, 4, Pair { A: 0.5, B: 0.5 }) == 4.0 }
            }

            pure Deep(s: Slot<Tree<Integer>>): Boolean {
              return match s {
                Full(t) => match t.Next {
                  Some(box) => box.V > 1
                  None => t.V > 1
                }
                _ => false
              }
              verify "a payload of a payload" { (Full(Tree { V: 0, Next: Some(Box { V: 2 }) })) == true }
              verify "the payload" { (Full(Tree { V: 1, Next: None })) == false }
            }

            pure Inner(s: Slot<Option<Box<Integer>>>): Integer {
              return match s {
                Full(q) => match q {
                  Some(box) => box.V + 1
                  None => 0
                }
                _ => -1
              }
              verify "inner" { (Full(Some(Box { V: 2 }))) == 3 }
            }
            """);

    /// <summary>A copy has the type of the record and not of the alias at its slot, so it enters the alias and runs
    /// its checks.</summary>
    [Fact]
    public void ACopyAtAnAliasOfARecord_EntersTheAlias() =>
        BuiltInHeadE2ETests.AssertEveryRowPasses(10, """
            module Test.Copies

            error E { High }

            shape Box<T> { V: T }

            shape Item { N: Integer }

            type Small: Box<Decimal>
              check value.V < 10 rejects E.High
              verify "small" { (Box { V: 1 }) == Small(Box { V: 1.0 }) }

            type Few: Item
              check value.N < 10 rejects E.High
              verify "few" { (Item { N: 1 }) == Few(Item { N: 1 }) }

            pure Built(n: Integer): Small rejects E.High {
              return Box { V: 1 } with { V: n }
              verify "a built record" { (5) == Small(Box { V: 5.0 }) }
              verify "a built record fails the check" { (50) rejects E.High }
            }

            pure Chosen(first: Boolean, box: Box<Decimal>, n: Integer): Small rejects E.High {
              return (first ? box : Box { V: 1 }) with { V: n }
              verify "a branch" { (true, Box { V: 1.5 }, 5) == Small(Box { V: 5.0 }) }
              verify "a branch fails the check" { (false, Box { V: 1.5 }, 50) rejects E.High }
            }

            pure Stored(item: Item, n: Integer): Few rejects E.High {
              return item with { N: n }
              verify "a stored record" { (Item { N: 1 }, 5) == Few(Item { N: 5 }) }
              verify "a stored record fails the check" { (Item { N: 1 }, 50) rejects E.High }
            }

            pure Added(all: List<Small>, n: Integer): List<Small> rejects E.High {
              return all.add(Box { V: 1 } with { V: n })
              verify "an argument" { ([], 5) == [Small(Box { V: 5.0 })] }
              verify "an argument fails the check" { ([], 50) rejects E.High }
            }
            """);

    /// <summary>The arms of a match with no slot join as branches do, and a fold beside another field takes the type
    /// that the two fields share, in either order.</summary>
    [Fact]
    public void ListsWithNoWrittenSlot_JoinInAMatchAndBesideAField() =>
        BuiltInHeadE2ETests.AssertEveryRowPasses(6, """
            module Test.Folds

            shape Pair<T> { A: T, B: T }

            pure Arms(n: Integer, d: Decimal): List<Rational> {
              let items = match n > 1 {
                true => [n]
                false => [d, 1.5]
              }
              return items
              verify "a list of whole numbers" { (2, 0.5) == [2] }
              verify "a wider list" { (1, 0.5) == [0.5, 1.5] }
            }

            pure StepAtAPeer(ns: List<Integer>): List<Rational> {
              let pair = Pair { A: [1.5], B: ns.fold([0], (acc, n) => [n]) }
              return pair.B
              verify "a step at the slot of a peer" { ([1, 2]) == [2] }
              verify "the seed" { ([]) == [0] }
            }

            pure BeforeAPeer(ns: List<Integer>): List<Integer> {
              let pair = Pair { A: ns.fold([0], (acc, n) => acc.add(n)), B: [1] }
              return pair.A
              verify "a list before its peer" { ([1, 2]) == [0, 1, 2] }
            }

            pure TotalBeforeAPeer(ns: List<Integer>): Integer {
              let pair = Pair { A: ns.fold(0, (acc, n) => acc + n), B: 1 }
              return pair.A + pair.B
              verify "a total before its peer" { ([1, 2]) == 4 }
            }
            """);

    /// <summary>An argument of <c>add</c>, <c>set</c> and <c>contains</c> converts what it holds, as a value at a
    /// declared slot does.</summary>
    [Fact]
    public void AContainerPassedToAListOrAMap_ConvertsToTheElementOfTheReceiver() =>
        BuiltInHeadE2ETests.AssertEveryRowPasses(18, """
            module Test.Arguments

            error E { Zero }

            type Id: Integer

            type Key: Integer
              check value > 0 rejects E.Zero
              verify "zero" { (0) rejects E.Zero }

            type Row: List<Decimal>

            shape Box<T> { V: T }

            union Slot<T> {
              Full(V: T)
              Empty
            }

            trait Named { Name: String }

            shape Cat : Named { Name: String }

            pure Added(rows: List<List<Decimal>>, n: Integer): List<List<Decimal>> {
              return rows.add([n])
              verify "added" { ([[0.5]], 2) == [[0.5], [2.0]] }
            }

            pure Stored(rows: List<List<Decimal>>, ns: List<Integer>): List<List<Decimal>> {
              return rows.add(ns)
              verify "stored" { ([[0.5]], [2, 3]) == [[0.5], [2.0, 3.0]] }
            }

            pure Chosen(rows: List<List<Decimal>>, n: Integer, ds: List<Decimal>): List<List<Decimal>> {
              return rows.add(n > 1 ? [n] : ds)
              verify "a narrower list" { ([], 2, [0.5]) == [[2.0]] }
              verify "a list of the element" { ([], 1, [0.5]) == [[0.5]] }
            }

            pure Aliased(rows: List<Row>, ns: List<Integer>): List<Row> {
              return rows.add(ns)
              verify "aliased" { ([], [2]) == [Row([2.0])] }
            }

            pure Replaced(rows: List<List<Decimal>>, n: Integer): List<List<Decimal>> {
              return rows.set(0, [n])
              verify "replaced" { ([[0.5]], 2) == [[2.0]] }
            }

            pure Entry(m: Map<String, List<Decimal>>, n: Integer): Option<List<Decimal>> {
              return m.set("a", [n]).get("a")
              verify "entry" { (Map {}, 2) == Some([2.0]) }
            }

            pure Has(rows: List<List<Decimal>>, n: Integer): Boolean {
              return rows.contains([n])
              verify "an equal list" { ([[2.0]], 2) == true }
              verify "another list" { ([[2.5]], 2) == false }
            }

            pure Maybe(os: List<Option<Decimal>>, n: Integer): List<Option<Decimal>> {
              return os.add(Some(n))
              verify "maybe" { ([None], 2) == [None, Some(2.0)] }
            }

            pure Boxed(bs: List<Box<Decimal>>, box: Box<Integer>): List<Box<Decimal>> {
              return bs.add(box).add(box with { V: 7 })
              verify "boxed" { ([], Box { V: 2 }) == [Box { V: 2.0 }, Box { V: 7.0 }] }
            }

            pure Case(s: Slot<Integer>, all: List<Slot<Decimal>>): List<Slot<Decimal>> {
              return match s {
                Full full => all.add(full).add(full with { V: 7 })
                Empty => all
              }
              verify "a case" { (Slot.Full(2), []) == [Slot.Full(2.0), Slot.Full(7.0)] }
            }

            pure HeldCase(s: Slot<Integer>, m: Map<String, List<Slot<Decimal>>>): Option<List<Slot<Decimal>>> {
              return match s {
                Full full => m.set("a", [full]).get("a")
                Empty => None
              }
              verify "a list of a case" { (Slot.Full(2), Map {}) == Some([Slot.Full(2.0)]) }
            }

            pure Widened(rows: List<List<Integer>>, id: Id): List<List<Integer>> {
              return rows.add([id])
              verify "an alias widens" { ([], Id(3)) == [[3]] }
            }

            pure Traits(all: List<List<Named>>, cat: Cat): List<List<Named>> {
              return all.add([cat])
              verify "a shape at its trait" { ([], Cat { Name: "a" }) == [[Cat { Name: "a" }]] }
            }

            pure Checked(rows: List<List<Key>>, n: Integer): List<List<Key>> rejects E.Zero {
              return rows.add([n])
              verify "each element enters its alias" { ([], 2) == [[Key(2)]] }
              verify "an element fails the check" { ([], 0) rejects E.Zero }
            }
            """);

    /// <summary>A success payload that fails the alias's check fails as a
    /// <c>List&lt;Integer&gt;</c> element at a <c>List&lt;UserId&gt;</c> slot
    /// does: with the same exception and the same rejection.</summary>
    [Fact]
    public void ASuccessThatFailsTheCheck_FailsAsAListElementDoes() =>
        Assert.Equal(Failure(() => Call("LandedList", 0)), Failure(() => Call("Landed", 0)));

    /// <summary>
    /// A fold whose seed is a <c>List&lt;UserId&gt;</c> and whose step gives
    /// a <c>List&lt;Integer&gt;</c> runs <c>UserId</c>'s check on each
    /// element, as a <c>map</c> callback's result does.
    /// </summary>
    [Fact]
    public void AFoldStepThatFailsTheCheck_FailsAsAMapCallbackDoes()
    {
        var folded = ((System.Collections.IEnumerable)Call("Folded", 3)).Cast<object>().Single();
        Assert.Equal("Lc.App.UserId", folded.GetType().FullName);
        Assert.Equal(3L, Read(folded, "Value"));
        Assert.Equal(Failure(() => Call("Mapped", 0)), Failure(() => Call("Folded", 0)));
    }

    /// <summary>The exception a call ends in and the rejection it carries.</summary>
    private static (string Type, string Kind) Failure(Func<object> call)
    {
        var thrown = Assert.Throws<TargetInvocationException>(() => call());
        var failure = Assert.IsType<AliasValidationException>(thrown.InnerException);
        return (failure.GetType().FullName!, failure.RejectionKind);
    }
}
