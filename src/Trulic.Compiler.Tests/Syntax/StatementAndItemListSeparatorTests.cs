using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// The two separator rules of ADR-0056 (#1667): a line break is whitespace inside a statement and separates two
/// items in an item list, and <c>trulic compile fix</c> writes the canonical form of each.
/// </summary>
public sealed class StatementAndItemListSeparatorTests
{
    private static ModuleSyntax Module(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        return module!.Syntax;
    }

    private static FunctionDeclarationSyntax Function(string source, string name) =>
        Module(source).Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == name);

    private static Diagnostic FirstError(string source) =>
        TrulicParser.TryParse(source).Diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);

    [Fact]
    public void AStatementWrapsBeforeAnOperatorAndAMemberCall()
    {
        var f = Function("""
            module Probe.Wrap

            pure F(age: Integer, xs: List<Integer>): Boolean
            {
              let adult = age >= 18
                && age < 120
              let best = xs
                .take(1)
                .sum(x => x)
              return adult
                ? best > 50
                : false
            }
            """, "F");

        var statements = f.Body!.Statements;
        Assert.Equal(3, statements.Count);
        var adult = Assert.IsType<BinaryExpressionSyntax>(Assert.IsType<LetStatementSyntax>(statements[0]).Value);
        Assert.Equal("&&", adult.Operator);
        Assert.Equal(">=", Assert.IsType<BinaryExpressionSyntax>(adult.Left).Operator);
        var best = Assert.IsType<CallExpressionSyntax>(Assert.IsType<LetStatementSyntax>(statements[1]).Value);
        Assert.Equal("sum", Assert.IsType<MemberAccessExpressionSyntax>(best.Target).MemberName);
        var returned = Assert.IsType<TernaryExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(statements[2]).Value);
        Assert.Equal(">", Assert.IsType<BinaryExpressionSyntax>(returned.ThenBranch).Operator);
    }

    [Fact]
    public void AStatementWrapsAfterAKeyword_AroundADot_AndBeforeALambdaArrow()
    {
        var f = Function("""
            module Probe.Wrap

            union Choice { A, B }

            pure F(flag: Boolean, k: Integer, xs: List<Integer>): Choice
            {
              let total = xs.
                sum(x
                  => x)
              let some = Some
                (total)
              let row = table
                (k) { (1) => 2, (_) => 3 }
              let picked = match
                k { 1 => 1, _ => 2 }
              if
                (flag) { return Choice
                  .A }
              return Choice.
                B
            }
            """, "F");

        var statements = f.Body!.Statements;
        Assert.Equal(6, statements.Count);
        var total = Assert.IsType<CallExpressionSyntax>(Assert.IsType<LetStatementSyntax>(statements[0]).Value);
        Assert.Equal("sum", Assert.IsType<MemberAccessExpressionSyntax>(total.Target).MemberName);
        Assert.IsType<LambdaExpressionSyntax>(Assert.Single(total.Arguments));
        Assert.IsType<SomeExpressionSyntax>(Assert.IsType<LetStatementSyntax>(statements[1]).Value);
        Assert.IsType<TableExpressionSyntax>(Assert.IsType<LetStatementSyntax>(statements[2]).Value);
        Assert.IsType<MatchExpressionSyntax>(Assert.IsType<LetStatementSyntax>(statements[3]).Value);
        var thenReturn = Assert.IsType<ReturnStatementSyntax>(
            Assert.Single(Assert.IsType<IfStatementSyntax>(statements[4]).ThenBlock!.Statements));
        Assert.Equal(["Choice", "A"], Assert.IsType<QualifiedNameExpressionSyntax>(thenReturn.Value).Parts);
        Assert.Equal(["Choice", "B"],
            Assert.IsType<QualifiedNameExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(statements[5]).Value).Parts);
    }

    [Fact]
    public void AWrapInsideParenthesesKeepsASomePatternAndAGenericVariant()
    {
        var f = Function("""
            module Probe.Wrap

            union Choice<T> { A(Value: T), B }

            pure F(o: Option<Integer>): Choice<Integer>
            {
              let n = match o {
                (Some
                  (v)) => v
                None => 0
              }
              return Choice<Integer>
                .A(n)
            }
            """, "F");

        var statements = f.Body!.Statements;
        var arm = Assert.IsType<MatchExpressionSyntax>(Assert.IsType<LetStatementSyntax>(statements[0]).Value).Arms[0];
        Assert.IsType<SomePatternSyntax>(arm.Pattern);
        var call = Assert.IsType<CallExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(statements[1]).Value);
        Assert.Equal(["Choice", "A"], Assert.IsType<QualifiedNameExpressionSyntax>(call.Target).Parts);
    }

    [Fact]
    public void AnIfOrMatchStatementEndsAtItsBrace()
    {
        var statements = Function(
            "module Probe.Brace\npure F(k: Integer): Integer {\n  if (k > 9) { return 9 } match k { 1 => return 1, _ => {} } return k\n}\n",
            "F").Body!.Statements;

        Assert.Collection(statements,
            s => Assert.IsType<IfStatementSyntax>(s),
            s => Assert.IsType<MatchExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(s).Expression),
            s => Assert.IsType<ReturnStatementSyntax>(s));
    }

    [Fact]
    public void SemicolonsAreOptional_AndSeparateStatementsOnOneLine()
    {
        const string withSemicolons = "module Probe.Semi\npure F(x: Integer): Integer {\n  let y = x + 1;\n  return y;\n}\n";
        const string without = "module Probe.Semi\npure F(x: Integer): Integer {\n  let y = x + 1\n  return y\n}\n";
        const string oneLine = "module Probe.Semi\npure F(x: Integer): Integer { let y = x + 1; return y }\n";

        foreach (var source in new[] { withSemicolons, without, oneLine })
        {
            var statements = Function(source, "F").Body!.Statements;
            Assert.Collection(statements,
                s => Assert.Equal("y", Assert.IsType<LetStatementSyntax>(s).Name),
                s => Assert.IsType<ReturnStatementSyntax>(s));
        }
    }

    [Fact]
    public void AnIfStatementTakesItsBracesAndElseOnTheirOwnLines()
    {
        var f = Function("""
            module Probe.Allman

            pure F(x: Integer): Integer
            {
              if (x > 0)
              {
                return 1
              }
              else
              if (x < 0)
              {
                return -1
              }
              else
              {
                return 0
              }
            }
            """, "F");

        var outer = Assert.IsType<IfStatementSyntax>(Assert.Single(f.Body!.Statements));
        var inner = Assert.IsType<IfStatementSyntax>(outer.ElseIf);
        Assert.NotNull(inner.ElseBlock);
    }

    [Fact]
    public void TwoStatementsOnOneLineWithoutASemicolon_AskForALineBreakOrASemicolon()
    {
        var error = FirstError("module Probe.Semi\npure F(x: Integer): Integer {\n  let y = x + 1 return y\n}\n");

        Assert.Equal(DiagnosticCodes.UnexpectedToken, error.Code);
        Assert.Equal("expected a line break or `;` after the `let` binding, found `return`", error.Message);
        Assert.Equal((3, 16), (error.Location.Line, error.Location.Column));
        Assert.Equal("put the next statement on its own line, or separate statements on one line with `;`", error.Help);
    }

    [Fact]
    public void VerifyRowsOnSeparateLines_StayTwoRows()
    {
        // In a statement a `(` on the next line continues a call; in an item list it starts the next row.
        var f = Function("""
            module Probe.Rows

            pure F(x: Integer): Boolean
              verify "rows" {
                (1) == true
                (0) == false
              }
            {
              return x > 0
            }
            """, "F");

        var rows = f.VerifyBlocks.Single().Assertions;
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public void BracedFieldsSeparateByLineBreakOrComma_AndALeadingOperatorStartsNoContinuation()
    {
        var f = Function("""
            module Probe.Fields

            shape Line {
              Sku: String
              Qty: Integer
            }

            pure F(n: Integer): Line
            {
              let a = Line { Sku: "a", Qty: n, }
              let b = Line {
                Sku: "b"
                Qty: n +
                  1
              }
              return b with {
                Qty: a.Qty
              }
            }
            """, "F");

        var statements = f.Body!.Statements;
        Assert.Equal(2, Assert.IsType<ConstructExpressionSyntax>(Assert.IsType<LetStatementSyntax>(statements[0]).Value).Assignments.Count);
        var b = Assert.IsType<ConstructExpressionSyntax>(Assert.IsType<LetStatementSyntax>(statements[1]).Value);
        Assert.Equal(2, b.Assignments.Count);
        Assert.Single(Assert.IsType<WithExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(statements[2]).Value).Assignments);

        var error = FirstError("module Probe.Fields\nshape Line { Qty: Integer }\npure F(n: Integer): Line {\n  return Line {\n    Qty: n\n    + 1\n  }\n}\n");
        Assert.Equal((6, 5), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void AFieldValueThatWrapsBeforeTheColonOfAConditional_IsAnError()
    {
        var error = FirstError(
            "module Probe.Fields\nshape Line { Qty: Integer }\npure F(on: Boolean): Line {\n  return Line {\n    Qty: on ? 1\n      : 2\n  }\n}\n");

        Assert.Equal("a line break ends the item above, so this line cannot start with `:`", error.Message);
        Assert.Equal((6, 7), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void FieldsOnOneLineWithoutAComma_AskForACommaOrALineBreak()
    {
        var error = FirstError("module Probe.Fields\nshape Line { Sku: String\n Qty: Integer }\npure F(n: Integer): Line {\n  return Line { Sku: \"a\" Qty: n }\n}\n");

        Assert.Equal("expected `,` or a line break between constructor fields, found `Qty`", error.Message);
        Assert.Equal("separate constructor fields with commas on one line (`{ A: 1, B: 2 }`) or put each on its own line", error.Help);
    }

    [Fact]
    public void Fix_DropsSemicolons_KeepsOneLineFieldsWithCommas_AndPutsMultilineFieldsOnePerLineWithoutCommas()
    {
        const string source = """
            module Probe.Fix
            shape Line { Sku: String
            Qty: Integer }
            pure F(n: Integer): Line {
              let a = Line { Sku: "a", Qty: n, };
              let b = Line { Sku: "b",
                Qty: n };
              return b with { Qty: a.Qty };
            }

            """;

        Assert.Equal("""
            module Probe.Fix

            shape Line {
              Sku: String
              Qty: Integer
            }

            pure F(n: Integer): Line
            {
              let a = Line { Sku: "a", Qty: n }
              let b = Line {
                Sku: "b"
                Qty: n
              }
              return b with { Qty: a.Qty }
            }

            """, Formatter.FormatOrThrow(source, new FormattingOptions(100, IndentStyle.Spaces2)), StringComparer.Ordinal);
    }

    [Fact]
    public void InitWithAndIsListsOnSeparateLines_NeedNoCommas_AndFixKeepsThem()
    {
        const string source = """
            module Probe.Lists

            union Tick {
              Added(Amount: Integer)
            }

            shape Tally {
              Count: Integer
              Sum: Integer

              transitions {
                init {
                  Count: 0
                  Sum: 0
                }

                Tick {
                  Added evt: _ => with {
                    Count: Count + 1
                    Sum: Sum + evt.Amount
                  }
                }

                verify "adds each tick" {
                  [Tick.Added { Amount: 2 }, Tick.Added { Amount: 3 }] is {
                    Count: 2
                    Sum: 5
                  }
                }
              }
            }

            """;

        _ = Module(source);
        Assert.Equal(source, Formatter.FormatOrThrow(source, new FormattingOptions(100, IndentStyle.Spaces2)), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("example One { A: 1, B: 2 }", "example One {\n    A: 1\n    B: 2\n  }")]
    [InlineData("init { A: 0, B: 0 }", "init {\n    A: 0\n    B: 0\n  }")]
    public void Fix_KeepsTheWrittenLayoutOfAnExampleAndAProjectionInit(string oneLine, string multiline)
    {
        var host = oneLine.StartsWith("example", StringComparison.Ordinal)
            ? "shape P {\n  A: Integer\n  B: Integer\n\n  {0}\n}\n"
            : "union Ev {\n  Made\n}\n\nprojection View handles Ev {\n  {0}\n\n  when Made(e) {\n    return state\n  }\n}\n";
        foreach (var list in new[] { oneLine, multiline })
        {
            var source = "module Probe.Layout\n\n" + host.Replace("{0}", list, StringComparison.Ordinal);
            _ = Module(source);
            Assert.Equal(source, Formatter.FormatOrThrow(source, new FormattingOptions(100, IndentStyle.Spaces2)), StringComparer.Ordinal);
        }
    }

    [Fact]
    public void Fix_KeepsAWrittenConjunctionInsideANestedExpectationOneEntry()
    {
        const string source = """
            module Probe.Enum
            enum Color { Red = 1, Blue = 2 }
            shape R { Color: Color }
            pure F(n: Integer): R
              verify "v" {
                (2) is { Color: { Text: == "Blue" && (Color.Text == "Blue" && Color.Red == Color.Red) } }
              }
            { return R { Color: Color.Blue } }
            """;

        var formatted = Formatter.FormatOrThrow(source, new FormattingOptions(100, IndentStyle.Spaces2));

        Assert.Equal("""
            module Probe.Enum

            enum Color {
              Red = 1
              Blue = 2
            }

            shape R {
              Color: Color
            }

            pure F(n: Integer): R
              verify "v" {
                (2) is { Color: { Text: == "Blue" && Color.Text == "Blue" && Color.Red == Color.Red } }
              }
            {
              return R { Color: Color.Blue }
            }

            """, formatted, StringComparer.Ordinal);
        _ = Module(formatted);
    }

    [Fact]
    public void Fix_KeepsEveryComparisonOfANestedExpectationOverTwoFields()
    {
        const string source = """
            module Probe.Nested
            shape C { Name: String, Age: Integer }
            shape Pair { Customer: C, Other: C }
            shape Q { P: Pair }
            pure F(c: C): Q
              verify "v" {
                (C { Name: "x", Age: 3 }) is { P: { Customer: { Name: "x", Age: 3 }, Other: { Name: "x", Age: 3 } } }
              }
            { return Q { P: Pair { Customer: c, Other: c } } }
            """;

        var formatted = Formatter.FormatOrThrow(source, new FormattingOptions(100, IndentStyle.Spaces2));

        Assert.Equal("""
            module Probe.Nested

            shape C {
              Name: String
              Age: Integer
            }

            shape Pair {
              Customer: C
              Other: C
            }

            shape Q {
              P: Pair
            }

            pure F(c: C): Q
              verify "v" {
                (C { Name: "x", Age: 3 }) is {
                  P: { Customer.Name: "x", Customer.Age: 3, Other.Name: "x", Other.Age: 3 }
                }
              }
            {
              return Q { P: Pair { Customer: c, Other: c } }
            }

            """, formatted, StringComparer.Ordinal);
        _ = Module(formatted);
    }

    [Fact]
    public void Fix_KeepsANestedExpectationOnOneLineOrOnePerLine_AsWritten()
    {
        const string source = """
            module Probe.Nested

            shape C {
              Name: String
              Age: Integer
            }

            shape P {
              Customer: C
              Other: C
            }

            pure F(c: C): P
              verify "v" {
                (C { Name: "x", Age: 3 }) is {
                  Customer: {
                    Name: "x"
                    Age: 3
                  }
                  Other: { Name: "x", Age: 3 }
                }
              }
            {
              return P { Customer: c, Other: c }
            }

            """;

        _ = Module(source);
        Assert.Equal(source, Formatter.FormatOrThrow(source, new FormattingOptions(100, IndentStyle.Spaces2)), StringComparer.Ordinal);
    }
}
