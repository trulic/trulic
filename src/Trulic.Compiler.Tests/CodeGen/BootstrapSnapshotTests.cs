using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The bootstrap staleness gate (ADR-0018). Trulic.Compiler cannot apply the
/// source generator to itself, so its own .trulic modules ship as a
/// checked-in stage-0 snapshot under <c>src/Trulic.Compiler/Generated/</c>,
/// compiled as ordinary sources. This test re-emits every compiler-internal
/// module through the same <see cref="CodeGenPipeline.EmitProject(System.Collections.Generic.IReadOnlyList{ModuleDecl}, System.Collections.Generic.IReadOnlyList{string}, Compiler.Config.TrulicProjectConfig?)"/>
/// the source generator uses and fails on any drift between the .trulic
/// source and the committed snapshot — so the snapshot can never silently
/// lag the source it was generated from. Regenerate with
/// <c>UPDATE_GOLDENS=1</c> (or <c>trulic compile emit</c>).
/// </summary>
public class BootstrapSnapshotTests
{
    private static readonly string RepoRoot = GoldenFile.RepoRoot();
    private static readonly string CompilerRoot = Path.Combine(RepoRoot, "src", "Trulic.Compiler");
    private static readonly string SnapshotDir = Path.Combine(CompilerRoot, "Generated");

    [Fact]
    public void CheckedInSnapshot_MatchesEmissionOfCompilerModules()
    {
        // Repo-relative forward-slash paths keep the manifest's stamped
        // SourceFile machine-independent, so the snapshot is identical no
        // matter where the checkout lives.
        var trulicFiles = Directory
            .GetFiles(CompilerRoot, "*.trulic", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(RepoRoot, p).Replace('\\', '/'))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        Assert.NotEmpty(trulicFiles);

        var modules = new List<ModuleDecl>();
        foreach (var relPath in trulicFiles)
        {
            var module = TrulicParser.Parse(File.ReadAllText(Path.Combine(RepoRoot, relPath)));
            modules.Add(module);
        }

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Compiler-internal .trulic modules failed analysis:\n" +
            string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        // Discover the same project config `trulic compile emit` discovers
        // (the repo-root trulic.json), so the two advertised regeneration
        // paths can never diverge when the config gains emission-affecting
        // settings (e.g. namespace_prefix).
        var (config, configDiagnostics) = Compiler.Config.TrulicProjectConfigLoader.Discover(CompilerRoot);
        Assert.DoesNotContain(configDiagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var emitted = CodeGenPipeline.EmitProject(modules, trulicFiles, config)
            .ToList();

        foreach (var (hintName, sourceText) in emitted)
        {
            GoldenFile.AssertMatches(
                Path.Combine(SnapshotDir, hintName), sourceText,
                $"Bootstrap snapshot drift in {hintName}: the checked-in stage-0 " +
                "code no longer matches what the compiler emits for its own " +
                ".trulic modules (ADR-0018).");
        }

        // A renamed or removed module must not leave its old snapshot file
        // compiling stale code.
        var expectedNames = emitted.Select(e => e.HintName).ToHashSet(StringComparer.Ordinal);
        var actualNames = Directory.GetFiles(SnapshotDir, "*.g.cs", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .ToList();
        var stale = actualNames.Where(n => !expectedNames.Contains(n!)).ToList();
        if (GoldenFile.UpdateGoldens)
        {
            foreach (var name in stale)
                File.Delete(Path.Combine(SnapshotDir, name!));
        }
        else
        {
            Assert.True(stale.Count == 0,
                "Stale bootstrap snapshot files (no matching emission): "
                + string.Join(", ", stale)
                + ". Re-run with UPDATE_GOLDENS=1 to remove them.");
        }
    }
}
