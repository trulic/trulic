using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class ExpressionEmitterTests
{
    private static string EmitFunction(string body)
    {
        var source = $$"""
            module Test.Expr
            pure Fn(x: Integer): Integer
            {
              {{body}}
            }
            """;
        var module = TrulicParser.Parse(source);
        return string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));
    }

    [Fact]
    public void StringLiteral_EmitsQuotedString()
    {
        var source = """
            module Test.Expr
            pure Fn(x: String): String
            {
              return "hello";
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("\"hello\"", code);
    }

    [Fact]
    public void IntegerLiteral_EmitsNumber()
    {
        var code = EmitFunction("return 42;");

        Assert.Contains("42", code);
    }

    [Fact]
    public void DecimalLiteral_EmitsMSuffix()
    {
        var source = """
            module Test.Expr
            pure Fn(x: Decimal): Decimal
            {
              return 3.14;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("3.14m", code);
    }

    [Fact]
    public void BooleanLiteralTrue_EmitsLowercase()
    {
        var source = """
            module Test.Expr
            pure Fn(x: Boolean): Boolean
            {
              return true;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("true", code);
    }

    [Fact]
    public void BooleanLiteralFalse_EmitsLowercase()
    {
        var source = """
            module Test.Expr
            pure Fn(x: Boolean): Boolean
            {
              return false;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("false", code);
    }

    [Fact]
    public void SomeExpression_EmitsOptionSome()
    {
        var code = EmitFunction("return Some(x);");

        Assert.Contains("Option.Some(", code);
    }

    [Fact]
    public void NoneExpression_EmitsDefault()
    {
        var code = EmitFunction("return none;");

        Assert.Contains("default", code);
    }

    [Fact]
    public void BinaryExpressionAdd_EmitsPlusOperator()
    {
        var code = EmitFunction("return x + 1;");

        Assert.Contains("+", code);
    }

    [Fact]
    public void BinaryExpressionEquals_EmitsDoubleEquals()
    {
        var source = """
            module Test.Expr
            pure Fn(a: Integer, b: Integer): Boolean
            {
              return a == b;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("==", code);
    }

    [Fact]
    public void UnaryNot_EmitsExclamation()
    {
        var source = """
            module Test.Expr
            pure Fn(x: Boolean): Boolean
            {
              return !x;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("!", code);
    }

    [Fact]
    public void MemberAccess_EmitsDotNotation()
    {
        var source = """
            module Test.Expr
            pure Fn(order: Order): Integer
            {
              return order.Total;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".Total", code);
    }

    [Fact]
    public void MemberAccess_Length_EmitsPascalCase()
    {
        var source = """
            module Test.Expr
            pure Fn(s: String): Integer
            {
              return s.length;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".Length", code);
        Assert.DoesNotContain(".length", code);
    }

    [Fact]
    public void CallExpression_Length_EmitsPascalCaseProperty()
    {
        var source = """
            module Test.Expr
            pure Fn(s: String): Integer
            {
              return s.length();
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".Length", code);
        Assert.DoesNotContain(".length", code);
        Assert.DoesNotContain(".Length()", code);
    }

    [Fact]
    public void CallExpression_EmitsFunctionCall()
    {
        var source = """
            module Test.Expr
            pure Fn(a: Integer): Integer
            {
              return Calc(a);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("Calc(a)", code);
    }

    [Fact]
    public void WithExpression_EmitsWithBlock()
    {
        var source = """
            module Test.Expr
            pure Fn(order: Order): Order
            {
              return order with { Total: 100 };
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("with {", code);
    }

    [Fact]
    public void IfExpression_EmitsTernary()
    {
        var source = """
            module Test.Expr
            pure Fn(a: Integer, b: Integer): Integer
            {
              return if (a > b) { a } else { b };
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("?", code);
    }

    [Fact]
    public void LetBinding_EmitsVarDeclaration()
    {
        var code = EmitFunction("""
            let y = x + 1;
                  return y;
            """);

        Assert.Contains("var y =", code);
    }

    [Fact]
    public void ReturnStatement_EmitsReturn()
    {
        var code = EmitFunction("return x;");

        Assert.Contains("return", code);
    }

    [Fact]
    public void RejectStatement_EmitsResultError()
    {
        var source = """
            module Test.Expr

            error TestError {
              Invalid
            }

            pure Fn(x: Integer): Integer
              rejects TestError
            {
              reject TestError.Invalid;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("Result.Error<int, TestError>(", code);
    }

    [Fact]
    public void ContainsKey_EmitsContainsKeyCall()
    {
        var source = """
            module Test.Expr
            pure Fn(m: Map<String, Integer>): Boolean
            {
              return m.containsKey("x");
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".ContainsKey(", code);
        Assert.DoesNotContain(".containsKey(", code);
    }

    [Fact]
    public void Head_EmitsOptionWrappedFirst()
    {
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): Option<Integer>
            {
              return items.head();
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("Option.Some(", code);
        Assert.Contains(".First()", code);
        Assert.Contains("default", code);
        Assert.DoesNotContain("Option.None<", code);
    }

    [Fact]
    public void FirstOrNone_EmitsOptionWrappedFirst()
    {
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): Option<Integer>
            {
              return items.firstOrNone();
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("Option.Some(", code);
        Assert.Contains(".First()", code);
        Assert.Contains("default", code);
    }
}
