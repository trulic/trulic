using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class BranchingAliasComparisonTests
{
    [Theory]
    [InlineData(false, "==")]
    [InlineData(true, "==")]
    [InlineData(false, "!=")]
    [InlineData(true, "!=")]
    public void ScalarBranch_RefusesTheSiblingJoin(bool reverse, string op)
    {
        var x = reverse ? "Valid()" : "Other()";
        var y = reverse ? "Other()" : "Valid()";
        var source = $"module Claim\ntype UserId: Integer\ntype OrderId: Integer\nprivate pure Flag(): Boolean {{ return true; }}\nprivate pure Other(): OrderId {{ return 1; }}\nprivate pure Valid(): UserId {{ return 1; }}\npure Same(): UserId\nverify \"mixed\" {{ () {op} if (Flag()) {{ {x} }} else {{ {y} }} }}\n{{ return 1; }}";
        var line = source.Split('\n')[7];
        Assert.Equal([new Diagnostic(DiagnosticCodes.DeclaredTypeMismatch,
            "`Other()` is `OrderId`, and this slot is `UserId`: an alias converts to its base, never to another alias",
            DiagnosticSeverity.Error, new SourceLocation(8, line.IndexOf("Other()", StringComparison.Ordinal) + 1))],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    public static IEnumerable<object[]> BuilderCases()
    {
        foreach (var shape in new[] { "list", "option", "nested", "some-list", "repeat", "map-key", "map-value" })
        foreach (var imported in new[] { false, true })
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
            yield return [shape, imported, reverse, op];
    }

    [Theory]
    [MemberData(nameof(BuilderCases))]
    public void BuilderElement_HasOnlyTheSlotDiagnostic(string shape, bool imported, bool reverse, string op)
    {
        var first = reverse ? "OrderId" : "UserId";
        var second = reverse ? "UserId" : "OrderId";
        var (type, value, expected) = shape switch
        {
            "option" => ($"Option<{first}>", "Some(1)", "Some(Other())"),
            "nested" => ($"List<List<{first}>>", "[[1]]", "[[Other()]]"),
            "some-list" => ($"Option<List<{first}>>", "Some([1])", "Some([Other()])"),
            "repeat" => ($"List<{first}>", "[1]", "List.Repeat(Other(), 1)"),
            "map-key" => ($"Map<{first}, String>", "Map { 1: \"a\" }", $"Map<{first}, String> {{ Other(): \"a\" }}"),
            "map-value" => ($"Map<String, {first}>", "Map { \"a\": 1 }", "Map { \"a\": Other() }"),
            _ => ($"List<{first}>", "[1]", "[Other()]"),
        };
        const string aliases = "type UserId: Integer\ntype OrderId: Integer";
        var source = $"module Claim\n{(imported ? "import Ids" : aliases)}\nprivate pure Other(): {second} {{ return 1; }}\npure Same(): {type}\nverify \"mixed\" {{ () {op} {expected} }}\n{{ return {value}; }}";
        var module = TrulicParser.Parse(source);
        var modules = imported ? new[] { TrulicParser.Parse("module Ids\n" + aliases), module } : new[] { module };
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, text => text.StartsWith("verify", StringComparison.Ordinal));
        Assert.Equal([new Diagnostic(DiagnosticCodes.DeclaredTypeMismatch,
            $"`Other()` is `{second}`, and this slot is `{first}`: an alias converts to its base, never to another alias",
            DiagnosticSeverity.Error, new SourceLocation(line + 1, lines[line].IndexOf("Other()", StringComparison.Ordinal) + 1))],
            SemanticAnalyzer.Analyze(modules).Diagnostics);
    }

    public static IEnumerable<object[]> BranchCases()
    {
        foreach (var container in new[] { "List<{0}>", "Option<{0}>", "Map<{0}, String>", "Map<String, {0}>", "List<Result<{0}, String>>", "List<Result<String, {0}>>", "List<Option<{0}>>", "Option<Map<String, List<{0}>>>" })
        foreach (var branch in new[] { "if", "nested-if", "match", "table" })
        foreach (var tier in new[] { "concrete", "forall", "body" })
        foreach (var imported in new[] { false, true })
        foreach (var reverse in new[] { false, true })
        foreach (var branchReverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
        foreach (var operandReverse in new[] { false, true })
        {
            // A concrete expectation binds no name that can be a table input.
            if (branch == "table" && tier == "concrete") continue;
            yield return [container, branch, tier, imported, reverse, branchReverse, op, operandReverse];
        }
    }

    [Theory]
    [InlineData("Option<List<UserId>>", "Some({0})", "Some([1])")]
    [InlineData("List<List<UserId>>", "[{0}]", "[[1]]")]
    [InlineData("List<List<UserId>>", "List.Repeat({0}, 1)", "[[1]]")]
    public void BuilderHeldBranch_RefusesATypedSiblingContainer(string target, string builder, string literal)
    {
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
        {
            var x = reverse ? "Valid()" : "Other()";
            var y = reverse ? "Other()" : "Valid()";
            var expected = string.Format(System.Globalization.CultureInfo.InvariantCulture, builder, $"if (Flag()) {{ {x} }} else {{ {y} }}");
            var module = TrulicParser.Parse($$"""
                module Claim
                type UserId: Integer
                type OrderId: Integer
                private pure Flag(): Boolean { return true; }
                private pure Other(): List<OrderId> { return [1]; }
                private pure Valid(): List<UserId> { return [1]; }
                pure Same(): {{target}}
                verify "mixed" { () {{op}} {{expected}} }
                { return {{literal}}; }
                """);
            var line = $"verify \"mixed\" {{ () {op} {expected} }}";
            var row = module.Declarations.OfType<FunctionDecl>().Last().VerifyBlocks.Single().Assertions.Single();
            Assert.Equal([new Diagnostic(DiagnosticCodes.DeclaredTypeMismatch,
                "`Other()` cannot land at `List<UserId>`: sibling aliases `OrderId` and `UserId` never coerce to each other",
                DiagnosticSeverity.Error, new SourceLocation(row.Location.Line, line.IndexOf("Other()", StringComparison.Ordinal) + 1))], SemanticAnalyzer.Analyze([module]).Diagnostics);
        }
    }

    [Theory]
    [MemberData(nameof(BranchCases))]
    public void BranchResults_KeepTheirSiblingIdentity(string container, string branch, string tier, bool imported, bool reverse, bool branchReverse, string op, bool operandReverse)
    {
        var first = reverse ? "OrderId" : "UserId";
        var second = reverse ? "UserId" : "OrderId";
        string Wrap(string name) => string.Format(System.Globalization.CultureInfo.InvariantCulture, container, name);
        var literal = container switch
        {
            "Option<{0}>" => "Some(1)",
            "Map<{0}, String>" => "Map { 1: \"a\" }",
            "Map<String, {0}>" => "Map { \"a\": 1 }",
            "List<Option<{0}>>" => "[Some(1)]",
            "Option<Map<String, List<{0}>>>" => "Some(Map { \"a\": [1] })",
            _ when container.Contains("Result", StringComparison.Ordinal) => "[]",
            _ => "[1]",
        };
        var other = tier == "concrete" ? "Other()" : "b";
        var valid = tier == "concrete" ? "Valid()" : "a";
        var x = branchReverse ? valid : other;
        var y = branchReverse ? other : valid;
        var flag = tier == "concrete" ? "Flag()" : "flag";
        var expected = branch switch
        {
            "nested-if" => $"if ({flag}) {{ if ({flag}) {{ {x} }} else {{ {valid} }} }} else {{ {y} }}",
            "match" => $"match Pick.A {{ A => {x}, B => {valid}, C => {y} }}",
            "table" => $"table({flag}) {{ (true) => {x}\n(false) => {y} }}",
            _ => $"if ({flag}) {{ {x} }} else {{ {y} }}",
        };
        var code = tier switch
        {
            "concrete" => $"pure Same(): {Wrap(first)}\nverify \"mixed\" {{ () {op} {expected} }}\n{{ return {literal}; }}",
            "forall" => $"pure Same(a: {Wrap(first)}, b: {Wrap(second)}, flag: Boolean): {Wrap(first)}\nverify \"happy\" {{ (a: {literal}, b: {literal}, flag: true) == {literal} }}\nverify \"mixed\" forall(a, b, flag) {{ (a, b, flag) {op} {expected} }}\n{{ return a; }}",
            _ => $"private pure Same(a: {Wrap(first)}, b: {Wrap(second)}, flag: Boolean): Boolean {{ return {(operandReverse ? $"a {op} ({expected})" : $"({expected}) {op} a")}; }}",
        };
        const string aliases = "type UserId: Integer\ntype OrderId: Integer";
        var source = $"module Claim\n{(imported ? "import Ids" : aliases)}\nenum Pick {{ A, B, C }}\nprivate pure Flag(): Boolean {{ return true; }}\nprivate pure Other(): {Wrap(second)} {{ return {literal}; }}\nprivate pure Valid(): {Wrap(first)} {{ return {literal}; }}\n{code}";
        var module = TrulicParser.Parse(source);
        var modules = imported ? new[] { TrulicParser.Parse("module Ids\n" + aliases), module } : new[] { module };
        var fn = module.Declarations.OfType<FunctionDecl>().Last();
        var location = tier switch
        {
            "concrete" => fn.VerifyBlocks.Single().Assertions.Single().Location,
            "forall" => fn.ForallBlocks.Single().Assertions.Single().Location,
            _ => ((ReturnStatement)fn.Body!.Statements.Single()).Value.Location,
        };
        var expressionStart = source.IndexOf(expected, StringComparison.Ordinal);
        if (tier != "body")
        {
            var own = System.Text.RegularExpressions.Regex.Match(expected,
                @"(?<!\w)" + System.Text.RegularExpressions.Regex.Escape(other) + @"(?!\w)").Index;
            var at = expressionStart + own;
            Assert.Equal([new Diagnostic(DiagnosticCodes.DeclaredTypeMismatch,
                $"`{other}` cannot land at `{Wrap(first)}`: sibling aliases `{second}` and `{first}` never coerce to each other",
                DiagnosticSeverity.Error, new SourceLocation(source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at)))], SemanticAnalyzer.Analyze(modules).Diagnostics);
            return;
        }
        var refused = x == other ? valid : other;
        var relative = branch == "table" ? expected.LastIndexOf(y, StringComparison.Ordinal)
            : expected.IndexOf(refused, expected.IndexOf(x, StringComparison.Ordinal) + x.Length, StringComparison.Ordinal);
        var index = expressionStart + relative;
        var line = source[..index].Count(c => c == '\n') + 1;
        var column = index - source.LastIndexOf('\n', index);
        Assert.Equal([JoinDiagnostic(x == other ? second : first, x == other ? first : second,
            new SourceLocation(line, column))], SemanticAnalyzer.Analyze(modules).Diagnostics);
    }
    private static Diagnostic JoinDiagnostic(string first, string second, SourceLocation location) =>
        new(DiagnosticCodes.DistinctAliasMixing,
            $"sibling aliases `{first}` and `{second}` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, location);
}
