using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A sibling join gets a contextual target only where the target is written at the merge:
/// an annotation on the <c>let</c>, a parameter, a field, a return or an argument slot. An
/// unannotated <c>let</c> takes a type from the slot that later reads it (#1241), and that
/// type is no target: the join stays context-free and is TRULIC2093 however the binding is
/// read (§3.3.1). The grid crosses the join with the reader, at the base and at a union that
/// lists both aliases; the controls write the same target at the merge and are accepted.
/// </summary>
public class ReaderTypedLetJoinTests
{
    private sealed record Join(string Header, string Parameters, string Value, string Second,
        string First, string Other, string Base, string Union);

    private const string Scalars = "type UserId: Integer\ntype OrderId: Integer\nunion Id(UserId, OrderId)\n";

    private static Join JoinOf(string name) => name switch
    {
        "scalar-if" => new(Scalars, "u: UserId, o: OrderId", "if (c) { u } else { o }", "else { o", "UserId", "OrderId", "Integer", "Id"),
        "scalar-match" => new(Scalars, "u: UserId, o: OrderId", "match c { true => u\n false => o }", "false => o", "UserId", "OrderId", "Integer", "Id"),
        "shape-if" => new("shape B { Total: Integer }\ntype BA: B\ntype BB: B\nunion Id(BA, BB)\n", "a: BA, b: BB",
            "if (c) { a } else { b }", "else { b", "BA", "BB", "B", "Id"),
        "list" => new(Scalars, "u: UserId, o: OrderId", "[u, o]", ", o", "UserId", "OrderId", "List<Integer>", "List<Id>"),
        "fold" => new(Scalars, "u: UserId, o: OrderId", "[1].fold(u, a => x => o)", "x => o", "UserId", "OrderId", "Integer", "Id"),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static readonly string[] Joins = ["scalar-if", "scalar-match", "shape-if", "list", "fold"];
    private static readonly string[] Readers = ["return", "argument", "some", "list-element", "annotated-let"];

    public static IEnumerable<object[]> ReaderCells() =>
        from kind in Joins
        from reader in Readers
        from union in new[] { false, true }
        select new object[] { kind, reader, union };

    [Fact]
    public void Population() => Assert.Equal(5 * 5 * 2, ReaderCells().Count());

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
            + $"{{ {let} {read} }}";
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

    [Theory]
    [InlineData("scalar-if")]
    [InlineData("scalar-match")]
    [InlineData("shape-if")]
    [InlineData("list")]
    [InlineData("fold")]
    public void AnUnreadUnannotatedLet_IsTheSameRefusal(string join)
    {
        var j = JoinOf(join);
        var source = Source(j, $"let x = {j.Value};", "none", j.Base);
        Assert.Equal([Refusal(j, source)], SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    public static IEnumerable<object[]> WrittenTargetCells() =>
        from kind in new[] { "scalar-if", "scalar-match", "shape-if", "list" }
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
        from kind in new[] { "scalar-if", "scalar-match", "shape-if", "list" }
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
}
