using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class ConstructedOuterLandingTests
{
    [Theory]
    [InlineData("Option<List<Pick>>", "Some([n])")]
    [InlineData("Option<Option<Pick>>", "Some(Some(n))")]
    [InlineData("List<Pick>", "[n]")]
    public void CompletedConstructionRetainsOuterCheck(string type, string expression)
    {
        var module = TrulicParser.Parse($$"""
            module Test.ConstructedOuter
            error E { Bad }
            union Pick(Decimal, String)
            type Outer: {{type}} check false rejects E.Bad
            pure F(n: Integer): Outer { return {{expression}}; }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.Equal("Outer", Assert.Single(LandingSites.InFunction(fn, analysis)).Type.Name);
    }
    [Theory]
    [InlineData("type Qty: Integer", "Qty", "Integer")]
    [InlineData("trait Named { N: Integer } shape S: Named { N: Integer }", "Named", "S")]
    [InlineData("type Qty: Integer", "Integer", "Qty")]
    [InlineData("", "Integer", "Integer")]
    public void NestedCaseEntryRetainsOuterCheck(string declarations, string caseType, string parameter)
    {
        var module = TrulicParser.Parse($$"""
            module Test.ConstructedCase
            error E { Bad }
            {{declarations}}
            union Pick({{caseType}}, String)
            type Outer: Option<Option<Pick>> check false rejects E.Bad
            pure F(n: {{parameter}}): Outer { return Some(Some(n)); }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.Equal("Outer", Assert.Single(LandingSites.InFunction(fn, analysis)).Type.Name);
    }
}
