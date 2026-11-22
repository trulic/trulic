using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
namespace Trulic.Compiler.Tests.Analysis;
public class ResultFlowAliasComparisonTests
{
    [Fact]
    public void RouteAxis_CoversTheResultFlowOwner()
    {
        var source = File.ReadAllText(Path.Combine(Trulic.Testing.GoldenFile.RepoRoot(), "src/Trulic.Compiler/Analysis/Binding/ResultFlow.cs"));
        var covered = new Dictionary<string, string[]>
        {
            ["ExprStatement"] = ["match"], ["IfExpr"] = ["if"], ["MatchExpr"] = ["match"],
            ["TableExpr"] = ["table"], ["Block"] = ["block"], ["SomeExpr"] = ["some"],
            ["ListExpr"] = ["list"], ["CallExpr"] = ["repeat"], ["LambdaExpr"] = ["map", "map-direct", "fixed-add-map", "filter", "reverse", "mapped-add"],
            ["MemberAccessExpr"] = ["add-receiver", "add-item", "add-fixed"], ["QualifiedIdentifierExpr"] = ["nested-map"],
        };
        var actual = typeof(AstNode).Assembly.GetTypes().Where(type => !type.IsAbstract && typeof(AstNode).IsAssignableFrom(type)
            && System.Text.RegularExpressions.Regex.IsMatch(source, @"\b" + type.Name + @"\b")).Select(type => type.Name).OrderBy(name => name);
        Assert.Equal(covered.Keys.OrderBy(name => name), actual);
        Assert.Equal(covered.Values.SelectMany(routes => routes).Append("leaf").Distinct().OrderBy(route => route),
            Testing.AliasResultFlowCases.Routes.OrderBy(route => route));

    }

    [Fact]
    public void MappedBuilderComparison_UsesItsBoundElements()
    {
        var source = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\nprivate pure Same(u: UserId, o: Option<List<OrderId>>): Boolean { return Some([1].map(i => u)) == o; }";
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "operator `==` mixes distinct constrained aliases `UserId` and `OrderId` inside its operands — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
            DiagnosticSeverity.Error, new SourceLocation(4, 74))
            { Help = "unwrap the contained alias chains to their raw bases before comparing the containers" }],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    public static IEnumerable<object[]> Routes()
    {
        foreach (var route in Testing.AliasResultFlowCases.Routes)
        foreach (var tier in new[] { "concrete", "forall" })
        foreach (var imported in new[] { false, true })
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
        foreach (var branchReverse in new[] { false, true })
            yield return [route, tier, imported, reverse, op, branchReverse];
    }
    [Theory]
    [MemberData(nameof(Routes))]
    public void EveryResultFlowRoute_RefusesSiblingContainers(string route, string tier, bool imported, bool reverse, string op, bool branchReverse)
    {
        var first = reverse ? "OrderId" : "UserId";
        var second = reverse ? "UserId" : "OrderId";
        var (type, expected, literal) = Testing.AliasResultFlowCases.Wrap(route, $"List<{first}>",
            tier == "concrete" ? "Other()" : "b", tier == "concrete" ? "Valid()" : "v",
            tier == "concrete" ? "Flag()" : "flag", "[1]", branchReverse);
        var code = tier == "concrete"
            ? $"pure Same(): {type}\nverify \"mixed\" {{ () {op} {expected} }}\n{{ return {literal}; }}"
            : $"pure Same(a: {type}, b: List<{second}>, v: List<{first}>, flag: Boolean): {type}\nverify \"happy\" {{ (a: {literal}, b: [1], v: [1], flag: true) == {literal} }}\nverify \"mixed\" forall(a, b, v, flag) {{ (a, b, v, flag) {op} {expected} }}\n{{ return a; }}";
        const string aliases = "type UserId: Integer\ntype OrderId: Integer";
        var source = $"module Probe\n{(imported ? "import Ids" : aliases)}\nenum Pick {{ A, B, C }}\nprivate pure Flag(): Boolean {{ return true; }}\nprivate pure Base(): List<Integer> {{ return [1]; }}\nprivate pure Other(): List<{second}> {{ return [1]; }}\nprivate pure Valid(): List<{first}> {{ return [1]; }}\n{code}";
        var module = TrulicParser.Parse(source);
        module = Testing.AliasResultFlowCases.ApplyRoute(module, route);
        var modules = imported ? new[] { TrulicParser.Parse("module Ids\n" + aliases), module } : new[] { module };
        var fn = module.Declarations.OfType<FunctionDecl>().Last();
        var location = tier == "concrete" ? fn.VerifyBlocks.Single().Assertions.Single().Location : fn.ForallBlocks.Single().Assertions.Single().Location;
        if (route is "table" or "add-fixed" or "map-direct" or "if" or "match" or "some" or "list" or "repeat" or "add-receiver" or "add-item" or "map" or "nested-map")
        {
            var operand = tier == "concrete" ? "Other()" : "b";
            var start = source.IndexOf(expected, StringComparison.Ordinal);
            var index = start + (route == "table" ? expected.IndexOf("=> ", StringComparison.Ordinal) + 3 : expected.IndexOf(operand, StringComparison.Ordinal));
            Assert.Equal([new Diagnostic(DiagnosticCodes.DeclaredTypeMismatch,
                $"`{operand}` cannot land at `List<{first}>`: sibling aliases `{second}` and `{first}` never coerce to each other",
                DiagnosticSeverity.Error, new SourceLocation(source[..index].Count(c => c == '\n') + 1, index - source.LastIndexOf('\n', index)))],
                SemanticAnalyzer.Analyze(modules).Diagnostics);
            return;
        }
        if (route == "fixed-add-map")
        {
            if (tier == "concrete")
            {
                Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics);
                return;
            }
            Assert.Equal([new Diagnostic(DiagnosticCodes.AliasBaseComparison,
                $"operator `{op}` compares `{first}` with its base type `Integer` inside its operands — the base value has not passed `{first}`'s validation, so the comparison crosses the alias's nominal boundary",
                DiagnosticSeverity.Error, location)
                { Help = "unwrap the contained alias values through every alias layer before comparing the containers" }], SemanticAnalyzer.Analyze(modules).Diagnostics);
            return;
        }
        if (route is not ("leaf" or "block" or "table" or "add-fixed" or "map-direct"))
        {
            var x = branchReverse ? (tier == "concrete" ? "Valid()" : "v") : (tier == "concrete" ? "Other()" : "b");
            var y = branchReverse ? (tier == "concrete" ? "Other()" : "b") : (tier == "concrete" ? "Valid()" : "v");
            var start = source.IndexOf(expected, StringComparison.Ordinal);
            var index = start + expected.IndexOf(y, expected.IndexOf(x, StringComparison.Ordinal) + x.Length, StringComparison.Ordinal)
                - (route == "add-receiver" ? 1 : 0);
            Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
                $"sibling aliases `{(branchReverse ? first : second)}` and `{(branchReverse ? second : first)}` have no common type; widen each source with a base-annotated `let` before joining them",
                DiagnosticSeverity.Error, new SourceLocation(source[..index].Count(c => c == '\n') + 1, index - source.LastIndexOf('\n', index)))],
                SemanticAnalyzer.Analyze(modules).Diagnostics);
            return;
        }
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            $"operator `{op}` mixes distinct constrained aliases `{first}` and `{second}` inside its operands — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
            DiagnosticSeverity.Error, location)
            { Help = "unwrap the contained alias chains to their raw bases before comparing the containers" }], SemanticAnalyzer.Analyze(modules).Diagnostics);
    }
    [Theory]
    [InlineData("add")]
    [InlineData("map")]
    public void ResultFlowExpectation_RefusesSiblingContainer(string route)
    {
        var expected = route == "add"
            ? "(if (true) { [Other()] } else { [Valid()] }).add(Valid())"
            : "[1].map(i => if (true) { Other() } else { Valid() })";
        var module = TrulicParser.Parse($$"""
            module Probe
            type UserId: Integer
            type OrderId: Integer
            private pure Other(): List<OrderId> { return [1]; }
            private pure Valid(): List<UserId> { return [1]; }
            pure Same(): List<List<UserId>>
            verify "mixed" { () == {{expected}} }
            { return {{(route == "add" ? "[[1], [1]]" : "[[1]]")}}; }
            """);
        var text = $"verify \"mixed\" {{ () == {expected} }}";
        if (route is "map" or "add")
        {
            Assert.Equal([new Diagnostic(DiagnosticCodes.DeclaredTypeMismatch,
                "`Other()` cannot land at `List<UserId>`: sibling aliases `OrderId` and `UserId` never coerce to each other",
                DiagnosticSeverity.Error, new SourceLocation(7, text.IndexOf("Other()", StringComparison.Ordinal) + 1))], SemanticAnalyzer.Analyze([module]).Diagnostics);
            return;
        }
        var column = text.IndexOf(route == "add" ? "[Valid()]" : "Valid()", StringComparison.Ordinal) + 1;
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "sibling aliases `OrderId` and `UserId` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, new SourceLocation(7, column))], SemanticAnalyzer.Analyze([module]).Diagnostics);
    }
}
