using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Full-pipeline check: parses a Trulic module, runs semantic analysis,
/// emits C#, compiles it to an in-memory assembly, loads it, and invokes a
/// generated function via reflection — proving the emitted code is
/// behaviourally correct, not merely buildable.
/// </summary>
public class EmittedCodeExecutionTests
{
    [Fact]
    public void EmittedFunction_ExecutesAndReturnsExpectedResult()
    {
        var module = TrulicParser.Parse("""
            module Test.Exec

            pure Add(a: Integer, b: Integer): Integer
              verify "Add sums its operands" {
                (17, 25) == 42
              }
            {
              return a + b;
            }
            """);

        // Run the analysis stage the codegen pipeline depends on: a module
        // that fails contract/semantic checks must never reach emission.
        var analysis = SemanticAnalyzer.Analyze([module]);
        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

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
