using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SiblingJoinCorrectionTests
{
    public static IEnumerable<object[]> DifferentBaseContainers()
    {
        foreach (var (shape, position) in new[]
        {
            ("List<{0}>", "element"), ("Option<{0}>", "payload"),
            ("Map<{0}, String>", "key"), ("Map<String, {0}>", "value"),
            ("List<Option<{0}>>", "element"), ("Option<Map<String, List<{0}>>>", "payload"),
        })
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
            yield return [shape, position, reverse, op];
    }

    [Theory]
    [MemberData(nameof(DifferentBaseContainers))]
    public void DifferentBaseContainerExpectations_KeepTheScalarMismatch(
        string shape, string position, bool reverse, string op)
    {
        var first = reverse ? "OtherId" : "UserId";
        var second = reverse ? "UserId" : "OtherId";
        var firstBase = reverse ? "String" : "Integer";
        var secondBase = reverse ? "Integer" : "String";
        var left = string.Format(shape, first);
        var right = string.Format(shape, second);
        string Literal(string alias)
        {
            var value = alias == "UserId" ? "1" : "\"x\"";
            return shape switch
            {
                "List<{0}>" => $"[{value}]", "Option<{0}>" => $"Some({value})",
                "Map<{0}, String>" => $"Map {{ {value}: \"value\" }}",
                "Map<String, {0}>" => $"Map {{ \"key\": {value} }}",
                "List<Option<{0}>>" => $"[Some({value})]",
                _ => $"Some(Map {{ \"key\": [{value}] }})",
            };
        }
        var source = "module Probe\ntype UserId: Integer\ntype OtherId: String\n"
            + $"private pure Other(): {right} {{ return {Literal(second)}; }}\n"
            + $"pure Same(): {left}\n  verify \"mixed\" {{ () {op} Other() }}\n{{ return {Literal(first)}; }}";
        Assert.Equal([new Diagnostic(DiagnosticCodes.MismatchedScalarEquality,
            $"`{left} {op} {right}` is not an equality this language defines. Its {position} equality `{firstBase} {op} {secondBase}` is not defined. Bring both {position} values to one type first, then compare.",
            DiagnosticSeverity.Error, new(6, 20))], SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    [Theory]
    [InlineData(false, "==")]
    [InlineData(true, "==")]
    [InlineData(false, "!=")]
    [InlineData(true, "!=")]
    public void DifferentBaseLandingExpectations_RefuseTheStoredElementAsAReturnDoes(bool reverse, string op)
    {
        var expected = reverse ? "[Valid(), Other()]" : "[Other(), Valid()]";
        var source = "module Claim\ntype UserId: Integer\ntype OtherId: String\n"
            + "private pure Other(): List<OtherId> { return [\"a\"]; }\n"
            + "private pure Valid(): List<UserId> { return [1]; }\n"
            + $"pure Same(): List<List<UserId>> verify \"cell\" {{ () {op} {expected} }} {{ return [[1], [1]]; }}";
        var at = source.LastIndexOf("Other()", StringComparison.Ordinal);
        Assert.Equal([new Diagnostic(DiagnosticCodes.ScalarSlotTypeMismatch,
            "A value of type `List<OtherId>` cannot fill the `List<UserId>` slot required here: a list converts its "
            + "elements one by one, and a `String` element does not convert to an `Integer` one. Declare the value as a `List<UserId>` "
            + "(a `let` takes an annotation), or declare the slot as a `List<OtherId>`.",
            DiagnosticSeverity.Error, new(6, at - source.LastIndexOf('\n', at)))],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    [Theory]
    [InlineData("{0}", "==")]
    [InlineData("{0}", "!=")]
    [InlineData("List<{0}>", "==")]
    [InlineData("List<{0}>", "!=")]
    public void OrdinaryDifferentBaseComparisons_KeepTheirDiagnostic(string shape, string op)
    {
        var source = "module Probe\ntype UserId: Integer\ntype OrderId: String\n"
            + $"private pure F(u: {string.Format(shape, "UserId")}, o: {string.Format(shape, "OrderId")}): Boolean {{ return u {op} o; }}";
        var inside = shape != "{0}";
        var at = source.LastIndexOf($"u {op} o", StringComparison.Ordinal);
        var alias = new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            $"operator `{op}` mixes distinct constrained aliases `UserId` and `OrderId`{(inside ? " inside its operands" : "")} — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
            DiagnosticSeverity.Error, new(4, at - source.LastIndexOf('\n', at)))
            { Help = inside ? "unwrap the contained alias chains to their raw bases before comparing the containers"
                : "unwrap every alias layer on both operands before comparing the underlying values" };
        var mismatch = new Diagnostic(DiagnosticCodes.MismatchedScalarEquality,
            $"`List<UserId> {op} List<OrderId>` is not an equality this language defines. Its element equality `Integer {op} String` is not defined. Bring both element values to one type first, then compare.",
            DiagnosticSeverity.Error, alias.Location);
        Assert.Equal(inside ? new[] { alias, mismatch } : [alias], SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DifferentNumericBases_KeepTheirContextualWidening(bool reverse)
    {
        var source = "module Probe\ntype Count: Integer\ntype Money: Decimal\n"
            + "private pure F(c: Boolean, n: Count, m: Money): Integer { let x = "
            + (reverse ? "if (c) { m } else { n }" : "if (c) { n } else { m }") + "; return 1; }";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    [Theory]
    [InlineData("{0}")]
    [InlineData("List<{0}>")]
    [InlineData("Option<{0}>")]
    [InlineData("Map<String, {0}>")]
    [InlineData("Result<{0}, String>")]
    public void AContextFreeSiblingJoin_OffersABaseAnnotatedLet(string shape)
    {
        var source = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\n"
            + $"private pure F(c: Boolean, first: {string.Format(shape, "UserId")}, other: {string.Format(shape, "OrderId")}): Integer\n"
            + "{ let x = if (c) { first } else { other }; return 1; }";
        var at = source.LastIndexOf("other }", StringComparison.Ordinal);
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "sibling aliases `UserId` and `OrderId` have no common type; widen each source with a base-annotated `let` before joining them",
            DiagnosticSeverity.Error, new(5, at - source.LastIndexOf('\n', at)))],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }
}
