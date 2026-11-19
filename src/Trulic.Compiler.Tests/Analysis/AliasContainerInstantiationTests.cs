using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class AliasContainerInstantiationTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (var container in new[] { "Result<{0}, String>", "Result<String, {0}>", "List<{0}>", "Option<{0}>", "Map<String, {0}>", "Map<{0}, String>", "Map<String, List<{0}>>", "List<Option<{0}>>" })
        foreach (var relation in new[] { "base", "sibling", "raw", "same", "chain-down", "chain-up", "numeric", "unwrap-base", "unwrap-chain", "unwrap-numeric" })
        foreach (var position in new[] { "direct", "some", "literal", "stored", "mixed" })
        foreach (var route in new[] { "local", "direct", "hidden", "transitive" })
        foreach (var chain in new[] { false, true })
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
            yield return [container, relation, position, route, chain, reverse, op];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ComparisonNamesTheActualBoundary(string container, string relation, string position, string route, bool chain, bool reverse, string op)
    {
        string Wrap(string element) => string.Format(System.Globalization.CultureInfo.InvariantCulture, container, element);
        var result = container.StartsWith("Result", StringComparison.Ordinal);
        var numeric = relation.Contains("numeric", StringComparison.Ordinal);
        var baseElement = numeric ? "Integer" : relation == "chain-up" ? "SubUserId" : "UserId";
        var otherElement = relation switch { "sibling" => "OrderId", "raw" => "Integer", "chain-down" or "unwrap-chain" => "SubUserId", "numeric" or "unwrap-numeric" => "Decimal", _ => "UserId" };
        var baseType = Wrap(baseElement);
        var otherType = relation == "same" ? "Users" : Wrap(otherElement);
        var unwrap = relation.StartsWith("unwrap-", StringComparison.Ordinal);
        var unwrapped = chain ? "value.Value.Value" : "value.Value";
        var left = unwrap ? (chain ? "p.Users.Value.Value" : "p.Users.Value") : "p.Users";
        if (result && unwrap) left = $"p.Users.map(value => {unwrapped})";
        var right = "p.Others";
        (left, right) = position switch
        {
            "some" => ($"Some({left})", $"Some({right})"),
            "literal" => ($"[{left}]", $"[{right}]"),
            "stored" => (unwrap && result ? $"p.Left.map(values => values.map(value => {unwrapped}))" : unwrap ? $"p.Left.map(value => {unwrapped})" : "p.Left", "p.Right"),
            "mixed" => (unwrap && result ? $"p.Left.map(values => values.map(value => {unwrapped}))" : unwrap ? $"p.Left.map(value => {unwrapped})" : "p.Left", $"[{right}]"),
            _ => (left, right),
        };
        var expression = reverse ? $"{right} {op} {left}" : $"{left} {op} {right}";
        var literal = container switch
        {
            "Result<{0}, String>" => "[]",
            "Result<String, {0}>" => "[]",
            "List<{0}>" => "[1]",
            "Option<{0}>" => "Some(1)",
            "Map<String, {0}>" => "Map { \"key\": 1 }",
            "Map<{0}, String>" => "Map { 1: \"key\" }",
            "Map<String, List<{0}>>" => "Map { \"key\": [1] }",
            _ => "[Some(1)]",
        };
        var pair = $"Pair {{ Users: {literal}, Others: {literal}, Left: [{literal}], Right: [{literal}] }}";
        var coreSource = $$"""
            module Core.Ids
            type UserId: Integer
            type SubUserId: UserId
            type OrderId: Integer
            type Inner: {{baseType}}
            type Users: {{(chain ? "Inner" : baseType)}}
            shape Pair {
                Users: {{(result ? "List<Users>" : "Users")}}
                Others: {{(result ? "List<" + otherType + ">" : otherType)}}
                Left: List<{{(result ? "List<Users>" : "Users")}}>
                Right: List<{{(result ? "List<" + otherType + ">" : otherType)}}>
            }
            pure Data(): Pair
            verify "data" { () == {{pair}} }
            { return {{pair}}; }
            """;
        var function = $$"""
            pure Equal(): Boolean
            verify "equal" { () == {{(op == "==" ? "true" : "false")}} }
            { let p = {{(route == "transitive" ? "Load" : "Data")}}(); return {{expression}}; }
            """;
        var core = TrulicParser.Parse(coreSource + (route == "local" ? "\n" + function : ""));
        var consumer = route == "local" ? core : TrulicParser.Parse("module Consumer\nimport " + (route == "transitive" ? "Bridge" : route == "hidden" ? "Core.Ids { Data }" : "Core.Ids") + "\n" + function);
        ModuleDecl[] modules = route switch
        {
            "local" => [core],
            "transitive" => [core, TrulicParser.Parse("module Bridge\nimport Core.Ids\npure Load(): Pair verify \"load\" { () == Data() } { return Data(); }"), consumer],
            _ => [core, consumer],
        };
        var diagnostics = SemanticAnalyzer.Analyze(modules).Diagnostics;
        if (relation == "same" || unwrap)
        {
            Assert.Empty(diagnostics);
            return;
        }
        var comparison = Assert.IsType<BinaryExpr>(Assert.IsType<ReturnStatement>(consumer.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Equal").Body!.Statements[^1]).Value);
        var prefix = route is "hidden" or "transitive" ? "Core.Ids." : "";
        var elementClash = relation is "sibling" or "raw";
        var inside = result || position != "direct" || elementClash;
        var alias = prefix + (elementClash ? "UserId" : "Users");
        var raw = elementClash ? "Integer" : Wrap(numeric ? "Decimal" : prefix + otherElement);
        var onChain = elementClash || relation == "base";
        var where = inside ? " inside its operands" : "";
        var first = prefix + (reverse ? "OrderId" : "UserId");
        var second = prefix + (reverse ? "UserId" : "OrderId");
        var expected = relation == "sibling"
            ? new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
                $"operator `{op}` mixes distinct constrained aliases `{first}` and `{second}` inside its operands — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
                DiagnosticSeverity.Error, comparison.Location)
                { Help = "unwrap the contained alias chains to their raw bases before comparing the containers" }
            : new Diagnostic(DiagnosticCodes.AliasBaseComparison,
                $"operator `{op}` compares `{alias}` with {(onChain ? "its base type " : "")}`{raw}`{where} — the base {(inside ? "value" : "operand")} has not passed `{alias}`'s validation, so the comparison crosses the alias's nominal boundary",
                DiagnosticSeverity.Error, comparison.Location)
                { Help = inside ? "unwrap the contained alias values through every alias layer before comparing the containers" : "unwrap every layer of the container alias before comparing the containers" };
        Assert.Equal([expected], diagnostics);
    }

    [Theory]
    [InlineData("Integer", "Decimal")]
    [InlineData("UserId", "String")]
    public void DifferentInstantiation_NamesTheOtherOperand(string element, string other)
    {
        var module = TrulicParser.Parse($$"""
            module Wording
            type UserId: Integer
            type Users: List<{{element}}>
            pure Equal(a: Users, b: List<{{other}}>): Boolean { return a == b; }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var location = ((ReturnStatement)module.Declarations.OfType<FunctionDecl>().Single().Body!.Statements.Single()).Value.Location;
        Assert.Equal([new Diagnostic(DiagnosticCodes.AliasBaseComparison,
            $"operator `==` compares `Users` with `List<{other}>` — the base operand has not passed `Users`'s validation, so the comparison crosses the alias's nominal boundary",
            DiagnosticSeverity.Error, location)
            { Help = "unwrap every layer of the container alias before comparing the containers" }],
            AliasMixingAnalyzer.Analyze(module, [module], symbols));
    }

    [Theory]
    [InlineData("List", "[1]")]
    [InlineData("Option", "Some(1)")]
    public void ForallRow_KeepsTheOuterContainerBoundary(string container, string literal)
    {
        var module = TrulicParser.Parse($$"""
            module Claim
            type UserId: Integer
            type SubUserId: UserId
            type Users: {{container}}<UserId>
            pure Identity(users: Users): Users
            verify "identity" { ({{literal}}) == {{literal}} }
            verify "boundary" forall (u: Users, o: {{container}}<SubUserId>) { (u) == o }
            { return users; }
            """);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var location = Assert.Single(Assert.Single(function.ForallBlocks).Assertions).Location;
        Assert.Equal([new Diagnostic(DiagnosticCodes.AliasBaseComparison,
            $"operator `==` compares `Users` with `{container}<SubUserId>` — the base operand has not passed `Users`'s validation, so the comparison crosses the alias's nominal boundary",
            DiagnosticSeverity.Error, location)
            { Help = "unwrap every layer of the container alias before comparing the containers" }],
            SemanticAnalyzer.Analyze([module]).Diagnostics);
    }

    public static IEnumerable<object[]> DeepResultCases()
    {
        foreach (var depth in new[] { 32, 33 })
        foreach (var callable in new[] { false, true })
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
            yield return [depth, callable, reverse, op];
    }

    [Theory]
    [MemberData(nameof(DeepResultCases))]
    public void DeepResultExactBase_KeepsTheFullChainRefusal(int depth, bool callable, bool reverse, string op)
    {
        static string Name(int index) => "R" + index.ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
        var aliases = "type R01: Result<UserId, String>\n" + string.Join("\n",
            Enumerable.Range(2, depth - 1).Select(index => $"type {Name(index)}: {Name(index - 1)}"));
        var expression = callable
            ? reverse ? $"y {op} x" : $"x {op} y"
            : reverse ? $"b {op} a" : $"a {op} b";
        var function = callable
            ? $$"""
                pure Equal(a: Option<{{Name(depth)}}>, b: Option<Result<UserId, String>>): Boolean
                verify "both none" { (a: None, b: None) == true }
                {
                    return match a {
                        None => true
                        Some(x) => match b {
                            None => false
                            Some(y) => {{expression}}
                        }
                    };
                }
                """
            : $"private pure Equal(a: {Name(depth)}, b: Result<UserId, String>): Boolean {{ return {expression}; }}";
        var source = "module Depth\ntype UserId: Integer\n" + aliases + "\n" + function;
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, text => text.Contains(expression, StringComparison.Ordinal));
        Assert.Equal([new Diagnostic(DiagnosticCodes.AliasBaseComparison,
            $"operator `{op}` compares `{Name(depth)}` with its base type `Result<UserId, String>` — the base operand has not passed `{Name(depth)}`'s validation, so the comparison crosses the alias's nominal boundary",
            DiagnosticSeverity.Error, new SourceLocation(line + 1, lines[line].IndexOf(expression, StringComparison.Ordinal) + 1))
            { Help = "unwrap every layer of the container alias before comparing the containers" }],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(40)]
    public void KnownContainerBase_DoesNotDependOnChainMembershipLimit(int depth)
    {
        var aliases = "type Users0: List<UserId>\n" + string.Join("\n",
            Enumerable.Range(1, depth - 1).Select(i => $"type Users{i}: Users{i - 1}"));
        var module = TrulicParser.Parse($$"""
            module Deep
            type UserId: Integer
            type SubUserId: UserId
            {{aliases}}
            pure Equal(users: Users{{depth - 1}}, others: List<SubUserId>): Boolean
            verify "equal" { (users: [1], others: [1]) == true }
            { return users == others; }
            """);
        var comparison = Assert.IsType<BinaryExpr>(Assert.IsType<ReturnStatement>(
            Assert.Single(Assert.Single(module.Declarations.OfType<FunctionDecl>()).Body!.Statements)).Value);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        Assert.Equal([new Diagnostic(DiagnosticCodes.AliasBaseComparison,
            $"operator `==` compares `Users{depth - 1}` with `List<SubUserId>` — the base operand has not passed `Users{depth - 1}`'s validation, so the comparison crosses the alias's nominal boundary",
            DiagnosticSeverity.Error, comparison.Location)
            { Help = "unwrap every layer of the container alias before comparing the containers" }],
            AliasMixingAnalyzer.Analyze(module, [module], symbols));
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
