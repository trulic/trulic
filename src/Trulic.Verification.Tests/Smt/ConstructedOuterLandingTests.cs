using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class ConstructedOuterLandingTests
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
    public void UncarriedConstructionHasOneObligation(string type, string expression, string bad)
    {
        var declarations = type == "alias" ? "type Qty: Integer" : type == "trait" ? "trait Named { N: Integer } shape S: Named { N: Integer }" : "";
        var caseType = type == "alias" ? "Qty" : type == "trait" ? "Named" : "Decimal";
        var parameter = type == "trait" ? "S" : "Integer";
        var goodInput = type == "trait" ? "S { N: 3 }" : "3";
        var target = type is "alias" or "trait" ? "Option<Option<Pick>>" : type;
        var source = $$"""
            module Test.ConstructedOuter
            error E { Bad }
            {{declarations}}
            union Pick({{caseType}}, String)
            type Outer: {{target}} check value != {{bad}} rejects E.Bad
              verify "badAlias" { ({{bad}}) rejects E.Bad }
            pure F(n: {{parameter}}): Integer
              verify "ok" { ({{goodInput}}) == 1 }
            { let result: Outer = {{expression}}; return 1; }
            """;
        if (type.StartsWith("generic-", StringComparison.Ordinal))
        {
            source = Trulic.Testing.GenericOuterFixture.Source(type.Substring(8), expression, false);
            parameter = "Box<Integer>";
        }
        var directory = Path.Combine(Path.GetTempPath(), "trulic-constructed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Test.trulic"), source);
            var analyzed = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(source)]);
            Assert.DoesNotContain(analyzed.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
            var run = VerifyRunner.Run(directory);
            var diagnostic = Assert.Single(run.Diagnostics, d => d.Code == "TRULIC3020");
            Assert.Equal((9, 23), (diagnostic.Location.Line, diagnostic.Location.Column));
            var carried = source.Replace($"pure F(n: {parameter}): Integer", $"pure F(n: {parameter}): Integer rejects E.Bad", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(directory, "Test.trulic"), carried);
            var missing = VerifyRunner.Run(directory);
            Assert.Single(missing.Diagnostics, d => d.Code == "TRULIC3002");
            Assert.DoesNotContain(missing.Diagnostics, d => d.Code is "TRULIC3003" or "TRULIC3020");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
