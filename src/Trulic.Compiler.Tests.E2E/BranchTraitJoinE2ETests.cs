using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Branches that no slot types join at the least upper bound of their
/// results (#1241, D4): two shapes join at the one trait both declare, and
/// the emitted host lands each result there. Two traits both declare are
/// two candidates and nothing picks one, so the branch is TRULIC2147 naming
/// each; a later use of the <c>let</c> at a slot picks it.
/// </summary>
public class BranchTraitJoinE2ETests
{
    private const string Shapes = """
        trait Totalled {
          Total: Integer
        }
        trait Named {
          Name: String
        }
        shape Bill : Totalled, Named {
          Total: Integer
          Name: String
        }
        shape Card : Totalled, Named {
          Total: Integer
          Name: String
        }
        """;

    private const string OneTrait = """
        trait Totalled {
          Total: Integer
        }
        shape Bill : Totalled {
          Total: Integer
        }
        shape Card : Totalled {
          Total: Integer
        }
        """;

    private static List<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    [Fact]
    public void TwoShapesOfOneTrait_JoinAtTheTrait()
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Join
            {{OneTrait}}
            pure Pick(p: Boolean, n: Integer): Integer
              verify "a bill" { (true, 3) == 3 }
              verify "a card" { (false, 3) == 4 }
            {
              let v = if (p) { Bill { Total: n } } else { Card { Total: n + 1 } };
              return v.Total;
            }
            """], withActual: true);
        Assert.Equal(["bill: Pass", "card: Pass"], rows);
    }

    [Fact]
    public void TwoTraitsBothDeclare_AreAnErrorThatNamesEach()
    {
        var error = Assert.Single(Errors($$"""
            module Test.Join
            {{Shapes}}
            pure Pick(p: Boolean, n: Integer): Integer
              verify "a bill" { (true, 3) == 3 }
            {
              let v = if (p) { Bill { Total: n, Name: "b" } } else { Card { Total: n, Name: "c" } };
              return n;
            }
            """));
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Contains("they share the traits `Totalled` and `Named`, and nothing here picks one", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ALaterUse_PicksTheTrait()
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Join
            {{Shapes}}
            pure Total(t: Totalled): Integer
              verify "total" { (Bill { Total: 2, Name: "b" }) == 2 }
            {
              return t.Total;
            }
            pure Pick(p: Boolean, n: Integer): Integer
              verify "a bill" { (true, 3) == 3 }
              verify "a card" { (false, 3) == 3 }
            {
              let v = if (p) { Bill { Total: n, Name: "b" } } else { Card { Total: n, Name: "c" } };
              return Total(v);
            }
            """], withActual: true);
        Assert.Equal(["total: Pass", "bill: Pass", "card: Pass"], rows);
    }
}
