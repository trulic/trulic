using Spectre.Console;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;

namespace Trulic.Cli.Build;

/// <summary>What one docs render wrote.</summary>
internal sealed record DocsWritten(string OutputDirectory, int Artifacts, int StaleRemoved, int Errors);

/// <summary>
/// Renders the system's docs into <c>docs/generated</c> under the root: the
/// <c>docs.json</c> artifact, one Markdown page per module, the requirements
/// and governance pages when they have entries, and the <c>README.md</c>
/// index. A claim's badge comes from the build's own run, so a failed claim
/// renders as failed (#939).
/// </summary>
internal static class DocsOutput
{
    /// <summary>The output directory under the root.</summary>
    internal const string DefaultOutput = "docs/generated";

    /// <summary>
    /// Writes the docs of <paramref name="run"/>. <paramref name="verified"/>
    /// is false only under the test seam that skips the claims; the pages then
    /// carry no badges.
    /// </summary>
    public static DocsWritten Write(
        TrulicRoot system, VerifyRun run, bool verified, bool verbose, CancellationToken cancellationToken)
    {
        var config = system.Config;
        var modules = run.Modules;
        var outputDir = Path.GetFullPath(Path.Combine(system.Directory, DefaultOutput));
        Directory.CreateDirectory(outputDir);
        var errors = 0;

        string? FileOf(string moduleName) =>
            run.ModuleFiles.TryGetValue(moduleName, out var path) ? ResultOutput.Relative(system.Directory, path) : null;

        void Report(Diagnostic diagnostic, string? file)
        {
            DiagnosticOutput.WriteDiagnosticLine(diagnostic, file);
            if (diagnostic.Severity == DiagnosticSeverity.Error)
                errors++;
        }

        IReadOnlyDictionary<string, string>? verificationStatus = null;
        IReadOnlyDictionary<string, string?>? moduleStatus = null;
        if (verified)
        {
            verificationStatus = DocClaimStatusMap.Build(modules, run.Results, run.SkippedClaims);
            moduleStatus = DocClaimStatusMap.BuildModuleRollup(modules, run.Results);
        }

        // Only a file a previous render recorded in the manifest is ever
        // deleted, so a file this tool did not write survives.
        var writtenPaths = new HashSet<string>(DocumentationManifest.PathComparer);
        var manifestPath = Path.Combine(outputDir, DocumentationManifest.FileName);
        var previousManifest = DocumentationManifest.Read(manifestPath, outputDir);

        void WriteArtifact(string fileName, string contents)
        {
            var path = Path.Combine(outputDir, fileName);
            File.WriteAllText(path, contents);
            writtenPaths.Add(Path.GetFullPath(path));
        }

        WriteArtifact("docs.json", DocumentationJsonEmitter.Emit(
            modules,
            run.Analysis ?? throw new InvalidOperationException("a build that renders docs has an analysis"),
            omitTimestamp: true,
            config: config,
            verificationStatus: verificationStatus));

        // One taint analysis over the whole set, so cross-module extern reach
        // resolves for every module's `reachesExtern` rendering (#280).
        var externTaint = ExternTaintAnalyzer.Analyze(modules);
        foreach (var module in modules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var markdown = DocumentationMarkdownEmitter.Emit(
                module, config, externTaint, out var diagnostics, verificationStatus, modules);
            foreach (var diagnostic in diagnostics)
                Report(diagnostic, FileOf(module.Name));
            WriteArtifact(module.Name + ".md", markdown);
        }

        var requirements = DocumentationMarkdownEmitter.EmitRequirements(modules, config);
        if (requirements is not null)
            WriteArtifact("REQUIREMENTS.md", requirements);

        var governance = DocumentationMarkdownEmitter.EmitTagGovernance(modules);
        if (governance is not null)
            WriteArtifact("GOVERNANCE.md", governance);

        // Written last, so it links exactly the views this render produced.
        WriteArtifact("README.md", DocumentationMarkdownEmitter.EmitIndex(
            modules,
            hasRequirements: requirements is not null,
            hasGovernance: governance is not null,
            moduleStatus: moduleStatus,
            config: config));

        var cleanup = DocumentationManifest.CleanupStale(previousManifest, writtenPaths);
        foreach (var deleted in cleanup.DeletedPaths)
        {
            if (verbose)
                AnsiConsole.MarkupLine($"  [yellow]removed stale[/] {Markup.Escape(Path.GetFileName(deleted))}");
        }
        foreach (var (path, error) in cleanup.Errors)
        {
            AnsiConsole.MarkupLine(
                $"  [red]could not delete stale[/] {Markup.Escape(Path.GetFileName(path))}: {Markup.Escape(error)}");
            errors++;
        }

        DocumentationManifest.Write(manifestPath, outputDir, writtenPaths);
        return new DocsWritten(outputDir, writtenPaths.Count, cleanup.DeletedPaths.Count, errors);
    }
}
