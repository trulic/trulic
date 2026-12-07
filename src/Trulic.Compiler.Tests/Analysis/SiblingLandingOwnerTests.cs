using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SiblingLandingOwnerTests
{
    public static IEnumerable<object[]> SynthesizedRows()
    {
        foreach (var shape in SiblingSlotMatrixTests.Cases().Select(row => (string)row[0]).Distinct())
        foreach (var imported in new[] { false, true })
            yield return [shape, imported];
    }

    [Theory]
    [MemberData(nameof(SynthesizedRows))]
    public void SynthesizedAliasRows_KeepTheirComparisonOwner(string shape, bool imported)
    {
        string Wrap(string element) => string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, element);
        var literal = shape switch
        {
            "{0}" => "1",
            "Option<{0}>" => "Some(1)",
            "Map<{0}, String>" => "Map { 1: \"one\" }",
            "Map<String, {0}>" => "Map { \"one\": 1 }",
            "List<Option<{0}>>" => "[Some(1)]",
            "Option<Map<String, List<{0}>>>" => "Some(Map { \"one\": [1] })",
            _ when shape.Contains("Result", StringComparison.Ordinal) => "[]",
            _ => "[1]",
        };
        const string aliases = "type UserId: Integer\ntype OrderId: Integer";
        var module = TrulicParser.Parse($"module Probe\n{(imported ? "import Ids" : aliases)}\nprivate pure Base(): {Wrap("UserId")} {{ return {literal}; }}\ntype Orders: {Wrap("OrderId")}\ntype Subject: {Wrap("UserId")}\nverify \"mixed\" {{ (Base()) == Orders({literal}).Value }}");
        var row = module.Declarations.OfType<TypeAliasDecl>().Last().VerifyBlocks.Single().Assertions.Single();
        var inside = shape != "{0}";
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            $"operator `==` mixes distinct constrained aliases `UserId` and `OrderId`{(inside ? " inside its operands" : "")} — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
            DiagnosticSeverity.Error, row.Location)
            { Help = inside ? "unwrap the contained alias chains to their raw bases before comparing the containers"
                : "unwrap every alias layer on both operands before comparing the underlying values" }],
            SemanticAnalyzer.Analyze(imported ? [TrulicParser.Parse("module Ids\n" + aliases), module] : [module]).Diagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameSpelledAliases_NameTheirDeclaringModules(bool join)
    {
        var foreign = TrulicParser.Parse("module Ids\ntype Id: Integer\npure Other(): List<Id> verify \"one\" { () == [1] } { return [1]; }");
        var body = join
            ? "private pure Same(c: Boolean): Integer { let x = if (c) { Other() } else { @@Valid() }; return 1; }"
            : "shape Box { Items: List<Id> }\npure Same(): Box verify \"mixed\" { () == Box { Items: @@Other() } } { return Box { Items: [1] }; }";
        var marked = "module Probe\nimport Ids { Other }\ntype Id: Integer\nprivate pure Valid(): List<Id> { return [1]; }\n" + body;
        var index = marked.IndexOf("@@", StringComparison.Ordinal);
        Assert.Equal([new Diagnostic(join ? DiagnosticCodes.DistinctAliasMixing : DiagnosticCodes.DeclaredTypeMismatch,
            join ? "sibling aliases `Ids.Id` and `Probe.Id` have no common type; widen each source with a base-annotated `let` before joining them"
                : "`Other()` cannot land at `List<Probe.Id>`: sibling aliases `Ids.Id` and `Probe.Id` never coerce to each other",
            DiagnosticSeverity.Error, new SourceLocation(marked[..index].Count(c => c == '\n') + 1, index - marked.LastIndexOf('\n', index)))],
            SemanticAnalyzer.Analyze([foreign, TrulicParser.Parse(marked.Replace("@@", "", StringComparison.Ordinal))]).Diagnostics);
    }

    [Theory]
    [InlineData("pure Same(x: List<UserId>): Integer verify \"input\" { (@@Other()) == 1 } { return 1; }")]
    [InlineData("error E { Bad(Value: List<UserId>) }\npure Same(n: Integer): Integer rejects E check n > 0 rejects E.Bad([1]) verify \"reject\" { (0) rejects E.Bad(@@Other()) } verify \"happy\" { (1) == 1 } { return n; }")]
    [InlineData("error E { Bad(Value: List<UserId>) }\npure Same(n: Integer): Integer rejects E check n > 0 rejects E.Bad([1]) verify \"reject\" { (0) rejects E.Bad { Value: @@Other() } } verify \"happy\" { (1) == 1 } { return n; }")]
    [InlineData("union Event { Seen(Value: List<UserId>) }\npure Same(): Integer verify \"emits\" { () == 1 emits [Event.Seen(@@Other())] } { emit Event.Seen([1]); return 1; }")]
    [InlineData("union Event { Seen(Value: List<UserId>) }\npure Same(): Integer verify \"emits\" { () == 1 emits [Event.Seen { Value: @@Other() }] } { emit Event.Seen([1]); return 1; }")]
    [InlineData("pure Same(): List<UserId> verify \"body\" { () == [1] } { return @@Other(); }")]
    [InlineData("shape Cart { Ids: List<UserId> }\npure Same(): Cart verify \"body\" { () == Cart { Ids: [1] } } { return Cart { Ids: @@Other() }; }")]
    public void PayloadInputAndBodySlots_RefuseSiblingContainers(string body)
    {
        var marked = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\nprivate pure Other(): List<OrderId> { return [1]; }\n" + body;
        var index = marked.IndexOf("@@", StringComparison.Ordinal);
        Assert.Equal([new Diagnostic(DiagnosticCodes.DeclaredTypeMismatch,
            "`Other()` cannot land at `List<UserId>`: sibling aliases `OrderId` and `UserId` never coerce to each other",
            DiagnosticSeverity.Error, new SourceLocation(marked[..index].Count(c => c == '\n') + 1, index - marked.LastIndexOf('\n', index)))],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(marked.Replace("@@", "", StringComparison.Ordinal))]).Diagnostics);
    }

    [Theory]
    [InlineData("shape Pair<T> { A: T, B: T }", "private pure Same(o: OrderId, u: UserId): Integer { let p = Pair { A: o, B: @@u }; return 1; }")]
    [InlineData("union Pair<T> { Both(A: T, B: T) }", "private pure Same(o: OrderId, u: UserId): Integer { let p = Pair.Both { A: o, B: @@u }; return 1; }")]
    [InlineData("", "private pure Same(o: OrderId, u: UserId): Integer { let p = [1].fold(o, acc => i => @@u); return 1; }")]
    [InlineData("private pure O(x: OrderId): Integer { return 1; }\nprivate pure U(x: UserId): Integer { return 1; }", "pure Same(): Integer\nverify \"one\" { () == 1 }\nverify \"both\" forall(p) { () == O(p) + U(@@p) }\n{ return 1; }")]
    public void EveryInferenceMerge_RefusesSiblingEvidence(string declarations, string body)
    {
        var marked = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\n" + declarations + "\n" + body;
        var index = marked.IndexOf("@@", StringComparison.Ordinal);
        var line = marked[..index].Count(c => c == '\n') + 1;
        var column = index - marked.LastIndexOf('\n', index);
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "sibling aliases `OrderId` and `UserId` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, new SourceLocation(line, column))],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(marked.Replace("@@", "", StringComparison.Ordinal))]).Diagnostics);
    }

    /// <summary>A <c>let</c> that two reads give sibling types takes the first read's type, so the
    /// later read is refused as a slot refuses a value of the other alias (§3.15.3).</summary>
    [Fact]
    public void ALetThatTwoReadsGiveSiblingTypes_IsRefusedAtTheLaterRead()
    {
        var marked = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\nprivate pure O(x: List<OrderId>): Integer { return 1; }\n"
            + "private pure U(x: List<UserId>): Integer { return 1; }\nprivate pure Same(): Integer { let p = []; let a = O(p); let b = U(@@p); return 1; }";
        var index = marked.IndexOf("@@", StringComparison.Ordinal);
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "`p` cannot land at `List<UserId>`: sibling aliases `OrderId` and `UserId` never coerce to each other",
            DiagnosticSeverity.Error, new SourceLocation(marked[..index].Count(c => c == '\n') + 1, index - marked.LastIndexOf('\n', index)))],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(marked.Replace("@@", "", StringComparison.Ordinal))]).Diagnostics);
    }

    public static IEnumerable<object[]> Joins()
    {
        foreach (var expression in new[] {
            "if (c) { o } else { u }",
            "match c { true => o, false => u }",
            "[o, u]",
            "Map { 1: o, 2: u }",
            "Map { \"a\": o, \"b\": u }",
            "[1].map(i => if (c) { o } else { u })",
            "[1].map(i => if (c) { o } else { u }).filter(x => true)",
            "[1].map(i => if (c) { o } else { u }).Reverse",
            "[1].map(i => if (c) { o } else { u }).add(o)",
            "[[1]].add([1].map(i => if (c) { o } else { u }))" })
        foreach (var reverse in new[] { false, true })
            yield return [expression, reverse];
    }

    [Theory]
    [MemberData(nameof(Joins))]
    public void SiblingResults_HaveNoImplicitJoin(string expression, bool reverse)
    {
        var first = reverse ? "UserId" : "OrderId";
        var second = reverse ? "OrderId" : "UserId";
        var source = $"module Probe\ntype UserId: Integer\ntype OrderId: Integer\nprivate pure Same(o: {first}, u: {second}, c: Boolean): Integer {{ let x = {expression}; return 1; }}";
        var module = TrulicParser.Parse(source);
        // `[[1]]` infers its element from its own items, so it is no target for the
        // added callback's results (§3.3.1): that join is refused like the others.
        var relative = expression.LastIndexOf("u): ", StringComparison.Ordinal);
        if (relative < 0) relative = expression.LastIndexOf("u }", StringComparison.Ordinal);
        if (relative < 0) relative = expression.LastIndexOf("u]", StringComparison.Ordinal);
        var at = source.LastIndexOf(expression, StringComparison.Ordinal) + relative;
        var column = at - source.LastIndexOf('\n', at);
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            $"sibling aliases `{first}` and `{second}` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, new SourceLocation(4, column))], SemanticAnalyzer.Analyze([module]).Diagnostics);
    }

    [Theory]
    [InlineData("List<UserId>", "[1].map(i => 1)")]
    [InlineData("List<List<UserId>>", "[1].map(i => [1])")]
    public void MappedBaseEquality_KeepsItsAliasBoundary(string type, string expression)
    {
        var line = $"private pure Same(ids: {type}): Boolean {{ return ids == {expression}; }}";
        var module = TrulicParser.Parse("module Probe\ntype UserId: Integer\n" + line);
        Assert.Equal([new Diagnostic(DiagnosticCodes.AliasBaseComparison,
            "operator `==` compares `UserId` with its base type `Integer` inside its operands — the base value has not passed `UserId`'s validation, so the comparison crosses the alias's nominal boundary",
            DiagnosticSeverity.Error, new SourceLocation(3, line.IndexOf("ids ==", StringComparison.Ordinal) + 1))
            { Help = "unwrap the contained alias values through every alias layer before comparing the containers" }],
            SemanticAnalyzer.Analyze([module]).Diagnostics);
    }

    [Theory]
    [InlineData("Cart { Ids: Other() }", "shape Cart { Ids: List<UserId> }", "Cart", "Cart { Ids: [1] }")]
    [InlineData("Holder.H(Other())", "union Holder { H(Ids: List<UserId>) }", "Holder", "Holder.H([1])")]
    [InlineData("Wrap(Other())", "private pure Wrap(xs: List<UserId>): List<UserId> { return xs; }", "List<UserId>", "[1]")]
    public void TypedSlot_RefusesSiblingContainer(string expected, string declaration, string result, string value)
    {
        var source = $"module Probe\ntype UserId: Integer\ntype OrderId: Integer\nprivate pure Other(): List<OrderId> {{ return [1]; }}\n{declaration}\npure Same(): {result}\nverify \"mixed\" {{ () == {expected} }}\n{{ return {value}; }}";
        var module = TrulicParser.Parse(source);
        var column = source.Split('\n')[6].IndexOf("Other()", StringComparison.Ordinal) + 1;
        var call = expected.StartsWith("Wrap", StringComparison.Ordinal);
        Assert.Equal([new Diagnostic(call ? DiagnosticCodes.DistinctAliasMixing : DiagnosticCodes.DeclaredTypeMismatch,
            $"`Other()` cannot land at `List<UserId>`: sibling aliases `OrderId` and `UserId` never coerce to each other",
            DiagnosticSeverity.Error, new SourceLocation(7, column))], SemanticAnalyzer.Analyze([module]).Diagnostics);
    }
}
