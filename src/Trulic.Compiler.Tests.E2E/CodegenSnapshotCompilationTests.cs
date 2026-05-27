using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Compiles the C# emitted for every codegen snapshot fixture — host code
/// and the generated verification manifest — with Roslyn. The
/// <see cref="Trulic.Compiler.Tests"/> snapshot suite pins the
/// emitted text byte-for-byte; this suite proves that pinned text is also
/// buildable, so an ABI golden can never be a non-compiling artifact.
/// </summary>
public class CodegenSnapshotCompilationTests
{
    private static readonly string SnapshotsDir =
        Path.Combine(AppContext.BaseDirectory, "snapshots");

    public static IEnumerable<object[]> SnapshotFixtures() =>
        Directory.EnumerateFiles(SnapshotsDir, "*.trulic")
            .Select(p => new object[] { Path.GetFileNameWithoutExtension(p) })
            .OrderBy(o => (string)o[0], StringComparer.Ordinal);

    [Fact]
    public void SnapshotFixtures_AreDiscovered()
    {
        // Guards against the content-copy silently breaking, which would
        // otherwise turn the theory below into a green no-op.
        Assert.True(Directory.Exists(SnapshotsDir),
            $"Snapshot fixtures directory not found: {SnapshotsDir}");
        Assert.NotEmpty(SnapshotFixtures());
    }

    [Theory]
    [MemberData(nameof(SnapshotFixtures))]
    public void SnapshotFixture_EmittedCode_Compiles(string fixture)
    {
        var source = File.ReadAllText(Path.Combine(SnapshotsDir, fixture + ".trulic"));
        var module = TrulicParser.Parse(source);

        // Run semantic analysis — the pipeline never bypasses the analyzer,
        // so a fixture that is not valid Trulic fails here rather than having
        // its (invalid) codegen silently compiled.
        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            $"Snapshot fixture '{fixture}' failed semantic analysis:\n" +
            string.Join(Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        // Emit the host code and the generated verification manifest
        // together: the manifest's Run delegates reference the emitted
        // functions and domain types, so they only form a valid
        // compilation as one unit.
        var emitted = CSharpEmitter.Emit(module)
            .Concat(ManifestEmitter.Emit(module))
            .ToList();

        Assert.NotEmpty(emitted);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "SnapshotAssembly",
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (errors.Count > 0)
        {
            var detail = string.Join(Environment.NewLine,
                errors.Select(d => $"  {d.Location}: {d.GetMessage()}"));
            var sources = string.Join(Environment.NewLine + "---" + Environment.NewLine,
                emitted.Select(e => $"// {e.HintName}\n{e.SourceText}"));
            Assert.Fail(
                $"Emitted C# for snapshot '{fixture}' has compilation errors:\n{detail}\n\n" +
                $"Generated sources:\n{sources}");
        }
    }
}
