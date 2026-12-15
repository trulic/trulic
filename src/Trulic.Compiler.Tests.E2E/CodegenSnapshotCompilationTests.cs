using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Compiles the host code and the verification manifest emitted for each
/// codegen snapshot fixture with Roslyn. <c>CodegenSnapshotTests</c> pins the
/// emitted text; this test proves that the pinned text also builds.
/// </summary>
public class CodegenSnapshotCompilationTests
{
    private static readonly string SnapshotsDir =
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "CodeGen", "Snapshots");

    public static TheoryData<string> SnapshotFixtures()
    {
        var data = new TheoryData<string>();
        foreach (var fixture in Directory.GetFiles(SnapshotsDir, "*.trulic")
                     .Select(p => Path.GetFileNameWithoutExtension(p))
                     .OrderBy(n => n, StringComparer.Ordinal))
        {
            data.Add(fixture);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(SnapshotFixtures))]
    public void SnapshotFixture_EmittedCode_Compiles(string fixture)
    {
        // CodegenSnapshotTests proves that each fixture analyzes without errors.
        var module = TrulicParser.Parse(File.ReadAllText(Path.Combine(SnapshotsDir, fixture + ".trulic")));

        // The manifest's Run delegates reference the emitted functions and types,
        // so the host code and the manifest compile only as one unit.
        var emitted = CSharpEmitter.Emit(module).Concat(ManifestEmitter.Emit(module)).ToList();
        var compilation = CSharpCompilation.Create(
            "SnapshotAssembly",
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        RoslynCompilationAssert.NoErrors(
            compilation, emitted, $"Emitted C# for snapshot '{fixture}' has compilation errors");
    }
}
