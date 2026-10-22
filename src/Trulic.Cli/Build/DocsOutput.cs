using Spectre.Console;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;

namespace Trulic.Cli.Build;

/// <summary>What one docs render wrote.</summary>
internal sealed record DocsWritten(string OutputDirectory, int Artifacts, int Errors);

/// <summary>
/// Renders the system's docs into <c>docs/generated</c> under the root, in the
/// formats <c>docs.formats</c> names: <c>docs.json</c> for <c>json</c>, and for
/// <c>markdown</c> one page per module, the requirements and governance pages
/// when they have entries, and the <c>README.md</c> index. A claim's badge
/// comes from the build's own run, so a failed claim renders as failed (#939).
/// </summary>
/// <remarks>
/// Trulic owns the folder: each render goes into a temporary folder that then
/// replaces <c>docs/generated</c> whole, so neither a stale page nor a
/// hand-made file survives a build.
/// </remarks>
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
        TrulicRoot system, VerifyRun run, bool verified, CancellationToken cancellationToken)
    {
        var config = system.Config;
        var formats = config.Docs;
        var modules = run.Modules;
        var outputDir = Path.GetFullPath(Path.Combine(system.Directory, DefaultOutput));
        var parentDir = Path.GetDirectoryName(outputDir)!;
        Directory.CreateDirectory(parentDir);
        // A sibling of the output, so the swap is a rename on one volume.
        var stagingDir = Path.Combine(parentDir, ".generated-staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        var errors = 0;
        var written = 0;

        string? FileOf(string moduleName) =>
            run.ModuleFiles.TryGetValue(moduleName, out var path) ? ResultOutput.Relative(system.Directory, path) : null;

        void Report(Diagnostic diagnostic, string? file)
        {
            DiagnosticOutput.WriteDiagnosticLine(diagnostic, file);
            if (diagnostic.Severity == DiagnosticSeverity.Error)
                errors++;
        }

        void WriteArtifact(string fileName, string contents)
        {
            File.WriteAllText(Path.Combine(stagingDir, fileName), contents);
            written++;
        }

        try
        {
            IReadOnlyDictionary<string, string>? verificationStatus = null;
            IReadOnlyDictionary<string, string?>? moduleStatus = null;
            if (verified)
            {
                verificationStatus = DocClaimStatusMap.Build(modules, run.Results, run.SkippedClaims);
                moduleStatus = DocClaimStatusMap.BuildModuleRollup(modules, run.Results);
            }

            if (formats.Renders(DocsConfig.Json))
            {
                WriteArtifact("docs.json", DocumentationJsonEmitter.Emit(
                    modules,
                    run.Analysis ?? throw new InvalidOperationException("a build that renders docs has an analysis"),
                    config: config,
                    verificationStatus: verificationStatus));
            }

            // The pages are rendered whatever the formats, because their
            // diagnostics (an unknown tracker, a transition the diagram cannot
            // draw) belong to the source, not to the Markdown output.
            var markdown = formats.Renders(DocsConfig.Markdown);
            // One taint analysis over the whole set, so cross-module extern reach
            // resolves for every module's `reachesExtern` rendering (#280).
            var externTaint = ExternTaintAnalyzer.Analyze(modules);
            foreach (var module in modules)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = DocumentationMarkdownEmitter.Emit(
                    module, config, externTaint, out var diagnostics, verificationStatus, modules);
                foreach (var diagnostic in diagnostics)
                    Report(diagnostic, FileOf(module.Name));
                if (markdown)
                    WriteArtifact(module.Name + ".md", page);
            }

            if (markdown)
            {
                var requirements = DocumentationMarkdownEmitter.EmitRequirements(modules, config);
                if (requirements is not null)
                    WriteArtifact("REQUIREMENTS.md", requirements);

                var governance = DocumentationMarkdownEmitter.EmitTagGovernance(modules);
                if (governance is not null)
                    WriteArtifact("GOVERNANCE.md", governance);

                WriteArtifact("README.md", DocumentationMarkdownEmitter.EmitIndex(
                    modules,
                    hasRequirements: requirements is not null,
                    hasGovernance: governance is not null,
                    moduleStatus: moduleStatus,
                    config: config));
            }

            Swap(stagingDir, outputDir);
        }
        catch (IOException ex)
        {
            AnsiConsole.MarkupLine(
                $"[red]Could not replace {Markup.Escape(outputDir)}[/]: {Markup.Escape(ex.Message)}");
            errors++;
        }
        catch (UnauthorizedAccessException ex)
        {
            AnsiConsole.MarkupLine(
                $"[red]Could not replace {Markup.Escape(outputDir)}[/]: {Markup.Escape(ex.Message)}");
            errors++;
        }
        finally
        {
            TryDelete(stagingDir);
        }

        return new DocsWritten(outputDir, written, errors);
    }

    /// <summary>
    /// Puts <paramref name="staging"/> in place of <paramref name="output"/>.
    /// The old folder is renamed aside first, so a failed move leaves it
    /// where it was.
    /// </summary>
    private static void Swap(string staging, string output)
    {
        if (!Directory.Exists(output))
        {
            Directory.Move(staging, output);
            return;
        }

        var retired = Path.Combine(
            Path.GetDirectoryName(output)!, ".generated-retired-" + Guid.NewGuid().ToString("N"));
        Directory.Move(output, retired);
        try
        {
            Directory.Move(staging, output);
        }
        catch
        {
            Directory.Move(retired, output);
            throw;
        }

        Directory.Delete(retired, recursive: true);
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
