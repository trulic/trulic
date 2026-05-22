using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Goes one step beyond compilation: emits C# for a Trulic module, compiles
/// it to an in-memory assembly, loads it, and invokes a generated function
/// via reflection — proving the emitted code is behaviourally correct, not
/// merely buildable.
/// </summary>
public class EmittedCodeExecutionTests
{
    [Fact]
    public void EmittedFunction_ExecutesAndReturnsExpectedResult()
    {
        var module = TrulicParser.Parse("""
            module Test.Exec

            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "ExecAssembly_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());

        // module Test.Exec -> namespace Test.Exec; functions are static
        // methods on the <LastSegment>Functions class.
        var functionsType = assembly.GetType("Test.Exec.ExecFunctions");
        Assert.NotNull(functionsType);

        var add = functionsType!.GetMethod("Add", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(add);

        var result = add!.Invoke(null, new object[] { 17, 25 });

        Assert.NotNull(result);
        Assert.Equal(42, (int)result!);
    }
}
