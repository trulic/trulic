using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

public class NegativeParserTests
{
    private static void AssertParseFailure(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);

        // Either TryParse returned null module with diagnostics,
        // or if it somehow returned a module, we still want to know.
        Assert.True(
            module is null || diagnostics.Count > 0,
            $"Expected parse failure but got success for input: {source}");
    }

    // =========================================================================
    // Missing or malformed module declaration
    // =========================================================================

    [Fact]
    public void MissingModuleDeclaration_Fails()
    {
        AssertParseFailure("shape Order { Id: String }");
    }

    [Fact]
    public void ModuleWithoutName_Fails()
    {
        AssertParseFailure("module");
    }

    [Fact]
    public void CompletelyEmptyInput_Fails()
    {
        AssertParseFailure("");
    }

    [Fact]
    public void RandomGarbageText_Fails()
    {
        AssertParseFailure("@#$%^&*() not valid trulic code at all!!!");
    }

    // =========================================================================
    // Shape errors
    // =========================================================================

    [Fact]
    public void Shape_MissingClosingBrace_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            shape Order {
              Id: String
            """);
    }

    [Fact]
    public void Shape_MissingColonInField_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            shape Order {
              Id String
            }
            """);
    }

    // =========================================================================
    // Function errors
    // =========================================================================

    [Fact]
    public void Function_MissingReturnType_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Process(input: String)
            {
              return input;
            }
            """);
    }

    [Fact]
    public void Function_ExternFunction_ParsesSuccessfully()
    {
        var module = TrulicParser.Parse("""
            module Test.Stdlib

            extern Process(input: String): String
            """);
        var func = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.Equal(FunctionKind.Extern, func.Kind);
        Assert.Null(func.Body);
        Assert.Equal("Process", func.Name);
    }

    [Fact]
    public void Function_PureWithoutBody_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Process(input: String): String
            """);
    }

    // =========================================================================
    // Union errors
    // =========================================================================

    [Fact]
    public void Union_NoVariants_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            union Status {
            }
            """);
    }

    // =========================================================================
    // Type alias errors
    // =========================================================================

    [Fact]
    public void TypeAlias_MissingBaseType_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            type Money:
            """);
    }

    // =========================================================================
    // Expression / syntax errors
    // =========================================================================

    [Fact]
    public void IncompleteExpression_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Add(a: Integer, b: Integer): Integer
            {
              return a +;
            }
            """);
    }

    [Fact]
    public void DuplicateCommaInParameterList_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Process(a: String,, b: Integer): String
            {
              return a;
            }
            """);
    }

    // =========================================================================
    // Missing semicolons in blocks
    // =========================================================================

    [Fact]
    public void MissingSemicolon_AfterReturn_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Add(a: Integer, b: Integer): Integer
            {
              return a + b
            }
            """);
    }

    [Fact]
    public void MissingSemicolon_AfterLet_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Calc(x: Integer): Integer
            {
              let y = x + 1
              return y;
            }
            """);
    }

    [Fact]
    public void MissingSemicolon_AfterReject_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            error CalcError { Overflow }

            pure SafeCalc(x: Integer): Integer
              rejects CalcError
            {
              reject CalcError.Overflow
            }
            """);
    }

    [Fact]
    public void MissingSemicolon_AfterEmit_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            union MyEvent { Happened }

            contextual DoWork(x: Integer): Integer
              emits MyEvent
              using [Moment]
            {
              emit MyEvent.Happened
              return x;
            }
            """);
    }

    [Fact]
    public void MissingSemicolon_MultipleStatements_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Calc(x: Integer): Integer
            {
              let y = x + 1;
              return y
            }
            """);
    }

    // =========================================================================
    // Missing parentheses around if condition
    // =========================================================================

    [Fact]
    public void IfWithoutParentheses_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Max(a: Integer, b: Integer): Integer
            {
              if a > b {
                return a;
              } else {
                return b;
              }
            }
            """);
    }

    [Fact]
    public void IfWithOnlyOpeningParen_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Max(a: Integer, b: Integer): Integer
            {
              if (a > b {
                return a;
              }
            }
            """);
    }

    [Fact]
    public void IfExpressionWithoutParentheses_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Max(a: Integer, b: Integer): Integer
            {
              return if a > b { a } else { b };
            }
            """);
    }

    // =========================================================================
    // Lexer-level errors
    // =========================================================================

    [Fact]
    public void UnterminatedString_ReportsSpecificDiagnostic()
    {
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Bad

            pure Greet(name: String): String
            {
              return "hello;
            }
            """);

        Assert.Null(module);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UnterminatedString);
    }

    // =========================================================================
    // Theory: various malformed inputs
    // =========================================================================

    [Theory]
    [InlineData("module")]
    [InlineData("")]
    [InlineData("pure")]
    [InlineData("shape")]
    [InlineData("union")]
    [InlineData("{{{")]
    [InlineData("module Test\nshape { }")]
    public void MalformedInput_Fails(string source)
    {
        AssertParseFailure(source);
    }
}
