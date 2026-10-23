using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A map literal that spells no type arguments infers its key and value
/// types (#1241, D11): from the slot it fills, from its entries, or from a
/// later use of the <c>let</c> it is bound to. <c>Map { }</c> works as
/// <c>[]</c> does. The emitted host spells the instance, so a cell that
/// passes check compiles and its rows run. Keys or values with no common
/// type, and an empty map nothing pins, are one hole at the literal that
/// names the spelling to write.
/// </summary>
public class MapLiteralInferenceE2ETests
{
    private static List<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    [Fact]
    public void AMapLiteral_TakesItsTypesFromTheSlotTheEntriesOrAUse()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Test.MapInfer
            pure FromTheReturn(n: Integer): Map<String, Integer>
              verify "returned" { (3) == Map<String, Integer> { "a": 3 } }
            {
              return Map { "a": n };
            }
            pure FromTheEntries(k: String): Boolean
              verify "has a" { ("a") == true }
              verify "has no c" { ("c") == false }
            {
              let prices = Map { "a": 3, "b": 7 };
              return prices.containsKey(k);
            }
            pure FromAUse(sku: String, qty: Integer): Integer
              verify "one entry" { ("a", 2) == 1 }
            {
              let empty = Map { };
              let one = empty.set(sku, qty);
              return one.length;
            }
            pure FromTheRow(m: Map<String, Integer>): Integer
              verify "row" { (Map { "a": 3, "b": 4 }) == 2 }
            {
              return m.length;
            }
            """], withActual: true);
        Assert.Equal(["returned: Pass", "a: Pass", "c: Pass", "entry: Pass", "row: Pass"], rows);
    }

    [Fact]
    public void KeysWithNoCommonType_AreOneHoleThatNamesBoth()
    {
        var error = Assert.Single(Errors("""
            module Test.MapInfer
            pure Bad(): Integer
              verify "zero" { () == 0 }
            {
              let bad = Map { "a": 1, 2: 3 };
              return 0;
            }
            """));
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal(
            "the keys of this map are `String` and `Integer`, which have no common type. "
            + "Write `Map<…, …> { … }`, or use the map where a slot states its type",
            error.Message);
        Assert.Equal((5, 13), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void AnEmptyMapNothingPins_IsOneHoleThatNamesTheSpelling()
    {
        var error = Assert.Single(Errors("""
            module Test.MapInfer
            pure Unpinned(): Integer
              verify "zero" { () == 0 }
            {
              let e = Map { };
              return 0;
            }
            """));
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal(
            "cannot infer the key and value types of `Map { }`: nothing here pins them. "
            + "Write `Map<…, …> { }`, or use the map where a slot states its type",
            error.Message);
    }
}
