using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class AliasHelpTests
{
    public static IEnumerable<object[]> BuilderCases()
    {
        foreach (var visible in new[] { false, true })
        foreach (var carrier in new[] { "list", "some", "repeat" })
        foreach (var relation in new[] { "sibling", "narrow-base", "narrow-alias", "widen" })
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
            yield return [visible, carrier, relation, reverse, op];
    }

    [Theory]
    [MemberData(nameof(BuilderCases))]
    public void BuilderHelp_DescribesValidationWithoutAConstructorBinding(bool visible, string carrier, string relation, bool reverse, string op)
    {
        var source = relation switch { "sibling" => "d.Y", "narrow-base" => "d.Raw", _ => "d.Id" };
        var target = relation switch
        {
            "narrow-alias" => carrier == "some" ? "d.TightMaybe" : "d.TightUsers",
            "widen" => carrier == "some" ? "d.RawMaybe" : "d.RawUsers",
            _ => carrier == "some" ? "d.Maybe" : "d.X",
        };
        var builder = carrier switch { "some" => $"Some({source})", "repeat" => $"List.Repeat({source}, 1)", _ => $"[{source}]" };
        var expression = reverse ? $"{builder} {op} {target}" : $"{target} {op} {builder}";
        var (diagnostics, comparison) = Analyze(visible, expression);
        var prefix = visible ? "" : "Base.Ids.";
        var from = relation == "narrow-base" ? "Integer" : prefix + (relation == "sibling" ? "OrderId" : "UserId");
        var to = relation == "widen" ? "Integer" : prefix + (relation == "narrow-alias" ? "SpecialId" : "UserId");
        var spelled = carrier switch { "some" => "`Some(…)`", "repeat" => "`List.Repeat(…)`", _ => "list literal" };
        var because = $"because the {spelled} takes the type of the other operand";
        var message = relation switch
        {
            "sibling" => $"operator `{op}` converts `{from}` to `{to}` inside its operands, {because} — distinct constrained aliases never coerce to each other",
            "widen" => $"operator `{op}` converts `{from}` to its base type `{to}` inside its operands, {because} — the `{to}` values have not passed `{from}`'s validation, so the comparison crosses the alias's nominal boundary",
            _ => $"operator `{op}` converts `{from}` to `{to}` inside its operands, {because} — the `{from}` value has not passed `{to}`'s validation, so the conversion can fail at run time",
        };
        var help = relation switch
        {
            "widen" => "unwrap every alias layer on the source value before building the operand",
            "narrow-base" => "use a value of the expected alias, or validate the source value for that alias",
            _ => "use a value of the expected alias, or unwrap every source alias layer and revalidate the source value for that alias",
        };
        Assert.Equal([new Diagnostic(relation == "sibling" ? DiagnosticCodes.DistinctAliasMixing : DiagnosticCodes.AliasBaseComparison,
            message, DiagnosticSeverity.Error, comparison.Location) { Help = help }], diagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArgumentHelp_DescribesRevalidationWithoutAConstructorBinding(bool visible)
    {
        var (diagnostics, node) = Analyze(visible, "Takes(d.Y)", call: true);
        var prefix = visible ? "" : "Base.Ids.";
        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            $"argument 1 of `Takes` has type `{prefix}OrderId`, but parameter `user` is declared `{prefix}UserId` — distinct constrained aliases never coerce to each other",
            DiagnosticSeverity.Error, Assert.IsType<CallExpr>(node).Arguments[0].Location)
            { Help = "pass a value of the parameter's alias, or unwrap every argument alias layer and revalidate it for that alias" }], diagnostics);
    }

    private static (IReadOnlyList<Diagnostic> Diagnostics, AstNode Node) Analyze(bool visible, string expression, bool call = false)
    {
        var declarations = TrulicParser.Parse("""
            module Base.Ids
            type UserId: Integer
            type OrderId: Integer
            type SpecialId: UserId
            type Users: List<UserId>
            shape Data {
                X: Users
                Y: OrderId
                Id: UserId
                Raw: Integer
                Maybe: Option<UserId>
                TightUsers: List<SpecialId>
                TightMaybe: Option<SpecialId>
                RawUsers: List<Integer>
                RawMaybe: Option<Integer>
            }
            pure Takes(user: UserId): Boolean
            verify "takes" { (1) == true }
            { return true; }
            """);
        var consumer = TrulicParser.Parse($$"""
            module Consumer
            import Base.Ids {{(visible ? "" : call ? "{ Data, Takes }" : "{ Data }")}}
            pure Equal(d: Data): Boolean
            verify "e" { (Data { X: [1], Y: 1, Id: 1, Raw: 1, Maybe: Some(1), TightUsers: [1], TightMaybe: Some(1), RawUsers: [1], RawMaybe: Some(1) }) == true }
            { return {{expression}}; }
            """);
        var function = Assert.Single(consumer.Declarations.OfType<FunctionDecl>());
        var node = Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements)).Value;
        return (SemanticAnalyzer.Analyze([declarations, consumer]).Diagnostics, node);
    }
}
