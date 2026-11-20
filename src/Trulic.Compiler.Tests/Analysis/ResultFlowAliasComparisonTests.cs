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
            ["ListExpr"] = ["list"], ["CallExpr"] = ["repeat"], ["LambdaExpr"] = ["map", "map-direct"],
            ["MemberAccessExpr"] = ["add-receiver", "add-item", "add-fixed"], ["QualifiedIdentifierExpr"] = ["nested-map"],
        };
        var actual = typeof(AstNode).Assembly.GetTypes().Where(type => !type.IsAbstract && typeof(AstNode).IsAssignableFrom(type)
            && System.Text.RegularExpressions.Regex.IsMatch(source, @"\b" + type.Name + @"\b")).Select(type => type.Name).OrderBy(name => name);
        Assert.Equal(covered.Keys.OrderBy(name => name), actual);
        Assert.Equal(covered.Values.SelectMany(routes => routes).Append("leaf").Distinct().OrderBy(route => route),
            Testing.AliasResultFlowCases.Routes.OrderBy(route => route));
        var parts = source[source.IndexOf("public static IReadOnlyList<Part>? Parts", StringComparison.Ordinal)..source.IndexOf("public static bool BranchesBelow", StringComparison.Ordinal)];
        var calls = System.Text.RegularExpressions.Regex.Matches(parts, @"([A-Za-z_][\w.]*)\(")
            .Select(match => match.Groups[1].Value).Where(name => name != "if").Distinct().OrderBy(name => name);
        Assert.Equal(new[] { "Branches", "BranchesBelow", "ElementCallbackBody", "Leaves", "ListBuilders.AddedTo", "ListBuilders.IsRepeat", "literal.Elements.Select", "Part", "Parts", "Select", "ToList" }, calls);
    }

    [Fact]
    public void MappedBuilderComparison_NamesTheListValue()
    {
        var source = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\nprivate pure Same(u: UserId, o: Option<List<OrderId>>): Boolean { return Some([1].map(i => u)) == o; }";
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "operator `==` converts `UserId` to `OrderId` inside its operands, because the list value takes the type of the other operand "
                + (char)0x2014 + " distinct constrained aliases never coerce to each other",
            DiagnosticSeverity.Error, new SourceLocation(4, 74))
            { Help = "use a value of the expected alias, or unwrap every source alias layer and revalidate the source value for that alias" }],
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
        var module = TrulicParser.Parse($"module Probe\n{(imported ? "import Ids" : aliases)}\nenum Pick {{ A, B, C }}\nprivate pure Flag(): Boolean {{ return true; }}\nprivate pure Base(): List<Integer> {{ return [1]; }}\nprivate pure Other(): List<{second}> {{ return [1]; }}\nprivate pure Valid(): List<{first}> {{ return [1]; }}\n{code}");
        module = Testing.AliasResultFlowCases.ApplyRoute(module, route);
        var modules = imported ? new[] { TrulicParser.Parse("module Ids\n" + aliases), module } : new[] { module };
        var fn = module.Declarations.OfType<FunctionDecl>().Last();
        var location = tier == "concrete" ? fn.VerifyBlocks.Single().Assertions.Single().Location : fn.ForallBlocks.Single().Assertions.Single().Location;
        if (route == "add-item")
        {
            var operand = tier == "concrete" ? "Other()" : "b";
            var assertion = tier == "concrete" ? $"verify \"mixed\" {{ () {op} {expected} }}"
                : $"verify \"mixed\" forall(a, b, v, flag) {{ (a, b, v, flag) {op} {expected} }}";
            var offset = assertion.LastIndexOf("{ " + operand + " }", StringComparison.Ordinal) + 2;
            Assert.Equal([new Diagnostic(DiagnosticCodes.IntrinsicArgumentType,
                $"`add` on a value of type `List` takes an element of type `List<{first}>`, and the result `{operand}` of its argument has type `List<{second}>`.",
                DiagnosticSeverity.Error, new SourceLocation(location.Line, offset + 1)) { Length = operand.Length }], SemanticAnalyzer.Analyze(modules).Diagnostics);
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
        var location = module.Declarations.OfType<FunctionDecl>().Last().VerifyBlocks.Single().Assertions.Single().Location;
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "operator `==` mixes distinct constrained aliases `UserId` and `OrderId` inside its operands — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
            DiagnosticSeverity.Error, location)
            { Help = "unwrap the contained alias chains to their raw bases before comparing the containers" }],
            SemanticAnalyzer.Analyze([module]).Diagnostics);
    }
}
