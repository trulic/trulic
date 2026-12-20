using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>How a <c>match</c> over one or more inputs is written and refused (ADR-0081), how the retired <c>table</c>
/// keyword is rewritten (TRULIC2225), and a signed number literal as a comparison operand (#1879).</summary>
public sealed class MatchOverInputsTests
{
    private const string Header = """
        module Probe.Inputs

        error E {
          Bad
        }

        shape Order {
          Zip: String
          Kg: Integer
        }

        pure Calc(o: Order): Integer {
          return o.Kg
        }

        """;

    private static IReadOnlyList<Diagnostic> Errors(string body) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(Header + body)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))];

    private static string Fn(string decision, string rejects = "") => $$"""
        pure Fee(o: Order): Integer{{rejects}}
        {
          return {{decision}}
        }
        """;

    [Fact]
    public void SeveralInputsAreADecisionTable_AndOneParenthesizedInputIsASubject()
    {
        var table = Assert.IsType<TableExpressionSyntax>(TrulicParser.ParseExpression("match (o.Zip, kg) { (\"1\", _) => 1 }"));
        Assert.Equal(["o.Zip", "kg"], table.InputVars.Select(SyntaxSpelling.Spell));
        Assert.Null(table.RetiredKeyword);

        Assert.IsType<MatchExpressionSyntax>(TrulicParser.ParseExpression("match (kg) { 1 => 1 }"));
        Assert.Equal(TokenKind.Table, Assert.IsType<TableExpressionSyntax>(
            TrulicParser.ParseExpression("table (kg) { (1) => 1 }")).RetiredKeyword?.Kind);
    }

    [Theory]
    [InlineData("  return match () {\n    () => 1\n  }", "a `match` needs at least one input")]
    [InlineData("  match (a, b) {\n    (_, _) => 1\n  }\n  return 1", "a `match` over several inputs gives a value; it cannot stand as a statement")]
    [InlineData("  match (a, b) {\n    (1, _) => { return 1 }\n    (_, _) => { return 2 }\n  }", "a `match` over several inputs gives a value; it cannot stand as a statement")]
    [InlineData("  match (P { X: a }, b) {\n    (_, _) => 1\n  }\n  return 1", "a `match` over several inputs gives a value; it cannot stand as a statement")]
    public void NoInputOrAStatement_IsAParseError(string body, string message)
    {
        var (_, diagnostics) = TrulicParser.TryParse($"module M\nshape P {{ X: Integer }}\npure F(a: Integer, b: Integer): Integer\n{{\n{body}\n}}\n");
        Assert.Equal(message, Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error).Message);
    }

    [Fact]
    public void AnUnclosedInputListInAStatement_KeepsTheNextDeclaration()
    {
        const string source = "module M\npure F(a: Integer, b: Integer): Integer\n{\n  match (a, b\n  return 1\n}\n\npure G(): Integer\n{\n  return 1\n}\n";
        var tree = TrulicParser.ParseSyntaxTree(source);
        Assert.Equal(source, tree.Root.ToFullString());
        Assert.Equal(["pure F", "pure G"], tree.Root.DescendantNodes()
            .Where(node => node.Kind == SyntaxKind.FunctionDeclaration)
            .Select(node => node.ToFullString().Trim()[..6]));
    }

    [Fact]
    public void NamesAndFieldPathsAreInputs()
    {
        Assert.Empty(Errors(Fn("match (o.Zip, o.Kg) {\n    (\"1\", _) => 1\n    (_, _) => 2\n  }")));
    }

    [Theory]
    [InlineData("Calc(o)", 17)]
    [InlineData("o.Kg + 1", 17)]
    [InlineData("3", 17)]
    public void AnInputThatIsNotAPath_IsTRULIC2226(string input, int column)
    {
        var error = Assert.Single(Errors(Fn($"match ({input}, o.Zip) {{\n    (1, _) => 1\n    (_, _) => 2\n  }}")));
        Assert.Equal((DiagnosticCodes.DecisionInputNotPath, 17, column),
            (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal($"the input `{input}` of a `match` over several inputs is not a name or a field path", error.Message);
    }

    [Fact]
    public void ACallAsTheOneSubject_StaysLegal()
    {
        Assert.Empty(Errors(Fn("match Calc(o) {\n    1 => 1\n    _ => 2\n  }")));
    }

    [Theory]
    [InlineData("match (o.Kg, o.Zip) {\n    (1) => 1\n    (_, _) => 2\n  }", "TRULIC2191", 18, 5)]
    [InlineData("match (o.Weight, o.Zip) {\n    (1, _) => 1\n    (_, _) => 2\n  }", "TRULIC2123", 17, 19)]
    [InlineData("match (o.Kg, o.Zip) {\n    (_, < -1) => 1\n    (_, _) => 2\n  }", "TRULIC2101", 18, 11)]
    public void AWrongRow_AMissingField_AndACellOfTheWrongType_AreRefused(string decision, string code, int line, int column)
    {
        var error = Assert.Single(Errors(Fn(decision)));
        Assert.Equal((code, line, column), (error.Code, error.Location.Line, error.Location.Column));
    }

    [Theory]
    [InlineData("match (o.Kg, o.Zip) {\n    (1, _) => reject E.Bad\n    (_, _) => 2\n  }")]
    [InlineData("match o.Kg {\n    1 => reject E.Bad\n    _ => 2\n  }")]
    public void ARejectingRow_GivesTheResultOfAReturn(string decision)
    {
        Assert.Empty(Errors(Fn(decision, "\n  rejects E")));
    }

    [Theory]
    [InlineData("1 + match (o.Kg, o.Zip) {\n    (1, _) => reject E.Bad\n    (_, _) => 2\n  }", "TRULIC2050")]
    [InlineData("[1].map(x => match (x, o.Zip) {\n    (1, _) => reject E.Bad\n    (_, _) => 2\n  }).Length", "TRULIC2139 TRULIC2050")]
    public void ARejectingRowInsideAnExpression_IsTRULIC2050(string decision, string codes)
    {
        Assert.Equal(codes, string.Join(' ', Errors(Fn(decision, "\n  rejects E")).Select(d => d.Code)));
    }

    [Fact]
    public void RowsOfDifferentTypes_AreNamedAsAMatch()
    {
        var error = Assert.Single(Errors(
            "pure Fee(o: Order): Integer\n{\n  let x = match (o.Kg, o.Zip) {\n    (1, _) => \"x\"\n    (_, _) => 2\n  }\n  return 1\n}\n"));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.StartsWith("The branches of this `match` give `String` and `Integer`", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANestedConditional_IsToldToUseMatch()
    {
        var (_, diagnostics) = TrulicParser.TryParse("module M\npure F(a: Boolean, b: Boolean): Integer\n{\n  return a ? b ? 1 : 2 : 3\n}\n");
        var error = Assert.Single(diagnostics);
        Assert.Equal(("parenthesize the nested `? :` conditional, or use `match`",
                "write `a ? (b ? c : d) : e`, `a ? b : (c ? d : e)`, or replace multi-way conditionals with `match` or `if` / `else if`"),
            (error.Label, error.Help));
    }

    [Fact]
    public void TheRetiredKeyword_IsTRULIC2225_WithAFix()
    {
        var error = Assert.Single(Errors(Fn("table (o.Kg) {\n    (1) => 1\n    (_) => 2\n  }")));
        Assert.Equal((DiagnosticCodes.RetiredTableKeyword, 17, 10, "write `match`"),
            (error.Code, error.Location.Line, error.Location.Column, error.Label));
        Assert.Equal("Write `match`", error.Fix!.Title);
    }

    [Fact]
    public void TheRewrite_MakesOneColumnASubject_KeepsSeveralColumns_AndKeepsComments()
    {
        const string before = """
            module M
            pure F(n: Integer, b: Boolean): Integer
            {
              // one column
              let one = table (n) {
                (< -1) => 1 // below
                (_) => 2
              }
              return table (n, b) {
                (_, true) => one // several
                (_, _) => 3
              }
            }
            """;
        const string after = """
            module M
            pure F(n: Integer, b: Boolean): Integer
            {
              // one column
              let one = match n {
                < -1 => 1 // below
                _ => 2
              }
              return match (n, b) {
                (_, true) => one // several
                (_, _) => 3
              }
            }
            """;
        Assert.Equal((after, 2), RetiredTableSpelling.Rewrite(before));
        Assert.Equal((after, 0), RetiredTableSpelling.Rewrite(after));
    }

    [Theory]
    [InlineData("table () {\n    () => 1\n  }")]
    [InlineData("table (n, b) {\n    (1) => 1\n  }")]
    public void ADecisionTheRewriteCannotState_IsLeftAsWritten(string decision)
    {
        var source = $"module M\npure F(n: Integer, b: Boolean): Integer\n{{\n  return {decision}\n}}\n";
        Assert.Equal((source, 0), RetiredTableSpelling.Rewrite(source));
    }

    [Fact]
    public void ASignedOperand_IsOneOperand_AndFormatsWithoutParentheses()
    {
        static string Source(string pattern) => $"module M\npure F(n: Integer): Integer\n{{\n  return match n {{\n    {pattern} => 1\n    _ => 2\n  }}\n}}\n";
        var formatted = Formatter.Format(Source("< (-1)")).Output!;
        Assert.Equal(formatted, Formatter.Format(Source("< -1")).Output);
        Assert.Equal(formatted, Formatter.Format(formatted).Output);
        Assert.Contains("< -1 => 1", formatted, StringComparison.Ordinal);
    }
}
