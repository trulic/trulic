using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A sibling join gets a contextual target only where the target is written at the merge:
/// an annotation on the <c>let</c>, a parameter, a field, a return or an argument slot, an
/// annotated container or union literal, or a row's declared result type. An unannotated
/// <c>let</c> takes a type from the slot that later reads it (#1241), and that type is no
/// target: the join stays context-free and is TRULIC2093 however the binding is read
/// (§3.3.1). That holds for repeated generic evidence (a generic construct or variant takes
/// no instance from the reader) and for an operand a later read types (an empty list or
/// <c>None</c>). The grid crosses the join with the reader, at the base and at a union that
/// lists both aliases; the controls write the same target at the merge and are accepted.
/// </summary>
public class ReaderTypedLetJoinTests
{
    private sealed record Join(string Header, string Parameters, string Value, string Second,
        string First, string Other, string Base, string Union, string Before = "", string After = "");

    private const string Scalars = "type UserId: Integer\ntype OrderId: Integer\nunion Id(UserId, OrderId)\n";
    private const string Generics = Scalars + "shape Pair<T> { A: T, B: T }\nunion Two<T> {\n Both(X: T, Y: T)\n Nope\n}\nunion Wrap<T> {\n One(V: T)\n Nope\n}\n";
    private const string Pairs = "u: UserId, o: OrderId";

    private static Join JoinOf(string name) => name switch
    {
        "scalar-if" => new(Scalars, Pairs, "if (c) { u } else { o }", "else { o", "UserId", "OrderId", "Integer", "Id"),
        "scalar-match" => new(Scalars, Pairs, "match c { true => u\n false => o }", "false => o", "UserId", "OrderId", "Integer", "Id"),
        "shape-if" => new("shape B { Total: Integer }\ntype BA: B\ntype BB: B\nunion Id(BA, BB)\n", "a: BA, b: BB",
            "if (c) { a } else { b }", "else { b", "BA", "BB", "B", "Id"),
        "list" => new(Scalars, Pairs, "[u, o]", ", o", "UserId", "OrderId", "List<Integer>", "List<Id>"),
        "fold" => new(Scalars, Pairs, "[1].fold(u, a => x => o)", "x => o", "UserId", "OrderId", "Integer", "Id"),
        // A pin reaches these joins through a built-in's open result: a payload, a repeated item.
        "some-join" => new(Scalars, Pairs, "Some(if (c) { u } else { o })", "else { o", "UserId", "OrderId", "Option<Integer>", "Option<Id>"),
        "repeat-join" => new(Scalars, Pairs, "List.Repeat(if (c) { u } else { o }, 1)", "else { o", "UserId", "OrderId", "List<Integer>", "List<Id>"),
        "generic-construct" => new(Generics, Pairs, "Pair { A: u, B: o }", "B: o", "UserId", "OrderId", "Pair<Integer>", "Pair<Id>"),
        "brace-variant" => new(Generics, Pairs, "Two.Both { X: u, Y: o }", "Y: o", "UserId", "OrderId", "Two<Integer>", "Two<Id>"),
        // A positional variant takes one payload field (ADR-0013), so its repeated evidence sits in a nested construction.
        "positional-variant" => new(Generics, Pairs, "Wrap.One(Pair { A: u, B: o })", "B: o", "UserId", "OrderId", "Wrap<Pair<Integer>>", "Wrap<Pair<Id>>"),
        "nested-construct" => new(Generics, Pairs, "[Pair { A: u, B: o }]", "B: o", "UserId", "OrderId", "List<Pair<Integer>>", "List<Pair<Id>>"),
        // An open builder takes its element from the pin, so its item does too.
        "add-construct" => new(Generics, Pairs, "[].add(Pair { A: u, B: o })", "B: o", "UserId", "OrderId", "List<Pair<Integer>>", "List<Pair<Id>>"),
        "add-variant" => new(Generics, Pairs, "[].add(Two.Both { X: u, Y: o })", "Y: o", "UserId", "OrderId", "List<Two<Integer>>", "List<Two<Id>>"),
        "set-construct" => new(Generics, Pairs, "Map {}.set(\"a\", Pair { A: u, B: o })", "B: o", "UserId", "OrderId", "Map<String, Pair<Integer>>", "Map<String, Pair<Id>>"),
        "fold-construct-seed" => new(Generics, Pairs, "[1].fold(Pair { A: u, B: o }, acc => x => acc)", "B: o", "UserId", "OrderId", "Pair<Integer>", "Pair<Id>"),
        "repeat-late" => new(Scalars, "os: List<OrderId>", "List.Repeat(if (c) { us } else { os }, 1)", "else { o", "UserId", "OrderId",
            "List<List<Integer>>", "List<List<Id>>", "let us = [];", "let n: List<UserId> = us;"),
        "late-list" => new(Scalars, "os: List<OrderId>", "if (c) { us } else { os }", "else { o", "UserId", "OrderId",
            "List<Integer>", "List<Id>", "let us = [];", "let n: List<UserId> = us;"),
        "late-none" => new(Scalars, "o: OrderId", "if (c) { su } else { Some(o) }", "else { S", "UserId", "OrderId",
            "Option<Integer>", "Option<Id>", "let su = None;", "let n: Option<UserId> = su;"),
        "late-chain" => new(Scalars, "os: List<OrderId>", "if (c) { vs } else { os }", "else { o", "UserId", "OrderId",
            "List<Integer>", "List<Id>", "let us = []; let vs = us;", "let n: List<UserId> = us;"),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static readonly string[] Joins = ["scalar-if", "scalar-match", "shape-if", "list", "fold", "some-join", "repeat-join",
        "generic-construct", "brace-variant", "positional-variant", "nested-construct",
        "add-construct", "add-variant", "set-construct", "fold-construct-seed", "repeat-late",
        "late-list", "late-none", "late-chain"];
    // A fold's accumulator is fixed by its seed, and a target written beside a late-typed
    // operand types that operand twice (TRULIC2157), so neither has a written-target control.
    private static readonly string[] Written = Joins.Where(join => join is not ("fold" or "fold-construct-seed" or "repeat-late")
        && !join.StartsWith("late-", StringComparison.Ordinal)).ToArray();
    // Unread, an open builder's element is unknown, so `[]`/`Map {}` adds its own TRULIC2157.
    private static readonly string[] Unread = Joins.Where(join => join is not ("add-construct" or "add-variant" or "set-construct")).ToArray();
    private static readonly string[] Readers = ["return", "argument", "some", "list-element", "annotated-let"];

    public static IEnumerable<object[]> ReaderCells() =>
        from kind in Joins
        from reader in Readers
        from union in new[] { false, true }
        select new object[] { kind, reader, union };

    [Fact]
    public void Population() => Assert.Equal(19 * 5 * 2, ReaderCells().Count());

    /// <summary>A function whose body joins at <paramref name="let"/> and reads the result
    /// as <paramref name="reader"/> does, at <paramref name="slot"/>.</summary>
    private static string Source(Join join, string let, string reader, string slot)
    {
        var (returns, read) = reader switch
        {
            "return" => (slot, "return x;"),
            "argument" => ("Integer", "return Take(x);"),
            "some" => ($"Option<{slot}>", "return Some(x);"),
            "list-element" => ($"List<{slot}>", "return [x];"),
            "annotated-let" => ("Integer", $"let y: {slot} = x; return Take(y);"),
            "none" => ("Integer", "return 1;"),
            _ => throw new ArgumentOutOfRangeException(nameof(reader)),
        };
        return "module Probe\n" + join.Header
            + $"private pure Take(v: {slot}): Integer {{ return 1; }}\n"
            + $"private pure F(c: Boolean, {join.Parameters}): {returns}\n"
            + $"{{ {join.Before} {let} {join.After} {read} }}";
    }

    private static Diagnostic Refusal(Join join, string source)
    {
        var at = source.LastIndexOf(join.Second, StringComparison.Ordinal) + join.Second.Length - 1;
        return new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            $"sibling aliases `{join.First}` and `{join.Other}` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, new(source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at)));
    }

    [Theory]
    [MemberData(nameof(ReaderCells))]
    public void AnUnannotatedLetReadByATypedSlot_StaysAContextFreeJoin(string join, string reader, bool union)
    {
        var j = JoinOf(join);
        var source = Source(j, $"let x = {j.Value};", reader, union ? j.Union : j.Base);
        Assert.Equal([Refusal(j, source)], SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    public static IEnumerable<object[]> JoinCells() => Unread.Select(join => new object[] { join });

    [Theory]
    [MemberData(nameof(JoinCells))]
    public void AnUnreadUnannotatedLet_IsTheSameRefusal(string join)
    {
        var j = JoinOf(join);
        var source = Source(j, $"let x = {j.Value};", "none", j.Base);
        Assert.Equal([Refusal(j, source)], SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    public static IEnumerable<object[]> WrittenTargetCells() =>
        from kind in Written
        from reader in Readers
        from union in new[] { false, true }
        select new object[] { kind, reader, union };

    /// <summary>The same join and reader with the target written on the <c>let</c> itself:
    /// each result lands at the base or in its own union case.</summary>
    [Theory]
    [MemberData(nameof(WrittenTargetCells))]
    public void TheSameJoinWithTheTargetWrittenOnTheLet_IsAccepted(string join, string reader, bool union)
    {
        var j = JoinOf(join);
        var slot = union ? j.Union : j.Base;
        var source = Source(j, $"let x: {slot} = {j.Value};", reader, slot);
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    public static IEnumerable<object[]> DirectSlotCells() =>
        from kind in Written
        from site in new[] { "return", "argument", "some", "list-element" }
        from union in new[] { false, true }
        select new object[] { kind, site, union };

    /// <summary>The join written straight into a typed slot: the OG1 contextual landings.</summary>
    [Theory]
    [MemberData(nameof(DirectSlotCells))]
    public void TheJoinWrittenIntoATypedSlot_IsAccepted(string join, string site, bool union)
    {
        var j = JoinOf(join);
        var source = Source(j, "", site, union ? j.Union : j.Base).Replace("(x)", $"({j.Value})")
            .Replace("[x]", $"[{j.Value}]").Replace("return x;", $"return {j.Value};");
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    public static IEnumerable<object[]> FixedFieldCells() =>
        // A generic brace variant's fixed field is not here: round 1 types it before the instance
        // is known, so a reader-typed `TW.Hold { V: [], Tag: if … }` keeps main's refusal.
        from form in new[] { "shape-id", "shape-integer", "positional-variant-id" }
        from reader in new[] { "return", "argument", "annotated-let" }
        select new object[] { form, reader };

    /// <summary>
    /// A generic construction's field declared at a fixed type (<c>Tag: Id</c>, <c>N: Integer</c>)
    /// is a slot written at the merge, so a join there lands in it even when the construction
    /// takes its instance from a reader (its other field, <c>V: []</c>, decides nothing).
    /// </summary>
    [Theory]
    [MemberData(nameof(FixedFieldCells))]
    public void AFixedFieldOfAReaderTypedConstruction_IsAWrittenTarget(string form, string reader)
    {
        const string branch = "if (c) { u } else { o }";
        var (declaration, value, slot) = form switch
        {
            "shape-id" => ("shape Tagged<T> { V: T, Tag: Id }\n", $"Tagged {{ V: [], Tag: {branch} }}", "Tagged<List<Integer>>"),
            "shape-integer" => ("shape T2<T> { V: T, N: Integer }\n", $"T2 {{ V: [], N: {branch} }}", "T2<List<Integer>>"),
            _ => ("union R<T> {\n Val(V: T)\n Code(Tag: Id)\n}\n", $"R.Code({branch})", "R<Integer>"),
        };
        var (returns, read) = reader switch
        {
            "return" => (slot, "return x;"),
            "argument" => ("Integer", "return Take(x);"),
            _ => ("Integer", $"let y: {slot} = x; return Take(y);"),
        };
        var source = "module Probe\n" + Scalars + declaration
            + $"private pure Take(v: {slot}): Integer {{ return 1; }}\n"
            + $"private pure F(c: Boolean, {Pairs}): {returns}\n{{ let x = {value}; {read} }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    /// <summary>The #1241 path: evidence that decides nothing takes the reader's instance.</summary>
    [Fact]
    public void OpenEvidence_TakesTheReadersInstance()
    {
        var source = "module Probe\n" + Generics
            + "private pure F(): Pair<List<Integer>>\n{ let p = Pair { A: [], B: [] }; return p; }";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }
}
