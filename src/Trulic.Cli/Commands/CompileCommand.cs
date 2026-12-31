using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Build;
using Trulic.Cli.ProofChecking;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Fixes;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using MutationBaseline = Trulic.Verification.Mutation.MutationBaseline;
using MutationResults = Trulic.Verification.Mutation.MutationResults;
using ReportKind = Trulic.Cli.CliPolicy.ReportKind;
using ResultCount = Trulic.Verification.VerificationPolicy.ResultCount;
using VerificationPolicyFunctions = Trulic.Verification.VerificationPolicy.VerificationPolicyFunctions;

namespace Trulic.Cli.Commands;

public sealed class CompileCommand : AsyncCommand<CompileCommand.Settings>
{
    public sealed class Settings : DiagnosticSettings
    {
        [CommandOption("-v|--verbose")]
        [Description("Show every claim, exploration plan and result")]
        public bool Verbose { get; init; }

        [CommandOption("--report <KIND=PATH>")]
        [Description("Write a report: junit=<file>, trx=<file>, cobertura=<file> (.trulic line and decision coverage), proofs=<dir> (checked Z3 proof artifacts) or diagnostics=<file> (JSON of each diagnostic and its fixes). Repeat for several kinds")]
        public string[] Reports { get; init; } = [];

        [CommandOption("--docs-source <MODE>")]
        [Description("Override docs.source for this build: none (default), links or embedded. Workspace member limits still apply")]
        public string? DocsSource { get; init; }

        [CommandOption("--explore")]
        [Description("Show each exploration result")]
        public bool Explore { get; init; }

        [CommandOption("--no-explore")]
        [Description("Skip exploration for this build")]
        public bool NoExplore { get; init; }

        [CommandOption("--no-discover")]
        [Description("Skip the search for limits that no claim states")]
        public bool NoDiscover { get; init; }

        [CommandOption("--explore-rule <NAME>")]
        [Description("Explore one rule or transition owner by full name")]
        public string? Rule { get; init; }

        [CommandOption("--explore-budget <COUNT>")]
        [Description("Set the project limit from 1 to 100000 inputs (default 1000)")]
        public string? Budget { get; init; }

        [CommandOption("--explore-seed <SEED>")]
        [Description("Set a nonnegative 32-bit seed for exploration (default 42)")]
        public string? Seed { get; init; }

        [CommandOption("--explore-engines <MODE>")]
        [Description("Use evaluator (default) or both to compare with generated C#")]
        public string? Engines { get; init; }

        [CommandOption("--explore-claims <MODE>")]
        [Description("Check assertions on extra inputs (on or off, default on)")]
        public string? Claims { get; init; }

        [CommandOption("--update-baseline")]
        [Description("Write mutation-baseline.json in the project's folder, or in each member's folder in a workspace, with each declaration's hashes, typed variant verdicts and sample evidence")]
        public bool UpdateBaseline { get; init; }
    }

    private static readonly AsyncLocal<bool> SkipClaimsOverride = new();

    internal static IDisposable WithoutClaims()
    {
        var previous = SkipClaimsOverride.Value;
        SkipClaimsOverride.Value = true;
        return new Restore(() => SkipClaimsOverride.Value = previous);
    }

    public const int CancelledExitCode = 130;

    protected override async Task<int> ExecuteAsync(
        CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        using var output = settings.Begin("compile");
        var exit = await RunAsync(settings, cancellationToken).ConfigureAwait(false);
        return output?.Write(exit) ?? exit;
    }

    private static async Task<int> RunAsync(Settings settings, CancellationToken cancellationToken)
    {
        if (ExplorationOutput.Invalid(settings) is { } message)
        {
            settings.Output?.Error(message);
            AnsiConsole.WriteLine(message);
            return 1;
        }
        if (settings.DocsSource is { } mode && !DocsConfig.IsSourceMode(mode))
        {
            settings.Output?.Error("--docs-source requires none, links or embedded.");
            AnsiConsole.MarkupLine("[red]Error:[/] --docs-source requires none, links or embedded.");
            return 1;
        }
        if (!ReportRequests.TryParse(settings.Reports, CommandInput.StartDirectory, out var reports, out var reportError))
        {
            settings.Output?.Error("Give each --report a distinct kind and path, such as junit=results.xml.");
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(reportError)}");
            return 1;
        }

        if (settings.Output is { } output && reports.Results is { } results)
        {
            results.ReportWriteFailure = output.Error;
            if (results.Diagnostics is { } diagnostics) output.Diagnostics = diagnostics;
        }
        using var collected = DiagnosticOutput.WithReport(reports.Results?.Diagnostics ?? settings.Output?.Diagnostics);
        try
        {
            return await BuildAsync(settings, reports, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            reports.Results?.Error("Build cancelled", CommandInput.StartDirectory);
            reports.Results?.Write();
            AnsiConsole.MarkupLine("[yellow]Build cancelled.[/]");
            return CancelledExitCode;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            settings.Output?.Error("Cannot read or write a build file.");
            reports.Results?.Error("Build interrupted", CommandInput.StartDirectory);
            reports.Results?.Write();
            AnsiConsole.MarkupLine($"[red]Build failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static async Task<int> BuildAsync(Settings settings, ReportRequests reports, CancellationToken cancellationToken)
    {
        var path = reports.PathOf(k => k is ReportKind.Variants.Proofs);
        ProofArtifactWriter? export;
        try
        {
            export = path is null ? null : new ProofArtifactWriter(path);
        }
        catch (Exception ex) when (IsProofOutputError(ex))
        {
            AnsiConsole.MarkupLine($"[red]Proof artifact failed:[/] {Markup.Escape(ex.Message)}");
            settings.Output?.Error("Cannot open the proof folder.");
            reports.Results?.Error("Proof artifact failed", CommandInput.StartDirectory);
            reports.Results?.Write(ProjectFolders.Canonical(ProofArtifactWriter.RootOf(path!)));
            AnsiConsole.MarkupLine("[red]Build failed.[/]");
            return 1;
        }
        using var proofs = export;

        if (CommandInput.FindSystem(out var noRoot) is not { } system)
        {
            settings.Output?.Error("No trulic.json found.");
            reports.Results?.Abort("no trulic.json found", CommandInput.StartDirectory, []);
            reports.Results?.Write(proofs is null ? null : ProjectFolders.Canonical(proofs.Root));
            return noRoot;
        }

        var docs = ProjectFolders.Canonical(Path.Combine(system.Directory, DocsOutput.DefaultOutput));
        if (reports.All.Any(r => r.Kind is not ReportKind.Variants.Proofs
            && ProjectFolders.IsAtOrBelow(docs, ProjectFolders.CanonicalOrParent(r.Path))))
        {
            settings.Output?.Error("Keep report files outside docs/generated.");
            AnsiConsole.MarkupLine("[red]Error:[/] Keep report files outside docs/generated.");
            return 1;
        }
        if (settings.DocsSource is { } source)
            system = system.WithDocs(system.Config.Docs.Formats, source);
        if (proofs is not null)
        {
            var root = ProjectFolders.Canonical(proofs.Root);
            if (ProjectFolders.IsAtOrBelow(docs, root)
                || reports.All.Any(r => r.Kind is not ReportKind.Variants.Proofs
                    && ProjectFolders.IsAtOrBelow(root, ProjectFolders.CanonicalOrParent(r.Path))))
            {
                AnsiConsole.MarkupLine("[red]Proof artifact failed:[/] Keep the proof folder separate from generated docs and other report files.");
                settings.Output?.Error("Keep the proof folder separate from generated docs and other report files.");
                reports.Results?.Error("Proof artifact failed", root);
                reports.Results?.Write(root);
                return 1;
            }
        }

        if (system.IsWorkspace && !system.HasErrors)
            return await BuildWorkspaceAsync(system, settings, reports, proofs, cancellationToken).ConfigureAwait(false);
        var outcome = await BuildProjectAsync(system, settings, reports, proofs, member: null, cancellationToken)
            .ConfigureAwait(false);
        return outcome.Exit;
    }

    /// <summary>How a workspace compile runs one member: paths shown from the workspace folder, the member's folder
    /// relative to the workspace, and the coverage kept for the workspace's report.</summary>
    private sealed record MemberBuild(
        string DisplayRoot,
        string MemberFolder,
        bool KeepsCoverage,
        bool SkipExploration);

    /// <summary>One project's compile: its exit code, its run or partial failed docs, and why it stopped.</summary>
    private sealed record ProjectOutcome(
        TrulicRoot Project,
        int Exit,
        WorkspaceMemberRun? Run,
        PartialProjectDocs? PartialDocs = null,
        Trulic.Compiler.Docs.DocBuildStatus? ConfigAbortStatus = null);

    /// <summary>A workspace compile (ADR-0050): every member in the order of its references, then one set of
    /// reports and one <c>docs/generated/</c> under the workspace folder.</summary>
    private static async Task<int> BuildWorkspaceAsync(
        TrulicRoot workspace, Settings settings, ReportRequests reports, ProofArtifactWriter? proofs, CancellationToken cancellationToken)
    {
        using var sourceRoot = DiagnosticOutput.WithSourceRoot(workspace.Directory);
        (reports.Results?.Diagnostics ?? settings.Output?.Diagnostics)?.Enter(workspace.Directory, workspace.ConfigPath);
        foreach (var diag in workspace.Diagnostics)
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);

        var members = InReferenceOrder(workspace.Members);
        var selector = settings.NoExplore ? null : settings.Rule ?? workspace.Config.Verify?.Explore?.Rule;
        TrulicRoot? owner = null;
        if (selector is not null)
        {
            owner = ExplorationOutput.Owner(members, selector, cancellationToken);
            if (owner is null)
            {
                const string error = "Exploration failed: no workspace member declares the selected module.";
                settings.Output?.Error(error);
                AnsiConsole.WriteLine(error);
                reports.Results?.Error("Invalid exploration rule", workspace.ConfigPath, error);
                reports.Results?.Write();
                return 1;
            }
            if (settings.Rule is null && owner.Config.Verify?.Explore?.Rule != selector)
                AnsiConsole.WriteLine("Exploration uses the member's verify settings. They replace the workspace rule selection.");
        }
        var outcomes = new List<ProjectOutcome>(members.Count);
        foreach (var member in members)
        {
            var folder = MemberFolder(workspace, member);
            AnsiConsole.MarkupLine($"[bold]Member {Markup.Escape(folder)}[/]");
            var build = new MemberBuild(
                workspace.Directory, folder, reports.PathOf(k => k is ReportKind.Variants.Cobertura) is not null,
                owner is not null && owner != member
                    && (settings.Rule is not null || !member.Config.WrittenKeys.Contains("verify")));
            var source = CliPolicy.CliPolicyFunctions.MemberSource(workspace.Config.Docs.Source ?? DocsConfig.None,
                member.Config.Docs.MemberSource ?? DocsConfig.Embedded);
            outcomes.Add(await BuildProjectAsync(member.WithDocs(workspace.Config.Docs.Formats, source), settings, reports, proofs, build, cancellationToken).ConfigureAwait(false));
        }

        (reports.Results?.Diagnostics ?? settings.Output?.Diagnostics)?.Enter(workspace.Directory, workspace.ConfigPath);
        var runs = outcomes.Select(o => o.Run).OfType<WorkspaceMemberRun>().ToList();
        var errors = 0;
        var proofErrors = 0;
        var found = WorkspaceFindings(workspace, runs);
        foreach (var finding in found)
            DiagnosticOutput.WriteDiagnosticLine(finding.Diagnostic, finding.SourceFile);
        var workspaceErrors = found.Where(f => f.Diagnostic.Severity == DiagnosticSeverity.Error).ToList();
        errors += workspaceErrors.Count;
        if (!SkipClaimsOverride.Value)
        {
            if (workspaceErrors.Count == 0)
                MutationResults.Merge(workspace.Directory, members.Select(m => m.Directory));
            else
                MutationResults.RecordSkipped(workspace.Directory);
        }

        if (workspaceErrors.Count > 0)
        {
            reports.Results?.Abort("workspace errors", workspaceErrors[0].SourceFile ?? workspace.ConfigPath,
                [.. workspaceErrors.Select(e => new AttributedDiagnostic(null, e.Diagnostic, e.SourceFile))]);
        }
        else if (outcomes.All(o => o.Run is not null))
        {
            if (proofs is not null)
            {
                proofErrors = await PrepareProofsAsync(proofs, cancellationToken).ConfigureAwait(false);
                errors += proofErrors;
            }
            if (reports.PathOf(k => k is ReportKind.Variants.Cobertura) is { } coveragePath)
            {
                WriteCoverage(
                    coveragePath,
                    [.. runs.SelectMany(r => r.Coverage ?? Trulic.Verification.Coverage.TrulicCoverage.Compute(r.Run))],
                    workspace.Directory);
            }
        }

        var docsInputs = outcomes
            .Select(o => new WorkspaceMemberDocsInput(o.Project, o.Run, o.PartialDocs, o.ConfigAbortStatus))
            .ToList();
        var docs = DocsOutput.WriteWorkspace(
            workspace, docsInputs, workspaceErrors, proofErrors, !SkipClaimsOverride.Value, cancellationToken);
        errors += docs.Errors;
        if (docs.Replaced)
        {
            AnsiConsole.MarkupLine(
                $"Docs: {docs.Artifacts} file(s) written to [blue]{Markup.Escape(docs.OutputDirectory)}[/].");
        }

        var failed = outcomes.Count(o => o.Exit != 0);
        errors += FinishReports(reports.Results, settings.Output, workspace.Directory, proofErrors, docs.Errors,
            proofs, workspace: true, failed == 0 && errors == 0, cancellationToken);
        if (failed > 0 || errors > 0)
        {
            AnsiConsole.MarkupLine(
                $"[red]Workspace build failed[/]{(failed > 0 ? $" ({failed} of {outcomes.Count} member(s) failed)" : "")}.");
            return 1;
        }
        AnsiConsole.MarkupLine($"[green]Workspace build passed[/] ({outcomes.Count} member(s)).");
        return 0;
    }

    /// <summary>What a workspace checks across its members (ADR-0050): one module name is one file across the
    /// members and the projects they reference, since the docs and the language server know a module by its name;
    /// and the members link each tracker prefix one way, since the docs have one requirements index.</summary>
    private static List<WorkspaceFinding> WorkspaceFindings(
        TrulicRoot workspace, IReadOnlyList<WorkspaceMemberRun> runs)
    {
        var found = new List<WorkspaceFinding>();
        string Shown(string path) => Path.GetRelativePath(workspace.Directory, path).Replace('\\', '/');

        var declaredIn = new Dictionary<string, string>(StringComparer.Ordinal);
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var run in runs)
        {
            var modules = run.Run.Modules;
            for (var i = 0; i < modules.Count && i < run.Run.ModulePaths.Count; i++)
            {
                var path = Path.GetFullPath(run.Run.ModulePaths[i]);
                var name = modules[i].Name;
                if (!declaredIn.TryGetValue(name, out var first))
                {
                    declaredIn[name] = path;
                    continue;
                }
                // A folder link names one file by two paths.
                if (ProjectFolders.SamePath(ProjectFolders.Canonical(first), ProjectFolders.Canonical(path)) || !reported.Add(name))
                    continue;
                found.Add(new WorkspaceFinding(
                    new Diagnostic(
                        DiagnosticCodes.DuplicateModule,
                        $"'{Shown(first)}' and '{Shown(path)}' both declare the module '{name}'. A module name is unique in a workspace and in the projects its members reference.",
                        DiagnosticSeverity.Error,
                        modules[i].Location),
                    Shown(path),
                    DuplicateModule: name));
            }
        }

        var trackers = new Dictionary<string, (string Url, string Member)>(StringComparer.Ordinal);
        foreach (var run in runs)
        {
            var folder = Shown(run.Project.Directory);
            foreach (var (prefix, url) in run.Project.Config.Trackers)
            {
                if (!trackers.TryGetValue(prefix, out var known))
                {
                    trackers[prefix] = (url, folder);
                    continue;
                }
                if (known.Url == url)
                    continue;
                var conflict = new Diagnostic(
                    DiagnosticCodes.WorkspaceTrackerConflict,
                    $"The members '{known.Member}' and '{folder}' link the tracker '{prefix}' to different URLs. The docs of a workspace link each identifier one way: give the members one URL for '{prefix}'.",
                    DiagnosticSeverity.Error,
                    new Trulic.Compiler.Syntax.SourceLocation(0, 0));
                if (TrulicProjectConfigLoader.TryApplyOverride(conflict, workspace.Config, out var configured))
                    found.Add(new WorkspaceFinding(configured, Shown(run.Project.ConfigPath)));
            }
        }
        return found;
    }

    /// <summary>The members, each after the members it references, else in the order the workspace lists them.</summary>
    internal static List<TrulicRoot> InReferenceOrder(IReadOnlyList<TrulicRoot> members)
    {
        var ordered = new List<TrulicRoot>(members.Count);
        void Place(TrulicRoot member)
        {
            if (ordered.Contains(member))
                return;
            // A project's references list every project it reaches, each before the projects that reference it.
            foreach (var reference in member.References)
            {
                if (members.FirstOrDefault(m => ProjectFolders.SamePath(m.ConfigPath, reference.Project.ConfigPath)) is { } listed
                    && !ordered.Contains(listed))
                    ordered.Add(listed);
            }
            ordered.Add(member);
        }
        foreach (var member in members)
            Place(member);
        return ordered;
    }

    private static string MemberFolder(TrulicRoot workspace, TrulicRoot member) =>
        Path.GetRelativePath(workspace.Directory, member.Directory).Replace('\\', '/');

    private static void WriteCoverage(
        string coveragePath, IReadOnlyList<Trulic.Verification.Coverage.FunctionCoverage> coverage, string root)
    {
        if (Path.GetDirectoryName(coveragePath) is { Length: > 0 } coverageDirectory)
            Directory.CreateDirectory(coverageDirectory);
        File.WriteAllText(coveragePath, Trulic.Verification.Coverage.CoberturaExporter.ToCoberturaXml(coverage, root));
        AnsiConsole.MarkupLine($"Coverage report written to [blue]{Markup.Escape(coveragePath)}[/].");
    }

    /// <summary>One project's compile. Alone, it writes the reports, the summary and the docs. As a member of a
    /// workspace compile, it leaves the reports and the docs to the workspace.</summary>
    private static async Task<ProjectOutcome> BuildProjectAsync(
        TrulicRoot system, Settings settings, ReportRequests reports, ProofArtifactWriter? proofs, MemberBuild? member,
        CancellationToken cancellationToken)
    {
        ExplorationFeedback.Clear(system.Directory);
        var displayRoot = member?.DisplayRoot ?? system.Directory;
        using var sourceRoot = DiagnosticOutput.WithSourceRoot(displayRoot);
        (reports.Results?.Diagnostics ?? settings.Output?.Diagnostics)?.Enter(displayRoot, system.ConfigPath);

        foreach (var diag in system.Diagnostics)
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);
        if (system.HasErrors)
        {
            var cause = CommandInput.ErrorCause(system);
            reports.Results?.Abort(cause, system.ConfigPath, [.. system.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => new AttributedDiagnostic(null, d, system.ConfigPath))]);
            if (member is null) reports.Results?.Write();
            AnsiConsole.MarkupLine($"[red]Error:[/] {cause}; aborting the {(member is null ? "build" : "member")}.");
            Trulic.Compiler.Docs.DocBuildStatus? configAbortStatus = null;
            if (member is not null)
            {
                var relConfig = Path.GetRelativePath(displayRoot, system.ConfigPath).Replace('\\', '/');
                var redaction = new Trulic.Compiler.Docs.DocDiagnosticRedaction([]);
                var diags = FailedBuildDocs.SortDiagnostics(system.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => redaction.ToDocDiagnostic(d, moduleName: null, relConfig)));
                configAbortStatus = new Trulic.Compiler.Docs.DocBuildStatus(
                    Trulic.Compiler.Docs.DocBuildOutcome.Failed, [cause], diags, []);
            }
            if (!SkipClaimsOverride.Value) MutationResults.RecordSkipped(system.Directory);
            return new ProjectOutcome(system, 1, null, ConfigAbortStatus: configAbortStatus);
        }

        var config = system.Config;
        var verifies = !SkipClaimsOverride.Value;
        var explore = verifies && !settings.NoExplore && member?.SkipExploration != true;
        var sw = Stopwatch.StartNew();

        var formatting = config.Formatting ?? FormattingOptions.Default;
        var compiledFileHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        var ownCount = system.Sources.Count;
        var ownSources = new ParsedSource[ownCount];
        var ownHashes = new (string Canonical, string Hash)[ownCount];
        var ownFormatDiags = new List<(Diagnostic Diagnostic, string? SourceFile)>[ownCount];
        if (ownCount >= 4)
        {
            Parallel.For(0, ownCount, new ParallelOptions { CancellationToken = cancellationToken }, i =>
            {
                var path = system.Sources[i];
                var bytes = File.ReadAllBytes(path);
                ownHashes[i] = (ProjectFolders.Canonical(path), Trulic.Verification.Mutation.HostSourceStamps.HashBytes(bytes));
                var text = DecodeSourceBytes(bytes);
                var (module, parseDiagnostics, tree) = SourceModule.TryParseWithTree(text, path);
                ownSources[i] = new ParsedSource(path, module, parseDiagnostics) { Tree = tree };
                if (module is null)
                    return;

                var relative = Path.GetRelativePath(displayRoot, path);
                var formatted = Formatter.Format(tree, formatting);
                var diags = new List<(Diagnostic Diagnostic, string? SourceFile)>();
                if (formatted.Output is null)
                {
                    foreach (var d in formatted.Diagnostics)
                        diags.Add((d, relative));
                }
                else if (formatted.Output != text)
                {
                    diags.Add((new Diagnostic(
                        DiagnosticCodes.FileNotFormatted,
                        "File is not formatted. Run `trulic compile fix`.",
                        DiagnosticSeverity.Warning,
                        new Trulic.Compiler.Syntax.SourceLocation(1, 1))
                    {
                        Fix = DiagnosticFixes.Format(tree, formatted.Output),
                    }, relative));
                }
                if (diags.Count > 0)
                    ownFormatDiags[i] = diags;
            });
        }
        else
        {
            for (var i = 0; i < ownCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = system.Sources[i];
                var bytes = File.ReadAllBytes(path);
                ownHashes[i] = (ProjectFolders.Canonical(path), Trulic.Verification.Mutation.HostSourceStamps.HashBytes(bytes));
                var text = DecodeSourceBytes(bytes);
                var (module, parseDiagnostics, tree) = SourceModule.TryParseWithTree(text, path);
                ownSources[i] = new ParsedSource(path, module, parseDiagnostics) { Tree = tree };
                if (module is null)
                    continue;

                var relative = Path.GetRelativePath(displayRoot, path);
                var formatted = Formatter.Format(tree, formatting);
                var diags = new List<(Diagnostic Diagnostic, string? SourceFile)>();
                if (formatted.Output is null)
                {
                    foreach (var d in formatted.Diagnostics)
                        diags.Add((d, relative));
                }
                else if (formatted.Output != text)
                {
                    diags.Add((new Diagnostic(
                        DiagnosticCodes.FileNotFormatted,
                        "File is not formatted. Run `trulic compile fix`.",
                        DiagnosticSeverity.Warning,
                        new Trulic.Compiler.Syntax.SourceLocation(1, 1))
                    {
                        Fix = DiagnosticFixes.Format(tree, formatted.Output),
                    }, relative));
                }
                if (diags.Count > 0)
                    ownFormatDiags[i] = diags;
            }
        }
        var sources = new List<ParsedSource>(ownCount);
        var formatDiagnostics = new List<(Diagnostic Diagnostic, string? SourceFile)>();
        for (var i = 0; i < ownCount; i++)
        {
            sources.Add(ownSources[i]);
            compiledFileHashes[ownHashes[i].Canonical] = ownHashes[i].Hash;
            if (ownFormatDiags[i] is { } diags)
                formatDiagnostics.AddRange(diags);
        }

        var projects = ProjectBoundaries.For(system);
        var refFiles = projects?.ReferenceFiles.ToArray();
        if (refFiles is { Length: >= 4 })
        {
            var refParsed = new ParsedSource[refFiles.Length];
            var refHashes = new (string Canonical, string Hash)[refFiles.Length];
            Parallel.For(0, refFiles.Length, new ParallelOptions { CancellationToken = cancellationToken }, i =>
            {
                var path = refFiles[i];
                var bytes = File.ReadAllBytes(path);
                refHashes[i] = (ProjectFolders.Canonical(path), Trulic.Verification.Mutation.HostSourceStamps.HashBytes(bytes));
                refParsed[i] = ParsedSource.Parse(path, DecodeSourceBytes(bytes));
            });
            for (var i = 0; i < refFiles.Length; i++)
            {
                sources.Add(refParsed[i]);
                compiledFileHashes[refHashes[i].Canonical] = refHashes[i].Hash;
            }
        }
        else if (refFiles is { Length: > 0 })
        {
            foreach (var path in refFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var bytes = File.ReadAllBytes(path);
                compiledFileHashes[ProjectFolders.Canonical(path)] = Trulic.Verification.Mutation.HostSourceStamps.HashBytes(bytes);
                sources.Add(ParsedSource.Parse(path, DecodeSourceBytes(bytes)));
            }
        }

        var run = VerifyRunner.RunParsed(
            sources,
            cacheRoot: system.Directory,
            config,
            system.Directory,
            proofs is null ? null : proofs.Claims.Add,
            cancellationToken,
            execute: verifies,
            projects,
            system.ClaimedSubdirectories,
            collectInputs: explore, reviewFiles: system.ReviewFiles);
        sw.Stop();
        proofs?.AddProject(run);
        (reports.Results?.Diagnostics ?? settings.Output?.Diagnostics)?.Analyzed(run, sources, projects);

        var withheld = FailedExample.WithheldClaims(run.Modules, run.Results, run.Analysis?.Bound);
        var attributed = TrulicProjectConfigLoader.ApplyOverrides(run.ModuleDiagnostics, config)
            .Select(m =>
            {
                string? sourceFile = null;
                if (m.Diagnostic.SourceFile is { Length: > 0 } diagFile)
                    sourceFile = Path.IsPathRooted(diagFile) ? Path.GetRelativePath(displayRoot, diagFile) : diagFile;
                else if (m.ModuleName is not null && run.ModuleFiles.TryGetValue(m.ModuleName, out var f))
                    sourceFile = Path.GetRelativePath(displayRoot, f);
                var finding = m as VerificationDiagnostic;
                var diagnostic = finding?.Result is { } claim && withheld.TryGetValue(claim, out var shown)
                    ? FailedExample.WithholdIn(m.Diagnostic, claim, shown) : m.Diagnostic;
                return new AttributedDiagnostic(m.ModuleName, diagnostic, sourceFile, finding?.Target, finding?.Result);
            })
            .ToList();
        var failures = FailedExample.Describe(run.Modules, run.Results, run.BranchTables, run.Analysis?.Bound);
        settings.Output?.Member(member?.MemberFolder);
        settings.Output?.Build(run, displayRoot, config, failures, withheld);
        if (verifies && !run.StoppedBeforeRunning)
        {
            CheckSnapshotStore.SeedFromCompile(
                system.Directory, run, compiledFileHashes, projects, system.ClaimedSubdirectories, failures, withheld);
        }
        foreach (var failure in failures.Values)
            ResultOutput.RenderResult(failure.Display, displayRoot, failure.Title);
        foreach (var item in attributed)
            DiagnosticOutput.WriteDiagnosticLine(item.Diagnostic, item.SourceFile);

        if (run.Results.Count == 0 && attributed.Any(a => a.Diagnostic.Severity == DiagnosticSeverity.Error))
        {
            if (reports.Results is { } results)
            {
                var errorsBeforeRun = attributed.Where(a => a.Diagnostic.Severity == DiagnosticSeverity.Error).ToList();
                var obligations = errorsBeforeRun.Where(a => a.Diagnostic.Code is
                    DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification
                    or DiagnosticCodes.UntakenOutcome).ToList();
                if (obligations.Count > 0) results.Project(run, obligations, system.ConfigPath);
                var other = errorsBeforeRun.Except(obligations).ToList();
                if (other.Count > 0)
                    results.Abort("compilation errors", other[0].SourceFile ?? displayRoot, other, run.Modules);
            }

            var abortDocErrors = 0;
            var partialDocs = FailedBuildDocs.BuildForAbort(
                system, displayRoot, sources, run, attributed, [], projects,
                linkable: null, member?.MemberFolder, ref abortDocErrors);
            if (member is null)
            {
                var written = DocsOutput.WriteSystem(
                    system.Directory, config.Docs, partialDocs.Build.System, abortDocErrors, cancellationToken);
                if (written.Replaced)
                {
                    AnsiConsole.MarkupLine(
                        $"Docs: {written.Artifacts} file(s) written to [blue]{Markup.Escape(written.OutputDirectory)}[/].");
                }
            }

            if (member is null) reports.Results?.Write();
            AnsiConsole.MarkupLine($"[red]{(member is null ? "Build" : "Member")} aborted due to compilation errors.[/]");
            if (verifies) MutationResults.RecordSkipped(system.Directory);
            return new ProjectOutcome(system, 1, null, partialDocs);
        }

        var errors = attributed.Count(a => a.Diagnostic.Severity == DiagnosticSeverity.Error);
        var untaken = attributed.Count(a => a.Diagnostic.Severity == DiagnosticSeverity.Error
            && a.Diagnostic.Code == DiagnosticCodes.UntakenOutcome);
        var effectiveFormatErrors = new List<AttributedDiagnostic>();
        foreach (var (diag, sourceFile) in formatDiagnostics)
        {
            if (!TrulicProjectConfigLoader.TryApplyOverride(diag, config, out var effective))
                continue;
            DiagnosticOutput.WriteDiagnosticLine(effective, sourceFile);
            if (effective.Severity == DiagnosticSeverity.Error)
            {
                errors++;
                string? moduleName = null;
                if (sourceFile is not null)
                {
                    var full = Path.GetFullPath(Path.Combine(displayRoot, sourceFile));
                    for (var i = 0; i < run.Modules.Count && i < run.ModulePaths.Count; i++)
                    {
                        if (ProjectFolders.SamePath(ProjectFolders.Canonical(run.ModulePaths[i]), ProjectFolders.Canonical(full)))
                        {
                            moduleName = run.Modules[i].Name;
                            break;
                        }
                    }
                }
                effectiveFormatErrors.Add(new AttributedDiagnostic(moduleName, effective, sourceFile));
            }
        }

        var disclosure = new Lazy<DocDiagnosticRedaction>(() =>
            run.Analysis?.Bound is { Count: > 0 } boundForDisclosure
                ? DocDiagnosticRedaction.ForBoundModules(boundForDisclosure)
                : new DocDiagnosticRedaction(run.Modules));
        var domains = settings.Verbose && run.Analysis is { } analysis ? ClaimDomain.Index(analysis) : null;
        foreach (var result in run.Results)
        {
            if (failures.ContainsKey(result) || !settings.Verbose && !ResultOutput.PrintsByDefault(result))
                continue;
            if (disclosure.Value.ProtectsImplementation(result.TargetFunction))
            {
                ResultOutput.RenderResult(result with
                {
                    Message = null, Help = null, Actual = null, Expected = null, Trace = null, CrossCheck = null,
                }, displayRoot, result.TargetFunction);
                continue;
            }
            ResultOutput.RenderResult(withheld.GetValueOrDefault(result, result), displayRoot);
            if (domains?.TryGetValue((result.TargetFunction, result.Line, result.Column), out var calls) == true)
                foreach (var call in calls)
                    AnsiConsole.WriteLine($"       row {call.Row} excludes inputs that {call.Target} rejects (line {call.Line}, column {call.Column})");
        }
        foreach (var claim in run.SkippedClaims)
            ResultOutput.RenderSkipped(claim with
            {
                EntryName = disclosure.Value.Entry(claim.TargetFunction, claim.EntryName, claim.Line, claim.Column),
            }, displayRoot);

        var failOnStates = config.Verify?.FailOn ?? VerifyConfig.DefaultFailOn;
        var failOn = new HashSet<VerificationState>(failOnStates.SelectMany(ToState));
        var failOnSampled = failOnStates.Contains("sampled");
        reports.Results?.Project(run, [.. attributed.Where(a => a.Diagnostic.Severity == DiagnosticSeverity.Error),
            .. effectiveFormatErrors], system.ConfigPath, failOn, failOnSampled);

        IReadOnlyList<Trulic.Verification.Coverage.FunctionCoverage>? computedCoverage = run.OutcomeCoverage;
        var proofErrors = 0;
        if (member is null)
        {
            if (proofs is not null)
            {
                proofErrors = await PrepareProofsAsync(proofs, cancellationToken).ConfigureAwait(false);
                errors += proofErrors;
            }

            if (reports.PathOf(k => k is ReportKind.Variants.Cobertura) is { } coveragePath)
            {
                computedCoverage ??= Trulic.Verification.Coverage.TrulicCoverage.Compute(run);
                WriteCoverage(coveragePath, computedCoverage, system.Directory);
            }
        }
        else if (member.KeepsCoverage)
        {
            computedCoverage ??= Trulic.Verification.Coverage.TrulicCoverage.Compute(run);
        }

        var (verified, failed, unverified, refused) = run.Counts();
        var summary = new Table().Border(TableBorder.Rounded);
        summary.AddColumn("State");
        summary.AddColumn(new TableColumn("Count").RightAligned());
        summary.AddRow("[green]Verified[/]", $"{verified}");
        if (failed > 0) summary.AddRow("[red]Failed[/]", $"{failed}");
        if (unverified > 0) summary.AddRow("[red]Unverified[/]", $"{unverified}");
        if (refused > 0) summary.AddRow("[yellow]Refused[/]", $"{refused}");
        if (run.SkippedClaims.Count > 0) summary.AddRow("[yellow]Skipped[/]", $"{run.SkippedClaims.Count}");
        summary.AddRow("Total", $"{run.Results.Count}");
        summary.AddRow("Time", $"{sw.ElapsedMilliseconds}ms");
        AnsiConsole.Write(summary);
        var answered = run.Results.Where(r => r.CrossCheck is not null).ToList();
        if (answered.Count > 0)
        {
            var confirmed = answered.Count(r => r.CrossCheck!.Kind == CrossCheckKind.Confirmed);
            var disputed = answered.Count(r => r.CrossCheck!.Kind == CrossCheckKind.Disputed);
            var empty = answered.Count(r => r.CrossCheck!.Kind == CrossCheckKind.EmptyDomain);
            var notRun = answered.Count - confirmed - disputed - empty;
            AnsiConsole.MarkupLine(
                $"Cross-check: the run confirmed {confirmed} of {answered.Count} Z3 answer(s)"
                + (disputed > 0 ? $", [red]disputed {disputed}[/]" : "")
                + (empty > 0 ? $", [red]found {empty} claim(s) with an empty assertion domain[/]" : "")
                + (notRun > 0 ? $", and could not run {notRun} (named above)" : "")
                + ".");
        }

        var sampled = run.Results.Count(r => r.State == VerificationState.Verified && r.SampledCases is not null);
        var stateExit = (int)VerificationPolicyFunctions.VerifyExitCode(
            ResultCount.Create(failed).Value, ResultCount.Create(unverified).Value,
            ResultCount.Create(refused).Value, ResultCount.Create(sampled).Value,
            failOn.Contains(VerificationState.Failed),
            failOn.Contains(VerificationState.Unverified),
            failOn.Contains(VerificationState.Refused),
            failOnSampled);

        if (verifies && !run.StoppedBeforeRunning && DiscoveryOutput.Enabled(config, settings))
            run = run with { Discovery = DiscoveryOutput.Run(run, system.Directory, settings.Verbose, settings.Output, cancellationToken) };

        var preloadedBaseline = explore ? MutationGateRunner.Snapshot.Read(system.Directory) : null;
        Action<MutationGateOutcome>? suggest = null;
        Action? publish = null;
        IReadOnlyList<DocSearch> searches = [];
        IReadOnlyList<AttributedDiagnostic> searchErrors = [];
        var explorationErrors = explore
            ? ExplorationOutput.Run(run, system, settings, reports.Results, preloadedBaseline?.Stored, displayRoot, cancellationToken,
                out suggest, out searches, out publish, out searchErrors)
            : 0;
        if (searches.Count > 0) run = run with { Searches = searches };
        if (explorationErrors > 0 && settings.UpdateBaseline)
            AnsiConsole.WriteLine("Exploration failed. The mutation baseline stays unchanged.");

        var mutation = verifies
            ? MutationGate.Run(system, run, settings.UpdateBaseline && explorationErrors == 0,
                hasErrorDiagnostics: errors > untaken,
                hasFailingStates: stateExit != 0 || untaken > 0,
                cancellationToken, settings.Verbose, member?.DisplayRoot, suggest, preloadedBaseline)
            : new MutationGateResult(0, null);
        if (verifies && mutation.Evidence is null) MutationResults.RecordSkipped(system.Directory);
        publish?.Invoke();
        errors += mutation.Errors + explorationErrors + searchErrors.Count;
        reports.Results?.Mutation(mutation, run, system.Directory);
        settings.Output?.Mutation(mutation);

        var postExecErrorDiags = attributed
            .Where(a => a.Diagnostic.Severity == DiagnosticSeverity.Error)
            .Concat(effectiveFormatErrors)
            .Concat(mutation.ErrorDiagnostics ?? [])
            .Concat(searchErrors)
            .ToList();
        var postExecStatus = FailedBuildDocs.BuildPostExecutionStatus(
            run, postExecErrorDiags, failed, unverified, refused, sampled,
            failOn, failOnSampled, mutation.Errors, proofErrors, mutation.SkippedTargets, explorationErrors);

        var docsErrors = 0;
        var docsSettings = ExplorationOutput.SettingsOf(system, run, settings);
        // Docs consume this build's measured or retained mutation evidence. A workspace writes its members' docs.
        if (member is null)
        {
            var docs = DocsOutput.Write(
                system, run, verifies, mutation.Evidence, cancellationToken, computedCoverage,
                buildStatus: postExecStatus, settings: docsSettings);
            docsErrors = docs.Errors;
            errors += docsErrors;
            if (docs.Replaced)
            {
                AnsiConsole.MarkupLine(
                    $"Docs: {docs.Artifacts} file(s) written to [blue]{Markup.Escape(docs.OutputDirectory)}[/].");
            }
        }
        var memberRun = new WorkspaceMemberRun(system, run, mutation.Evidence, computedCoverage, postExecStatus, docsSettings);
        var label = member is null ? "Build" : "Member";

        var clauses = new List<string>();
        var skipped = verifies && (failed > 0 || unverified > 0) ? MutationBaseline.SkippedRowsOf(run) : [];
        if (skipped.Any(row => !failOn.Contains(row.State)))
            clauses.Add("verify.failOn cannot waive skipped mutation analysis");

        var excluded = new List<string>();
        var otherFailed = failed - skipped.Count(row => row.State == VerificationState.Failed);
        var otherUnverified = unverified - skipped.Count(row => row.State == VerificationState.Unverified);
        if (otherFailed > 0 && !failOn.Contains(VerificationState.Failed)) excluded.Add($"{otherFailed} failed");
        if (otherUnverified > 0 && !failOn.Contains(VerificationState.Unverified)) excluded.Add($"{otherUnverified} unverified");
        if (refused > 0 && !failOn.Contains(VerificationState.Refused)) excluded.Add($"{refused} refused");

        if (verifies && run.Results.Count == 0)
            clauses.Add(VerificationRunNotes.NoRowsEvaluated);
        if (!verifies)
        {
            clauses.Add("claims not run");
            clauses.Add("mutation not run");
        }
        if (failOnSampled && sampled > 0)
            clauses.Add($"{sampled} sampled claim(s) fail by verify.failOn");
        if (excluded.Count > 0)
        {
            clauses.Add($"{string.Join(", ", excluded)} excluded by "
                + $"{(config.Verify?.FailOn is not null ? "verify.failOn" : "the default failing set")}"
                + " — see the rows above");
        }
        var note = clauses.Count == 0 ? "" : $" [yellow]({string.Join("; ", clauses)})[/]";

        if (member is null)
            errors += FinishReports(reports.Results, settings.Output, system.Directory, proofErrors, docsErrors,
                proofs, workspace: false, stateExit == 0 && errors == 0, cancellationToken);
        if (stateExit != 0 || errors > 0)
        {
            AnsiConsole.MarkupLine($"[red]{label} failed[/]{note}.");
            return new ProjectOutcome(system, 1, memberRun);
        }

        AnsiConsole.MarkupLine($"[green]{label} passed[/]{note}.");
        return new ProjectOutcome(system, 0, memberRun);
    }

    private static int FinishReports(
        BuildReports? reports, CompactReport? output, string directory, int proofErrors, int docsErrors,
        ProofArtifactWriter? proofs, bool workspace, bool passed, CancellationToken cancellationToken)
    {
        void Error(string cause)
        {
            reports?.Error(cause, directory);
            output?.Error(cause);
        }
        if (proofErrors > 0) Error("Proof artifact failed");
        if (docsErrors > 0) Error("Documentation failed");
        var errors = reports?.Write() ?? 0;
        var publicationErrors = PublishProofs(proofs, workspace, passed && errors == 0, cancellationToken);
        if (publicationErrors > 0)
        {
            Error("Proof publication failed");
            reports?.Write();
        }
        return errors + publicationErrors;
    }

    private static IEnumerable<VerificationState> ToState(string name) => name switch
    {
        "failed" => [VerificationState.Failed],
        "unverified" => [VerificationState.Unverified],
        "refused" => [VerificationState.Refused],
        "sampled" => [],
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "the loader admits no other state"),
    };

    private static async Task<int> PrepareProofsAsync(ProofArtifactWriter proofs, CancellationToken cancellationToken)
    {
        try
        {
            var failures = await proofs.PrepareAsync(cancellationToken).ConfigureAwait(false);
            foreach (var failure in failures)
                AnsiConsole.MarkupLine($"[red]Proof artifact failed:[/] {Markup.Escape(failure.Claim)} ({failure.Status}).");
            return failures.Count;
        }
        catch (Exception ex) when (IsProofOutputError(ex))
        {
            AnsiConsole.MarkupLine($"[red]Proof artifact failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static int PublishProofs(
        ProofArtifactWriter? proofs, bool workspace, bool passed, CancellationToken cancellationToken)
    {
        if (proofs is null) return 0;
        try
        {
            if (proofs.Publish(workspace, passed, cancellationToken))
            {
                var message = proofs.Claims.Any(c => c.Query is not null)
                    ? "Checked proof artifacts written to" : "Proof manifest written to";
                AnsiConsole.MarkupLine($"{message} [blue]{Markup.Escape(proofs.Current)}[/] (build {proofs.BuildId}).");
            }
            return 0;
        }
        catch (Exception ex) when (IsProofOutputError(ex))
        {
            AnsiConsole.MarkupLine($"[red]Proof artifact failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static string DecodeSourceBytes(byte[] bytes)
    {
        using var reader = new StreamReader(
            new MemoryStream(bytes, writable: false),
            System.Text.Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static bool IsProofOutputError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException;

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
