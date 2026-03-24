using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Compiler.Tests.CodeGen;

public class TestEmitterTests
{
    private static string EmitTests(string source)
    {
        var module = TrulicParser.Parse(source);
        var outputs = XUnitTestEmitter.Emit(module).ToList();
        return string.Join("\n", outputs.Select(o => o.SourceText));
    }

    [Fact]
    public void FunctionWithEqualityVerify_GeneratesAssertEqual()
    {
        var code = EmitTests("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
                (5) == 10
              }
            {
              return n * 2
            }
            """);

        Assert.Contains("Assert.Equal(", code);
        Assert.Contains("Double(", code);
    }

    [Fact]
    public void FunctionWithRejectsVerify_GeneratesIsErrorAssertion()
    {
        var code = EmitTests("""
            module Test.V

            error DivError {
              DivByZero
            }

            pure SafeDiv(a: Integer, b: Integer): Integer
              rejects DivError
              verify "Rejects on zero" {
                (10, 0) rejects DivError.DivByZero
              }
            {
              return a / b
            }
            """);

        Assert.Contains("Assert.True(result.IsError)", code);
    }

    [Fact]
    public void FunctionWithPatternVerify_GeneratesMultipleAssertEqual()
    {
        var code = EmitTests("""
            module Test.V

            shape Point {
              X: Integer
              Y: Integer
            }

            pure MakePoint(x: Integer, y: Integer): Point
              verify "Creates point" {
                (1, 2) is {
                  X: 1,
                  Y: 2,
                }
              }
            {
              return Point { X: x, Y: y }
            }
            """);

        Assert.Contains("Assert.Equal(1, value.X)", code);
        Assert.Contains("Assert.Equal(2, value.Y)", code);
    }

    [Fact]
    public void FunctionWithNoVerifyBlocks_NoTestOutput()
    {
        var code = EmitTests("""
            module Test.V

            pure Add(a: Integer, b: Integer): Integer {
              return a + b
            }
            """);

        Assert.Equal("", code);
    }

    [Fact]
    public void TestClassNaming_MatchesFunctionName()
    {
        var code = EmitTests("""
            module Test.V

            pure CalculateTotal(a: Integer): Integer
              verify "Basic calc" {
                (5) == 5
              }
            {
              return a
            }
            """);

        Assert.Contains("public class CalculateTotalTests", code);
    }

    [Fact]
    public void TestMethod_HasFactAttribute()
    {
        var code = EmitTests("""
            module Test.V

            pure Identity(n: Integer): Integer
              verify "Returns same" {
                (42) == 42
              }
            {
              return n
            }
            """);

        Assert.Contains("[Fact]", code);
    }

    [Fact]
    public void EqualityVerify_WithRejectsFunction_ChecksIsOk()
    {
        var code = EmitTests("""
            module Test.V

            error MyError {
              Bad
            }

            pure SafeOp(n: Integer): Integer
              rejects MyError
              verify "Success case" {
                (5) == 5
              }
            {
              return n
            }
            """);

        Assert.Contains("Assert.True(result.IsOk)", code);
        Assert.Contains("Assert.Equal(", code);
    }

    [Fact]
    public void TestEmitter_GeneratesCorrectNamespace()
    {
        var code = EmitTests("""
            module Test.V

            pure Id(n: Integer): Integer
              verify "identity" {
                (1) == 1
              }
            {
              return n
            }
            """);

        Assert.Contains("namespace Test_V.Tests;", code);
    }

    [Fact]
    public void TestEmitter_GeneratesUsings()
    {
        var code = EmitTests("""
            module Test.V

            pure Id(n: Integer): Integer
              verify "identity" {
                (1) == 1
              }
            {
              return n
            }
            """);

        Assert.Contains("using Xunit;", code);
        Assert.Contains("using Trulic.Runtime;", code);
    }

    [Fact]
    public void MultipleAssertions_GenerateMultipleTestMethods()
    {
        var code = EmitTests("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
                (5) == 10
              }
            {
              return n * 2
            }
            """);

        Assert.Contains("_Case1", code);
        Assert.Contains("_Case2", code);
    }

    [Fact]
    public void HintName_IncludesModuleAndFunctionName()
    {
        var module = TrulicParser.Parse("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
              }
            {
              return n * 2
            }
            """);

        var outputs = XUnitTestEmitter.Emit(module).ToList();
        Assert.Single(outputs);
        Assert.Contains("DoubleTests", outputs[0].HintName);
    }
}
