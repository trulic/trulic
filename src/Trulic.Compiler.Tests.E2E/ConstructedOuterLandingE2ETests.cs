namespace Trulic.Compiler.Tests.E2E;

public class ConstructedOuterLandingE2ETests
{
    [Theory]
    [InlineData("Option<List<Pick>>", "Some([n])", "Some([Pick.Decimal(0.0)])")]
    [InlineData("Option<Option<Pick>>", "Some(Some(n))", "Some(Some(Pick.Decimal(0.0)))")]
    [InlineData("List<Pick>", "[n]", "[Pick.Decimal(0.0)]")]
    [InlineData("alias", "Some(Some(n))", "Some(Some(Pick.Qty(0)))")]
    [InlineData("trait", "Some(Some(n))", "Some(Some(Pick.Named(S { N: 0 })))")]
    [InlineData("generic-shape", "list", "")]
    [InlineData("generic-shape", "some", "")]
    [InlineData("generic-shape", "some-list", "")]
    [InlineData("generic-shape", "some-some", "")]
    [InlineData("generic-union", "list", "")]
    [InlineData("generic-union", "some", "")]
    [InlineData("generic-union", "some-list", "")]
    [InlineData("generic-union", "some-some", "")]
    public void SuccessfulAndRejectingRowsRun(string type, string expression, string bad)
    {
        var declarations = type == "alias" ? "type Qty: Integer" : type == "trait" ? "trait Named { N: Integer } shape S: Named { N: Integer }" : "";
        var caseType = type == "alias" ? "Qty" : type == "trait" ? "Named" : "Decimal";
        var parameter = type == "trait" ? "S" : "Integer";
        var goodInput = type == "trait" ? "S { N: 3 }" : "3";
        var badInput = type == "trait" ? "S { N: 0 }" : "0";
        var target = type is "alias" or "trait" ? "Option<Option<Pick>>" : type;
        var goodValue = bad.Replace("0.0", "3.0", StringComparison.Ordinal).Replace("(0)", "(3)", StringComparison.Ordinal).Replace("N: 0", "N: 3", StringComparison.Ordinal);
        var source = $$"""
            module Test.ConstructedOuter
            error E { Bad }
            {{declarations}}
            union Pick({{caseType}}, String)
            type Outer: {{target}} check value != {{bad}} rejects E.Bad
              verify "badAlias" { ({{bad}}) rejects E.Bad }
            pure F(n: {{parameter}}): Outer rejects E.Bad
              verify "ok" { ({{goodInput}}) == {{goodValue}} }
              verify "bad" { ({{badInput}}) rejects E.Bad }
            { return {{expression}}; }
            """;
        if (type.StartsWith("generic-", StringComparison.Ordinal))
        {
            source = Trulic.Testing.GenericOuterFixture.Source(type.Substring(8), expression, true);
        }
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(source)]).Diagnostics, d => d.Code == "TRULIC3003");
        Assert.Equal(["ok: Pass", "bad: Pass", "badAlias: Pass"], ListSlotElementGridTests.RunRows([source], withActual: true));
    }
    [Theory]
    [InlineData("final")]
    [InlineData("intermediate")]
    [InlineData("element")]
    public void MapSetRepairsOnlyTheFinalAlias(string kind)
    {
        var element = kind == "element";
        var source = $$"""
            module Test.MapRepair
            error E { Bad }
            type Amount: Integer {{(element ? "check value > 0 rejects E.Bad verify \"badValue\" { (0) rejects E.Bad }" : "")}}
            type Prices: Map<String, Amount> check value.Length > 1 rejects E.Bad
              verify "short" { (Map { "a": 1 }) rejects E.Bad }
            pure F(p: Map<String, Integer>, flag: Boolean): Integer {{(kind == "final" ? "" : "rejects E.Bad")}}
              verify "ok" { (Map { "a": 1, "b": 2 }, true) == 2 }
              verify "boundary" { (Map { "a": {{(element ? "0" : "1")}} }, false) {{(kind == "final" ? "== 2" : "rejects E.Bad")}} }
            {
              {{(kind == "intermediate" ? "let checked: Prices = (if (flag) { p } else { p });" : "")}}
              let result: Prices = {{(kind == "intermediate" ? "checked" : element ? "(if (flag) { Map { \"a\": 1, \"b\": 2 } } else { p })" : "(if (flag) { p } else { p })")}}.set("a", 1).set("b", 2);
              return result.Length;
            }
            """;
        var expected = element
            ? new[] { "ok: Pass", "boundary: Unverified Value '0' is not a valid Amount (Parameter 'value')", "badValue: Pass", "short: Pass" }
            : new[] { "ok: Pass", "boundary: Pass", "short: Pass" };
        Assert.Equal(expected, ListSlotElementGridTests.RunRows([source], withActual: true));
    }
}
