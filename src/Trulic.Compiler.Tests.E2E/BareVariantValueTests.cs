using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A variant written without its union in a value position takes its union from
/// the slot it fills (#1116). Three axes:
/// <list type="bullet">
///   <item>the spelling: nullary (<c>Nothing</c>), positional
///   (<c>Holds(3)</c>) and named record (<c>Holds { Slot: 3 }</c>);</item>
///   <item>the slot route: each position TRULIC2099 resolves to a declared
///   union, plus the other operand of <c>==</c> / <c>!=</c> and the expected side
///   of a verify row (<see cref="Routes"/>);</item>
///   <item>the outcome: the slot's union declares the variant (the program
///   emits, compiles and runs with that value), the slot's union does not
///   (TRULIC2099, as its qualified spelling), or no slot gives one union,
///   and the one visible union that declares it is its union (#1241, D3,
///   <see cref="NoUnionRoutes"/>); two such unions are TRULIC2133.</item>
/// </list>
/// Each refused cell pins the whole message and its position, and asserts that
/// the host refuses the emitted program too, so neither rule turns away a
/// program that compiles. The route axis is hand-kept: a slot the language adds
/// is not crossed here until a route names it.
/// </summary>
public sealed class BareVariantValueTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-bare-variant-" + Guid.NewGuid().ToString("N"));

    public BareVariantValueTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private static string Header(string module) => $$"""
        module {{module}}

        union Holder {
          Holds(Slot: Integer)
          Nothing
        }

        union Other {
          Gone
          Kept(Count: Integer)
        }

        shape Box {
          H: Holder
        }

        union Wrap {
          W(Inner: Holder)
          Empty
        }


        """;

    /// <summary>A spelling of a <c>Holder</c> value, the qualified value it
    /// must equal at run time, and the same spelling of an <c>Other</c>
    /// variant.</summary>
    private sealed record Spelling(string Name, string Value, string Expected, string Foreign, string ForeignName);

    private static readonly Spelling[] Spellings =
    [
        new("nullary", "Nothing", "Holder.Nothing", "Gone", "Gone"),
        new("positional", "Holds(3)", "Holder.Holds(3)", "Kept(3)", "Kept"),
        new("named", "Holds { Slot: 3 }", "Holder.Holds(3)", "Kept { Count: 3 }", "Kept"),
    ];

    /// <summary>A slot route: declarations in which <c>{V}</c> is the bare
    /// value and <c>{E}</c> the qualified value the verify rows expect, and the
    /// position TRULIC2099 names.</summary>
    private sealed record Route(string Name, string Template, string Position);

    private static readonly Route[] Routes =
    [
        new("return", """
            pure F(n: Integer): Holder
              verify "r" {
                (0) == {E}
              }
            {
              return {V};
            }
            """, "the return type of function 'F'"),
        new("implicit return", """
            pure F(n: Integer): Holder
              verify "r" {
                (0) == {E}
              }
            {
              {V};
            }
            """, "the return type of function 'F'"),
        new("annotated let", """
            pure F(n: Integer): Holder
              verify "r" {
                (0) == {E}
              }
            {
              let x: Holder = {V};
              return x;
            }
            """, "the annotated binding 'x'"),
        new("match arm", """
            pure F(n: Integer): Holder
              verify "r" {
                (0) == {E}
                (1) == Holder.Holds(9)
              }
            {
              return match n {
                0 => {V}
                _ => Holder.Holds(9)
              };
            }
            """, "the return type of function 'F'"),
        new("if branch", """
            pure F(n: Integer): Holder
              verify "r" {
                (0) == {E}
                (1) == Holder.Holds(9)
              }
            {
              return if (n == 0) { {V} } else { Holder.Holds(9) };
            }
            """, "the return type of function 'F'"),
        new("table row", """
            pure F(n: Integer): Holder
              verify "r" {
                (0) == {E}
                (1) == Holder.Holds(9)
              }
            {
              return table (n) {
                (0) => {V}
                (_) => Holder.Holds(9)
              };
            }
            """, "the return type of function 'F'"),
        new("call argument", """
            pure Take(h: Holder): Holder
              verify "t" {
                (Holder.Nothing) == Holder.Nothing
              }
            {
              return h;
            }

            pure F(n: Integer): Holder
              verify "r" {
                (0) == {E}
              }
            {
              return Take({V});
            }
            """, "parameter 'h' of function 'Take'"),
        new("construction field", """
            pure F(n: Integer): Box
              verify "r" {
                (0) == Box { H: {E} }
              }
            {
              return Box { H: {V} };
            }
            """, "field 'H' of 'Box'"),
        new("with field", """
            pure F(b: Box): Box
              verify "r" {
                (Box { H: Holder.Holds(9) }) == Box { H: {E} }
              }
            {
              return b with { H: {V} };
            }
            """, "field 'H' of 'Box'"),
        new("positional payload", """
            pure F(n: Integer): Wrap
              verify "r" {
                (0) == Wrap.W({E})
              }
            {
              return Wrap.W({V});
            }
            """, "payload field 'Inner' of variant 'Wrap.W'"),
        new("named payload", """
            pure F(n: Integer): Wrap
              verify "r" {
                (0) == Wrap.W({E})
              }
            {
              return Wrap.W { Inner: {V} };
            }
            """, "payload field 'Inner' of variant 'Wrap.W'"),
        new("bare payload", """
            pure F(n: Integer): Wrap
              verify "r" {
                (0) == Wrap.W({E})
              }
            {
              return W({V});
            }
            """, "payload field 'Inner' of variant 'Wrap.W'"),
        new("list element", """
            pure F(n: Integer): List<Holder>
              verify "r" {
                (0) == [{E}, Holder.Holds(9)]
              }
            {
              return [{V}, Holder.Holds(9)];
            }
            """, "the element type of the return type of function 'F'"),
        new("Some element", """
            pure F(n: Integer): Option<Holder>
              verify "r" {
                (0) == Some({E})
              }
            {
              return Some({V});
            }
            """, "the element type of the return type of function 'F'"),
        new("== operand", """
            pure F(h: Holder): Boolean
              verify "r" {
                ({E}) == true
                (Holder.Holds(9)) == false
              }
            {
              return h == {V};
            }
            """, "the operand it is compared with"),
        new("!= operand", """
            pure F(h: Holder): Boolean
              verify "r" {
                ({E}) == false
                (Holder.Holds(9)) == true
              }
            {
              return {V} != h;
            }
            """, "the operand it is compared with"),
        new("verify input", """
            pure F(h: Holder): Boolean
              verify "r" {
                ({V}) == true
              }
            {
              return h == {E};
            }
            """, "parameter 'h' of function 'F'"),
        new("verify expectation ==", """
            pure F(n: Integer): Holder
              verify "r" {
                (0) == {V}
              }
            {
              return {E};
            }
            """, "the expected value of a verify row on function 'F'"),
        new("verify expectation is", """
            pure F(n: Integer): Holder
              verify "r" {
                (0) is {V}
              }
            {
              return {E};
            }
            """, "the expected value of a verify row on function 'F'"),
        new("verify expectation field", """
            pure F(n: Integer): Box
              verify "r" {
                (0) is { H: {V} }
              }
            {
              return Box { H: {E} };
            }
            """, "field 'H' of the expected value of a verify row on function 'F'"),
        new("example field", """
            shape Kept2 {
              H: Holder

              example Sample {
                H: {V}
              }
            }

            pure F(n: Integer): Holder
              verify "r" {
                (0) == {E}
              }
            {
              return Kept2.Sample.H;
            }
            """, "field 'H' of 'Kept2'"),
        new("transition update", """
            union DocState {
              Draft
              Done
            }

            shape Doc {
              S: DocState
              H: Holder

              transitions on S {
                Go() {
                  Draft => Done
                    with { H: {V} }
                }

                verify "g" {
                  Go(Doc { S: DocState.Draft, H: Holder.Holds(9) }) is { H: {E} }
                }
              }
            }
            """, "field 'H' of 'Doc'"),
        new("transition target payload", """
            union DocState {
              Draft
              Held(H: Holder)
            }

            shape Doc {
              S: DocState

              transitions on S {
                Hold() {
                  Draft => Held({V})
                }

                verify "h" {
                  Hold(Doc { S: DocState.Draft }) is { S: DocState.Held({E}) }
                }
              }
            }
            """, "payload field 'H' of variant 'DocState.Held'"),
        new("intrinsic argument", """
            pure F(xs: List<Holder>): Boolean
              verify "r" {
                ([{E}]) == true
                ([Holder.Holds(9)]) == false
              }
            {
              return xs.contains({V});
            }
            """, "the argument of 'contains'"),
        new("fold seed", """
            pure F(xs: List<Integer>): Holder
              verify "r" {
                ([1, 2]) == {E}
              }
            {
              return xs.fold({V}, acc => x => acc);
            }
            """, "the return type of function 'F'"),
        new("fold seed compared", """
            pure F(xs: List<Integer>, h: Holder): Boolean
              verify "r" {
                ([1], {E}) == true
                ([1], Holder.Holds(9)) == false
              }
            {
              return xs.fold({V}, acc => x => acc) == h;
            }
            """, "the operand it is compared with"),
        new("fold seed as an intrinsic argument", """
            pure F(xs: List<Integer>, hs: List<Holder>): Boolean
              verify "r" {
                ([1], [{E}]) == true
                ([1], [Holder.Holds(9)]) == false
              }
            {
              return hs.contains(xs.fold({V}, acc => x => acc));
            }
            """, "the argument of 'contains'"),
        new("projection init", """
            union Ev {
              Bump(N: Integer)
            }

            shape Tally {
              H: Holder
            }

            projection Tally handles Ev {
              init {
                H: {V},
              }

              when Bump(e) {
                return state;
              }

              verify "p" {
                [Ev.Bump(1)] is { H: {E} }
              }
            }
            """, "field 'H' of 'Tally'"),
    ];

    /// <summary>A route where no slot gives one union, with the value written
    /// <c>{V}</c>.</summary>
    private static readonly (string Name, string Template)[] NoUnionRoutes =
    [
        ("un-annotated let", """
            pure F(n: Integer): Integer
              verify "r" {
                (0) == 0
              }
            {
              let x = {V};
              return n;
            }
            """),
        ("Integer slot", """
            pure F(n: Integer): Integer
              verify "r" {
                (0) == 0
              }
            {
              return {V};
            }
            """),
        ("untyped callback", """
            pure F(xs: List<Integer>): Integer
              verify "r" {
                ([1]) == 1
              }
            {
              return xs.map(x => {V}).length;
            }
            """),
        ("== an Integer", """
            pure F(n: Integer): Boolean
              verify "r" {
                (0) == false
              }
            {
              return n == {V};
            }
            """),
    ];

    /// <summary>
    /// The refused cells whose emitted program the host compiles: #1116 refuses
    /// them by decision. A named-record spelling lowers through the emitter's
    /// name-only factory lookup, so a foreign value on the expected side of a
    /// verify row lowered to object equality and failed the row at run time.
    /// </summary>
    private static bool HostMayCompile(string route, string spelling) =>
        spelling == "named"
        && route is "verify expectation ==" or "verify expectation is" or "verify expectation field";

    private static string Fill(string template, string value, string expected) =>
        template.Replace("{V}", value, StringComparison.Ordinal).Replace("{E}", expected, StringComparison.Ordinal);

    public static TheoryData<string> RouteNames()
    {
        var data = new TheoryData<string>();
        foreach (var route in Routes) data.Add(route.Name);
        return data;
    }

    public static TheoryData<string, string> RouteSpellingCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var route in Routes)
            foreach (var spelling in Spellings)
                data.Add(route.Name, spelling.Name);
        return data;
    }

    public static TheoryData<string, string> NoUnionCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var (name, _) in NoUnionRoutes)
            foreach (var spelling in Spellings)
                data.Add(name, spelling.Name);
        return data;
    }

    /// <summary>The axes are what the class says they are: a route lost from
    /// the table fails here rather than shrinking the grid.</summary>
    [Fact]
    public void TheGrid_HasItsDeclaredSize()
    {
        Assert.Equal(28, Routes.Length);
        Assert.Equal(3, Spellings.Length);
        Assert.Equal(4, NoUnionRoutes.Length);
        Assert.Equal(2, ShadowingCells().Count);
        Assert.Equal(3, ValueNamesSpelledLikeAVariant().Count);
        Assert.Equal(84, RouteSpellingCells().Count);
        Assert.Equal(12, NoUnionCells().Count);
    }

    /// <summary>Every spelling of a route resolves to the slot's union, and the
    /// emitted program runs every row to <c>Verified</c>: the rows compare the
    /// value with its qualified spelling, and a route with a second row
    /// separates it from another value.</summary>
    [Theory]
    [MemberData(nameof(RouteNames))]
    public void ABareVariantInTheSlotOfItsUnion_RunsAsItsQualifiedSpelling(string routeName)
    {
        var route = Routes.Single(r => r.Name == routeName);
        var modules = Spellings
            .Select(spelling => (
                File: $"{spelling.Name}.trulic",
                Source: Header($"Test.Bare.{char.ToUpperInvariant(spelling.Name[0])}{spelling.Name[1..]}")
                    + Fill(route.Template, spelling.Value, spelling.Expected)))
            .ToArray();

        foreach (var (_, source) in modules)
            Assert.Empty(Errors(source));
        AssertRuns(modules);
    }

    /// <summary>A bare variant in the slot of a union that does not declare it
    /// is TRULIC2099, in the words its qualified spelling gets.</summary>
    [Theory]
    [MemberData(nameof(RouteSpellingCells))]
    public void ABareVariantInTheSlotOfAnotherUnion_IsTRULIC2099(string routeName, string spellingName)
    {
        var route = Routes.Single(r => r.Name == routeName);
        var spelling = Spellings.Single(s => s.Name == spellingName);
        var source = Header("Test.Bare.Foreign") + Fill(route.Template, spelling.Foreign, spelling.Expected);

        AssertRefusedAt(
            source,
            DiagnosticCodes.ForeignUnionVariantValue,
            $"Value '{spelling.ForeignName}' is a variant of 'Other', not of 'Holder' — the declared union of "
            + $"{route.Position}. The value can never be a 'Holder'; use a variant of 'Holder'.",
            Position(source, spelling.Foreign),
            HostMayCompile(route.Name, spelling.Name),
            spelling.Name == "named" ? null : spelling.ForeignName);
    }

    /// <summary>A bare variant that no slot resolves takes the one visible
    /// union that declares it (#1241, D3): an un-annotated <c>let</c> and an
    /// untyped callback body build a <c>Holder</c>, and the host compiles
    /// them. At a slot of another type, or beside a value of one, it is then
    /// a <c>Holder</c> there, TRULIC2147, and the host refuses it
    /// too.</summary>
    [Theory]
    [MemberData(nameof(NoUnionCells))]
    public void ABareVariantNoSlotResolves_TakesItsOneUnion(string routeName, string spellingName)
    {
        var template = NoUnionRoutes.Single(r => r.Name == routeName).Template;
        var spelling = Spellings.Single(s => s.Name == spellingName);
        var source = Header("Test.Bare.Loose") + Fill(template, spelling.Value, spelling.Expected);

        if (routeName is "un-annotated let" or "untyped callback")
        {
            Assert.Empty(Errors(source));
            Assert.Empty(HostRefusals(TrulicParser.Parse(source)));
            return;
        }
        var errors = Errors(source);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Contains("Holder", error.Message, StringComparison.Ordinal);
        Assert.NotEmpty(HostRefusals(TrulicParser.Parse(source)));
    }

    [Fact]
    public void TwoUnionsDeclaringTheVariant_AreBothNamed()
    {
        var source = """
            module Test.Bare.Two

            union Holder {
              Holds(Slot: Integer)
              Nothing
            }

            union Other {
              Nothing
            }

            pure F(n: Integer): Integer
              verify "r" {
                (0) == 0
              }
            {
              let x = Nothing;
              return n;
            }
            """;

        AssertRefusedAt(
            source,
            DiagnosticCodes.BareVariantValueWithoutUnion,
            "Variant 'Nothing' is written without its union, and its position does not give one union. "
            + "'Holder' and 'Other' each declare it; write the union: 'Holder.Nothing' or 'Other.Nothing'.",
            Position(source, "Nothing;"));
    }

    [Fact]
    public void TwoUnionsDeclaringTheVariant_TheSlotPicksOne()
    {
        var source = """
            module Test.Bare.Pick

            union Holder {
              Holds(Slot: Integer)
              Nothing
            }

            union Other {
              Nothing
              Kept(Count: Integer)
            }

            pure F(n: Integer): Holder
              verify "r" {
                (0) == Holder.Nothing
              }
            {
              return Nothing;
            }

            pure G(n: Integer): Other
              verify "r" {
                (0) == Other.Nothing
              }
            {
              return Nothing;
            }
            """;

        Assert.Empty(Errors(source));
        AssertRuns(("M.trulic", source));
    }

    /// <summary>Two bare operands of a comparison name the one visible union
    /// that declares them (#1241, D3), and the program runs.</summary>
    [Fact]
    public void TwoBareOperandsOfOneUnion_AreThatUnion()
    {
        var source = Header("Test.Bare.Both") + """
            pure F(n: Integer): Boolean
              verify "r" {
                (0) == true
              }
            {
              return Nothing == Nothing;
            }
            """;

        Assert.Empty(Errors(source));
        AssertRuns(("M.trulic", source));
    }

    /// <summary>Two bare operands that two visible unions each declare give
    /// each other no union, so each is refused, naming both.</summary>
    [Fact]
    public void TwoBareOperandsOfTwoUnions_AreEachRefused()
    {
        var source = Header("Test.Bare.Both") + """
            union Third {
              Nothing
              Some3
            }

            pure F(n: Integer): Boolean
              verify "r" {
                (0) == true
              }
            {
              return Nothing == Nothing;
            }
            """;

        var errors = Errors(source);
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal(DiagnosticCodes.BareVariantValueWithoutUnion, e.Code));
        Assert.All(errors, e => Assert.Contains("'Holder' and 'Third' each declare it", e.Message, StringComparison.Ordinal));
        var line = Position(source, "Nothing == Nothing").Line;
        Assert.Equal([(line, 10), (line, 21)], errors.Select(e => (e.Location.Line, e.Location.Column)).ToArray());
    }

    /// <summary>A bare projection event takes the event union from the event
    /// list, and credits its handler with the verify row.</summary>
    [Fact]
    public void ABareEventInAProjectionRow_RunsAndExercisesItsHandler()
    {
        var source = Header("Test.Bare.Events") + """
            union Ev {
              Put(N: Integer)
              Clear
            }

            shape Tally {
              H: Holder
            }

            projection Tally handles Ev {
              init {
                H: Nothing,
              }

              when Put(e) {
                return state with { H: Holds(e.N) };
              }

              when Clear(c) {
                return state with { H: Nothing };
              }

              verify "p" {
                [Put(3)] is { H: Holder.Holds(3) }
                [Put(3), Clear] is { H: Holder.Nothing }
              }
            }
            """;

        Assert.Empty(AllErrors(source));
        AssertRuns(("M.trulic", source));
    }

    /// <summary>
    /// The shadowing axis: each kind of name a position can bind, named like a
    /// variant a visible union declares. The name is that value, never the
    /// variant, and the program runs with the bound value. A parameter, a
    /// lambda parameter and an arm binding are value names, which are
    /// lowercase (#1241, D16), so they cannot be spelled like a variant;
    /// <see cref="ValueNamesSpelledLikeAVariant"/> pins their refusal.
    /// </summary>
    private static readonly (string Name, string Source)[] Shadowers =
    [
        ("subject member", """
            shape Quote {
              Gone: Integer
              Total: Integer
            }

            pure Make(n: Integer): Quote
              verify "m" {
                (3) is { Total - Gone == 1 }
                (3) is { true && Other.Gone != Other.Kept(Gone) }
              }
            {
              return Quote { Gone: n, Total: n + 1 };
            }
            """),
        ("transition entry", """
            union Command {
              Ship(N: Integer)
              Halt
            }

            union DocState {
              Draft
              Shipped
            }

            shape Doc {
              S: DocState

              transitions on S {
                Ship() {
                  Draft => Shipped
                }

                verify "ship" {
                  Ship(Doc { S: DocState.Draft }) is { S: DocState.Shipped }
                }
              }
            }
            """),
    ];

    public static TheoryData<string> ShadowingCells()
    {
        var data = new TheoryData<string>();
        foreach (var (name, _) in Shadowers) data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(ShadowingCells))]
    public void ANameBoundAtThePosition_ShadowsTheVariant(string shadower)
    {
        var source = Header("Test.Bare.Shadow") + Shadowers.Single(c => c.Name == shadower).Source;

        Assert.Empty(AllErrors(source));
        AssertRuns(("M.trulic", source));
    }

    /// <summary>
    /// A value name spelled like a variant, which a value name cannot be
    /// (#1241, D16). A parameter and a lambda parameter are TRULIC2165 at the
    /// declaration, once each. An arm's payload position reads the name as
    /// the case it spells, here a variant of <c>Holder</c> over an
    /// <c>Integer</c> field (TRULIC2098); the body's <c>Nothing</c> is that
    /// variant too, which the <c>Integer</c> result refuses (TRULIC2147).
    /// </summary>
    public static TheoryData<string, string, string[]> ValueNamesSpelledLikeAVariant() => new()
    {
        {
            "parameter",
            "pure F(Nothing: Holder): Holder\n  verify \"r\" {\n    (Holder.Holds(4)) == Holder.Holds(4)\n  }\n{\n  return Nothing;\n}\n\n"
            + "pure H(Holds: Integer): Integer\n  verify \"r\" {\n    (6) == 6\n  }\n{\n  return Holds;\n}\n",
            ["TRULIC2165", "TRULIC2165"]
        },
        {
            "lambda parameter",
            "pure G(xs: List<Holder>): List<Holder>\n  verify \"r\" {\n    ([Holder.Holds(5)]) == [Holder.Holds(5)]\n  }\n{\n  return xs.map(Nothing => Nothing);\n}\n",
            ["TRULIC2165"]
        },
        {
            "arm binding",
            "pure F(o: Other): Integer\n  verify \"r\" {\n    (Other.Kept(4)) == 4\n    (Other.Gone) == 0\n  }\n{\n  return match o {\n    Kept(Nothing) => Nothing\n    _ => 0\n  };\n}\n",
            ["TRULIC2098", "TRULIC2147"]
        },
    };

    [Theory]
    [MemberData(nameof(ValueNamesSpelledLikeAVariant))]
    public void AValueNameSpelledLikeAVariant_IsRefused(string position, string declarations, string[] expected)
    {
        Assert.NotEmpty(position);
        var source = Header("Test.Bare.Shadow") + declarations;
        Assert.Equal(expected, AllErrors(source).Select(d => d.Code).Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>A bare variant of an imported union resolves through a slot
    /// declared in the other module, and the emitted program runs.</summary>
    [Fact]
    public void AnImportedUnion_ResolvesAcrossTheModuleBoundary()
    {
        const string lib = """
            module Test.Bare.Lib

            union Holder {
              Holds(Slot: Integer)
              Nothing
            }

            pure Take(h: Holder): Integer
              verify "t" {
                (Holder.Nothing) == 0
                (Holder.Holds(2)) == 2
              }
            {
              return match h {
                Holds(s) => s
                Nothing => 0
              };
            }
            """;
        const string app = """
            module Test.Bare.App

            import Test.Bare.Lib

            pure F(n: Integer): Integer
              verify "r" {
                (0) == 0
                (1) == 7
              }
            {
              return if (n == 0) { Take(Nothing) } else { Take(Holds(7)) };
            }
            """;

        AssertRuns(("lib.trulic", lib), ("app.trulic", app));
    }

    private static (int Line, int Column) Position(string source, string text)
    {
        var normalized = source.ReplaceLineEndings("\n");
        // The last occurrence: the header declares the variants by name.
        var index = normalized.LastIndexOf(text, StringComparison.Ordinal);
        Assert.True(index >= 0, $"`{text}` is not in the fixture.");
        var line = normalized[..index].Count(c => c == '\n') + 1;
        var column = index - normalized.LastIndexOf('\n', index - 1);
        return (line, column);
    }

    /// <summary>
    /// Asserts the one refusal, its whole message and its position. The host
    /// must refuse the emitted program too, unless
    /// <paramref name="hostMayCompile"/>: see <see cref="HostMayCompile"/>.
    /// <para>
    /// With <paramref name="unqualifiedName"/>, the host's refusal must be
    /// CS0103 naming that variant: the emitter leaves a refused bare value as
    /// written, so the emitted program fails at that value and nowhere else. A
    /// rewrite that qualified a refused value, or a fixture that fails for
    /// another reason, fails here. A named record lowers through the factory
    /// instead, so its refusal is the host's own type error.
    /// </para>
    /// </summary>
    private static void AssertRefusedAt(
        string source, string code, string message, (int Line, int Column) at, bool hostMayCompile = false,
        string? unqualifiedName = null)
    {
        var errors = Errors(source);
        Assert.True(errors.Count == 1 && errors[0].Code == code,
            $"expected one {code}, got [{string.Join(", ", errors.Select(e => $"{e.Code} {e.Message}"))}].");
        Assert.Equal(message, errors[0].Message);
        Assert.Equal(at, (errors[0].Location.Line, errors[0].Location.Column));

        if (hostMayCompile)
            return;
        var host = HostRefusals(TrulicParser.Parse(source));
        Assert.True(host.Count > 0, $"the host compiles the refused program, so {code} refuses a working program.");
        if (unqualifiedName is not null)
            Assert.Equal([$"CS0103 The name '{unqualifiedName}' does not exist in the current context"], host);
    }

    private void AssertRuns(params (string File, string Source)[] modules)
    {
        foreach (var (file, source) in modules)
            File.WriteAllText(Path.Combine(_root, file), source.ReplaceLineEndings("\n"));

        var run = VerifyRunner.Run(_root);

        Assert.Empty(run.Diagnostics);
        // Every authored row ran, counted from the parsed sources rather than
        // from the run.
        var authored = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(modules.Sum(m => AuthoredRowCount(m.Source)), authored.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    /// <summary>The verify rows a module states: function, alias, transition
    /// and projection blocks.</summary>
    private static int AuthoredRowCount(string source) =>
        TrulicParser.Parse(source).Declarations.Sum(declaration => declaration switch
        {
            Ast.FunctionDecl fn => fn.VerifyBlocks.Sum(b => b.Assertions.Count),
            Ast.TypeAliasDecl alias => alias.VerifyBlocks.Sum(b => b.Assertions.Count),
            Ast.ShapeDecl { Transitions: { } t } => t.VerifyBlocks.Sum(b => b.Assertions.Count),
            Ast.EntityDecl { Transitions: { } t } => t.VerifyBlocks.Sum(b => b.Assertions.Count),
            Ast.ProjectionDecl projection => projection.VerifyBlocks.Sum(b => b.Assertions.Count),
            _ => 0,
        });

    private static List<Diagnostic> Errors(string source) =>
        AllErrors(source)
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    private static List<Diagnostic> AllErrors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

    /// <summary>The host's distinct errors for the emitted program, its verify
    /// manifest included, as "id message".</summary>
    private static List<string> HostRefusals(Ast.ModuleDecl module)
    {
        var emitted = CodeGenPipeline.EmitProject([module], ["M.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "BareVariant_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        return compilation.Emit(stream).Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => $"{d.Id} {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
