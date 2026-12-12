using System.Diagnostics;
using Spectre.Console;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Cli.Docs;
using Trulic.Verification;
using Trulic.Verification.Coverage;
using Trulic.Verification.Mutation;

namespace Trulic.Cli.Build;

internal sealed record DocsWritten(string OutputDirectory, int Artifacts, int Errors, bool Replaced);

internal sealed record DocsOutputHooks(
    Action? LockWaiting = null,
    Action<string>? DeleteRetired = null,
    Action<string, string>? MoveStaging = null,
    TimeSpan? LockTimeout = null);

internal static class DocsOutput
{
    internal const string DefaultOutput = "docs/generated";

    internal const string HtmlFileName = "index.html";

    private const string StagingPrefix = ".generated-staging-";
    private const string RetiredPrefix = ".generated-retired-";

    internal const string LockPath = ".trulic/docs.lock";

    private static readonly TimeSpan LockRetry = TimeSpan.FromMilliseconds(100);
    internal static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(60);

    private static readonly AsyncLocal<DocsOutputHooks?> CurrentHooks = new();

    internal static IDisposable Override(DocsOutputHooks hooks)
    {
        var previous = CurrentHooks.Value;
        CurrentHooks.Value = hooks;
        return new Restore(() => CurrentHooks.Value = previous);
    }

    public static DocsWritten Write(
        TrulicRoot system,
        VerifyRun run,
        bool verified,
        IReadOnlyDictionary<string, MutationRatchet.Entry>? evidence,
        CancellationToken cancellationToken,
        IReadOnlyList<FunctionCoverage>? precomputedCoverage = null,
        DocsOutputHooks? hooks = null)
    {
        var activeHooks = hooks ?? CurrentHooks.Value;
        var config = system.Config;
        var formats = config.Docs;
        var modules = run.OwnModules.ToList();
        var outputDir = Path.GetFullPath(Path.Combine(system.Directory, DefaultOutput));
        var parentDir = Path.GetDirectoryName(outputDir)!;
        var id = Guid.NewGuid().ToString("N");
        // A sibling of the output, so the swap is a rename on one volume.
        var stagingDir = Path.Combine(parentDir, StagingPrefix + id);
        FileStream? held = null;
        var errors = 0;
        var staged = 0;
        var replaced = false;

        string? FileOf(string moduleName) =>
            run.ModuleFiles.TryGetValue(moduleName, out var path) ? ResultOutput.Relative(system.Directory, path) : null;

        void Report(Diagnostic diagnostic, string? file)
        {
            if (!TrulicProjectConfigLoader.TryApplyOverride(diagnostic, config, out var configured))
                return;
            DiagnosticOutput.WriteDiagnosticLine(configured, file);
            if (configured.Severity == DiagnosticSeverity.Error)
                errors++;
        }

        void WriteArtifact(string fileName, string contents)
        {
            File.WriteAllText(Path.Combine(stagingDir, fileName), contents);
            staged++;
        }

        try
        {
            held = TakeLock(Path.Combine(system.Directory, LockPath), activeHooks, cancellationToken);
            Directory.CreateDirectory(parentDir);
            SweepLeftovers(parentDir);
            Directory.CreateDirectory(stagingDir);

            DocClaimRun? claims = null;
            IReadOnlyDictionary<string, DocModuleBadge>? moduleBadges = null;
            IReadOnlyList<ModuleTrustEntry>? buildTrust = null;
            if (verified)
            {
                claims = DocClaimStatusMap.Build(modules, run.Results, run.SkippedClaims);
                moduleBadges = DocClaimStatusMap.BuildModuleRollup(modules, run.Results);
                buildTrust =
                [
                    .. DocTrustEntries.FromRun(modules, run.Results),
                    .. evidence is not null ? DocTrustEntries.SampledEquivalences(modules, evidence) : [],
                ];
            }

            var coverage = verified ? (precomputedCoverage ?? TrulicCoverage.Compute(run)) : null;
            var evidenceReport = verified ? DocEvidenceEntries.From(run, evidence, coverage) : null;
            var callerCredit = verified ? CallerRows.DocCredit(run, coverage) : null;
            var build = DocSystemBuilder.Build(
                run.Modules,
                run.Analysis ?? throw new InvalidOperationException("a build that renders docs has an analysis"),
                config,
                new DocRunFacts
                {
                    Claims = claims,
                    ModuleBadges = moduleBadges,
                    BuildTrust = buildTrust,
                    CallerCredit = callerCredit,
                    OwnerFigures = coverage is not null
                        ? coverage
                            .Where(owner => !owner.IsMetadataOnly)
                            .ToDictionary(owner => owner.Target, owner => new DocOwnerFigures(owner.Lines.Count, owner.Outcomes.Count()), StringComparer.Ordinal)
                        : null,
                    Evidence = evidenceReport,
                },
                run.ReferenceModules.Count == 0 ? null : modules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal));
            foreach (var found in build.Diagnostics)
                Report(found.Diagnostic, FileOf(found.Module));
            var docs = build.System;

            if (formats.Renders(DocsConfig.Json))
                WriteArtifact("docs.json", DocumentationJsonEmitter.Emit(docs));

            var markdown = formats.Renders(DocsConfig.Markdown);
            var html = formats.Renders(DocsConfig.Html);
            if (markdown || html)
            {
                // The HTML page reads a recorded result by its mark; the Markdown files carry none.
                var badgeMark = html ? DocumentationHtmlEmitter.NewBadgeMark() : "";
                string Unmarked(string page) => badgeMark.Length == 0 ? page : page.Replace(badgeMark, "");
                var modulePages = new List<HtmlDocPage>();
                foreach (var module in docs.Modules)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var page = DocumentationMarkdownEmitter.Emit(docs, module, badgeMark);
                    if (markdown)
                        WriteArtifact(module.Name + ".md", Unmarked(page));
                    modulePages.Add(new HtmlDocPage("m-" + module.Name, module.Name, page, module.Name));
                }

                var requirements = DocumentationMarkdownEmitter.EmitRequirements(docs);
                var governance = DocumentationMarkdownEmitter.EmitTagGovernance(docs);
                var index = DocumentationMarkdownEmitter.EmitIndex(
                    docs, hasRequirements: requirements is not null, hasGovernance: governance is not null, badgeMark);

                if (markdown)
                {
                    if (requirements is not null)
                        WriteArtifact("REQUIREMENTS.md", requirements);
                    if (governance is not null)
                        WriteArtifact("GOVERNANCE.md", governance);
                    WriteArtifact("README.md", Unmarked(index));
                }

                if (html)
                {
                    List<HtmlDocPage> pages = [new("index", "Modules", index, null), .. modulePages];
                    if (requirements is not null)
                        pages.Add(new HtmlDocPage("requirements", "Requirements", requirements, null));
                    if (governance is not null)
                        pages.Add(new HtmlDocPage("governance", "Tag governance", governance, null));
                    WriteArtifact(HtmlFileName, DocumentationHtmlEmitter.Emit(docs, pages, MermaidScript.Text, badgeMark));
                }
            }

            Swap(stagingDir, outputDir, id, activeHooks);
            replaced = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] could not write the docs into {Markup.Escape(outputDir)}: {Markup.Escape(ex.Message)}");
            errors++;
        }
        finally
        {
            TryDelete(stagingDir);
            held?.Dispose();
        }

        return new DocsWritten(outputDir, replaced ? staged : 0, errors, replaced);
    }

    private static FileStream TakeLock(string path, DocsOutputHooks? hooks, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var waiting = false;
        var timeout = hooks?.LockTimeout ?? DefaultLockTimeout;
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Held: another build of this system is writing its docs.
            }

            if (!waiting)
            {
                waiting = true;
                AnsiConsole.MarkupLine("Waiting for another build of this system to finish writing its docs.");
                hooks?.LockWaiting?.Invoke();
            }

            var elapsed = Stopwatch.GetElapsedTime(started);
            if (elapsed >= timeout)
            {
                throw new IOException(
                    $"timed out after {timeout.TotalSeconds:0.#}s waiting for the docs lock '{path}'; "
                    + "another build may still be running or left a lock behind");
            }

            var remaining = timeout - elapsed;
            var wait = remaining < LockRetry ? remaining : LockRetry;
            cancellationToken.WaitHandle.WaitOne(wait);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static void SweepLeftovers(string parentDir)
    {
        foreach (var path in Directory.EnumerateDirectories(parentDir).ToList())
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith(StagingPrefix, StringComparison.Ordinal)
                || name.StartsWith(RetiredPrefix, StringComparison.Ordinal))
                TryDelete(path);
        }
    }

    private static void Swap(string staging, string output, string id, DocsOutputHooks? hooks)
    {
        var moveStaging = hooks?.MoveStaging ?? Directory.Move;
        var deleteRetired = hooks?.DeleteRetired ?? (static directory => Directory.Delete(directory, recursive: true));

        if (!Directory.Exists(output))
        {
            moveStaging(staging, output);
            return;
        }

        var retired = Path.Combine(Path.GetDirectoryName(output)!, RetiredPrefix + id);
        Directory.Move(output, retired);
        try
        {
            moveStaging(staging, output);
        }
        catch
        {
            Directory.Move(retired, output);
            throw;
        }

        try
        {
            deleteRetired(retired);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine(
                $"[yellow]Warning:[/] the previous docs folder {Markup.Escape(retired)} could not be deleted: "
                + $"{Markup.Escape(ex.Message.TrimEnd('.'))}. The next build removes it.");
        }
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

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
