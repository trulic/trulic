namespace Trulic.Compiler.Tests.E2E;

public class ConstructedOuterLandingE2ETests
{
    [Theory]
    [InlineData("Option<List<Pick>>", "Some([n])", "Some([Pick.Decimal(0.0)])")]
    [InlineData("Option<Option<Pick>>", "Some(Some(n))", "Some(Some(Pick.Decimal(0.0)))")]
    [InlineData("List<Pick>", "[n]", "[Pick.Decimal(0.0)]")]
    [InlineData("alias", "Some(Some(n))", "Some(Some(Pick.Qty(0)))")]
    [InlineData("trait", "Some(Some(n))", "Some(Some(Pick.Named(S { N: 0 })))")]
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
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(source)]).Diagnostics, d => d.Code == "TRULIC3003");
        Assert.Equal(["ok: Pass", "bad: Pass", "badAlias: Pass"], ListSlotElementGridTests.RunRows([source], withActual: true));
    }
}
