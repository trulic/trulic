using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip behavioural tests for <see cref="ExpressionEmitter"/>: emit C# for
/// a range of expression forms, compile, execute, and assert the computed
/// result. Mutation run #32 left <see cref="ExpressionEmitter"/> with 132
/// surviving mutants — the emitter was exercised (the C# compiled) but no test
/// checked what the emitted expression *evaluated to*, so a flipped operator or
/// dropped operand survived. Asserting exact results kills the Arithmetic,
/// Logical, Equality, and Statement mutations the compile-only tests miss.
/// </summary>
public class ExpressionEvaluationTests
{
    private static Assembly Compile(string trulicSource)
    {
        var module = TrulicParser.Parse(trulicSource);
        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName));
        var compilation = CSharpCompilation.Create(
            "TrulicExprEval_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emit failed");
        peStream.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(peStream.ToArray());
    }

    private static object? Invoke(Assembly asm, string module, string function, params object[] args)
    {
        var type = asm.GetType($"{module}.{module.Split('.').Last()}Functions")
            ?? throw new InvalidOperationException($"Functions type for '{module}' not found");
        var method = type.GetMethod(function, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Method '{function}' not found");
        return method.Invoke(null, args);
    }

    [Fact]
    public void Arithmetic_RespectsPrecedence()
    {
        var asm = Compile("""
            module Test.Expr
            pure Calc(a: Integer, b: Integer, c: Integer): Integer { return a + b * c; }
            """);
        // 2 + 3*4 = 14. A '*' → '+' mutation gives 9; '+' → '-' gives -10.
        Assert.Equal(14, (long)Invoke(asm, "Test.Expr", "Calc", 2, 3, 4)!);
    }

    [Fact]
    public void Subtraction_IsLeftAssociative()
    {
        var asm = Compile("""
            module Test.Expr
            pure Diff(a: Integer, b: Integer, c: Integer): Integer { return a - b - c; }
            """);
        // (10 - 3) - 2 = 5; right-assoc would give 9.
        Assert.Equal(5, (long)Invoke(asm, "Test.Expr", "Diff", 10, 3, 2)!);
    }

    [Fact]
    public void Conjunction_AndComparison()
    {
        var asm = Compile("""
            module Test.Expr
            pure Between(x: Integer, lo: Integer, hi: Integer): Boolean { return x >= lo && x <= hi; }
            """);
        Assert.True((bool)Invoke(asm, "Test.Expr", "Between", 5, 1, 10)!);
        Assert.False((bool)Invoke(asm, "Test.Expr", "Between", 0, 1, 10)!);  // < lo
        Assert.False((bool)Invoke(asm, "Test.Expr", "Between", 11, 1, 10)!); // > hi
        Assert.True((bool)Invoke(asm, "Test.Expr", "Between", 1, 1, 10)!);   // == lo boundary
        Assert.True((bool)Invoke(asm, "Test.Expr", "Between", 10, 1, 10)!);  // == hi boundary
    }

    [Fact]
    public void Disjunction_AndNegation()
    {
        var asm = Compile("""
            module Test.Expr
            pure Outside(x: Integer, lo: Integer, hi: Integer): Boolean { return !(x >= lo && x <= hi); }
            """);
        Assert.False((bool)Invoke(asm, "Test.Expr", "Outside", 5, 1, 10)!);
        Assert.True((bool)Invoke(asm, "Test.Expr", "Outside", 11, 1, 10)!);
    }

    [Fact]
    public void UnaryMinus_NegatesOperand()
    {
        var asm = Compile("""
            module Test.Expr
            pure Negate(a: Integer): Integer { return -a; }
            """);
        Assert.Equal(-7, (long)Invoke(asm, "Test.Expr", "Negate", 7)!);
        Assert.Equal(4, (long)Invoke(asm, "Test.Expr", "Negate", -4)!);
    }

    [Fact]
    public void IfExpression_SelectsBranchByCondition()
    {
        var asm = Compile("""
            module Test.Expr
            pure Max(a: Integer, b: Integer): Integer { return if (a > b) { a } else { b }; }
            """);
        Assert.Equal(9, (long)Invoke(asm, "Test.Expr", "Max", 9, 4)!);
        Assert.Equal(8, (long)Invoke(asm, "Test.Expr", "Max", 3, 8)!); // else branch
    }

    [Fact]
    public void Equality_DistinguishesEqualFromUnequal()
    {
        var asm = Compile("""
            module Test.Expr
            pure Same(a: Integer, b: Integer): Boolean { return a == b; }
            """);
        Assert.True((bool)Invoke(asm, "Test.Expr", "Same", 3, 3)!);
        Assert.False((bool)Invoke(asm, "Test.Expr", "Same", 3, 4)!);
    }
}
