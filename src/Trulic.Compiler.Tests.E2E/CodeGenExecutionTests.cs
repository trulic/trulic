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
    private static readonly MetadataReference[] SharedReferences = BuildSharedReferences();

    private static MetadataReference[] BuildSharedReferences()
    {
        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var dlls = new[]
        {
            typeof(object).Assembly.Location,
            Path.Combine(runtimeDir, "System.Runtime.dll"),
            Path.Combine(runtimeDir, "System.Collections.dll"),
            Path.Combine(runtimeDir, "System.Collections.Immutable.dll"),
            Path.Combine(runtimeDir, "System.Linq.dll"),
            Path.Combine(runtimeDir, "System.Console.dll"),
            Path.Combine(runtimeDir, "netstandard.dll"),
            typeof(Trulic.Runtime.Result).Assembly.Location,
        };
        return dlls
            .Where(File.Exists)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToArray();
    }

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
            SharedReferences,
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
}
