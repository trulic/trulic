using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SiblingRowComparisonTests
{
    [Theory]
    [InlineData("List<{0}>")]
    [InlineData("Option<{0}>")]
    [InlineData("Map<{0}, String>")]
    [InlineData("Map<String, {0}>")]
    [InlineData("Result<{0}, String>")]
    [InlineData("Result<String, {0}>")]
    [InlineData("List<Option<{0}>>")]
    public void AliasVerificationRows_UseTheSameSiblingRule(string container)
    {
        foreach (var op in new[] { "==", "!=" })
        foreach (var reverse in new[] { false, true })
        {
            var first = reverse ? "OtherId" : "UserId";
            var second = reverse ? "UserId" : "OtherId";
            string Wrap(string name) => string.Format(System.Globalization.CultureInfo.InvariantCulture, container, name);
            // Partial input: only the synthesized comparison is under test.
            var module = TrulicParser.Parse($$"""
                module Claim
                type UserId: Integer
                type OtherId: Integer
                type Other: {{Wrap(second)}}
                type Subject: {{Wrap(first)}}
                verify "mixed" { ([]) {{op}} Other([]).Value }
                """);
            var location = module.Declarations.OfType<TypeAliasDecl>().Last().VerifyBlocks.Single().Assertions.Single().Location;
            Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
                $"operator `{op}` mixes distinct constrained aliases `{first}` and `{second}` inside its operands — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
                DiagnosticSeverity.Error, location)
                { Help = "unwrap the contained alias chains to their raw bases before comparing the containers" }], ScalarEqualityAnalyzer.Analyze(module, [module]));
        }
    }

    [Theory]
    [InlineData(false, "==")]
    [InlineData(true, "==")]
    [InlineData(false, "!=")]
    [InlineData(true, "!=")]
    public void RawContainerMismatch_KeepsItsDiagnostic(bool reverse, string op)
    {
        var first = reverse ? "String" : "Integer";
        var second = reverse ? "Integer" : "String";
        var module = TrulicParser.Parse($"module Claim\nprivate pure Equal(a: List<{first}>, b: List<{second}>): Boolean {{ return a {op} b; }}");
        var location = ((ReturnStatement)module.Declarations.OfType<FunctionDecl>().Single().Body!.Statements.Single()).Value.Location;
        Assert.Equal([new Diagnostic(DiagnosticCodes.MismatchedScalarEquality,
            $"`List<{first}> {op} List<{second}>` is not an equality this language defines. Its element equality `{first} {op} {second}` is not defined. Bring both element values to one type first, then compare.",
            DiagnosticSeverity.Error, location)], SemanticAnalyzer.Analyze([module]).Diagnostics);
    }

    [Fact]
    public void ConcreteValueRoute_IsRefusedByThePipeline()
    {
        var module = TrulicParser.Parse("""
            module Claim
            type UserId: Integer
            type OrderId: Integer
            type Orders: List<OrderId>
            pure Same(): List<UserId>
            verify "mixed" { () == Orders([1]).Value }
            { return [1]; }
            """);
        var location = module.Declarations.OfType<FunctionDecl>().Single().VerifyBlocks.Single().Assertions.Single().Location;
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "operator `==` mixes distinct constrained aliases `UserId` and `OrderId` inside its operands — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
            DiagnosticSeverity.Error, location)
            { Help = "unwrap the contained alias chains to their raw bases before comparing the containers" }], SemanticAnalyzer.Analyze([module]).Diagnostics);
    }

    public static IEnumerable<object[]> Cases()
    {
        Assert.Equal(new[] { ("List", 1), ("Map", 2), ("Option", 1), ("Result", 2) },
            SymbolTable.BuiltInGenericArities.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (pair.Key, pair.Value)));
        foreach (var container in new[] { "List<{0}>", "Option<{0}>", "Map<{0}, String>", "Map<String, {0}>", "Result<{0}, String>", "Result<String, {0}>", "List<Option<{0}>>", "Option<Map<String, List<{0}>>>" })
        foreach (var route in new[] { "call", "field", "value" })
        foreach (var tier in new[] { "concrete", "forall", "body" })
        foreach (var imported in new[] { false, true })
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
        foreach (var differentBase in new[] { false, true })
            yield return [container, route, tier, imported, reverse, op, differentBase];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void SiblingsHaveOneDiagnostic(string container, string route, string tier, bool imported, bool reverse, string op, bool differentBase)
    {
        string Wrap(string type) => string.Format(System.Globalization.CultureInfo.InvariantCulture, container, type);
        var aliases = $"type UserId: Integer\ntype OtherId: {(differentBase ? "String" : "Integer")}";
        var first = reverse ? "OtherId" : "UserId";
        var second = reverse ? "UserId" : "OtherId";
        var left = Wrap(first);
        var right = Wrap(second);
        var expected = route switch { "call" => "Other()", "field" => "Boxed().Items", _ => "Wrapped().Value" };
        var code = tier switch
        {
            "concrete" => $"pure Same(): {left}\nverify \"mixed\" {{ () {op} {expected} }}\n{{ return Same(); }}",
            "forall" => $"pure Same(a: {left}): {left}\nverify \"mixed\" forall (a: {left}, b: {right}) {{ (a) {op} b }}\n{{ return a; }}",
            _ => $"private pure Same(a: {left}, b: {right}): Boolean {{ return a {op} b; }}",
        };
        var module = TrulicParser.Parse($$"""
            module Claim
            {{(imported ? "import Ids" : aliases)}}
            type WrappedItems: {{right}}
            shape Box { Items: {{right}} }
            private pure Other(): {{right}} { return Other(); }
            private pure Boxed(): Box { return Boxed(); }
            private pure Wrapped(): WrappedItems { return Wrapped(); }
            {{code}}
            """);
        var modules = imported ? new[] { TrulicParser.Parse("module Ids\n" + aliases), module } : new[] { module };
        var fn = module.Declarations.OfType<FunctionDecl>().Last();
        var location = tier switch
        {
            "concrete" => fn.VerifyBlocks.Single().Assertions.Single().Location,
            "forall" => fn.ForallBlocks.Single().Assertions.Single().Location,
            _ => ((ReturnStatement)fn.Body!.Statements.Single()).Value.Location,
        };
        var symbols = new SymbolTable(module.Name);
        foreach (var input in modules) symbols.Register(input);
        // Partial fixtures exercise the two comparison passes without execution.
        var diagnostics = AliasMixingAnalyzer.Analyze(module, modules, symbols)
            .Concat(ScalarEqualityAnalyzer.Analyze(module, modules)).ToArray();
        var mismatch = differentBase
            ? new Diagnostic(DiagnosticCodes.MismatchedScalarEquality,
                $"`{left} {op} {right}` is not an equality this language defines. Its {Position()} equality `{(reverse ? "String" : "Integer")} {op} {(reverse ? "Integer" : "String")}` is not defined. Bring both {Position()} values to one type first, then compare.",
                DiagnosticSeverity.Error, location)
            : null;
        if (differentBase && tier == "concrete")
        {
            Assert.Equal(mismatch is null ? [] : new[] { mismatch }, diagnostics);
            return;
        }
        var alias = new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            $"operator `{op}` mixes distinct constrained aliases `{first}` and `{second}` inside its operands — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
            DiagnosticSeverity.Error, location)
            {
                Help = differentBase
                    ? $"these values cannot be compared: their raw values are {(reverse ? "a `String` and an `Integer`" : "an `Integer` and a `String`")}, which have no equality"
                    : "unwrap the contained alias chains to their raw bases before comparing the containers",
            };
        Assert.Equal(tier == "body" && mismatch is not null ? new[] { alias, mismatch } : [alias], diagnostics);

        string Position() => container.StartsWith("List", StringComparison.Ordinal) ? "element"
            : container.StartsWith("Option", StringComparison.Ordinal) ? "payload"
            : container.StartsWith("Result<{0}", StringComparison.Ordinal) ? "success"
            : container.StartsWith("Result", StringComparison.Ordinal) ? "error"
            : container.StartsWith("Map<{0}", StringComparison.Ordinal) ? "key" : "value";
    }
}
