using Spectre.Console;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Cli.Docs;
using Trulic.Verification;
using Trulic.Verification.Mutation;

namespace Trulic.Cli.Build;

/// <summary>What one docs render wrote. <paramref name="Replaced"/> is false
/// when the folder could not be put in place; nothing was written then.</summary>
internal sealed record DocsWritten(string OutputDirectory, int Artifacts, int Errors, bool Replaced);

/// <summary>
/// Renders the system's docs into <c>docs/generated</c> under the root, in the
/// formats <c>docs.formats</c> names: <c>docs.json</c> for <c>json</c>; for
/// <c>markdown</c> one page per module, the requirements and governance pages
/// when they have entries, and the <c>README.md</c> index; and for <c>html</c>
/// the one self-contained <c>index.html</c> that holds all of them. A claim's badge
/// comes from the build's own run, so a failed claim renders as failed (#939).
/// </summary>
/// <remarks>
/// Trulic owns the folder: each render goes into a temporary folder that then
/// replaces <c>docs/generated</c> whole, so neither a stale page nor a
/// hand-made file survives a build. A staging or retired folder that a
/// crashed build left beside it is removed first. A build holds the system's
/// docs lock, <c>.trulic/docs.lock</c> under the root, from that sweep to the
/// swap, so two builds of one system render one after the other: a second
/// build waits for the lock, and never sweeps or swaps while the first one
/// is between its rename steps.
/// </remarks>
internal static class DocsOutput
{
    /// <summary>The output directory under the root.</summary>
    internal const string DefaultOutput = "docs/generated";

    /// <summary>The single page <c>html</c> writes.</summary>
    internal const string HtmlFileName = "index.html";

    private const string StagingPrefix = ".generated-staging-";
    private const string RetiredPrefix = ".generated-retired-";

    /// <summary>The docs lock under the root. The file stays: a build that
    /// deleted it on release would let a waiting build lock the deleted file
    /// while a third one locks a new file at the same path.</summary>
    internal const string LockPath = ".trulic/docs.lock";

    /// <summary>How long a build waits between two tries of the docs lock.</summary>
    private static readonly TimeSpan LockRetry = TimeSpan.FromMilliseconds(100);

    /// <summary>Called once when a build finds the docs lock held and starts
    /// to wait. A test seam.</summary>
    internal static Action LockWaiting = () => { };

    /// <summary>Deletes the replaced folder. A test seam: a held file makes
    /// this fail on some systems only.</summary>
    internal static Action<string> DeleteRetired = directory => Directory.Delete(directory, recursive: true);

    /// <summary>Moves the staged folder into place. A test seam, as
    /// <see cref="DeleteRetired"/>.</summary>
    internal static Action<string, string> MoveStaging = Directory.Move;

    /// <summary>
    /// Writes the docs of <paramref name="run"/>. <paramref name="verified"/>
    /// is false only under the test seam that skips the claims; the pages then
    /// carry no badges. <paramref name="honoured"/> is the acceptances the
    /// build's mutation step honoured; when the step did not judge them
    /// (null), the trust report lists no accepted survivor, since nothing in
    /// the build checked that the baseline still holds them.
    /// </summary>
    public static DocsWritten Write(
        TrulicRoot system,
        VerifyRun run,
        bool verified,
        IReadOnlyList<(string Target, MutationRatchet.Acceptance Acceptance)>? honoured,
        CancellationToken cancellationToken)
    {
        var config = system.Config;
        var formats = config.Docs;
        var modules = run.Modules;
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

        // At the severity trulic.json gives it, as every other diagnostic of
        // the build is printed and counted: a raised one fails the build, a
        // silenced one is not printed (#1276 pass 8, N15).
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
            held = TakeLock(Path.Combine(system.Directory, LockPath), cancellationToken);
            Directory.CreateDirectory(parentDir);
            SweepLeftovers(parentDir);
            Directory.CreateDirectory(stagingDir);

            IReadOnlyDictionary<string, string>? verificationStatus = null;
            IReadOnlyDictionary<string, string?>? moduleStatus = null;
            IReadOnlyList<ModuleTrustEntry>? buildTrust = null;
            if (verified)
            {
                verificationStatus = DocClaimStatusMap.Build(modules, run.Results, run.SkippedClaims);
                moduleStatus = DocClaimStatusMap.BuildModuleRollup(modules, run.Results);
                buildTrust =
                [
                    .. DocTrustEntries.FromRun(modules, run.Results),
                    .. honoured is not null ? DocTrustEntries.AcceptedSurvivors(modules, honoured) : [],
                ];
            }

            var callerCredit = verified ? Trulic.Verification.Coverage.CallerRows.DocCredit(run) : null;
            if (formats.Renders(DocsConfig.Json))
            {
                WriteArtifact("docs.json", DocumentationJsonEmitter.Emit(
                    modules,
                    run.Analysis ?? throw new InvalidOperationException("a build that renders docs has an analysis"),
                    config: config,
                    verificationStatus: verificationStatus,
                    buildTrust: buildTrust, callerCredit: callerCredit,
                    ownerFigures: verified ? Trulic.Verification.Coverage.TrulicCoverage.Compute(run)
                        .ToDictionary(owner => owner.Target, owner => new DocOwnerFigures(owner.Lines.Count, owner.Outcomes.Count()), StringComparer.Ordinal) : null));
            }

            // The pages are rendered whatever the formats, because their
            // diagnostics (an unknown tracker, a transition the diagram cannot
            // draw) belong to the source, not to the Markdown output.
            var markdown = formats.Renders(DocsConfig.Markdown);
            var html = formats.Renders(DocsConfig.Html);
            // One taint analysis over the whole set, so cross-module extern reach
            // resolves for every module's `reachesExtern` rendering (#280).
            var externTaint = ExternTaintAnalyzer.Analyze(modules);
            var inferred = run.Analysis is { } analysis ? DocInferredTypes.From(analysis) : DocInferredTypes.None;
            // #1278 D: a helper's page quotes the callers' rows that took its
            // outcomes, from this build's run.
            var modulePages = new List<HtmlDocPage>();
            foreach (var module in modules)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = DocumentationMarkdownEmitter.Emit(
                    module, config, externTaint, out var diagnostics, verificationStatus, modules, buildTrust, inferred, callerCredit);
                foreach (var diagnostic in diagnostics)
                    Report(diagnostic, FileOf(module.Name));
                if (markdown)
                    WriteArtifact(module.Name + ".md", page);
                modulePages.Add(new HtmlDocPage("m-" + module.Name, module.Name, page, module.Name));
            }

            if (markdown || html)
            {
                var requirements = DocumentationMarkdownEmitter.EmitRequirements(modules, config);
                var governance = DocumentationMarkdownEmitter.EmitTagGovernance(modules);
                var index = DocumentationMarkdownEmitter.EmitIndex(
                    modules,
                    hasRequirements: requirements is not null,
                    hasGovernance: governance is not null,
                    moduleStatus: moduleStatus,
                    config: config);

                if (markdown)
                {
                    if (requirements is not null)
                        WriteArtifact("REQUIREMENTS.md", requirements);
                    if (governance is not null)
                        WriteArtifact("GOVERNANCE.md", governance);
                    WriteArtifact("README.md", index);
                }

                if (html)
                {
                    List<HtmlDocPage> pages = [new("index", "Modules", index, null), .. modulePages];
                    if (requirements is not null)
                        pages.Add(new HtmlDocPage("requirements", "Requirements", requirements, null));
                    if (governance is not null)
                        pages.Add(new HtmlDocPage("governance", "Tag governance", governance, null));
                    WriteArtifact(HtmlFileName, DocumentationHtmlEmitter.Emit(modules, pages, buildTrust, MermaidScript.Text, callerCredit));
                }
            }

            Swap(stagingDir, outputDir, id);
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

    /// <summary>Takes the docs lock at <paramref name="path"/>, and waits
    /// while another build of the system holds it.</summary>
    private static FileStream TakeLock(string path, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var waiting = false;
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
                LockWaiting();
            }

            cancellationToken.WaitHandle.WaitOne(LockRetry);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Removes the staging and retired folders that a build which
    /// crashed left beside the output. The caller holds the docs lock, so no
    /// other build is using them. One that cannot be removed now is left for
    /// the next build.</summary>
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

    /// <summary>
    /// Puts <paramref name="staging"/> in place of <paramref name="output"/>.
    /// The old folder is renamed aside first, so a failed move leaves it
    /// where it was. Once the new folder is in place, an old one that cannot
    /// be deleted is a warning: the docs were written.
    /// </summary>
    private static void Swap(string staging, string output, string id)
    {
        if (!Directory.Exists(output))
        {
            MoveStaging(staging, output);
            return;
        }

        var retired = Path.Combine(Path.GetDirectoryName(output)!, RetiredPrefix + id);
        Directory.Move(output, retired);
        try
        {
            MoveStaging(staging, output);
        }
        catch
        {
            Directory.Move(retired, output);
            throw;
        }

        try
        {
            DeleteRetired(retired);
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
}
