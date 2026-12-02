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

    /// <summary>Numbers join at the wider type through a list and a map a
    /// branch builds (review B2): the literal results are built at the
    /// joined element, so `[1]` beside `[1.5]` is a `List&lt;Decimal&gt;` and
    /// the host runs it.</summary>
    [Fact]
    public void NumbersInBuiltListsAndMaps_JoinAtTheWiderElement()
    {
        const string Source = """
            module Test.Join
            pure Mixed(p: Boolean): Boolean
              verify "whole" { (true) == true }
              verify "fraction" { (false) == true }
            {
              let xs = if (p) { [1] } else { [1.5] };
              let m = if (p) { Map { "a": 1 } } else { Map { "a": 1.5 } };
              let o = if (p) { Some(1) } else { Some(1.5) };
              return xs.Length == 1 && m.containsKey("a") && o != None;
            }
            """;
        var module = TrulicParser.Parse(Source);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var analyses = result.Analyses!;
        var typed = analyses.For(analyses.Modules[0]).Typed;
        var lets = analyses.Modules[0].Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>().Single()
            .Body!.Statements.OfType<Trulic.Compiler.Ast.LetStatement>().ToList();
        Assert.Equal(
            ["List<Rational>", "Map<String, Rational>", "Option<Rational>"],
            lets.Select(let => typed.TypeOf(let)?.Type.Format()).ToList());
        var rows = ListSlotElementGridTests.RunRows([Source], withActual: true);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    /// <summary>A stored list converts its elements one by one (#1477), so
    /// two stored lists of two numbers join at the wider element, as two
    /// built ones do, and the joined list runs in the host.</summary>
    [Fact]
    public void NumbersInStoredLists_JoinAtTheWiderElement()
    {
        const string Source = """
            module Test.Join
            pure Stored(p: Boolean): List<Rational>
              verify "whole" { (true) == [1] }
              verify "fraction" { (false) == [1.5] }
            {
              let a = [1];
              let b = [1.5];
              let xs = if (p) { a } else { b };
              return xs;
            }
            """;
        var module = TrulicParser.Parse(Source);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var analyses = result.Analyses!;
        var typed = analyses.For(analyses.Modules[0]).Typed;
        var join = analyses.Modules[0].Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>().Single()
            .Body!.Statements.OfType<Trulic.Compiler.Ast.LetStatement>().Last();
        Assert.Equal("List<Rational>", typed.TypeOf(join)?.Type.Format());
        var rows = ListSlotElementGridTests.RunRows([Source], withActual: true);
        Assert.Equal(["whole: Pass", "fraction: Pass"], rows);
    }
}
