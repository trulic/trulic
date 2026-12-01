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
/// <c>StoredContainerScalarGridTests</c> crosses the same landings with
/// every container, scalar pair and alias.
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
            private pure Base(): List<Result<Integer, String>> { return []; }
            pure Same(): List<Result<UserId, String>>
              verify "base" { () == Base() }
            { return []; }
            """, ["base"]),
        ["result-error-arm"] = ("""
            module Landing
            type Name: String
            private pure Base(): List<Result<Integer, String>> { return []; }
            pure Same(): List<Result<Integer, Name>>
              verify "base" { () == Base() }
            { return []; }
            """, ["base"]),
        ["result-body-return"] = ("""
            module Landing
            type UserId: Integer
            private pure Base(): List<Result<Integer, String>> { return []; }
            pure Same(): List<Result<UserId, String>>
              verify "base" { () == [] }
            { return Base(); }
            """, ["base"]),
        ["result-alias-to-base"] = ("""
            module Landing
            type UserId: Integer
            private pure Held(): List<Result<UserId, String>> { return []; }
            pure Same(): List<Result<Integer, String>>
              verify "base" { () == Held() }
            { return Held(); }
            """, ["base"]),
        ["result-in-map"] = ("""
            module Landing
            type UserId: Integer
            private pure Base(): Map<String, Result<Integer, String>> { return Map { }; }
            pure Same(): Map<String, Result<UserId, String>>
              verify "base" { () == Base() }
            { return Base(); }
            """, ["base"]),

        // #1464: an unannotated `let` the `return` types.
        ["pinned-let"] = ("""
            module Claim
            type Id: Integer
            type UserId: Id
            private pure Other(): List<Integer> { return [1]; }
            private pure Valid(): List<UserId> { return [1]; }
            pure Same(): List<List<UserId>>
              verify "cell" { () == [[1], [1]] }
            {
              let x = [Other(), Valid()];
              return x;
            }
            """, ["cell"]),
        ["pinned-let-reversed"] = ("""
            module Claim
            type UserId: Integer
            private pure Other(): List<Integer> { return [1]; }
            private pure Valid(): List<UserId> { return [1]; }
            pure Same(): List<List<UserId>>
              verify "cell" { () == [[1], [1]] }
            {
              let x = [Valid(), Other()];
              return x;
            }
            """, ["cell"]),
        ["pinned-let-at-base"] = ("""
            module Claim
            type UserId: Integer
            private pure Other(): List<Integer> { return [1]; }
            private pure Valid(): List<UserId> { return [1]; }
            pure Same(): List<List<Integer>>
              verify "cell" { () == [[1], [1]] }
            {
              let x = [Other(), Valid()];
              return x;
            }
            """, ["cell"]),
        ["pinned-let-control"] = ("""
            module Claim
            type UserId: Integer
            private pure Valid(): List<UserId> { return [1]; }
            pure Same(): List<List<UserId>>
              verify "cell" { () == [[1], [1]] }
            {
              let x = [Valid(), Valid()];
              return x;
            }
            """, ["cell"]),
        ["pinned-let-option-of-map"] = ("""
            module Claim
            type Count: Integer
            private pure Counted(): Option<Map<String, Count>> { return Some(Map { "a": 1 }); }
            private pure Plain(): Option<Map<String, Integer>> { return Some(Map { "a": 1 }); }
            pure Same(): List<Option<Map<String, Integer>>>
              verify "cell" { () == [Some(Map { "a": 1 }), Some(Map { "a": 1 })] }
            {
              let x = [Counted(), Plain()];
              return x;
            }
            """, ["cell"]),

        // #1467: a fold step's container lands at the accumulator.
        ["fold-step"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Base(): List<Integer> { return [1]; }
            private pure Alias(): List<UserId> { return [1]; }
            pure Same(): List<Integer>
              verify "one" { () == [1] }
            {
              let xs = [1].fold(Base(), acc => i => Alias());
              return xs;
            }
            """, ["one"]),
        ["fold-step-option"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Base(): Option<Integer> { return Some(1); }
            private pure Alias(): Option<UserId> { return Some(1); }
            pure Same(): Option<Integer>
              verify "one" { () == Some(1) }
            {
              let xs = [1].fold(Base(), acc => i => Alias());
              return xs;
            }
            """, ["one"]),
        ["fold-step-nested"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Base(): List<List<Integer>> { return [[1]]; }
            private pure Alias(): List<List<UserId>> { return [[2]]; }
            pure Same(): List<List<Integer>>
              verify "two" { () == [[2]] }
            {
              let xs = [1].fold(Base(), acc => i => Alias());
              return xs;
            }
            """, ["two"]),
        ["fold-step-at-return"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Base(): List<Integer> { return [1]; }
            private pure Alias(): List<UserId> { return [2]; }
            pure Same(): List<Integer>
              verify "two" { () == [2] }
            { return [1].fold(Base(), acc => i => Alias()); }
            """, ["two"]),
        ["fold-step-into-alias"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Base(): List<Integer> { return [2]; }
            private pure Alias(): List<UserId> { return [1]; }
            pure Same(): List<UserId>
              verify "two" { () == [2] }
            {
              let xs = [1].fold(Alias(), acc => i => Base());
              return xs;
            }
            """, ["two"]),
        ["fold-step-control"] = ("""
            module FoldLanding
            private pure Base(): List<Integer> { return [1]; }
            pure Same(): List<Integer>
              verify "one" { () == [1] }
            { return [1].fold(Base(), acc => i => Base()); }
            """, ["one"]),

        // A step that builds its value lands at the accumulator as a return
        // of it does: a list literal and a `Some` of another element.
        ["fold-step-literal-at-alias"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Seed(): List<UserId> { return [1]; }
            pure Same(): List<UserId>
              verify "two" { () == [2] }
            { return [1].fold(Seed(), acc => i => [2]); }
            """, ["two"]),
        ["fold-step-literal-at-decimal"] = ("""
            module FoldLanding
            private pure Decs(): List<Decimal> { return [1.5]; }
            pure Same(): List<Decimal>
              verify "one" { () == [1] }
            { return [1].fold(Decs(), acc => i => [1]); }
            """, ["one"]),
        ["fold-step-element-at-alias"] = ("""
            module FoldLanding
            type UserId: Integer
            private pure Seed(): List<UserId> { return [1]; }
            pure Same(n: Integer): List<UserId>
              verify "two" { (2) == [2] }
            { return [1].fold(Seed(), acc => i => [n]); }
            """, ["two"]),
        ["fold-step-some-at-decimal"] = ("""
            module FoldLanding
            private pure Half(): Option<Decimal> { return Some(1.5); }
            pure Same(n: Integer): Option<Decimal>
              verify "two" { (2) == Some(2) }
            { return [1].fold(Half(), acc => i => Some(n)); }
            """, ["two"]),

        // #1469: a `Some` at an alias over an option of a list, and the
        // issue's other forms.
        ["alias-expectation"] = ("""
            module Probe
            type UserId: Integer
            type Landing: Option<List<UserId>>
            pure F(): Landing
              verify "cell" { () == Some([1]) }
            { return Landing(Some([1])); }
            """, ["cell"]),
        ["alias-expectation-no-alias"] = ("""
            module Probe
            type UserId: Integer
            pure F(): Option<List<UserId>>
              verify "cell" { () == Some([1]) }
            { return Some([1]); }
            """, ["cell"]),
        ["alias-expectation-nested"] = ("""
            module Probe
            type UserId: Integer
            type Landing: Option<Option<List<UserId>>>
            pure F(): Landing
              verify "cell" { () == Some(Some([1])) }
            { return Landing(Some(Some([1]))); }
            """, ["cell"]),
        ["alias-expectation-call"] = ("""
            module Probe
            type UserId: Integer
            type Landing: Option<List<UserId>>
            private pure Exp(): Option<List<Integer>> { return Some([1]); }
            pure F(): Landing
              verify "cell" { () == Exp() }
            { return Landing(Some([1])); }
            """, ["cell"]),

        // #1479: a whole-number literal takes the `Integer` case, not the
        // alias over `Integer` beside it.
        ["union-literal-return"] = ("""
            module U
            type UserId: Integer
            union Choice(UserId, Integer)
            private pure Expected(): Choice { return 2; }
            pure Same(): Integer
              verify "cell" { () == 2 }
            {
              return match Expected() {
                UserId u => 0
                Integer i => i
              };
            }
            """, ["cell"]),
        ["union-literal-let"] = ("""
            module U
            type UserId: Integer
            union Choice(UserId, Integer)
            pure Same(): Integer
              verify "cell" { () == 2 }
            {
              let c: Choice = 2;
              return match c {
                UserId u => 0
                Integer i => i
              };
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
              };
            }
            pure Same(): Integer
              verify "cell" { () == 2 }
            { return Take(2); }
            """, ["cell"]),
        ["union-literal-list-element"] = ("""
            module U
            type UserId: Integer
            union Choice(UserId, Integer)
            pure Same(): List<Choice>
              verify "cell" { () == [2] }
            { return [2]; }
            """, ["cell"]),
        ["union-literal-negative"] = ("""
            module U
            type UserId: Integer
            union Choice(UserId, Integer)
            private pure Expected(): Choice { return -2; }
            pure Same(): Integer
              verify "cell" { () == -2 }
            {
              return match Expected() {
                UserId u => 0
                Integer i => i
              };
            }
            """, ["cell"]),
        ["union-literal-reversed"] = ("""
            module U
            type UserId: Integer
            union Choice(Integer, UserId)
            private pure Expected(): Choice { return 2; }
            pure Same(): Integer
              verify "cell" { () == 2 }
            {
              return match Expected() {
                Integer i => i
                UserId u => 0
              };
            }
            """, ["cell"]),
        ["union-literal-row-some"] = ("""
            module U
            type UserId: Integer
            union Choice(UserId, Integer)
            private pure Other(): Option<Integer> { return Some(2); }
            pure Same(): Option<Choice>
              verify "cell" { () == Some(2) }
            { return Other(); }
            """, ["cell"]),

        // #1215: a conversion through a recursive alias ends.
        ["recursive-at-base"] = ("""
            module P
            type A: List<A>
            pure F(x: A): List<A>
              verify "row" { (A([])) == [] }
            { return x; }
            """, ["row"]),
        ["recursive-into-alias"] = ("""
            module P
            type A: List<A>
            pure F(x: List<A>): A
              verify "row" { ([]) == A([]) }
            { return x; }
            """, ["row"]),
        ["recursive-chain"] = ("""
            module P
            type A: List<A>
            type C: A
            pure F(x: List<C>): List<A>
              verify "row" { ([]) == [] }
            { return x; }
            """, ["row"]),
        ["recursive-unrolled"] = ("""
            module P
            type A: List<A>
            pure F(x: A): List<List<A>>
              verify "row" { (A([])) == [] }
            { return x; }
            """, ["row"]),
        ["recursive-map"] = ("""
            module P
            type A: Map<String, A>
            type C: A
            pure F(x: Option<C>): Option<A>
              verify "row" { (None) == None }
            { return x; }
            """, ["row"]),
        // Two recursive aliases over one container: the conversion recurses.
        ["recursive-two-aliases"] = ("""
            module P
            type A: List<A>
            type B: List<B>
            pure F(x: List<A>): List<B>
              verify "row" { ([A([A([])])]) == [B([B([])])] }
            { return x; }
            """, ["row"]),
        ["recursive-result-arm"] = ("""
            module P
            type Count: Integer
            type Pile: List<Result<Integer, Pile>>
            pure F(x: List<Result<Count, Pile>>): Pile
              verify "row" { ([]) == Pile([]) }
            { return x; }
            """, ["row"]),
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
    [InlineData("List<UserId>", "return xs.fold([Other()], acc => x => acc);")]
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
            private pure Other(): List<Integer> { return [1]; }
            private pure Others(): List<List<Integer>> { return [[1]]; }
            private pure Ids(): List<UserId> { return [1]; }
            private pure Take(x: List<UserId>): Integer { return 1; }
            private pure Opt(): Option<List<Integer>> { return None; }
            private pure OptId(): Option<UserId> { return None; }
            private pure OptOpt(): Option<Option<List<Integer>>> { return None; }
            private pure TakeOpt(x: Option<UserId>): Integer { return 1; }
            private pure OptRes(): Option<Result<List<Integer>, String>> { return None; }
            private pure TakeRes(x: Result<UserId, String>): Integer { return 1; }
            private pure TakeErr(x: Result<Integer, UserId>): Integer { return 1; }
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
    [InlineData("pure F(): List<List<UserId>>\n  verify \"r\" { () == [[1]] }\n{ let held = [Other()]; return held; }")]
    [InlineData("pure F(): List<List<UserId>>\n  verify \"r\" { () == [[1]] }\n{ return [Other()]; }")]
    [InlineData("pure F(): Integer\n  verify \"r\" { () == 1 }\n{ let held = [Other()]; return Take(held); }")]
    [InlineData("pure F(): Integer\n  verify \"r\" { () == 1 }\n{ let held: List<List<UserId>> = [Other()]; return held.Length; }")]
    [InlineData("pure F(xs: List<Integer>): List<List<UserId>>\n  verify \"r\" { ([1]) == [[1]] }\n{ return xs.fold([Other()], acc => x => acc); }")]
    public void AContainerElement_AtAContainerElement_Lands(string function)
    {
        var source = $$"""
            module K
            type UserId: Integer
            private pure Other(): List<Integer> { return [1]; }
            private pure Take(x: List<List<UserId>>): Integer { return x.Length; }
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
              if (n < 0) { reject E.Bad; }
              return {{rawValue}};
            }
            pure F(n: Integer): {{returns}}
              rejects E
              verify "ok" { (3) == {{expected}} }
              verify "bad" { (-1) rejects E.Bad }
            { {{body}} }
            """;
        Assert.Equal(["ok: Pass", "bad: Pass"], ListSlotElementGridTests.RunRows([source], withActual: true));
        var wrong = TableConversions.Disagreements(EmittedProgramCorpus.SpelledConversionsOf([("R.trulic", source)]));
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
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
              if (n > 100) { reject E.Bad; }
              return n;
            }
            pure F(n: Integer): UserId
              rejects E
              verify "t" { (1) == UserId(1) }
              verify "r" { (101) rejects E.Bad }
              verify "z" { (0) rejects E.Bad }
            { {{body}} }
            """;
        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        Assert.Equal(["bad", "ok", "r", "t", "z"], rows.Select(row => row.Split(':')[0]).Order(StringComparer.Ordinal));
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    /// <summary>
    /// A whole-number literal at a union with type cases names its case with
    /// a cast only where another case takes the literal too, so the host
    /// overload would be ambiguous (#1479); a union whose one number case
    /// alone takes it emits the literal as it did. Two number cases at the
    /// host's own types (`long` and `decimal`, or `long` and `Rational`)
    /// resolve the bare literal to `long` already, so they take no cast.
    /// </summary>
    [Theory]
    [InlineData("String, Integer", "new global::U.Choice(2)", "(long)(2)")]
    [InlineData("UserId, Integer", "new global::U.Choice((long)(2))", "Choice(2)")]
    [InlineData("Integer, Decimal", "new global::U.Choice(2)", "(long)(2)")]
    [InlineData("Integer, Rational", "new global::U.Choice(2)", "(long)(2)")]
    public void ALiteralAtAUnion_IsCastOnlyWhereTwoCasesTakeIt(string cases, string emitted, string absent)
    {
        var module = TrulicParser.Parse($$"""
            module U
            type UserId: Integer
            union Choice({{cases}})
            pure F(): Choice { return 2; }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
            && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification);
        var functions = Assert.Single(
            CodeGenPipeline.EmitProject([module], ["U.trulic"], config: null), e => e.HintName == "UFunctions.g.cs");
        Assert.Contains(emitted, functions.SourceText);
        Assert.DoesNotContain(absent, functions.SourceText);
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
            private pure Pick(): Num { return 2; }
            private pure Neg(): Frac { return -3; }
            pure Use(): Integer { let a = Pick(); let b = Neg(); let c: Num = 4; return 1; }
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
    [InlineData("(xs: List<String>): List<Tag>", "xs.fold([], acc => s => [Tag(s)])",
        "global::Trulic.Runtime.TrulicList.Of<Tag>(((global::M5.Tag)(s)))")]
    [InlineData("(xs: List<Integer>): List<Integer>", "xs.fold([0], acc => i => List.Repeat(i, 2))",
        "(global::Trulic.Runtime.TrulicList<long> acc, long i) => global::Trulic.Runtime.TrulicList.Repeat<long>(i, 2))")]
    [InlineData("(xs: List<Integer>): List<Integer>", "xs.fold([0], acc => i => [i])",
        "(global::Trulic.Runtime.TrulicList<long> acc, long i) => global::Trulic.Runtime.TrulicList.Of<long>(i))")]
    [InlineData("(xs: List<Integer>): Option<Decimal>", "xs.fold(Some(0.5), acc => i => Some(i))",
        "global::Trulic.Runtime.Option.Some<decimal>(checked((decimal)(i)))")]
    [InlineData("(xs: List<Integer>, n: Integer): List<Decimal>",
        "xs.fold([0.5], acc => i => if (n > 0) { [1.5] } else { [2] })",
        "global::Trulic.Runtime.TrulicList.Of<decimal>(global::Trulic.Runtime.Rational.ParseExact(\"2\").ToDecimalExact())")]
    public void AFoldStep_LandsOnlyWhereItsSourceDiffersFromTheAccumulator(string signature, string body, string emitted)
    {
        var module = TrulicParser.Parse($$"""
            module M5
            type Tag: String
            pure F{{signature}} { return {{body}}; }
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
          let m = ResultMap(n);
          let b: Box<Map<UserId, Result<Integer, String>>> = Box.Full(m);
          return match b { Box.Full(v) => v };
        }

        pure Landed(n: Integer): List<Result<UserId, String>>
          rejects ExternFault
        {
          let xs = Pairs(n);
          return xs;
        }

        pure LandedList(n: Integer): List<UserId>
          rejects ExternFault
        {
          let xs = Numbers(n);
          return xs;
        }

        private pure Seed(): List<UserId> { return [1]; }

        private pure Raw(n: Integer): List<Integer> { return [n]; }

        pure Folded(n: Integer): List<UserId> {
          return [1].fold(Seed(), acc => i => Raw(n));
        }

        pure Mapped(n: Integer): List<List<UserId>> {
          return [1].map(i => Raw(n));
        }

        pure Returned(n: Integer): List<Result<UserId, String>>
          rejects ExternFault
        {
          return Pairs(n);
        }

        pure ReturnedList(n: Integer): List<UserId>
          rejects ExternFault
        {
          return Numbers(n);
        }

        pure Annotated(n: Integer): List<Result<UserId, String>>
          rejects ExternFault
        {
          let xs: List<Result<UserId, String>> = Pairs(n);
          return xs;
        }

        pure AnnotatedList(n: Integer): List<UserId>
          rejects ExternFault
        {
          let xs: List<UserId> = Numbers(n);
          return xs;
        }

        pure SameWhole(n: Integer): Boolean
          rejects ExternFault
        {
          return Pairs(n) == Decs(n, false);
        }

        pure SameFrac(n: Integer): Boolean
          rejects ExternFault
        {
          return Pairs(n) == Decs(n, true);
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

    /// <summary>
    /// A constructed <c>Some(b)</c> whose payload converts at a checked
    /// <c>Option</c> alias runs the outer check through the function's carried
    /// rejection clause with no unused-rejection diagnostic (#1537).
    /// </summary>
    [Theory]
    [InlineData("Box<OptBA>.Full(Some(b))")]
    [InlineData("Holder<OptBA> { V: Some(b) }")]
    public void AConstructedSome_AtACheckedOptionAlias_CarriedClause_RunsBothRows(string expression)
    {
        var source = $$"""
            module SomeOuterE2E
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type OptBA: Option<BA>
              check match value { Some(x) => x.N > 0, None => false } rejects E.Bad
              verify "none" { (None) rejects E.Bad }
              verify "nonpos" { (Some(BA(B { N: 0 }))) rejects E.Bad }
            union Box<T> { Full(V: T) }
            shape Holder<T> { V: T }
            pure F(b: B): Integer
              rejects E.Bad
              verify "ok" { (B { N: 3 }) == 1 }
              verify "bad" { (B { N: 0 }) rejects E.Bad }
            { let h = {{expression}}; return 1; }
            """;
        var module = TrulicParser.Parse(source);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        Assert.DoesNotContain(diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error || d.Code == "TRULIC3003");
        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        Assert.Equal(["bad", "none", "nonpos", "ok"], rows.Select(row => row.Split(':')[0]).Order(StringComparer.Ordinal));
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }
}
