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

/// <summary>One member's part of a workspace compile: its project, its run, its measured mutation evidence,
/// its coverage and its build status.</summary>
internal sealed record WorkspaceMemberRun(
    TrulicRoot Project,
    VerifyRun Run,
    IReadOnlyDictionary<string, MutationRatchet.Entry>? Evidence,
    IReadOnlyList<FunctionCoverage>? Coverage,
    DocBuildStatus? BuildStatus = null,
    IReadOnlyList<EffectiveSetting>? Settings = null);

/// <summary>One workspace-level diagnostic finding, carrying structured duplicate-module identity for TRULIC2060.</summary>
internal sealed record WorkspaceFinding(Diagnostic Diagnostic, string? SourceFile, string? DuplicateModule = null);

/// <summary>One workspace member's contribution to the workspace docs: either a completed run, a partial failed
/// build, or a config-aborted member.</summary>
internal sealed record WorkspaceMemberDocsInput(
    TrulicRoot Project,
    WorkspaceMemberRun? Run,
    PartialProjectDocs? Partial,
    DocBuildStatus? ConfigAbortStatus);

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
        DocsOutputHooks? hooks = null,
        DocBuildStatus? buildStatus = null,
        IReadOnlyList<EffectiveSetting>? settings = null)
    {
        var errors = 0;
        var build = BuildDocs(
            system.Directory, system, run, verified, evidence, precomputedCoverage,
            run.ReferenceModules.Count == 0 ? null : run.OwnModules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal),
            linkable: null, buildStatus, settings, ref errors);
        return Write(system.Directory, system.Config.Docs, build.System, errors, hooks, cancellationToken);
    }

    public static DocsWritten WriteSystem(
        string directory,
        DocsConfig formats,
        DocSystem docs,
        int errors,
        CancellationToken cancellationToken,
        DocsOutputHooks? hooks = null) =>
        Write(directory, formats, docs, errors, hooks, cancellationToken);

    /// <summary>The docs of a workspace (ADR-0050): each member's docs as its own compile builds them, under its
    /// own settings, merged into one artifact under the workspace folder with the links between members.</summary>
    public static DocsWritten WriteWorkspace(
        TrulicRoot workspace,
        IReadOnlyList<WorkspaceMemberDocsInput> members,
        IReadOnlyList<WorkspaceFinding> workspaceErrors,
        int proofErrors,
        bool verified,
        CancellationToken cancellationToken)
    {
        var errors = 0;
        // A page links to a module of another member, also through a folder link, and to no project outside.
        var memberSources = new HashSet<string>(
            members.SelectMany(m => m.Project.Sources).Select(ProjectFolders.Canonical), ProjectFolders.Comparer);
        var builds = new List<DocMemberBuild>();
        var trackers = new Dictionary<string, string>(StringComparer.Ordinal);
        var conflictingTrackers = new HashSet<string>(StringComparer.Ordinal);
        var statuses = new List<DocBuildStatus>();
        var allReasons = new List<string>();
        var allDiagnostics = new List<DocBuildDiagnostic>();
        var allUnavailable = new List<DocUnavailableModule>();
        var allRejected = new List<DocRejectedClaim>();
        var moduleFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var moduleProjects = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var member in members)
        {
            var folder = Path.GetRelativePath(workspace.Directory, member.Project.Directory).Replace('\\', '/');
            foreach (var (prefix, url) in member.Project.Config.Trackers)
            {
                if (trackers.TryGetValue(prefix, out var existing) && existing != url)
                    conflictingTrackers.Add(prefix);
                else
                    trackers[prefix] = url;
            }

            if (member.Run is { } completed)
            {
                var run = completed.Run;
                var linkable = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < run.Modules.Count && i < run.ModulePaths.Count; i++)
                {
                    if (memberSources.Contains(ProjectFolders.Canonical(run.ModulePaths[i])))
                        linkable.Add(run.Modules[i].Name);
                    if (!run.ReferenceModules.Contains(run.Modules[i].Name))
                    {
                        moduleFiles.TryAdd(run.Modules[i].Name,
                            Path.GetRelativePath(workspace.Directory, run.ModulePaths[i]).Replace('\\', '/'));
                        moduleProjects.TryAdd(run.Modules[i].Name, folder);
                    }
                }
                var build = BuildDocs(
                    workspace.Directory, completed.Project, run, verified, completed.Evidence, completed.Coverage,
                    run.OwnModules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal), linkable, completed.BuildStatus, completed.Settings, ref errors);
                builds.Add(new DocMemberBuild(folder, build));
                if (build.System.Build is { } status)
                    statuses.Add(status);
            }
            else if (member.Partial is { } partial)
            {
                builds.Add(new DocMemberBuild(folder, partial.Build));
                statuses.Add(partial.Status);
            }
            else if (member.ConfigAbortStatus is { } configAbort)
            {
                statuses.Add(configAbort);
            }
        }

        foreach (var prefix in conflictingTrackers)
            trackers.Remove(prefix);

        foreach (var status in statuses)
        {
            if (status.Outcome == DocBuildOutcome.Failed)
            {
                allReasons.AddRange(status.Reasons);
                allDiagnostics.AddRange(status.Diagnostics);
                allUnavailable.AddRange(status.UnavailableModules);
                allRejected.AddRange(status.RejectedClaims);
            }
        }

        var duplicateModuleNames = new HashSet<string>(StringComparer.Ordinal);
        if (workspaceErrors.Count > 0)
        {
            var redaction = new DocDiagnosticRedaction([]);
            allReasons.Add("workspace errors");
            foreach (var finding in workspaceErrors)
            {
                allDiagnostics.Add(redaction.ToDocDiagnostic(finding.Diagnostic, moduleName: null, finding.SourceFile));
                if (finding.DuplicateModule is { Length: > 0 } duplicate)
                    duplicateModuleNames.Add(duplicate);
            }
        }

        if (proofErrors > 0)
            allReasons.Add("proof artifact check failed");

        // Exclude modules that collide across workspace members (TRULIC2060) and any modules that import them.
        if (duplicateModuleNames.Count > 0)
        {
            var excluded = new HashSet<string>(duplicateModuleNames, StringComparer.Ordinal);
            var blocked = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            var allRendered = builds.SelectMany(b => b.Build.System.Modules.Select(m => (Project: b.Project, Module: m))).ToList();
            foreach (var dup in duplicateModuleNames.OrderBy(n => n, StringComparer.Ordinal))
            {
                var matching = allRendered.Where(r => r.Module.Name == dup).ToList();
                if (matching.Count == 0)
                {
                    allUnavailable.Add(new DocUnavailableModule(dup, DocUnavailableKind.Invalid, null, null, []));
                }
                else
                {
                    foreach (var m in matching)
                    {
                        allUnavailable.Add(new DocUnavailableModule(
                            dup, DocUnavailableKind.Invalid,
                            moduleFiles.GetValueOrDefault(dup), m.Project, []));
                    }
                }
            }

            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (var (proj, mod) in allRendered)
                {
                    if (excluded.Contains(mod.Name))
                        continue;
                    var deps = mod.Imports
                        .Select(i => i.Module)
                        .Where(excluded.Contains)
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(d => d, StringComparer.Ordinal)
                        .ToList();
                    if (deps.Count > 0)
                    {
                        excluded.Add(mod.Name);
                        blocked[mod.Name] = deps;
                        allUnavailable.Add(new DocUnavailableModule(
                            mod.Name, DocUnavailableKind.Blocked,
                            moduleFiles.GetValueOrDefault(mod.Name), proj, deps));
                        changed = true;
                    }
                }
            }

            builds = [.. builds.Select(b =>
            {
                var kept = b.Build.System.Modules.Where(m => !excluded.Contains(m.Name)).ToList();
                var keptNames = new HashSet<string>(kept.Select(m => m.Name), StringComparer.Ordinal);
                DocModule CleanLinks(DocModule m) => m with
                {
                    UsedBy = [.. m.UsedBy.Where(u => !excluded.Contains(u))],
                    DeclarationLinks = [.. m.DeclarationLinks.Select(l => l with
                    {
                        UsedBy = [.. l.UsedBy.Where(u => !excluded.Contains(u))],
                        Calls = [.. l.Calls.Where(t => !excluded.Contains(t.Module))],
                        CalledBy = [.. l.CalledBy.Where(t => !excluded.Contains(t.Module))],
                        Types = [.. l.Types.Select(t => t with
                        {
                            Parts = [.. t.Parts.Select(p => p.Target is not null && excluded.Contains(p.Target.Module) ? p with { Target = null } : p)],
                        })],
                    })],
                };
                var prunedSystem = b.Build.System with
                {
                    Modules = [.. kept.Select(CleanLinks)],
                    Requirements = [.. b.Build.System.Requirements
                        .Select(r => r with { FulfilledBy = [.. r.FulfilledBy.Where(a => keptNames.Contains(a.Module))] })
                        .Where(r => r.FulfilledBy.Count > 0)],
                    TagGovernance = [.. b.Build.System.TagGovernance
                        .Select(t => t with
                        {
                            DeclaredIn = [.. t.DeclaredIn.Where(d => !excluded.Contains(d.Module))],
                            AppliedTo = [.. t.AppliedTo.Where(a => keptNames.Contains(a.Module))],
                            PropagatesThrough = [.. t.PropagatesThrough.Where(fn => keptNames.Any(n => fn.StartsWith(n + ".", StringComparison.Ordinal)))],
                        })
                        .Where(t => t.DeclaredIn.Count > 0 || t.AppliedTo.Count > 0)],
                };
                return b with
                {
                    Build = b.Build with
                    {
                        System = prunedSystem,
                        Linked = [.. b.Build.Linked.Where(m => !excluded.Contains(m.Name)).Select(CleanLinks)],
                    },
                };
            })];
        }

        var anyFailed = workspaceErrors.Count > 0
            || proofErrors > 0
            || errors > 0
            || statuses.Any(s => s.Outcome == DocBuildOutcome.Failed);

        var mergedStatus = anyFailed
            ? new DocBuildStatus(
                DocBuildOutcome.Failed,
                [.. allReasons.Distinct(StringComparer.Ordinal)],
                FailedBuildDocs.SortDiagnostics(allDiagnostics),
                FailedBuildDocs.SortUnavailable(allUnavailable))
            {
                RejectedClaims = FailedBuildDocs.SortRejected(allRejected),
            }
            : DocBuildStatus.Passed;

        var nonEmptyBuilds = builds.Where(b => b.Build.System.Modules.Count > 0).ToList();
        var docs = nonEmptyBuilds.Count == 0 && anyFailed
            ? DocSystemBuilder.FailedWithoutModel(mergedStatus, workspace.Config)
            : DocSystemBuilder.Merge(builds, trackers, mergedStatus);
        return Write(workspace.Directory, workspace.Config.Docs, docs, errors, CurrentHooks.Value, cancellationToken);
    }

    // Reviews can change without a library rebuild. Use the records and citations that this run read.
    internal static string ReviewDigest(TrulicRoot project, VerifyRun run) =>
        Digest.Of(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            source = project.Config.Docs.Source ?? DocsConfig.None,
            trackers = project.Config.Trackers.OrderBy(t => t.Key, StringComparer.Ordinal),
            files = SourceFiles(project, run).OrderBy(f => f.Key, StringComparer.Ordinal),
            reviews = run.Ledger.Files.Select(f => new
            {
                path = Path.GetRelativePath(project.Directory, f.Key).Replace('\\', '/'),
                file = f.Value,
            }).OrderBy(f => f.path, StringComparer.Ordinal),
            references = run.DecisionReviews.Select(r => r.Current.References),
        }));

    internal static IReadOnlyDictionary<string, string> SourceFiles(TrulicRoot project, VerifyRun run)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < run.Modules.Count && i < run.ModulePaths.Count; i++)
        {
            var name = run.Modules[i].Name;
            if (run.ReferenceModules.Contains(name))
                continue;
            files[name] = Path.GetRelativePath(project.Directory, run.ModulePaths[i]).Replace(Path.DirectorySeparatorChar, '/');
        }
        return files;
    }

    /// <summary>The digest of the files that the rows ran against, those of referenced projects included. An edit after the run
    /// is not part of it.</summary>
    internal static string? ImplDigest(VerifyRun run) => ExternImplPaths.DigestOf(ExternImplPaths.FilesOf(run.Modules, run.ModulePaths, (_, _, path) =>
        (run.ImplTexts is { } ran ? ran.GetValueOrDefault(path) : File.Exists(path) ? File.ReadAllText(path) : null) is { } text ? Digest.OfText(text) : null));

    /// <summary>One project's doc model from its run, with its findings reported under <paramref name="project"/>
    /// and named from <paramref name="directory"/>.</summary>
    private static DocBuild BuildDocs(
        string directory,
        TrulicRoot project,
        VerifyRun run,
        bool verified,
        IReadOnlyDictionary<string, MutationRatchet.Entry>? evidence,
        IReadOnlyList<FunctionCoverage>? precomputedCoverage,
        ISet<string>? documented,
        ISet<string>? linkable,
        DocBuildStatus? buildStatus,
        IReadOnlyList<EffectiveSetting>? settings,
        ref int errors)
    {
        var config = project.Config;
        var modules = run.OwnModules.ToList();
        DocClaimRun? claims = null;
        IReadOnlyDictionary<string, DocModuleBadge>? moduleBadges = null;
        IReadOnlyList<ModuleTrustEntry>? buildTrust = null;
        if (verified)
        {
            IReadOnlyList<Trulic.Compiler.Hir.BoundModule>? ownBound = null;
            if (run.Analysis?.Bound is { Count: > 0 } allBound && allBound.Count == run.Modules.Count)
            {
                ownBound = run.ReferenceModules.Count == 0
                    ? allBound
                    : [.. allBound.Where(b => !run.ReferenceModules.Contains(b.Name))];
            }
            claims = DocClaimStatusMap.Build(modules, run.Results, run.SkippedClaims, ownBound);
            moduleBadges = DocClaimStatusMap.BuildModuleRollup(modules, run.Results, ownBound);
            buildTrust =
            [
                .. DocTrustEntries.FromRun(modules, run.Results),
                .. evidence is not null ? DocTrustEntries.UnresolvedComparisons(run.Modules, evidence) : [],
            ];
        }

        var coverage = verified ? (precomputedCoverage ?? TrulicCoverage.Compute(run)) : null;
        var evidenceReport = verified ? DocEvidenceEntries.From(run, evidence, coverage) : null;
        var callerCredit = verified ? CallerRows.DocCredit(run, coverage) : null;
        var revision = verified ? DocSystemBuilder.SourceDigest(run.Modules) : null;
        var build = DocSystemBuilder.Build(
            run.Modules,
            run.Analysis ?? throw new InvalidOperationException("a build that renders docs has an analysis"),
            config with { ReferenceBoundaries = run.Config?.ReferenceBoundaries, ReferenceProjects = run.Config?.ReferenceProjects },
            new DocRunFacts
            {
                SourceFiles = SourceFiles(project, run),
                ReviewDigest = ReviewDigest(project, run),
                EvidenceRevision = revision,
                PolicyQuestions = revision is null ? null : new PolicyQuestions(run, revision).For,
                Toolchain = TrulicVersion.Current,
                Settings = settings,
                ImplDigest = ImplDigest(run),
                Claims = claims,
                VerificationDefaults = verified ? new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["Moment"] = System.Xml.XmlConvert.ToString(CapabilityDefaults.Moment.UtcDateTime,
                        System.Xml.XmlDateTimeSerializationMode.Utc),
                    ["CauseId"] = CapabilityDefaults.CauseId.ToString("D"),
                    ["Collation"] = ReferenceEquals(CapabilityDefaults.Collation, Trulic.Runtime.Collation.Ordinal)
                        ? "Unicode code point order" : "Host order",
                } : null,
                ModuleBadges = moduleBadges,
                BuildTrust = buildTrust,
                CallerCredit = callerCredit,
                Limits = DocDiscoveryEntries.From(run),
                OwnerFigures = coverage is not null
                    ? coverage
                        .Where(owner => !owner.IsMetadataOnly)
                        .ToDictionary(owner => owner.Target, owner => new DocOwnerFigures(owner.Lines.Count, owner.Outcomes.Count()), StringComparer.Ordinal)
                    : null,
                Work = verified ? DocWorkEntries.From(run) : null,
                Evidence = evidenceReport,
                BuildStatus = buildStatus,
            },
            documented,
            linkable);
        var docErrorDiags = new List<AttributedDiagnostic>();
        foreach (var found in build.Diagnostics)
        {
            if (!TrulicProjectConfigLoader.TryApplyOverride(found.Diagnostic, config, out var configured))
                continue;
            var relPath = run.ModuleFiles.TryGetValue(found.Module, out var path) ? ResultOutput.Relative(directory, path) : null;
            DiagnosticOutput.WriteDiagnosticLine(configured, relPath);
            if (configured.Severity == DiagnosticSeverity.Error)
            {
                errors++;
                docErrorDiags.Add(new AttributedDiagnostic(found.Module, configured, relPath));
            }
        }
        if (docErrorDiags.Count > 0)
        {
            var redaction = run.Analysis?.Bound is { Count: > 0 } boundForRedaction
                ? DocDiagnosticRedaction.ForBoundModules(boundForRedaction)
                : new DocDiagnosticRedaction(run.Modules);
            var converted = docErrorDiags.Select(e => redaction.ToDocDiagnostic(e.Diagnostic, e.ModuleName, e.SourceFile));
            var baseStatus = build.System.Build is { Outcome: DocBuildOutcome.Failed } existing
                ? existing
                : new DocBuildStatus(DocBuildOutcome.Failed, [], [], []);
            var reasons = baseStatus.Reasons.Count > 0
                ? baseStatus.Reasons
                : [$"{docErrorDiags.Count} error diagnostic(s) reported"];
            var updatedStatus = baseStatus with
            {
                Outcome = DocBuildOutcome.Failed,
                Reasons = reasons,
                Diagnostics = FailedBuildDocs.SortDiagnostics(baseStatus.Diagnostics.Concat(converted)),
            };
            build = build with { System = build.System with { Build = updatedStatus } };
        }
        return build;
    }

    private static DocsWritten Write(
        string directory,
        DocsConfig formats,
        DocSystem docs,
        int errors,
        DocsOutputHooks? hooks,
        CancellationToken cancellationToken)
    {
        var activeHooks = hooks ?? CurrentHooks.Value;
        var outputDir = Path.GetFullPath(Path.Combine(directory, DefaultOutput));
        var parentDir = Path.GetDirectoryName(outputDir)!;
        var id = Guid.NewGuid().ToString("N");
        // A sibling of the output, so the swap is a rename on one volume.
        var stagingDir = Path.Combine(parentDir, StagingPrefix + id);
        FileStream? held = null;
        var staged = 0;
        var replaced = false;

        var files = new List<DocFile>();

        void WriteArtifact(string fileName, string contents)
        {
            File.WriteAllText(Path.Combine(stagingDir, fileName), contents);
            files.Add(new DocFile(fileName, Digest.OfText(contents)));
            staged++;
        }

        try
        {
            held = TakeLock(Path.Combine(directory, LockPath), activeHooks, cancellationToken);
            Directory.CreateDirectory(parentDir);
            SweepLeftovers(parentDir);
            Directory.CreateDirectory(stagingDir);

            var json = formats.Renders(DocsConfig.Json);
            // A failed build can lack a module, and the document has no place to say so.
            if (formats.Renders(DocsConfig.OpenApi) && docs.Build is not { Outcome: DocBuildOutcome.Failed })
                WriteArtifact(DocumentationOpenApiEmitter.FileName, DocumentationOpenApiEmitter.Emit(docs));

            var markdown = formats.Renders(DocsConfig.Markdown);
            var html = formats.Renders(DocsConfig.Html);
            if (markdown || html)
            {
                // The HTML page reads a recorded result by its mark; the Markdown files carry none.
                var badgeMark = html ? DocumentationHtmlEmitter.NewBadgeMark() : "";
                string Unmarked(string page) => badgeMark.Length == 0 ? page : page.Replace(badgeMark, "");
                if (markdown)
                {
                    foreach (var page in DocumentationMarkdownEmitter.ModulePages(docs, "", cancellationToken))
                        WriteArtifact(page.Module + ".md", page.Markdown);
                }

                var decisions = DocumentationMarkdownEmitter.EmitDecisions(docs);
                var glossary = DocumentationMarkdownEmitter.EmitGlossary(docs);
                var requirements = DocumentationMarkdownEmitter.EmitRequirements(docs);
                var events = DocumentationMarkdownEmitter.EmitEvents(docs);
                var flows = DocumentationMarkdownEmitter.EmitFlows(docs);
                var governance = DocumentationMarkdownEmitter.EmitTagGovernance(docs);
                var index = DocumentationMarkdownEmitter.IndexPage(
                    docs, hasRequirements: requirements is not null, hasGovernance: governance is not null, badgeMark, hasJson: json);

                if (markdown)
                {
                    if (decisions is not null)
                        WriteArtifact(DocumentationMarkdownEmitter.ViewFile(docs, DocumentationMarkdownEmitter.DecisionLog), decisions);
                    if (glossary is not null)
                        WriteArtifact(DocumentationMarkdownEmitter.ViewFile(docs, DocumentationMarkdownEmitter.Glossary), glossary);
                    if (requirements is not null)
                        WriteArtifact(DocumentationMarkdownEmitter.ViewFile(docs, DocumentationMarkdownEmitter.Requirements), requirements);
                    if (events is not null)
                        WriteArtifact("EVENT-FLOW.md", events);
                    if (flows is not null)
                        WriteArtifact(DocumentationMarkdownEmitter.ViewFile(docs, DocumentationMarkdownEmitter.Flows), flows);
                    if (governance is not null)
                        WriteArtifact(DocumentationMarkdownEmitter.ViewFile(docs, DocumentationMarkdownEmitter.Governance), governance);
                    WriteArtifact("README.md", Unmarked(index.Markdown));
                }

                if (html)
                {
                    List<HtmlDocPage> pages = [index, .. DocumentationMarkdownEmitter.ModulePages(docs, badgeMark, cancellationToken)];
                    if (decisions is not null)
                        pages.Add(new HtmlDocPage("decisions", "Decision log", decisions, null));
                    if (glossary is not null)
                        pages.Add(new HtmlDocPage("glossary", "Glossary", glossary, null));
                    if (requirements is not null)
                        pages.Add(new HtmlDocPage("requirements", "Requirements", requirements, null));
                    if (events is not null)
                        pages.Add(new HtmlDocPage("event-flow", "Event flow", events, null));
                    if (flows is not null)
                        pages.Add(new HtmlDocPage("flows", "Flows", flows, null));
                    if (governance is not null)
                        pages.Add(new HtmlDocPage("governance", "Tag governance", governance, null));
                    WriteArtifact(HtmlFileName, DocumentationHtmlEmitter.Emit(docs, pages, MermaidScript.Text, badgeMark, hasJson: json));
                }
            }

            // Last, because it lists the others.
            if (json)
                WriteArtifact("docs.json", DocumentationJsonEmitter.Emit(docs with { Files = [.. files.OrderBy(file => file.Name, StringComparer.Ordinal)] }));

            Swap(stagingDir, outputDir, id, activeHooks);
            replaced = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var stale = Directory.Exists(outputDir)
                ? " The previous docs in this folder were not replaced and are stale."
                : "";
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] could not write the docs into {Markup.Escape(outputDir)}: {Markup.Escape(ex.Message.TrimEnd('.'))}.{stale}");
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
