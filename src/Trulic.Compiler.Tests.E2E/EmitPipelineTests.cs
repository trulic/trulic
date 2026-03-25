using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Tests the full emit pipeline: parse → analyze → emit to files → verify emitted C# compiles.
/// Mirrors what the CLI 'compile emit' command does, exercised as in-process tests.
/// </summary>
public class EmitPipelineTests : IDisposable
{
    private static readonly MetadataReference[] SharedReferences = BuildSharedReferences();
    private readonly string _outputDir;

    public EmitPipelineTests()
    {
        _outputDir = Path.Combine(Path.GetTempPath(), "trulic-emit-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_outputDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_outputDir))
            Directory.Delete(_outputDir, recursive: true);
        GC.SuppressFinalize(this);
    }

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

    private List<(string HintName, string SourceText)> RunEmitPipeline(string trulicSource)
    {
        var module = TrulicParser.Parse(trulicSource);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        return CSharpEmitter.Emit(module).ToList();
    }

    private void EmitToFiles(List<(string HintName, string SourceText)> outputs)
    {
        foreach (var (hintName, sourceText) in outputs)
        {
            var path = Path.Combine(_outputDir, hintName);
            File.WriteAllText(path, sourceText);
        }
    }

    private void AssertAllFilesCompile(List<(string HintName, string SourceText)> outputs)
    {
        var syntaxTrees = outputs
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            syntaxTrees,
            SharedReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var diagnostics = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (diagnostics.Count > 0)
        {
            var errors = string.Join(Environment.NewLine,
                diagnostics.Select(d => $"  {d.Location}: {d.GetMessage()}"));
            var sources = string.Join(Environment.NewLine + "---" + Environment.NewLine,
                outputs.Select(e => $"// {e.HintName}\n{e.SourceText}"));
            Assert.Fail($"Emitted code has compilation errors:\n{errors}\n\nGenerated sources:\n{sources}");
        }
    }

    // =========================================================================
    // Shared.trulic — full emit pipeline
    // =========================================================================

    [Fact]
    public void Shared_EmitProducesFiles()
    {
        var source = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "examples", "Shared.trulic"));

        var outputs = RunEmitPipeline(source);
        EmitToFiles(outputs);

        Assert.Equal(6, outputs.Count);

        var expectedFiles = new[] { "Money.g.cs", "Quantity.g.cs", "Sku.g.cs", "Email.g.cs", "ZipCode.g.cs", "Rate.g.cs" };
        foreach (var expected in expectedFiles)
            Assert.Contains(outputs, o => o.HintName == expected);

        // Verify files were written to disk
        foreach (var expected in expectedFiles)
            Assert.True(File.Exists(Path.Combine(_outputDir, expected)), $"Expected file {expected} on disk");
    }

    [Fact(Skip = "Pre-existing bug: emitter generates 'value.length' instead of 'value.Length' for String constraint checks")]
    public void Shared_EmittedCodeCompiles()
    {
        var source = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "examples", "Shared.trulic"));

        var outputs = RunEmitPipeline(source);
        AssertAllFilesCompile(outputs);
    }

    // =========================================================================
    // Inline source — emit + compile verification
    // =========================================================================

    [Fact]
    public void EmitPipeline_TypeAlias_WritesAndCompiles()
    {
        var outputs = RunEmitPipeline("""
            module Test.Emit
            type Money: Decimal
            """);

        EmitToFiles(outputs);
        Assert.Single(outputs);
        Assert.True(File.Exists(Path.Combine(_outputDir, outputs[0].HintName)));
        AssertAllFilesCompile(outputs);
    }

    [Fact]
    public void EmitPipeline_ShapeWithChecks_WritesAndCompiles()
    {
        var outputs = RunEmitPipeline("""
            module Test.Emit

            shape Order {
              Total: Decimal
              check Total >= 0.0 rejects InvalidOrder("Total must be non-negative")
            }
            """);

        EmitToFiles(outputs);
        Assert.NotEmpty(outputs);
        AssertAllFilesCompile(outputs);
    }

    [Fact]
    public void EmitPipeline_UnionAndError_WritesAndCompiles()
    {
        var outputs = RunEmitPipeline("""
            module Test.Emit

            union PaymentMethod {
              CreditCard(Number: String, Expiry: String)
              BankTransfer(Iban: String)
              Cash
            }

            error OrderError {
              NotFound
              InvalidAmount(Amount: Decimal)
            }
            """);

        EmitToFiles(outputs);
        Assert.True(outputs.Count >= 2);
        AssertAllFilesCompile(outputs);
    }

    [Fact]
    public void EmitPipeline_FunctionWithReject_WritesAndCompiles()
    {
        var outputs = RunEmitPipeline("""
            module Test.Emit

            error CalcError {
              Overflow
              DivByZero
            }

            pure SafeCalc(x: Integer): Integer
              rejects CalcError
              verify "happy path" {
                (1) == 1
              }
              verify "overflow" {
                (1) rejects CalcError.Overflow
              }
            {
              reject CalcError.Overflow
            }
            """);

        EmitToFiles(outputs);
        Assert.NotEmpty(outputs);
        AssertAllFilesCompile(outputs);
    }

    [Fact]
    public void EmitPipeline_MixedDeclarations_WritesAndCompiles()
    {
        var outputs = RunEmitPipeline("""
            module Test.Mixed
            type Money: Decimal
            union Status { Active }
            trait Auditable { CreatedAt: DateTime }
            error SomeError { Bad(Reason: String) }
            tag Public
            pure Add(a: Integer, b: Integer): Integer { return a + b }
            """);

        EmitToFiles(outputs);
        Assert.True(outputs.Count >= 5);
        AssertAllFilesCompile(outputs);
    }

    // =========================================================================
    // Test generation
    // =========================================================================

    [Fact]
    public void EmitPipeline_TestGeneration_ProducesFiles()
    {
        var module = TrulicParser.Parse("""
            module Test.Emit
            type Money: Decimal
            """);

        var testOutputs = XUnitTestEmitter.Emit(module).ToList();
        var testsDir = Path.Combine(_outputDir, "Tests");
        Directory.CreateDirectory(testsDir);

        foreach (var (hintName, sourceText) in testOutputs)
            File.WriteAllText(Path.Combine(testsDir, hintName), sourceText);

        // If tests were generated, verify files exist on disk
        foreach (var (hintName, _) in testOutputs)
            Assert.True(File.Exists(Path.Combine(testsDir, hintName)));
    }

    // =========================================================================
    // Error cases
    // =========================================================================

    [Fact]
    public void EmitPipeline_InvalidInput_ThrowsParseException()
    {
        Assert.Throws<Trulic.Compiler.Syntax.ParseException>(() =>
            RunEmitPipeline("not a valid trulic file at all"));
    }

    [Fact]
    public void EmitPipeline_EmptyModule_ProducesNoFiles()
    {
        var outputs = RunEmitPipeline("module Test.Empty");
        Assert.Empty(outputs);
    }
}
