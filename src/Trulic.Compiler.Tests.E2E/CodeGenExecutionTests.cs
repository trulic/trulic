using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Parses Trulic source, emits C#, compiles it to an in-memory assembly,
/// loads it, and invokes the generated methods. This is a stronger guarantee
/// than <see cref="CodeGenCompilationTests"/>: it proves the generated code
/// not only compiles but produces the expected runtime results.
/// </summary>
public class CodeGenExecutionTests
{
    private static Assembly CompileToAssembly(string trulicSource)
    {
        var module = TrulicParser.Parse(trulicSource);
        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "TrulicExecTest_" + Guid.NewGuid().ToString("N"),
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);

        if (!emitResult.Success)
        {
            var errors = string.Join(Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}"));
            var sources = string.Join(Environment.NewLine + "---" + Environment.NewLine,
                emitted.Select(e => $"// {e.HintName}\n{e.SourceText}"));
            Assert.Fail($"Emit failed:\n{errors}\n\nGenerated sources:\n{sources}");
        }

        peStream.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(peStream.ToArray());
    }

    private static MethodInfo GetFunction(Assembly asm, string moduleName, string functionName)
    {
        var className = moduleName.Split('.').Last() + "Functions";
        var fullTypeName = $"{moduleName}.{className}";
        var type = asm.GetType(fullTypeName)
            ?? throw new InvalidOperationException($"Type '{fullTypeName}' not found in emitted assembly");
        return type.GetMethod(functionName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Method '{functionName}' not found on '{fullTypeName}'");
    }

    // -----------------------------------------------------------------
    // Lambda collection intrinsics — verify runtime behavior, not just
    // that the emitted C# compiles.
    // -----------------------------------------------------------------

    [Fact]
    public void Lambda_InMap_TransformsEachElement()
    {
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Transform(items: List<Integer>): List<Integer>
            {
              return items.map(x => x + 1);
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Transform");
        var input = TrulicList.Of(1, 2, 3);
        var result = (TrulicList<int>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of(2, 3, 4), result);
    }

    [Fact]
    public void Lambda_InFilter_KeepsMatchingElements()
    {
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Positives(items: List<Integer>): List<Integer>
            {
              return items.filter(x => x > 0);
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Positives");
        var input = TrulicList.Of(-1, 0, 1, 2, -3, 4);
        var result = (TrulicList<int>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of(1, 2, 4), result);
    }

    [Fact]
    public void Lambda_UnderscoreDiscardParameter_IgnoresInput()
    {
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Zeros(items: List<Integer>): List<Integer>
            {
              return items.map(_ => 0);
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Zeros");
        var input = TrulicList.Of(5, 10, 15);
        var result = (TrulicList<int>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of(0, 0, 0), result);
    }

    [Fact]
    public void Lambda_ParameterCollidesWithCSharpKeyword_RunsCorrectly()
    {
        // `params` collides with a C# reserved keyword; the emitter must
        // escape it as `@params` in *both* the parameter position and every
        // reference inside the body for the generated code to run.
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Shift(items: List<Integer>): List<Integer>
            {
              return items.map(params => params + 1);
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Shift");
        var input = TrulicList.Of(10, 20, 30);
        var result = (TrulicList<int>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of(11, 21, 31), result);
    }

    // -----------------------------------------------------------------
    // UFCS — verify the rewrite produces runnable C#, not just
    // compilable C#. The `CodeGenCompilationTests` suite only checks
    // that emitted code compiles; these cases pin down argument order
    // and that the rewrite fires inside nested AST positions.
    // -----------------------------------------------------------------

    [Fact]
    public void Ufcs_SingleArgument_PassesReceiverAsFirstArg()
    {
        var asm = CompileToAssembly("""
            module Test.Ufcs
            pure Double(n: Integer): Integer { return n * 2; }
            pure Run(x: Integer): Integer {
              return x.Double();
            }
            """);

        var method = GetFunction(asm, "Test.Ufcs", "Run");
        var result = (int)method.Invoke(null, [21])!;

        Assert.Equal(42, result);
    }

    [Fact]
    public void Ufcs_ExtraArgument_PreservesArgumentOrder()
    {
        // Receiver must become the *first* argument; the explicit `(y)`
        // argument must follow. Swapping them would still compile but
        // produce the wrong answer for non-commutative functions.
        var asm = CompileToAssembly("""
            module Test.Ufcs
            pure Subtract(a: Integer, b: Integer): Integer { return a - b; }
            pure Run(x: Integer, y: Integer): Integer {
              return x.Subtract(y);
            }
            """);

        var method = GetFunction(asm, "Test.Ufcs", "Run");
        var result = (int)method.Invoke(null, [10, 3])!;

        Assert.Equal(7, result);
    }

    [Fact]
    public void Ufcs_InsideConstructExpr_RunsCorrectly()
    {
        // Regression guard for the ConstructExpr traversal gap: the
        // rewriter must descend into `Box { Value: i.Triple() }` so
        // that the emitted C# constructs the shape with the transformed
        // value, not with a literal method call on an int.
        var asm = CompileToAssembly("""
            module Test.Ufcs
            shape Box { Value: Integer }
            pure Triple(n: Integer): Integer { return n * 3; }
            pure Make(i: Integer): Box {
              return Box { Value: i.Triple() };
            }
            """);

        var method = GetFunction(asm, "Test.Ufcs", "Make");
        var box = method.Invoke(null, [4])!;
        var value = (int)box.GetType().GetProperty("Value")!.GetValue(box)!;

        Assert.Equal(12, value);
    }
}
