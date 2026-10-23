using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A bare <c>{ Field: … }</c> builds the shape or entity its position states
/// (#1241, D14): a return, an argument, a field, an annotated <c>let</c>, a
/// verify row, a <c>Some</c> at a slot and a <c>match</c> arm at one. The
/// rewrite writes the name in, so the emitted host builds the shape and the
/// rows run. No slot, a later use, or a union slot does not name it: each is
/// one hole at the brace that names the spelling to write.
/// </summary>
public class BareConstructionE2ETests
{
    private const string Shapes = """
        shape Money {
          Amount: Decimal
          Currency: String
        }
        shape Order {
          Price: Money
          Count: Integer
        }
        """;

    private static List<Diagnostic> Errors(params string[] sources) =>
        [.. SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    [Fact]
    public void ABareConstruction_BuildsTheShapeItsPositionStates()
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Bare
            {{Shapes}}
            pure Total(m: Money): Decimal
              verify "row" { ({ Amount: 10, Currency: "SEK" }) == 10 }
            {
              return m.Amount;
            }
            pure Zero(c: String): Money
              verify "return" { ("SEK") == Money { Amount: 0, Currency: "SEK" } }
            {
              return { Amount: 0, Currency: c };
            }
            pure Pay(n: Decimal): Decimal
              verify "argument" { (3) == 3 }
            {
              return Total({ Amount: n, Currency: "SEK" });
            }
            pure Priced(n: Integer): Decimal
              verify "field" { (2) == 5 }
            {
              let o = Order { Price: { Amount: 5, Currency: "SEK" }, Count: n };
              return o.Price.Amount;
            }
            pure Annotated(n: Decimal): Decimal
              verify "annotated" { (4) == 4 }
            {
              let m: Money = { Amount: n, Currency: "SEK" };
              return m.Amount;
            }
            pure Maybe(n: Decimal): Option<Money>
              verify "some" { (1) == Some(Money { Amount: 1, Currency: "SEK" }) }
            {
              return Some({ Amount: n, Currency: "SEK" });
            }
            pure Pick(p: Boolean): Money
              verify "arm" { (false) == Money { Amount: 2, Currency: "b" } }
            {
              return match p {
                true => { Amount: 1, Currency: "a" }
                false => { Amount: 2, Currency: "b" }
              };
            }
            """], withActual: true);
        Assert.Equal(["row: Pass", "return: Pass", "argument: Pass", "field: Pass", "annotated: Pass", "some: Pass", "arm: Pass"], rows);
    }

    [Fact]
    public void ABareConstructionAtAnImportedSlot_BuildsTheImportedShape()
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Lib
            {{Shapes}}
            pure Total(m: Money): Decimal
              verify "total" { (Money { Amount: 2, Currency: "SEK" }) == 2 }
            {
              return m.Amount;
            }
            """, """
            module Test.App
            import Test.Lib
            pure Pay(n: Decimal): Decimal
              verify "imported" { (3) == 3 }
            {
              return Total({ Amount: n, Currency: "SEK" });
            }
            """], withActual: true);
        Assert.Equal(["imported: Pass", "total: Pass"], rows);
    }

    [Fact]
    public void ABareConstructionNoSlotTypes_IsOneHoleThatNamesTheShape()
    {
        var error = Assert.Single(Errors($$"""
            module Test.Bare
            {{Shapes}}
            pure Total(m: Money): Decimal
              verify "row" { (Money { Amount: 10, Currency: "SEK" }) == 10 }
            {
              return m.Amount;
            }
            pure Pay(n: Decimal): Decimal
              verify "argument" { (3) == 3 }
            {
              let m = { Amount: n, Currency: "SEK" };
              return Total(m);
            }
            """));
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal("nothing here states the type that `{ … }` builds: write `Money { … }`", error.Message);
        Assert.Equal((18, 11), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void ABareConstructionAtAUnionSlot_MustNameItsCase()
    {
        var error = Assert.Single(Errors("""
            module Test.Bare
            union Status {
              Pending
              Done(At: Integer)
            }
            pure Finish(t: Integer): Status
              verify "done" { (1) == Status.Done(1) }
            {
              return { At: t };
            }
            """));
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal("`{ … }` at a slot of the union `Status` must name its case: write `Done { … }`", error.Message);
        Assert.Equal((9, 10), (error.Location.Line, error.Location.Column));
    }
}
