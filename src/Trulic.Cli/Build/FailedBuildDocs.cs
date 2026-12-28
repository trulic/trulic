using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using Trulic.Compiler.Syntax;

namespace Trulic.Cli.Build;

/// <summary>An effective diagnostic with its module attribution and relative source path.</summary>
internal sealed record AttributedDiagnostic(string? ModuleName, Diagnostic Diagnostic, string? SourceFile,
    string? Owner = null, VerificationResult? Claim = null);

/// <summary>A project's documentation build prepared from a failed compile (parse, analysis, or execution abort),
/// containing any valid independent modules alongside unavailable modules and redacted diagnostics.</summary>
internal sealed record PartialProjectDocs(
    TrulicRoot Project,
    DocBuild Build,
    DocBuildStatus Status,
    IReadOnlyList<string> ImportsOfAllParsed,
    IReadOnlyDictionary<string, IReadOnlyList<string>> ModuleImports);

internal static class FailedBuildDocs
{
    internal static List<DocBuildDiagnostic> SortDiagnostics(IEnumerable<DocBuildDiagnostic> diagnostics) =>
    [
        .. diagnostics
            .Distinct()
            .OrderBy(d => d.File ?? "", StringComparer.Ordinal)
            .ThenBy(d => d.Line ?? 0)
            .ThenBy(d => d.Column ?? 0)
            .ThenBy(d => d.Code, StringComparer.Ordinal)
            .ThenBy(d => d.Message, StringComparer.Ordinal),
    ];

    internal static List<DocUnavailableModule> SortUnavailable(IEnumerable<DocUnavailableModule> modules) =>
    [
        .. modules
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ThenBy(m => m.File ?? "", StringComparer.Ordinal)
            .ThenBy(m => m.Project ?? "", StringComparer.Ordinal),
    ];

    internal static DocBuildStatus BuildPostExecutionStatus(
        VerifyRun run,
        IReadOnlyList<AttributedDiagnostic> errorDiagnostics,
        int failed,
        int unverified,
        int refused,
        int sampled,
        IReadOnlySet<VerificationState> failOn,
        bool failOnSampled,
        int mutationErrors,
        int proofErrors,
        IReadOnlySet<string>? skippedMutationTargets, int explorationErrors = 0)
    {
        var reasons = new List<string>();
        if (failed > 0 && failOn.Contains(VerificationState.Failed))
            reasons.Add($"{failed} verification claim(s) failed");
        if (unverified > 0 && failOn.Contains(VerificationState.Unverified))
            reasons.Add($"{unverified} verification claim(s) unverified");
        if (refused > 0 && failOn.Contains(VerificationState.Refused))
            reasons.Add($"{refused} verification claim(s) refused (verify.failOn)");
        if (failOnSampled && sampled > 0)
            reasons.Add($"{sampled} sampled claim(s) fail by verify.failOn");
        if (errorDiagnostics.Count > 0)
            reasons.Add($"{errorDiagnostics.Count} error diagnostic(s) reported");
        if (explorationErrors > 0)
            reasons.Add("exploration failed");
        if (mutationErrors > 0)
            reasons.Add("mutation gate failed");
        if (proofErrors > 0)
            reasons.Add("proof artifact check failed");

        if (reasons.Count == 0)
            return DocBuildStatus.Passed;

        var redaction = new DocDiagnosticRedaction(run.Modules);
        var docDiagnostics = SortDiagnostics(errorDiagnostics.Select(e =>
            redaction.ToDocDiagnostic(e.Diagnostic, e.ModuleName, e.SourceFile)));

        return new DocBuildStatus(DocBuildOutcome.Failed, reasons, docDiagnostics, [])
        {
            RejectedClaims = RejectedClaims(run, failOn, failOnSampled, skippedMutationTargets),
        };
    }

    /// <summary>The results that fail the build, each with the module that holds it, so a page can tell its own
    /// rejected claim from a failure elsewhere (#1949). <c>verify.failOn</c> rejects the results the exit code counts,
    /// and the green baseline rejects each row that skipped the mutation analysis of its declaration.</summary>
    internal static List<DocRejectedClaim> RejectedClaims(VerifyRun run, IReadOnlySet<VerificationState> failOn, bool failOnSampled,
        IReadOnlySet<string>? skippedMutationTargets)
    {
        var modules = run.ModuleFiles.ToLookup(p => p.Value, p => p.Key, ProjectFolders.Comparer);
        var skipping = skippedMutationTargets is { Count: > 0 }
            ? MutationBaseline.SkippedRowsOf(run).Where(row => skippedMutationTargets.Contains(row.TargetFunction))
                .ToHashSet(ReferenceEqualityComparer.Instance)
            : [];
        static DocFailOnState? Rejected(VerificationState state, bool listed) => !listed ? null : state switch
        {
            VerificationState.Failed => DocFailOnState.Failed,
            VerificationState.Unverified => DocFailOnState.Unverified,
            VerificationState.Refused => DocFailOnState.Refused,
            _ => null,
        };
        List<DocRejectedClaim> rejected =
        [
            .. run.Results
                .Select(row => (Row: row, Module: modules[row.SourceFile].FirstOrDefault(),
                    Rejection: row.State == VerificationState.Verified
                        ? failOnSampled && row.SampledCases is not null ? (DocFailOnState.Sampled, DocRejectingRule.FailOn) : default((DocFailOnState, DocRejectingRule)?)
                        : Rejected(row.State, failOn.Contains(row.State)) is { } listed ? (listed, DocRejectingRule.FailOn)
                        : skipping.Contains(row) && Rejected(row.State, true) is { } baseline ? (baseline, DocRejectingRule.GreenBaseline)
                        : null))
                .Where(item => item is { Module: not null, Rejection: not null })
                .Select(item => new DocRejectedClaim(item.Module!, item.Row.TargetFunction, item.Row.EntryName,
                    item.Rejection!.Value.Item1, item.Rejection.Value.Item2))
                .Distinct(),
        ];
        return SortRejected(rejected);
    }

    internal static List<DocRejectedClaim> SortRejected(IEnumerable<DocRejectedClaim> claims) =>
    [
        // Each project deduplicates before it hides entry names. Distinct protected rows can now look identical.
        .. claims
            .OrderBy(claim => claim.Module, StringComparer.Ordinal)
            .ThenBy(claim => claim.Target, StringComparer.Ordinal)
            .ThenBy(claim => claim.Entry, StringComparer.Ordinal),
    ];

    /// <summary>Partitions a project that aborted during parse, analysis, or execution into valid independent modules
    /// (rendered with claims marked <c>not run</c>) and unavailable modules (invalid or blocked by unavailable
    /// dependencies), keeping redaction intact.</summary>
    internal static PartialProjectDocs BuildForAbort(
        TrulicRoot system,
        string displayRoot,
        IReadOnlyList<ParsedSource> sources,
        VerifyRun run,
        IReadOnlyList<AttributedDiagnostic> attributed,
        IReadOnlyList<AttributedDiagnostic> formatErrors,
        ProjectBoundaries? projects,
        ISet<string>? linkable,
        string? memberProject,
        ref int docErrors)
    {
        var config = system.Config;
        string Rel(string path) => Path.GetRelativePath(displayRoot, path).Replace('\\', '/');

        var ownFiles = new HashSet<string>(
            system.Sources.Select(ProjectFolders.Canonical), ProjectFolders.Comparer);
        bool IsOwnPath(string path) => ownFiles.Contains(ProjectFolders.Canonical(path));

        var failedRefNames = CollectFailedReferenceModules(sources, run, IsOwnPath, projects, config, system.Directory);

        var unavailableEntries = new List<DocUnavailableModule>();
        var unavailableNames = new HashSet<string>(failedRefNames, StringComparer.Ordinal);
        var unparsedWithTags = new HashSet<string>(ProjectFolders.Comparer);
        var unparsedByPath = new Dictionary<string, (string DisplayName, string RelFile, bool HasModuleName)>(ProjectFolders.Comparer);

        foreach (var source in sources)
        {
            if (!IsOwnPath(source.Path) || source.Module is not null)
                continue;
            var relFile = Rel(source.Path);
            if (DocDiagnosticRedaction.HoldsTag(source.Tree))
                unparsedWithTags.Add(relFile);
            var declared = ExtractModuleName(source, config, system.Directory);
            var hasName = !string.IsNullOrWhiteSpace(declared);
            var displayName = hasName ? declared! : relFile;
            unparsedByPath[ProjectFolders.Canonical(source.Path)] = (displayName, relFile, hasName);
            unavailableEntries.Add(new DocUnavailableModule(
                displayName, DocUnavailableKind.Invalid, relFile, memberProject, []));
            if (hasName)
                unavailableNames.Add(displayName);
        }

        // Map own parsed modules (resolved names from run.Modules) with their paths and any bound extern impl files.
        var ownParsed = new List<(ParsedModule Module, string Path, string RelFile)>();
        var moduleNameByCanonicalPath = new Dictionary<string, string>(ProjectFolders.Comparer);
        for (var i = 0; i < run.Modules.Count && i < run.ModulePaths.Count; i++)
        {
            var module = run.Modules[i];
            var path = run.ModulePaths[i];
            if (run.ReferenceModules.Contains(module.Name) || !IsOwnPath(path))
                continue;
            ownParsed.Add((module, path, Rel(path)));
            moduleNameByCanonicalPath.TryAdd(ProjectFolders.Canonical(path), module.Name);
            if (module.ImplPaths.Count > 0 && Path.GetDirectoryName(Path.GetFullPath(path)) is { } baseDir)
            {
                foreach (var impl in module.ImplPaths)
                {
                    if (!Path.IsPathRooted(impl))
                        moduleNameByCanonicalPath.TryAdd(ProjectFolders.Canonical(Path.Combine(baseDir, impl)), module.Name);
                }
            }
        }

        // Normalize all effective error diagnostics, remapping unparsed-file path keys to module names.
        var allErrorDiags = new List<AttributedDiagnostic>();
        foreach (var item in attributed.Concat(formatErrors))
        {
            if (item.Diagnostic.Severity != DiagnosticSeverity.Error)
                continue;
            var mod = item.ModuleName;
            var file = item.SourceFile?.Replace('\\', '/');
            if (mod is not null && unparsedByPath.TryGetValue(ProjectFolders.Canonical(mod), out var unparsed))
            {
                mod = unparsed.HasModuleName ? unparsed.DisplayName : null;
                file ??= unparsed.RelFile;
            }
            else if (file is not null)
            {
                var full = Path.GetFullPath(Path.Combine(displayRoot, file));
                if (unparsedByPath.TryGetValue(ProjectFolders.Canonical(full), out var unparsedByFile))
                {
                    mod = unparsedByFile.HasModuleName ? unparsedByFile.DisplayName : null;
                    file = unparsedByFile.RelFile;
                }
                else if (mod is null && moduleNameByCanonicalPath.TryGetValue(ProjectFolders.Canonical(full), out var resolvedMod))
                {
                    mod = resolvedMod;
                }
            }
            allErrorDiags.Add(new AttributedDiagnostic(mod, item.Diagnostic, file));
        }

        var errorsByModule = allErrorDiags
            .Where(d => d.ModuleName is not null)
            .GroupBy(d => d.ModuleName!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        // Duplicate module names among own parsed modules cannot be analyzed or rendered cleanly.
        var duplicateNames = ownParsed
            .GroupBy(p => p.Module.Name, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);

        var remaining = new Dictionary<string, (ParsedModule Module, string Path, string RelFile)>(StringComparer.Ordinal);
        foreach (var entry in ownParsed)
        {
            var name = entry.Module.Name;
            if (duplicateNames.Contains(name))
            {
                unavailableEntries.Add(new DocUnavailableModule(
                    name, DocUnavailableKind.Invalid, entry.RelFile, memberProject, []));
                unavailableNames.Add(name);
                continue;
            }
            if (errorsByModule.TryGetValue(name, out var diags)
                && diags.Any(d => d.Diagnostic.Code == DiagnosticCodes.ImportCycle))
            {
                unavailableEntries.Add(new DocUnavailableModule(
                    name, DocUnavailableKind.Invalid, entry.RelFile, memberProject, []));
                unavailableNames.Add(name);
                continue;
            }
            remaining[name] = entry;
        }

        // Process remaining parsed modules in topological dependency order (dependencies before dependents)
        // so that a semantic error in a dependency classifies its dependents as Blocked rather than Invalid.
        var ordered = TopologicalOrder(remaining);
        var validOwn = new List<(ParsedModule Module, string Path, string RelFile)>();
        foreach (var name in ordered)
        {
            var entry = remaining[name];
            var blockedBy = entry.Module.Imports
                .Select(i => i.ModulePath)
                .OfType<string>()
                .Where(dep => !string.Equals(dep, name, StringComparison.Ordinal) && unavailableNames.Contains(dep))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(dep => dep, StringComparer.Ordinal)
                .ToList();
            if (blockedBy.Count > 0)
            {
                unavailableEntries.Add(new DocUnavailableModule(
                    name, DocUnavailableKind.Blocked, entry.RelFile, memberProject, blockedBy));
                unavailableNames.Add(name);
                continue;
            }
            if (errorsByModule.TryGetValue(name, out var moduleDiags) && moduleDiags.Count > 0)
            {
                unavailableEntries.Add(new DocUnavailableModule(
                    name, DocUnavailableKind.Invalid, entry.RelFile, memberProject, []));
                unavailableNames.Add(name);
                continue;
            }
            validOwn.Add(entry);
        }

        var invalidCount = unavailableEntries.Count(u => u.Kind == DocUnavailableKind.Invalid);
        var blockedCount = unavailableEntries.Count(u => u.Kind == DocUnavailableKind.Blocked);
        var reasons = new List<string>();
        if (invalidCount > 0 && blockedCount > 0)
            reasons.Add($"{invalidCount} module(s) failed to compile; {blockedCount} module(s) blocked by unavailable dependencies");
        else if (invalidCount > 0)
            reasons.Add($"{invalidCount} module(s) failed to compile");
        else if (blockedCount > 0)
            reasons.Add($"{blockedCount} module(s) blocked by unavailable dependencies");
        else
            reasons.Add("compilation aborted due to build errors");

        var redaction = new DocDiagnosticRedaction(run.Modules);
        var docDiagnostics = SortDiagnostics(allErrorDiags.Select(e =>
        {
            var diagnostic = redaction.ToDocDiagnostic(e.Diagnostic, e.ModuleName, e.SourceFile);
            return diagnostic.File is { } file && unparsedWithTags.Contains(file)
                ? DocDiagnosticRedaction.Withhold(diagnostic) : diagnostic;
        }));
        var sortedUnavailable = SortUnavailable(unavailableEntries);
        var buildStatus = new DocBuildStatus(DocBuildOutcome.Failed, reasons, docDiagnostics, sortedUnavailable);

        var moduleImports = ownParsed
            .GroupBy(p => p.Module.Name, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)[.. g.First().Module.Imports.Select(i => i.ModulePath).OfType<string>().Distinct(StringComparer.Ordinal)],
                StringComparer.Ordinal);

        DocBuild docBuild;
        if (validOwn.Count == 0)
        {
            docBuild = new DocBuild(DocSystemBuilder.FailedWithoutModel(buildStatus, config), []);
        }
        else
        {
            var validModules = new List<ParsedModule>();
            var validPaths = new List<string>();
            var validOwnNames = new HashSet<string>(validOwn.Select(v => v.Module.Name), StringComparer.Ordinal);

            for (var i = 0; i < run.Modules.Count && i < run.ModulePaths.Count; i++)
            {
                var module = run.Modules[i];
                var path = run.ModulePaths[i];
                if (validOwnNames.Contains(module.Name)
                    || (run.ReferenceModules.Contains(module.Name) && !failedRefNames.Contains(module.Name)))
                {
                    validModules.Add(module);
                    validPaths.Add(path);
                }
            }

            AnalysisResult analysis;
            if (validModules.Count == run.Modules.Count && run.Analysis is not null)
            {
                analysis = run.Analysis;
            }
            else
            {
                analysis = SemanticAnalyzer.AnalyzeComponent(
                    validModules, config, validPaths.Select(Path.GetFullPath).ToList(), system.Directory, projects);
            }

            // A target in an unavailable module can protect a decision in any other module, independently of imports.
            if (unparsedByPath.Count > 0)
                analysis = analysis with { Decisions = DecisionIndex.Empty };
            else if (run.Analysis is { } original && !ReferenceEquals(analysis, original))
                analysis = analysis with { Decisions = original.Decisions };
            var documented = validOwnNames;
            docBuild = DocSystemBuilder.Build(
                validModules,
                analysis,
                config,
                new DocRunFacts { BuildStatus = buildStatus, SourceFiles = DocsOutput.SourceFiles(system, run), Toolchain = TrulicVersion.Current },
                documented,
                linkable);

            var extraDocErrors = new List<AttributedDiagnostic>();
            foreach (var found in docBuild.Diagnostics)
            {
                if (!TrulicProjectConfigLoader.TryApplyOverride(found.Diagnostic, config, out var configured))
                    continue;
                var relPath = run.ModuleFiles.TryGetValue(found.Module, out var path) ? Rel(path) : null;
                DiagnosticOutput.WriteDiagnosticLine(configured, relPath);
                if (configured.Severity == DiagnosticSeverity.Error)
                {
                    docErrors++;
                    extraDocErrors.Add(new AttributedDiagnostic(found.Module, configured, relPath));
                }
            }

            if (extraDocErrors.Count > 0)
            {
                var mergedDiags = SortDiagnostics(buildStatus.Diagnostics.Concat(
                    extraDocErrors.Select(e => redaction.ToDocDiagnostic(e.Diagnostic, e.ModuleName, e.SourceFile))));
                buildStatus = buildStatus with { Diagnostics = mergedDiags };
                docBuild = docBuild with { System = docBuild.System with { Build = buildStatus } };
            }
        }

        return new PartialProjectDocs(system, docBuild, buildStatus, [], moduleImports);
    }

    private static HashSet<string> CollectFailedReferenceModules(
        IReadOnlyList<ParsedSource> sources,
        VerifyRun run,
        Func<string, bool> isOwnPath,
        ProjectBoundaries? projects,
        TrulicProjectConfig config,
        string configDirectory)
    {
        var failed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (isOwnPath(source.Path) || source.Module is not null)
                continue;
            var owner = projects?.ProjectOf(source.Path);
            var name = ExtractModuleName(source, owner?.Config ?? config, owner?.Directory ?? configDirectory);
            if (!string.IsNullOrWhiteSpace(name))
                failed.Add(name!);
        }

        if (run.Analysis is { } analysis && run.ReferenceModules.Count > 0)
        {
            foreach (var md in analysis.ModuleDiagnostics)
            {
                if (md.ModuleName is not null
                    && run.ReferenceModules.Contains(md.ModuleName)
                    && md.Diagnostic.Severity == DiagnosticSeverity.Error)
                {
                    failed.Add(md.ModuleName);
                }
            }
        }

        // Propagate failures across referenced modules that import failed referenced modules.
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var module in run.Modules)
            {
                if (!run.ReferenceModules.Contains(module.Name) || failed.Contains(module.Name))
                    continue;
                if (module.Imports.Any(i => i.ModulePath is { } path && failed.Contains(path)))
                {
                    failed.Add(module.Name);
                    changed = true;
                }
            }
        }

        return failed;
    }

    private static string? ExtractModuleName(ParsedSource source, TrulicProjectConfig config, string configDirectory)
    {
        if (source.Tree is not { } tree)
            return null;
        var syntax = ModuleSyntax.Of(tree);
        var declared = syntax?.Name;
        if (string.IsNullOrWhiteSpace(declared))
            return null;
        if (config.ModuleNames is { Mode: not ModuleNamesMode.Declared } && syntax is not null)
        {
            var (names, _) = ModuleIdentityResolver.Resolve([syntax], [source.Path], config, configDirectory);
            if (names.Count == 1 && !string.IsNullOrWhiteSpace(names[0]))
                return names[0];
        }
        return declared;
    }

    private static List<string> TopologicalOrder(
        Dictionary<string, (ParsedModule Module, string Path, string RelFile)> modules)
    {
        var result = new List<string>(modules.Count);
        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0=unvisited, 1=visiting, 2=done

        void Visit(string name)
        {
            if (state.TryGetValue(name, out var s))
            {
                if (s > 0)
                    return;
            }
            state[name] = 1;
            var entry = modules[name];
            foreach (var dep in entry.Module.Imports.Select(i => i.ModulePath).OfType<string>().OrderBy(d => d, StringComparer.Ordinal))
            {
                if (modules.ContainsKey(dep))
                    Visit(dep);
            }
            state[name] = 2;
            result.Add(name);
        }

        foreach (var name in modules.Keys.OrderBy(n => n, StringComparer.Ordinal))
            Visit(name);
        return result;
    }
}
