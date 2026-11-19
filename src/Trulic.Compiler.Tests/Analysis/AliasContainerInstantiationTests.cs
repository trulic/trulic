using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class AliasContainerInstantiationTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (var container in new[] { "List<{0}>", "Option<{0}>", "Map<String, {0}>", "Map<{0}, String>", "Map<String, List<{0}>>", "List<Option<{0}>>", "Some" })
        foreach (var relation in new[] { "base", "sibling", "raw", "same", "unwrap-base", "unwrap-sibling", "unwrap-raw" })
        foreach (var chain in new[] { false, true })
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
            yield return [container, relation, chain, reverse, op];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ComparisonNamesTheActualBoundary(string container, string relation, bool chain, bool reverse, string op)
    {
        var some = container == "Some";
        if (some) container = "List<{0}>";
        var baseType = string.Format(System.Globalization.CultureInfo.InvariantCulture, container, "UserId");
        var element = relation.EndsWith("sibling", StringComparison.Ordinal) ? "OrderId" : relation.EndsWith("raw", StringComparison.Ordinal) ? "Integer" : "UserId";
        var otherType = relation == "same" ? "Users" : string.Format(System.Globalization.CultureInfo.InvariantCulture, container, element);
        var lhs = relation.StartsWith("unwrap-", StringComparison.Ordinal) ? (chain ? "users.Value.Value" : "users.Value") : "users";
        var left = some ? $"Some({lhs})" : lhs;
        var right = some ? "Some(others)" : "others";
        var expression = reverse ? $"{right} {op} {left}" : $"{left} {op} {right}";
        var literal = container switch { "List<{0}>" => "[1]", "Option<{0}>" => "Some(1)", "Map<String, {0}>" => "Map { \"key\": 1 }", "Map<{0}, String>" => "Map { 1: \"key\" }", "Map<String, List<{0}>>" => "Map { \"key\": [1] }", _ => "[Some(1)]" };
        var module = TrulicParser.Parse($$"""
            module ContainerProbe
            type UserId: Integer
            type OrderId: Integer
            type Inner: {{baseType}}
            type Users: {{(chain ? "Inner" : baseType)}}
            pure Equal(users: Users, others: {{otherType}}): Boolean
            verify "equal" { (users: {{literal}}, others: {{literal}}) == {{(op == "==" ? "true" : "false")}} }
            { return {{expression}}; }
            """);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        if (relation is "same" or "unwrap-base")
        {
            Assert.Empty(diagnostics);
            return;
        }
        var comparison = Assert.IsType<BinaryExpr>(Assert.IsType<ReturnStatement>(Assert.Single(Assert.Single(module.Declarations.OfType<FunctionDecl>()).Body!.Statements)).Value);
        var sibling = element == "OrderId";
        var inside = relation != "base" || some;
        var alias = relation != "base" ? "UserId" : "Users";
        var raw = relation != "base" ? "Integer" : baseType;
        var where = inside ? " inside its operands" : "";
        var first = reverse ? "OrderId" : "UserId";
        var second = reverse ? "UserId" : "OrderId";
        var expected = sibling
            ? new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
                $"operator `{op}` mixes distinct constrained aliases `{first}` and `{second}` inside its operands — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
                DiagnosticSeverity.Error, comparison.Location)
                { Help = "unwrap both operands explicitly (`.Value`) if the underlying values are really meant to be compared" }
            : new Diagnostic(DiagnosticCodes.AliasBaseComparison,
                $"operator `{op}` compares `{alias}` with its base type `{raw}`{where} — the base {(inside ? "value" : "operand")} has not passed `{alias}`'s validation, so the comparison crosses the alias's nominal boundary",
                DiagnosticSeverity.Error, comparison.Location)
                { Help = $"unwrap the alias explicitly (`.Value`) to compare raw `{raw}` values, or widen it first through a `{raw}`-annotated `let`" };
        Assert.Equal([expected], diagnostics);
    }

    [Theory]
    [InlineData("List<{0}>")]
    [InlineData("Map<String, List<{0}>>")]
    public void ChainMembershipIncludesEveryArgument(string container)
    {
        var module = TrulicParser.Parse($$"""
            module Chain
            type UserId: Integer
            type OrderId: Integer
            type Users: {{string.Format(System.Globalization.CultureInfo.InvariantCulture, container, "UserId")}}
            type MoreUsers: Users
            shape Types {
                Same: {{string.Format(System.Globalization.CultureInfo.InvariantCulture, container, "UserId")}}
                Sibling: {{string.Format(System.Globalization.CultureInfo.InvariantCulture, container, "OrderId")}}
                Raw: {{string.Format(System.Globalization.CultureInfo.InvariantCulture, container, "Integer")}}
            }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var candidates = Assert.Single(module.Declarations.OfType<ShapeDecl>()).Fields.Select(f => analysis.BindType(f.Type)!).ToArray();
        foreach (var name in new[] { "Users", "MoreUsers" })
            Assert.Equal(new[] { true, false, false }, candidates.Select(t => analysis.AliasChainContains(analysis.BindTypeName(name)!, t)));
    }
}
