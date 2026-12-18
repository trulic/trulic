using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>The parameter count a collection operation passes its callback, and the statements a lambda block holds (#1670).</summary>
public class LambdaCallbackTests
{
    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

    [Theory]
    [InlineData("xs.fold(0, a => a)", "Integer", 21,
        "`fold` calls its callback with 2 values, and this lambda takes 1; write `(acc, x) => ...`")]
    [InlineData("xs.reduce(a => a)", "Integer", 20,
        "`reduce` calls its callback with 2 values, and this lambda takes 1; write `(a, b) => ...`")]
    [InlineData("xs.map((a, b) => a)", "List<Integer>", 17,
        "`map` calls its callback with 1 value, and this lambda takes 2; write `x => ...`")]
    [InlineData("xs.count((a, b) => true)", "Integer", 19,
        "`count` calls its callback with 1 value, and this lambda takes 2; write `x => ...`")]
    public void ACallbackWithAnotherParameterCount_NamesTheHeadToWrite(string call, string type, int column, string message)
    {
        var errors = Errors($$"""
            module Test.Arity

            pure F(xs: List<Integer>): {{type}}
            {
              return {{call}}
            }
            """);

        var error = Assert.Single(errors, e => e.Code == DiagnosticCodes.IntrinsicCallTypeMismatch);
        Assert.Equal((message, 5, column), (error.Message, error.Location.Line, error.Location.Column));
    }

    /// <summary>The body of a miscounted callback is still typed: a name it reads stays read, and its holes do not
    /// hide the count.</summary>
    [Fact]
    public void ACallbackWithAnotherParameterCount_KeepsTheNamesItReads()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Arity

            pure F(xs: List<Integer>): Integer
            {
              let z = 2
              return xs.fold(0, a => a + z)

              verify "v" {
                ([1]) == 3
              }
            }
            """)]).Diagnostics;

        var only = Assert.Single(diagnostics);
        Assert.Equal((DiagnosticCodes.IntrinsicCallTypeMismatch, 6, 21), (only.Code, only.Location.Line, only.Location.Column));
    }

    [Fact]
    public void ANestedCallbackWithAnotherParameterCount_IsReportedToo()
    {
        var errors = Errors("""
            module Test.Arity

            pure F(xs: List<Integer>): Integer
            {
              return xs.fold(0, a => xs.count((b, c) => true))
            }
            """);

        Assert.Equal(
            [("`fold` calls its callback with 2 values, and this lambda takes 1; write `(acc, x) => ...`", 5, 21),
                ("`count` calls its callback with 1 value, and this lambda takes 2; write `x => ...`", 5, 35)],
            errors.Where(e => e.Code == DiagnosticCodes.IntrinsicCallTypeMismatch)
                .Select(e => (e.Message, e.Location.Line, e.Location.Column)).OrderBy(e => e.Column));
    }

    /// <summary>The returns of a block callback convert to the slot the call gives it, as the branches of a `? :`
    /// do; without a slot, sibling aliases share no type.</summary>
    [Theory]
    [InlineData("List<Integer>", "return xs.map(x => {", "  })", null)]
    [InlineData("Integer", "return xs.fold(0, (acc, x) => {", "  })", null)]
    [InlineData("Integer", "return xs.reduce((a, x) => {", "  })", null)]
    [InlineData("Integer", "let ys = xs.map(x => {", "  })\n  return ys.Length", DiagnosticCodes.DistinctAliasMixing)]
    public void BlockCallbackReturnsOfSiblingAliases_TakeTheCallbackSlot(string type, string head, string tail, string? code)
    {
        var errors = Errors($$"""
            module Test.Siblings

            type UserId: Integer
            type OrderId: Integer

            pure F(xs: List<Integer>, u: UserId, o: OrderId): {{type}}
            {
              {{head}}
                if (x == 0) {
                  return u
                }
                return o
            {{tail}}
            }
            """);

        Assert.Equal(code is null ? [] : [(code, 12)],
            errors.Where(e => e.Code != DiagnosticCodes.MissingHappyPathVerification).Select(e => (e.Code, e.Location.Line)));
    }

    [Theory]
    [InlineData("reject E.Neg", "reject", "return a value that the function tests, and reject there")]
    [InlineData("emit Audit.Seen { N: x }", "emit", "return a value and emit from the function")]
    public void ALambdaBlock_CannotCarryAnEffect(string statement, string keyword, string instead)
    {
        var errors = Errors($$"""
            module Test.Effects

            error E {
              Neg
            }

            union Audit {
              Seen(N: Integer)
            }

            pure F(xs: List<Integer>): List<Integer>
              rejects E
            {
              return xs.map(x => {
                if (x < 0) {
                  {{statement}}
                }
                return x
              })

              verify "v" {
                ([1]) == [1]
                ([-1]) rejects E.Neg
              }
            }
            """);

        var error = Assert.Single(errors, e => e.Code == DiagnosticCodes.EffectfulCallInConditionalPosition);
        Assert.Equal(
            ($"A lambda body cannot `{keyword}`: the callback runs once per element, or not at all, and has no channel for the effect; {instead}",
                16, 7),
            (error.Message, error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void ALambdaBlockThatCanEndWithoutAValue_IsReportedAtTheLambda()
    {
        var errors = Errors("""
            module Test.FallOff

            pure F(xs: List<Integer>): List<Integer>
            {
              return xs.map(x => {
                if (x > 0) {
                  return x
                }
              })

              verify "v" {
                ([1]) == [1]
              }
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(
            (DiagnosticCodes.BodyEndsWithoutValue,
                "The lambda can end without a value: the `if` at line 6 has no `else`, so the body ends when its condition is false.",
                5, 17, "end every path of the lambda's body with `return`"),
            (error.Code, error.Message, error.Location.Line, error.Location.Column, error.Help));
    }

    [Fact]
    public void AStatementAfterALambdaReturn_LeavesTheLambda()
    {
        var errors = Errors("""
            module Test.After

            pure F(xs: List<Integer>): List<Integer>
            {
              return xs.map(x => {
                return x
                let y = x
              })

              verify "v" {
                ([1]) == [1]
              }
            }
            """);

        var error = Assert.Single(errors, e => e.Code == DiagnosticCodes.UnreachableStatement);
        Assert.Equal(
            ("Function 'F': the statement at line 7 is unreachable: the `return` at line 6 leaves the lambda.", 7),
            (error.Message, error.Location.Line));
    }

    [Fact]
    public void AStatementAfterAReturn_InALambdaOfAVerifyRow_LeavesTheLambda()
    {
        var errors = Errors("""
            module Test.After

            pure F(xs: List<Integer>): List<Integer>
            {
              return xs

              verify "v" {
                ([1].map(x => {
                  return x
                  return 2
                })) == [1]
              }
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(
            (DiagnosticCodes.UnreachableStatement,
                "The statement at line 10 is unreachable: the `return` at line 9 leaves the lambda.", 10, 7),
            (error.Code, error.Message, error.Location.Line, error.Location.Column));
    }

    /// <summary>A `return` in a lambda block gives the callback's value, so the function's return type does not
    /// judge it, and a `None` it returns takes the join of the other returns, as a `? :` branch does.</summary>
    [Theory]
    [InlineData("Color", "let sizes = xs.map(x => {\n    if (x < 5) {\n      return Size.Small\n    }\n    return Size.Large\n  })\n  return sizes.Length > 1 ? Color.Red : Color.Blue")]
    [InlineData("Integer", "let ys = xs.map(x => {\n    if (x > 1) {\n      return Some(x)\n    }\n    return None\n  })\n  return ys.Length")]
    public void ALambdaBlockReturn_IsJudgedAsTheCallbackValue(string type, string body)
    {
        var errors = Errors($$"""
            module Test.Returns

            union Color {
              Red
              Blue
            }

            union Size {
              Small
              Large
            }

            pure F(xs: List<Integer>): {{type}}
            {
              {{body}}
            }
            """);

        Assert.Empty(errors.Where(e => e.Code != DiagnosticCodes.MissingHappyPathVerification));
    }

    [Fact]
    public void ARejectingCallInALambdaBlock_NamesTheCallbackLimit()
    {
        var errors = Errors("""
            module Test.Calls

            error E {
              Neg
            }

            pure Checked(x: Integer): Integer
              rejects E
            {
              if (x < 0) {
                reject E.Neg
              }
              return x

              verify "v" {
                (1) == 1
                (-1) rejects E.Neg
              }
            }

            pure F(xs: List<Integer>): List<Integer>
              rejects E
            {
              return xs.map(x => {
                let y = Checked(x)
                return y
              })

              verify "v" {
                ([1]) == [1]
              }
            }
            """);

        var error = Assert.Single(errors, e => e.Code == DiagnosticCodes.EffectfulCallInConditionalPosition);
        Assert.Equal(
            ("Function 'F' calls 'Checked' (which rejects 'E') in a lambda body, which runs only on some paths; "
                + "a callback runs once per element, or not at all, and has no channel for the effect; "
                + "handle the rejection with a `match` on the call", 25, 13),
            (error.Message, error.Location.Line, error.Location.Column));
    }
}
