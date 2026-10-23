using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A construction of a generic shape that spells no type arguments infers
/// them (#1241, D2): from the slot it fills, from its fields' values, or from
/// a later use of the <c>let</c> it is bound to. The emitted host spells the
/// instance, so a cell that passes check compiles and its rows run. A type
/// argument nothing pins is one hole at the construction that names the
/// parameter and the spelling to write; TRULIC2145 no longer refuses the
/// construction.
/// </summary>
public class GenericConstructionInferenceE2ETests
{
    private const string Page = """
        shape Product { Sku: String }
        shape Page<T> {
          Item: T
          Next: Option<Product>
        }
        """;

    private static void AssertRowsPass(string source)
    {
        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        var written = System.Text.RegularExpressions.Regex.Count(
            source, "^\\s*verify \"", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.True(written > 0, "the cell writes no verify row");
        Assert.Equal(written, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    [Fact]
    public void AConstruction_TakesItsArgumentsFromTheSlotOrItsFields() =>
        AssertRowsPass($$"""
            module Test.GenericConstruct
            {{Page}}
            pure FromTheReturn(p: Product): Page<Product>
              verify "returned" { (Product { Sku: "a" }) == Page<Product> { Item: Product { Sku: "a" }, Next: None } }
            {
              return Page { Item: p, Next: None };
            }
            pure FromTheField(p: Product): String
              verify "read" { (Product { Sku: "a" }) == "a" }
            {
              let page = Page { Item: p, Next: None };
              return page.Item.Sku;
            }
            pure FromAUse(n: Integer): Page<Integer>
              verify "used" { (3) == Page<Integer> { Item: 3, Next: None } }
            {
              let page = Page { Item: n, Next: None };
              return page;
            }
            """);

    [Fact]
    public void AConstructionNothingPins_IsOneHoleThatNamesTheSpelling()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.GenericConstruct
            shape Box<T> { Item: Option<T> }
            pure Unpinned(): Integer
              verify "zero" { () == 0 }
            {
              let e = Box { Item: None };
              return 0;
            }
            """)]).Diagnostics;
        var hole = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, hole.Code);
        Assert.Equal(
            "cannot infer `T` of `Box` for `Box { … }`: nothing here pins it. Write `Box<…> { … }`, "
            + "or use the value where a slot states its type",
            hole.Message);
        Assert.Equal((6, 11), (hole.Location.Line, hole.Location.Column));
    }
}
