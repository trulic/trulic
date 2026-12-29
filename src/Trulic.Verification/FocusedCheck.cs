using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

internal enum SelectionReasonKind
{
    Edited,
    Dependency,
    ExampleEdited,
    ExampleDependency,
    NewExample,
    Requested,
    Caller,
    Widened,
    Unchanged,
    All,
}

internal enum SelectionErrorKind
{
    None,
    UnknownTarget,
    AmbiguousTarget,
    ReferencedTargetNeedsCallers,
    EmptySelection,
    NoExamplesInProject,
}

internal sealed record CheckExampleDescriptor(
    string EntryKey,
    string EntryName,
    string TargetFunction,
    string OwnerDecl,
    string ModuleName,
    string BlockName,
    string SourceFile,
    int Line,
    int Column,
    ulong RowHash,
    ulong RowOwnHash,
    IReadOnlySet<string> RowReferences,
    IReadOnlySet<string> ExampleOwners,
    bool IsValueJudgement,
    bool ContinuesHistory,
    bool IsFlowRow,
    ulong DirectRowOwnHash = 0,
    bool DependsOnExtern = false);

internal sealed record CheckSelectionReason(
    string Rule,
    IReadOnlyList<string> DependencyPath,
    SelectionReasonKind Kind,
    int FreshCount,
    int ReusedCount);

internal sealed record FocusedCheckRequest(
    IReadOnlyList<string> Targets,
    bool IncludeCallers = false,
    string? ExampleFilter = null,
    int? LineFilter = null,
    bool ErrorsOnly = false,
    bool SelectAll = false,
    bool ForceFresh = false,
    bool SaveSnapshot = true,
    IReadOnlySet<string>? AdditionalCallerRoots = null,
    bool CollectExplanations = false);

internal sealed record FocusedCheckResult(
    IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics,
    IReadOnlyDictionary<string, string> ModuleFiles,
    IReadOnlyList<ParsedModule> Modules,
    IReadOnlyList<string> ModulePaths,
    IReadOnlySet<string> ReferenceModules,
    TrulicProjectConfig? EffectiveConfig)
{
    public bool StoppedBySourceErrors { get; init; }

    public bool ErrorsOnly { get; init; }

    public SelectionErrorKind SelectionErrorKind { get; init; }

    public string? SelectionError { get; init; }

    public SnapshotTrustKind SnapshotTrust { get; init; } = SnapshotTrustKind.Trusted;

    public bool WasWidened { get; init; }

    public string? WidenedReason { get; init; }

    public string ScopeSummary { get; init; } = "";

    public IReadOnlyList<CheckSelectionReason> SelectedRules { get; init; } = [];

    public IReadOnlyList<CheckExampleExplanation> ExampleExplanations { get; init; } = [];

    public IReadOnlySet<string> ProtectedFreshKeys { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public IReadOnlyList<string> UnselectedRules { get; init; } = [];

    public int UnselectedExampleCount { get; init; }

    public IReadOnlyList<VerificationResult> FreshResults { get; init; } = [];

    public IReadOnlyList<CachedCheckEntry> ReusedResults { get; init; } = [];

    public Dictionary<VerificationResult, FailedExample> FreshFailures { get; init; } = [];

    public Dictionary<VerificationResult, VerificationResult> WithheldFresh { get; init; } = [];

    public IReadOnlyList<string> OmittedChecks { get; init; } = [];

    public long ElapsedMs { get; init; }

    public long? FirstActionableFailureMs { get; init; }

    public bool UsedCompiledFallback { get; init; }

    public bool HasAnyFailureOrError =>
        StoppedBySourceErrors
        || SelectionErrorKind != SelectionErrorKind.None
        || VerificationPipeline.TheBuildRejects(ModuleDiagnostics.Select(m => m.Diagnostic), EffectiveConfig)
        || FreshResults.Any(r => r.State is VerificationState.Failed or VerificationState.Unverified)
        || ReusedResults.Any(r => r.State is VerificationState.Failed or VerificationState.Unverified);
}

internal static class FocusedCheck
{
    internal static readonly IReadOnlyList<string> StandardOmittedChecks =
    [
        "forall proofs",
        "module VCs",
        "dead outcomes",
        "outcome obligations",
        "exploration",
        "mutation analysis",
        "formatting",
        "docs",
    ];

    internal static readonly IReadOnlyList<string> ErrorsOnlyOmittedChecks =
    [
        "examples",
        .. StandardOmittedChecks,
    ];

    private sealed record SelectionInventory(
        HashSet<string> OwnModules,
        Dictionary<string, List<string>> OwnDeclsByModule,
        HashSet<string> OwnDecls,
        HashSet<string> AllDecls,
        Dictionary<string, List<string>> OwnDeclsByShort,
        Dictionary<string, List<string>> AllDeclsByShort,
        Dictionary<string, List<string>> ReverseDeps);

    private sealed class ComponentArtifacts
    {
        public LogicHasher.DeclarationGraph? Graph;
        public Dictionary<string, ulong>? ExampleHashes;
        public List<CheckExampleDescriptor>? AllExamples;
        public Dictionary<string, CachedCheckEntry>? FreshCached;
        public IReadOnlyList<BoundModule>? BoundModules;
        public IReadOnlyDictionary<string, List<CitedFile>>? CitedFiles;
        public HashSet<(string TargetFunction, string BlockName)>? ProtectedBlocks;
    }

    /// <summary>Fast entry point for a project on disk: hashes files first to skip parsing and analysis on unchanged
    /// trees, or restrict parsing and analysis to the modules linked to the edited files when safe.</summary>
    internal static FocusedCheckResult RunProjectOnDisk(
        TrulicRoot system,
        FocusedCheckRequest request,
        CancellationToken cancellationToken,
        CheckTrustPolicy? trustPolicy = null,
        Stopwatch? sharedWatch = null)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(request);

        var sw = sharedWatch ?? Stopwatch.StartNew();
        var projects = ProjectBoundaries.For(system);
        var referenceFiles = projects?.ReferenceFiles.ToArray() ?? [];
        var allPaths = referenceFiles.Length > 0
            ? [.. system.Sources, .. referenceFiles]
            : system.Sources.ToArray();

        // Compute file hashes + read bytes once so files are never read twice from disk.
        var fileBytes = new byte[allPaths.Length][];
        var fileCanonical = new string[allPaths.Length];
        var currentFileHashes = new Dictionary<string, string>(allPaths.Length, StringComparer.Ordinal);
        for (var i = 0; i < allPaths.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var canonical = ProjectFolders.Canonical(allPaths[i]);
            fileCanonical[i] = canonical;
            var bytes = File.ReadAllBytes(allPaths[i]);
            fileBytes[i] = bytes;
            currentFileHashes[canonical] = HostSourceStamps.HashBytes(bytes);
        }

        var loaded = CheckSnapshotStore.Load(system.Directory);
        var libraryCs = CheckSnapshotStore.ComputeLibraryCsFingerprint(
            system.Directory, system.Config, system.ClaimedSubdirectories);
        var configFingerprint = CheckSnapshotStore.ComputeConfigFingerprint(system.Directory, system.Config, projects);

        var snapshotMatchesBasic = loaded.Status == SnapshotLoadStatus.Ok
            && loaded.Snapshot is { } snapshot
            && CheckSnapshotStore.IsOfThisToolchain(snapshot)
            && snapshot.Complete
            && !snapshot.HasOwnDiagnostics
            && string.Equals(snapshot.Globalization, CheckSnapshotStore.CurrentGlobalization, StringComparison.Ordinal)
            && libraryCs is not null
            && string.Equals(snapshot.LibraryCsFingerprint, libraryCs, StringComparison.Ordinal)
            && string.Equals(snapshot.ConfigFingerprint, configFingerprint, StringComparison.Ordinal)
            && HostSourceStamps.MatchesOnDisk(snapshot.ImplStamps)
            && snapshot.CitedFiles.Values.All(files => files.All(cited => cited.Exists));

        if (snapshotMatchesBasic && SameKeySet(loaded.Snapshot!.FileHashes, currentFileHashes))
        {
            var cachedSnapshot = loaded.Snapshot!;
            var changedIndices = new List<int>();
            for (var i = 0; i < allPaths.Length; i++)
            {
                if (!string.Equals(cachedSnapshot.FileHashes[fileCanonical[i]], currentFileHashes[fileCanonical[i]], StringComparison.Ordinal))
                    changedIndices.Add(i);
            }

            // Fast Path 1: zero bytes changed in any .trulic file, project config, referenced config, or .impl.cs.
            if (changedIndices.Count == 0 && !request.ForceFresh)
            {
                if (TryServeUnchangedFromSnapshot(cachedSnapshot, system.Config, request, trustPolicy, sw) is { } fastUnchanged)
                    return fastUnchanged;
            }

            // Fast Path 2: subset of files changed in a pure, unfiltered, single-project affected run.
            // Filtered runs (--example/--line) and projects with extern impls or standalone library .cs files stay on the full path.
            var libraryHasStandaloneCs = libraryCs is not ("" or "csproj" or "none");
            if (changedIndices.Count > 0
                && projects is null
                && allPaths.Length >= 4
                && !request.ErrorsOnly
                && !request.SelectAll
                && !request.ForceFresh
                && request.Targets.Count == 0
                && request.AdditionalCallerRoots is null
                && request.ExampleFilter is null
                && request.LineFilter is null
                && cachedSnapshot.ImplStamps.Count == 0
                && !libraryHasStandaloneCs)
            {
                if (TryRunChangedComponent(
                        allPaths, fileCanonical, fileBytes, changedIndices, currentFileHashes,
                        cachedSnapshot, system, request, libraryCs!, sw, trustPolicy, cancellationToken) is { } componentResult)
                    return componentResult;
            }
        }

        // Standard path: parse all files in parallel from the bytes already read into memory.
        var parsed = ParseFromBytes(allPaths, fileBytes, cancellationToken);
        return RunProject(
            parsed, system.Directory, system.Config, request, cancellationToken,
            projects, system.ClaimedSubdirectories, trustPolicy, sw, currentFileHashes, libraryCs);
    }

    private static FocusedCheckResult? TryServeUnchangedFromSnapshot(
        CheckSnapshot snapshot,
        TrulicProjectConfig config,
        FocusedCheckRequest request,
        CheckTrustPolicy? trustPolicy,
        Stopwatch sw)
    {
        if (request.ErrorsOnly)
        {
            return new FocusedCheckResult(
                [], new Dictionary<string, string>(StringComparer.Ordinal), [], [], new HashSet<string>(StringComparer.Ordinal), config)
            {
                ErrorsOnly = true,
                ScopeSummary = "source errors only",
                OmittedChecks = ErrorsOnlyOmittedChecks,
                ElapsedMs = sw.ElapsedMilliseconds,
            };
        }

        var allEntries = snapshot.Entries.Values
            .OrderBy(e => e.SourceFile, StringComparer.Ordinal)
            .ThenBy(e => e.Line)
            .ThenBy(e => e.Column)
            .ThenBy(e => e.EntryName, StringComparer.Ordinal)
            .ToList();
        var allOwnRules = allEntries.Select(e => e.OwnerDecl).Distinct(StringComparer.Ordinal)
            .OrderBy(r => r, StringComparer.Ordinal).ToList();
        var rulesWithExamples = allOwnRules.ToHashSet(StringComparer.Ordinal);

        var hasNamedTargets = request.Targets.Count > 0 || request.AdditionalCallerRoots is { Count: > 0 };
        var selected = new List<CachedCheckEntry>();
        var ruleReasons = new Dictionary<string, (IReadOnlyList<string> Path, SelectionReasonKind Kind)>(StringComparer.Ordinal);
        string scopeSummary;

        if (hasNamedTargets)
        {
            var inventory = BuildInventoryFromSnapshot(snapshot);
            if (!ResolveNamedSelection(
                    inventory, request, rulesWithExamples.Contains,
                    out var selectedDecls, out ruleReasons, out scopeSummary, out var errKind, out var errMsg))
            {
                return FastSelectionError(errKind, errMsg!);
            }

            selected.AddRange(allEntries.Where(e => selectedDecls.Contains(e.OwnerDecl)));
            if (selected.Count == 0)
            {
                var hint = BuildCallerHint(inventory, request, selectedDecls, rulesWithExamples.Contains);
                return FastSelectionError(SelectionErrorKind.EmptySelection, $"No examples matched {scopeSummary}.{hint}");
            }
        }
        else if (request.SelectAll)
        {
            if (allEntries.Count == 0)
                return FastSelectionError(SelectionErrorKind.NoExamplesInProject, "No examples found in this project.");
            selected.AddRange(allEntries);
            foreach (var rule in allOwnRules)
                ruleReasons[rule] = ([rule], SelectionReasonKind.All);
            scopeSummary = "all own examples";
        }
        else
        {
            if (allEntries.Count == 0)
                return FastSelectionError(SelectionErrorKind.NoExamplesInProject, "No examples found in this project.");
            selected.AddRange(allEntries);
            foreach (var rule in allOwnRules)
                ruleReasons[rule] = ([rule], SelectionReasonKind.Unchanged);
            scopeSummary = $"no changes since last check ({allEntries.Count} current example(s))";
        }

        if (!ApplyExampleAndLineFilters(selected, request, e => e.BlockName, e => e.Line, out var filtered, out var filterError))
            return FastSelectionError(SelectionErrorKind.EmptySelection, filterError!);
        selected = filtered;

        var selectedKeys = selected.Select(e => VerifyRun.ClaimKey(e.TargetFunction, e.EntryName)).ToHashSet(StringComparer.Ordinal);
        var selectedRuleSet = selected.Select(e => e.OwnerDecl).ToHashSet(StringComparer.Ordinal);
        var unselectedExampleCount = allEntries.Count(e => !selectedKeys.Contains(VerifyRun.ClaimKey(e.TargetFunction, e.EntryName)));
        var unselectedRules = allOwnRules.Where(r => !selectedRuleSet.Contains(r)).ToList();

        var reusedCountByRule = selected.GroupBy(e => e.OwnerDecl, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var selectedReasons = selectedRuleSet
            .OrderBy(r => r, StringComparer.Ordinal)
            .Select(rule =>
            {
                var (path, kind) = ruleReasons.TryGetValue(rule, out var info) ? info : ([rule], SelectionReasonKind.Unchanged);
                return new CheckSelectionReason(rule, path, kind, FreshCount: 0, reusedCountByRule.GetValueOrDefault(rule));
            })
            .ToList();

        var protectedBlocks = new HashSet<(string TargetFunction, string BlockName)>();
        foreach (var entry in allEntries)
            if (entry.IsProtected)
                protectedBlocks.Add((entry.TargetFunction, entry.BlockName));
        if (protectedBlocks.Count > 0)
        {
            for (var i = 0; i < selected.Count; i++)
                selected[i] = CheckSnapshotStore.ApplyBlockProtection(selected[i], protectedBlocks);
        }

        var exampleExplanations = request.CollectExplanations
            ? selected.Select(e => BuildReusedExplanation(e, RequireReasonText(trustPolicy)(CheckInvalidationKind.Reused), protectedBlocks)).ToList()
            : [];

        var hasReusedFailure = selected.Any(r => r.State is VerificationState.Failed or VerificationState.Unverified);
        return new FocusedCheckResult(
            [], new Dictionary<string, string>(StringComparer.Ordinal), [], [], new HashSet<string>(StringComparer.Ordinal), config)
        {
            SnapshotTrust = SnapshotTrustKind.Trusted,
            ScopeSummary = scopeSummary,
            SelectedRules = selectedReasons,
            ExampleExplanations = exampleExplanations,
            UnselectedRules = unselectedRules,
            UnselectedExampleCount = unselectedExampleCount,
            ReusedResults = selected,
            OmittedChecks = StandardOmittedChecks,
            ElapsedMs = sw.ElapsedMilliseconds,
            FirstActionableFailureMs = hasReusedFailure ? sw.ElapsedMilliseconds : null,
        };

        FocusedCheckResult FastSelectionError(SelectionErrorKind kind, string message) =>
            new([], new Dictionary<string, string>(StringComparer.Ordinal), [], [], new HashSet<string>(StringComparer.Ordinal), config)
            {
                SelectionErrorKind = kind,
                SelectionError = message,
                OmittedChecks = StandardOmittedChecks,
                ElapsedMs = sw.ElapsedMilliseconds,
                FirstActionableFailureMs = sw.ElapsedMilliseconds,
            };
    }

    private static FocusedCheckResult? TryRunChangedComponent(
        string[] allPaths,
        string[] fileCanonical,
        byte[][] fileBytes,
        List<int> changedIndices,
        Dictionary<string, string> currentFileHashes,
        CheckSnapshot snapshot,
        TrulicRoot system,
        FocusedCheckRequest request,
        string libraryCs,
        Stopwatch sw,
        CheckTrustPolicy? trustPolicy,
        CancellationToken cancellationToken)
    {
        // Parse only the changed files first to inspect their module names and links.
        var changedParsed = new Dictionary<int, ParsedSource>(changedIndices.Count);
        var changedModules = new HashSet<string>(StringComparer.Ordinal);
        var newLinks = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var allKnownModules = snapshot.FileToModule.Values.ToHashSet(StringComparer.Ordinal);

        foreach (var idx in changedIndices)
        {
            var src = ParseOne(allPaths[idx], fileBytes[idx]);
            if (src.Module is null || src.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                return null;
            if (src.Module.IsExtern || src.Module.ImplPaths.Count > 0)
                return null; // Extern edit needs full-project boundary validation.
            if (src.Module.SyntaxTree is { } tree && TransitionFacts.Participates(ModuleSyntax.Of(tree)))
                return null; // Flow participation affects project-wide Flow.Run routes and flow-key redaction.
            var resolved = ModuleIdentityResolver.Resolve([src.Module], [allPaths[idx]], system.Config, system.Directory).Modules[0];
            if (!snapshot.FileToModule.TryGetValue(fileCanonical[idx], out var prevModuleName)
                || !string.Equals(resolved.Name, prevModuleName, StringComparison.Ordinal))
                return null; // Module renamed: run full project to check collisions and broken importers.

            changedParsed[idx] = src;
            changedModules.Add(resolved.Name);
            newLinks[resolved.Name] = CheckSnapshotStore.ExtractLinks(resolved);
        }

        // Build undirected adjacency over BOTH old and new links so no module on either side of a link is missed.
        var undirected = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        static void Link(Dictionary<string, HashSet<string>> adj, string a, string b)
        {
            if (string.Equals(a, b, StringComparison.Ordinal)) return;
            if (!adj.TryGetValue(a, out var sa)) adj[a] = sa = new HashSet<string>(StringComparer.Ordinal);
            if (!adj.TryGetValue(b, out var sb)) adj[b] = sb = new HashSet<string>(StringComparer.Ordinal);
            sa.Add(b);
            sb.Add(a);
        }

        foreach (var (mod, links) in snapshot.ModuleLinks.Concat(newLinks))
            foreach (var linked in links)
                if (allKnownModules.Contains(linked))
                    Link(undirected, mod, linked);

        var componentModules = new HashSet<string>(changedModules, StringComparer.Ordinal);
        var queue = new Queue<string>(changedModules);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!undirected.TryGetValue(cur, out var neighbors)) continue;
            foreach (var n in neighbors)
                if (componentModules.Add(n))
                    queue.Enqueue(n);
        }

        // Only narrow when the component is strictly smaller than the whole project and no component module shares a
        // dot-prefix namespace relationship with an outside module (which EmitNamespaceCollisionAnalyzer must check together).
        foreach (var mod in componentModules)
        {
            var modPrefix = mod + ".";
            if (allKnownModules.Any(other =>
                    !componentModules.Contains(other)
                    && (other.StartsWith(modPrefix, StringComparison.Ordinal)
                        || mod.StartsWith(other + ".", StringComparison.Ordinal))))
            {
                return null;
            }
        }
        var componentIndices = new List<int>();
        for (var i = 0; i < allPaths.Length; i++)
        {
            if (snapshot.FileToModule.TryGetValue(fileCanonical[i], out var modName) && componentModules.Contains(modName))
                componentIndices.Add(i);
        }
        if (componentIndices.Count == 0 || componentIndices.Count >= allPaths.Length)
            return null;

        // If any module in the changed component previously participated in flows,
        // fall back to full-project analysis so project-wide Flow.Run routes stay consistent.
        if (snapshot.FlowModules.Count > 0 && snapshot.FlowModules.Any(componentModules.Contains))
            return null;

        // Parse ONLY the files in this component (reusing already-parsed changed files).
        var componentSources = new ParsedSource[componentIndices.Count];
        if (componentIndices.Count >= 4)
        {
            Parallel.For(0, componentIndices.Count, new ParallelOptions { CancellationToken = cancellationToken }, k =>
            {
                var idx = componentIndices[k];
                componentSources[k] = changedParsed.TryGetValue(idx, out var ready)
                    ? ready
                    : ParseOne(allPaths[idx], fileBytes[idx]);
            });
        }
        else
        {
            for (var k = 0; k < componentIndices.Count; k++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var idx = componentIndices[k];
                componentSources[k] = changedParsed.TryGetValue(idx, out var ready)
                    ? ready
                    : ParseOne(allPaths[idx], fileBytes[idx]);
            }
        }

        if (componentSources.Any(s => s.Module is { IsExtern: true } or { ImplPaths.Count: > 0 }))
            return null;

        // Run FocusedCheck over the component without overwriting the full-project snapshot directly;
        // merge component updates back into the full-project snapshot below.
        var componentRequest = request with { SaveSnapshot = false };
        var artifacts = new ComponentArtifacts();
        var result = RunProjectCore(
            componentSources, system.Directory, system.Config, componentRequest,
            projects: null, system.ClaimedSubdirectories, trustPolicy, sw, currentFileHashes, libraryCs,
            priorSnapshotOverride: snapshot,
            artifacts: artifacts,
            forceExternInvalidation: false,
            cancellationToken);

        // Widening or a 0-example component must cover the whole project, never just the edited component.
        if (result.WasWidened || result.SelectionErrorKind == SelectionErrorKind.NoExamplesInProject)
            return null;
        if (result.StoppedBySourceErrors || result.SelectionErrorKind != SelectionErrorKind.None)
            return result;

        var componentGraph = artifacts.Graph!;
        var componentExampleHashes = artifacts.ExampleHashes!;
        var componentAllExamples = artifacts.AllExamples!;
        var componentFreshCached = artifacts.FreshCached!;
        var componentBoundModules = artifacts.BoundModules!;

        var componentExampleKeys = componentAllExamples.Select(e => e.EntryKey).ToHashSet(StringComparer.Ordinal);
        var componentOwnDecls = componentModules
            .Where(snapshot.OwnModuleDeclarations.ContainsKey)
            .SelectMany(m => snapshot.OwnModuleDeclarations[m])
            .ToHashSet(StringComparer.Ordinal);
        var outsideEntries = snapshot.Entries.Values
            .Where(e => !componentOwnDecls.Contains(e.OwnerDecl) && !componentExampleKeys.Contains(VerifyRun.ClaimKey(e.TargetFunction, e.EntryName)))
            .ToList();
        var outsideFailing = outsideEntries
            .Where(e => e.State is VerificationState.Failed or VerificationState.Unverified)
            .ToList();
        var outsidePassing = outsideEntries
            .Where(e => e.State is not (VerificationState.Failed or VerificationState.Unverified))
            .ToList();
        var outsideRules = outsidePassing.Select(e => e.OwnerDecl).Distinct(StringComparer.Ordinal).ToList();

        var componentProtectedBlocks = artifacts.ProtectedBlocks ?? new HashSet<(string TargetFunction, string BlockName)>();
        foreach (var entry in outsideEntries)
            if (entry.IsProtected)
                componentProtectedBlocks.Add((entry.TargetFunction, entry.BlockName));

        if (request.SaveSnapshot)
        {
            var mergedEntries = new Dictionary<string, CachedCheckEntry>(outsideEntries.Count + componentAllExamples.Count, StringComparer.Ordinal);
            foreach (var outside in outsideEntries)
                mergedEntries[VerifyRun.ClaimKey(outside.TargetFunction, outside.EntryName)] =
                    CheckSnapshotStore.ApplyBlockProtection(outside, componentProtectedBlocks);
            foreach (var item in componentAllExamples)
            {
                if (snapshot.Entries.TryGetValue(item.EntryKey, out var oldEntry) && CanReuseEntry(oldEntry, item))
                    mergedEntries[item.EntryKey] = CheckSnapshotStore.ApplyBlockProtection(RefreshReusedEntry(oldEntry, item), componentProtectedBlocks);
            }
            foreach (var reused in result.ReusedResults)
                mergedEntries[VerifyRun.ClaimKey(reused.TargetFunction, reused.EntryName)] =
                    CheckSnapshotStore.ApplyBlockProtection(reused, componentProtectedBlocks);
            foreach (var kv in componentFreshCached)
                mergedEntries[kv.Key] = CheckSnapshotStore.ApplyBlockProtection(kv.Value, componentProtectedBlocks);

            var mergedOwnHashes = new Dictionary<string, ulong>(snapshot.OwnHashes, StringComparer.Ordinal);
            var mergedTargetHashes = new Dictionary<string, ulong>(snapshot.TargetHashes, StringComparer.Ordinal);
            var mergedExampleHashes = new Dictionary<string, ulong>(snapshot.ExampleHashes, StringComparer.Ordinal);
            var mergedRefEdges = new Dictionary<string, List<string>>(snapshot.ReferenceEdges, StringComparer.Ordinal);
            foreach (var oldDecl in componentOwnDecls)
            {
                mergedOwnHashes.Remove(oldDecl);
                mergedTargetHashes.Remove(oldDecl);
                mergedExampleHashes.Remove(oldDecl);
                mergedRefEdges.Remove(oldDecl);
            }
            foreach (var kv in componentGraph.OwnHashes) mergedOwnHashes[kv.Key] = kv.Value;
            foreach (var kv in componentGraph.TargetHashes) mergedTargetHashes[kv.Key] = kv.Value;
            foreach (var kv in componentExampleHashes) mergedExampleHashes[kv.Key] = kv.Value;
            foreach (var (caller, callees) in componentGraph.References)
                if (callees.Count > 0)
                    mergedRefEdges[caller] = callees.OrderBy(c => c, StringComparer.Ordinal).ToList();

            var mergedModuleLinks = new Dictionary<string, List<string>>(snapshot.ModuleLinks, StringComparer.Ordinal);
            var mergedCitedFiles = new Dictionary<string, List<CitedFile>>(snapshot.CitedFiles, StringComparer.Ordinal);
            foreach (var m in result.Modules)
            {
                mergedModuleLinks[m.Name] = CheckSnapshotStore.ExtractLinks(m);
                if (artifacts.CitedFiles!.TryGetValue(m.Name, out var cited))
                    mergedCitedFiles[m.Name] = cited;
                else
                    mergedCitedFiles.Remove(m.Name);
            }

            var mergedOwnDecls = new Dictionary<string, List<string>>(snapshot.OwnModuleDeclarations, StringComparer.Ordinal);
            var mergedAllDecls = new Dictionary<string, List<string>>(snapshot.AllModuleDeclarations, StringComparer.Ordinal);
            foreach (var b in componentBoundModules)
            {
                var decls = new List<string>();
                foreach (var d in b.Declarations)
                    if (LogicHasher.DeclName(d) is { } name)
                        decls.Add($"{b.Name}.{name}");
                mergedOwnDecls[b.Name] = decls;
                mergedAllDecls[b.Name] = decls;
            }

            var effectiveDiags = TrulicProjectConfigLoader.ApplyOverrides(result.ModuleDiagnostics, system.Config).ToList();
            var expectedTotal = outsideEntries.Count + componentAllExamples.Count;
            CheckSnapshotStore.Save(system.Directory, new CheckSnapshot
            {
                Version = CheckSnapshot.CurrentVersion,
                Complete = mergedEntries.Count == expectedTotal,
                HasOwnDiagnostics = effectiveDiags.Count > 0,
                HasFlowParticipations = snapshot.HasFlowParticipations,
                FlowModules = snapshot.FlowModules,
                ToolchainKey = snapshot.ToolchainKey,
                Globalization = snapshot.Globalization,
                ConfigFingerprint = snapshot.ConfigFingerprint,
                LibraryCsFingerprint = libraryCs,
                ImplStamps = snapshot.ImplStamps,
                FileHashes = currentFileHashes,
                FileToModule = snapshot.FileToModule,
                ModuleLinks = mergedModuleLinks,
                CitedFiles = mergedCitedFiles,
                OwnModuleDeclarations = mergedOwnDecls,
                AllModuleDeclarations = mergedAllDecls,
                ReferenceEdges = mergedRefEdges,
                OwnHashes = mergedOwnHashes,
                TargetHashes = mergedTargetHashes,
                ExampleHashes = mergedExampleHashes,
                Entries = mergedEntries,
            });
        }

        var reusedReasonText = request.CollectExplanations
            ? RequireReasonText(trustPolicy)(CheckInvalidationKind.Reused)
            : "";

        // If the edit inside the component was trivia/comment-only (0 fresh results), report all project examples as current/reused.
        if (result.FreshResults.Count == 0 && result.SelectedRules.All(r => r.Kind == SelectionReasonKind.Unchanged))
        {
            var allReused = result.ReusedResults.Concat(outsideEntries)
                .Select(e => CheckSnapshotStore.ApplyBlockProtection(e, componentProtectedBlocks))
                .OrderBy(e => e.SourceFile, StringComparer.Ordinal)
                .ThenBy(e => e.Line)
                .ThenBy(e => e.Column)
                .ThenBy(e => e.EntryName, StringComparer.Ordinal)
                .ToList();
            var allExplanations = request.CollectExplanations
                ? allReused.Select(e => BuildReusedExplanation(e, reusedReasonText, componentProtectedBlocks)).ToList()
                : [];
            var outsideReasons = outsideEntries
                .GroupBy(e => e.OwnerDecl, StringComparer.Ordinal)
                .Select(g => new CheckSelectionReason(g.Key, [g.Key], SelectionReasonKind.Unchanged, 0, g.Count()));
            var allReasons = result.SelectedRules.Concat(outsideReasons)
                .OrderBy(r => r.Rule, StringComparer.Ordinal)
                .ToList();
            var anyReusedFail = allReused.Any(e => e.State is VerificationState.Failed or VerificationState.Unverified);
            return result with
            {
                ScopeSummary = $"no changes since last check ({allReused.Count} current example(s))",
                SelectedRules = allReasons,
                ExampleExplanations = allExplanations,
                UnselectedRules = [],
                UnselectedExampleCount = 0,
                ReusedResults = allReused,
                ElapsedMs = sw.ElapsedMilliseconds,
                FirstActionableFailureMs = result.FirstActionableFailureMs ?? (anyReusedFail ? sw.ElapsedMilliseconds : null),
            };
        }

        var combinedUnselectedRules = result.UnselectedRules.Concat(outsideRules)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToList();
        if (outsideFailing.Count == 0)
        {
            return result with
            {
                UnselectedRules = combinedUnselectedRules,
                UnselectedExampleCount = result.UnselectedExampleCount + outsidePassing.Count,
                ElapsedMs = sw.ElapsedMilliseconds,
            };
        }

        // Keep known failing/unverified examples outside the edited component visible in bare affected runs.
        var combinedReused = result.ReusedResults.Concat(outsideFailing)
            .OrderBy(e => e.SourceFile, StringComparer.Ordinal)
            .ThenBy(e => e.Line)
            .ThenBy(e => e.Column)
            .ThenBy(e => e.EntryName, StringComparer.Ordinal)
            .ToList();
        var combinedExplanations = request.CollectExplanations
            ? result.ExampleExplanations
                .Concat(outsideFailing.Select(e => BuildReusedExplanation(e, reusedReasonText)))
                .OrderBy(e => e.SourceFile, StringComparer.Ordinal)
                .ThenBy(e => e.Line)
                .ThenBy(e => e.Column)
                .ThenBy(e => e.EntryKey, StringComparer.Ordinal)
                .ToList()
            : [];
        var failingOutsideReasons = outsideFailing
            .GroupBy(e => e.OwnerDecl, StringComparer.Ordinal)
            .Select(g => new CheckSelectionReason(g.Key, [g.Key], SelectionReasonKind.Unchanged, 0, g.Count()));
        var combinedReasons = result.SelectedRules.Concat(failingOutsideReasons)
            .OrderBy(r => r.Rule, StringComparer.Ordinal)
            .ToList();
        return result with
        {
            SelectedRules = combinedReasons,
            ExampleExplanations = combinedExplanations,
            ReusedResults = combinedReused,
            UnselectedRules = combinedUnselectedRules,
            UnselectedExampleCount = result.UnselectedExampleCount + outsidePassing.Count,
            ElapsedMs = sw.ElapsedMilliseconds,
            FirstActionableFailureMs = result.FirstActionableFailureMs ?? sw.ElapsedMilliseconds,
        };
    }

    internal static FocusedCheckResult RunProject(
        IReadOnlyList<ParsedSource> sources,
        string projectDirectory,
        TrulicProjectConfig? config,
        FocusedCheckRequest request,
        CancellationToken cancellationToken,
        ProjectBoundaries? projects = null,
        IReadOnlyList<string>? claimedSubdirectories = null,
        CheckTrustPolicy? trustPolicy = null,
        Stopwatch? sharedWatch = null,
        Dictionary<string, string>? precomputedFileHashes = null,
        string? precomputedLibraryCs = null) =>
        RunProjectCore(
            sources, projectDirectory, config, request,
            projects, claimedSubdirectories, trustPolicy, sharedWatch,
            precomputedFileHashes, precomputedLibraryCs,
            priorSnapshotOverride: null, artifacts: null, forceExternInvalidation: false, cancellationToken);

    private static FocusedCheckResult RunProjectCore(
        IReadOnlyList<ParsedSource> sources,
        string projectDirectory,
        TrulicProjectConfig? config,
        FocusedCheckRequest request,
        ProjectBoundaries? projects,
        IReadOnlyList<string>? claimedSubdirectories,
        CheckTrustPolicy? trustPolicy,
        Stopwatch? sharedWatch,
        Dictionary<string, string>? precomputedFileHashes,
        string? precomputedLibraryCs,
        CheckSnapshot? priorSnapshotOverride,
        ComponentArtifacts? artifacts,
        bool forceExternInvalidation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(projectDirectory);
        ArgumentNullException.ThrowIfNull(request);

        var sw = sharedWatch ?? Stopwatch.StartNew();
        long? firstFailureMs = null;

        var diagnostics = new List<CompilerDiagnostic>();
        var moduleDiagnostics = new List<ModuleDiagnostic>();
        var moduleFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var referenceModules = new HashSet<string>(StringComparer.Ordinal);
        var referenceNames = new HashSet<string>(StringComparer.Ordinal);
        var parsedModules = new List<ParsedModule>(sources.Count);
        var modulePaths = new List<string>(sources.Count);
        var absolutePaths = new List<string>(sources.Count);

        ProjectBoundaries.Project? ReferenceOf(string? file) =>
            projects?.ProjectOf(file) is { } p && !ReferenceEquals(p, projects.Projects[0]) ? p : null;

        void AddDiagnostics(string? moduleName, IEnumerable<CompilerDiagnostic> newDiagnostics) =>
            AddAttributedDiagnostics(newDiagnostics.Select(d => new ModuleDiagnostic(moduleName, d)));

        void AddAttributedDiagnostics(IEnumerable<ModuleDiagnostic> attributed)
        {
            foreach (var md in attributed)
            {
                if (md.ModuleName is not null && referenceNames.Contains(md.ModuleName))
                    continue;
                diagnostics.Add(md.Diagnostic);
                moduleDiagnostics.Add(md);
            }
        }

        foreach (var (path, source, fileDiagnostics) in sources)
        {
            var module = source?.Module;
            var attributionKey = module?.Name ?? path;
            if (ReferenceOf(path) is null)
            {
                AddDiagnostics(attributionKey, fileDiagnostics);
                moduleFiles[attributionKey] = path;
            }
            if (module is not null)
            {
                parsedModules.Add(module);
                modulePaths.Add(path);
                absolutePaths.Add(Path.GetFullPath(path));
            }
        }

        AnalysisResult? analysisResult = null;
        if (parsedModules.Count > 0)
        {
            var written = parsedModules;
            var analysis = SemanticAnalyzer.Analyze(parsedModules, config, absolutePaths, projectDirectory, projects);
            analysisResult = analysis;
            parsedModules = analysis.Modules.ToList();
            if (projects is not null)
            {
                var ownership = ReferenceAnalysis.Own(projects, written, parsedModules, absolutePaths);
                referenceModules.UnionWith(ownership.ReferenceModules);
                referenceNames.UnionWith(ownership.ReferenceNames);
                AddDiagnostics(null, ownership.Clashes);
            }
            for (var i = 0; i < parsedModules.Count && i < absolutePaths.Count; i++)
                if (ReferenceOf(absolutePaths[i]) is null)
                    moduleFiles[parsedModules[i].Name] = modulePaths[i];
            if (projects is not null)
                config = projects.WithReferencePrefixes(config, parsedModules, absolutePaths);
            AddAttributedDiagnostics(analysis.ModuleDiagnostics);
        }
        if (projects is not null)
            AddAttributedDiagnostics(VerifyRunner.ReferenceFailures(projects, sources, cancellationToken));
        VerifyRunner.ValidateProjectCSharpBoundary(
            sources, parsedModules, absolutePaths, config, projectDirectory, claimedSubdirectories, ReferenceOf, AddDiagnostics, cancellationToken);

        var stopsExecution = VerificationPipeline.StopTheRun(diagnostics, config);
        var buildRejects = VerificationPipeline.TheBuildRejects(diagnostics, config);
        if (buildRejects)
            firstFailureMs ??= sw.ElapsedMilliseconds;

        if (request.ErrorsOnly)
        {
            return new FocusedCheckResult(moduleDiagnostics, moduleFiles, parsedModules, modulePaths, referenceModules, config)
            {
                StoppedBySourceErrors = buildRejects,
                ErrorsOnly = true,
                ScopeSummary = "source errors only",
                OmittedChecks = ErrorsOnlyOmittedChecks,
                ElapsedMs = sw.ElapsedMilliseconds,
                FirstActionableFailureMs = firstFailureMs,
            };
        }

        if (stopsExecution || analysisResult is null)
        {
            return new FocusedCheckResult(moduleDiagnostics, moduleFiles, parsedModules, modulePaths, referenceModules, config)
            {
                StoppedBySourceErrors = true,
                ScopeSummary = "stopped by source errors",
                OmittedChecks = ErrorsOnlyOmittedChecks,
                ElapsedMs = sw.ElapsedMilliseconds,
                FirstActionableFailureMs = firstFailureMs ?? sw.ElapsedMilliseconds,
            };
        }

        var boundModules = analysisResult.Hir;
        var graph = LogicHasher.BuildBoundDeclarationGraph(boundModules);
        var allExamples = CollectOwnExamples(boundModules, parsedModules, modulePaths, referenceModules, graph.TargetHashes, out var exampleHashes, out var ownExampleHashes);
        var allOwnRules = allExamples.Select(e => e.OwnerDecl).Distinct(StringComparer.Ordinal).OrderBy(r => r, StringComparer.Ordinal).ToList();
        var rulesWithExamples = allOwnRules.ToHashSet(StringComparer.Ordinal);

        if (artifacts is not null)
        {
            artifacts.Graph = graph;
            artifacts.ExampleHashes = exampleHashes;
            artifacts.AllExamples = allExamples;
            artifacts.BoundModules = boundModules;
            artifacts.CitedFiles = analysisResult.Decisions.CitedFiles;
        }

        var inventory = BuildInventoryFromBound(boundModules, referenceModules, graph, out var allDeclsByModule);

        var structureUncertain = boundModules.Select(m => m.Name).Distinct(StringComparer.Ordinal).Count() != boundModules.Count
            || inventory.OwnDecls.Any(d => !graph.TargetHashes.ContainsKey(d));

        var implStamps = HostSourceStamps.ComputeForModules(parsedModules, modulePaths);
        var configFingerprint = CheckSnapshotStore.ComputeConfigFingerprint(projectDirectory, config, projects);
        var libraryCs = precomputedLibraryCs ?? CheckSnapshotStore.ComputeLibraryCsFingerprint(projectDirectory, config, claimedSubdirectories);
        var loaded = priorSnapshotOverride is not null
            ? SnapshotLoadResult.Loaded(priorSnapshotOverride)
            : CheckSnapshotStore.Load(projectDirectory);
        var snapshot = loaded.Snapshot;

        var hasNamedTargets = request.Targets.Count > 0 || request.AdditionalCallerRoots is { Count: > 0 };
        var isAffectedMode = !hasNamedTargets && !request.SelectAll;
        var requireComplete = isAffectedMode && request.ExampleFilter is null && request.LineFilter is null;
        var trust = forceExternInvalidation
            ? SnapshotTrustKind.ExternImplChanged
            : CheckSnapshotStore.EvaluateTrust(
                loaded, requireComplete, configFingerprint, libraryCs, implStamps, structureUncertain);

        var selectedExamples = new List<CheckExampleDescriptor>();
        var ruleReasons = new Dictionary<string, (IReadOnlyList<string> Path, SelectionReasonKind Kind)>(StringComparer.Ordinal);
        var wasWidened = false;
        string? widenedReason = null;
        string scopeSummary;

        if (hasNamedTargets)
        {
            if (!ResolveNamedSelection(
                    inventory, request, rulesWithExamples.Contains,
                    out var selectedDecls, out ruleReasons, out scopeSummary, out var errKind, out var errMsg))
            {
                return SelectionErrorResult(errKind, errMsg!);
            }

            selectedExamples.AddRange(allExamples.Where(e => selectedDecls.Contains(e.OwnerDecl)));
            if (selectedExamples.Count == 0)
            {
                var hint = BuildCallerHint(inventory, request, selectedDecls, rulesWithExamples.Contains);
                return SelectionErrorResult(SelectionErrorKind.EmptySelection, $"No examples matched {scopeSummary}.{hint}");
            }
        }
        else if (request.SelectAll)
        {
            if (allExamples.Count == 0)
                return SelectionErrorResult(SelectionErrorKind.NoExamplesInProject, "No examples found in this project.");
            selectedExamples.AddRange(allExamples);
            foreach (var rule in allOwnRules)
                ruleReasons[rule] = ([rule], SelectionReasonKind.All);
            scopeSummary = "all own examples";
        }
        else
        {
            if (allExamples.Count == 0)
                return SelectionErrorResult(SelectionErrorKind.NoExamplesInProject, "No examples found in this project.");

            var mustWiden = (trustPolicy?.MustWiden ?? DefaultMustWiden)(trust);
            var canDiff = !mustWiden && snapshot is not null && !request.ForceFresh;
            if (!canDiff)
            {
                wasWidened = !request.ForceFresh;
                widenedReason = request.ForceFresh
                    ? null
                    : (trustPolicy?.WideningReason ?? DefaultWideningReason)(trust);
                selectedExamples.AddRange(allExamples);
                foreach (var rule in allOwnRules)
                    ruleReasons[rule] = ([rule], wasWidened ? SelectionReasonKind.Widened : SelectionReasonKind.All);
                scopeSummary = wasWidened
                    ? $"all own examples (widened: {widenedReason})"
                    : "all own examples (fresh)";
            }
            else
            {
                var directChangedDecls = FindDirectlyChanged(graph.OwnHashes, snapshot!.OwnHashes);
                var directChangedExamples = FindDirectlyChanged(exampleHashes, snapshot.ExampleHashes);
                var changedRoots = new HashSet<string>(directChangedDecls, StringComparer.Ordinal);
                foreach (var exOwner in directChangedExamples)
                    changedRoots.Add(exOwner);

                var changedPaths = ShortestPathsFrom(changedRoots, inventory.ReverseDeps);

                var affectedRules = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in allExamples)
                {
                    var isCached = snapshot.Entries.TryGetValue(item.EntryKey, out var cached)
                        && CanReuseEntry(cached, item);
                    var targetHashChanged = !snapshot.TargetHashes.TryGetValue(item.OwnerDecl, out var prevTarget)
                        || !graph.TargetHashes.TryGetValue(item.OwnerDecl, out var curTarget)
                        || prevTarget != curTarget;

                    if (isCached && !targetHashChanged)
                        continue;

                    affectedRules.Add(item.OwnerDecl);
                    if (ruleReasons.ContainsKey(item.OwnerDecl))
                        continue;

                    if (directChangedDecls.Contains(item.OwnerDecl))
                    {
                        ruleReasons[item.OwnerDecl] = ([item.OwnerDecl], SelectionReasonKind.Edited);
                    }
                    else if (changedPaths.TryGetValue(item.OwnerDecl, out var path) && path.Count > 1)
                    {
                        ruleReasons[item.OwnerDecl] = (path, SelectionReasonKind.Dependency);
                    }
                    else if (FindRowDependencyPath(item, directChangedDecls, changedPaths, directChangedExamples) is { } rowPath)
                    {
                        ruleReasons[item.OwnerDecl] = (rowPath, SelectionReasonKind.ExampleDependency);
                    }
                    else if (cached is null)
                    {
                        ruleReasons[item.OwnerDecl] = ([item.OwnerDecl], SelectionReasonKind.NewExample);
                    }
                    else if (cached.RowOwnHash != item.RowOwnHash)
                    {
                        ruleReasons[item.OwnerDecl] = ([item.OwnerDecl], SelectionReasonKind.ExampleEdited);
                    }
                    else
                    {
                        ruleReasons[item.OwnerDecl] = ([item.OwnerDecl], SelectionReasonKind.Dependency);
                    }
                }

                if (affectedRules.Count > 0)
                {
                    // Also keep known cached failures/unverified examples visible in bare affected runs so an edit to
                    // one rule cannot hide an existing failure in another rule under `Check passed`.
                    var failingCachedKeys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var item in allExamples)
                    {
                        if (affectedRules.Contains(item.OwnerDecl))
                            continue;
                        if (snapshot.Entries.TryGetValue(item.EntryKey, out var cached)
                            && CanReuseEntry(cached, item)
                            && cached.State is VerificationState.Failed or VerificationState.Unverified)
                        {
                            failingCachedKeys.Add(item.EntryKey);
                            if (!ruleReasons.ContainsKey(item.OwnerDecl))
                                ruleReasons[item.OwnerDecl] = ([item.OwnerDecl], SelectionReasonKind.Unchanged);
                        }
                    }

                    selectedExamples.AddRange(allExamples.Where(e =>
                        affectedRules.Contains(e.OwnerDecl) || failingCachedKeys.Contains(e.EntryKey)));
                    scopeSummary = $"affected ({affectedRules.Count} rule(s), {selectedExamples.Count} example(s))";
                }
                else
                {
                    selectedExamples.AddRange(allExamples);
                    foreach (var rule in allOwnRules)
                        ruleReasons[rule] = ([rule], SelectionReasonKind.Unchanged);
                    scopeSummary = $"no changes since last check ({allExamples.Count} current example(s))";
                }
            }
        }

        if (!ApplyExampleAndLineFilters(selectedExamples, request, e => e.BlockName, e => e.Line, out var filteredExamples, out var filterError))
            return SelectionErrorResult(SelectionErrorKind.EmptySelection, filterError!);
        selectedExamples = filteredExamples;

        var selectedKeys = selectedExamples.Select(e => e.EntryKey).ToHashSet(StringComparer.Ordinal);
        var selectedRuleSet = selectedExamples.Select(e => e.OwnerDecl).ToHashSet(StringComparer.Ordinal);
        var unselectedExamples = allExamples.Where(e => !selectedKeys.Contains(e.EntryKey)).ToList();
        var unselectedRules = allOwnRules.Where(r => !selectedRuleSet.Contains(r)).ToList();

        // EvaluateTrust checks completeness last, so Trusted or PartialCoverage guarantees all other invariants match.
        var canReuse = !request.ForceFresh
            && !wasWidened
            && snapshot is not null
            && trust is SnapshotTrustKind.Trusted or SnapshotTrustKind.PartialCoverage;

        var freshDescriptors = new List<CheckExampleDescriptor>();
        var reusedEntries = new List<CachedCheckEntry>();

        foreach (var item in selectedExamples)
        {
            if (canReuse && snapshot!.Entries.TryGetValue(item.EntryKey, out var cached) && CanReuseEntry(cached, item))
            {
                reusedEntries.Add(RefreshReusedEntry(cached, item));
                if (cached.State is VerificationState.Failed or VerificationState.Unverified)
                    firstFailureMs ??= sw.ElapsedMilliseconds;
            }
            else
            {
                freshDescriptors.Add(item);
            }
        }

        var freshResults = new List<VerificationResult>(freshDescriptors.Count);
        var evaluatorResults = new List<VerificationResult>();
        var compiledResults = new List<VerificationResult>();
        var evaluatorBranchTables = new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);
        var compiledBranchTables = new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);
        var landingFailedKeys = new HashSet<string>(StringComparer.Ordinal);
        var usedCompiledFallback = false;

        var implStampsChangedDuringRun = false;
        if (freshDescriptors.Count > 0)
        {
            var exec = ExecuteFreshEntries(
                freshDescriptors, parsedModules, boundModules, modulePaths, config, graph.TargetHashes, sw, cancellationToken);
            usedCompiledFallback = exec.UsedCompiledFallback;
            if (exec.CompiledImplStamps is not null)
            {
                foreach (var (path, stamp) in exec.CompiledImplStamps)
                {
                    var resolved = VerificationPipeline.ResolveSourcePath(path);
                    if (!implStamps.TryGetValue(resolved, out var before) || !string.Equals(before, stamp, StringComparison.Ordinal))
                        implStampsChangedDuringRun = true;
                    implStamps[resolved] = stamp;
                }
            }
            // If an extern .impl.cs changed on disk between reuse selection and compilation, discard reused entries
            // and re-run without reuse so old reused results are never paired with new implementation stamps.
            if (implStampsChangedDuringRun && !forceExternInvalidation && (reusedEntries.Count > 0 || (isAffectedMode && selectedExamples.Count < allExamples.Count)))
            {
                return RunProjectCore(
                    sources, projectDirectory, config, request,
                    projects, claimedSubdirectories, trustPolicy, sw,
                    precomputedFileHashes, precomputedLibraryCs,
                    priorSnapshotOverride: null, artifacts: null, forceExternInvalidation: true, cancellationToken);
            }
            if (exec.FirstFailureMs is { } ms)
                firstFailureMs = firstFailureMs is null ? ms : Math.Min(firstFailureMs.Value, ms);
            foreach (var kv in exec.EvaluatorBranchTables)
                evaluatorBranchTables[kv.Key] = kv.Value;
            foreach (var kv in exec.CompiledBranchTables)
                compiledBranchTables[kv.Key] = kv.Value;

            if (exec.Diagnostics.Count > 0)
            {
                AddDiagnostics(null, exec.Diagnostics);
                if (VerificationPipeline.StopTheRun(diagnostics, config))
                {
                    return new FocusedCheckResult(moduleDiagnostics, moduleFiles, parsedModules, modulePaths, referenceModules, config)
                    {
                        StoppedBySourceErrors = true,
                        SnapshotTrust = trust,
                        WasWidened = wasWidened,
                        WidenedReason = widenedReason,
                        ScopeSummary = scopeSummary,
                        OmittedChecks = StandardOmittedChecks,
                        ElapsedMs = sw.ElapsedMilliseconds,
                        FirstActionableFailureMs = firstFailureMs ?? sw.ElapsedMilliseconds,
                        UsedCompiledFallback = usedCompiledFallback,
                    };
                }
            }

            evaluatorResults.AddRange(exec.EvaluatorResults);
            compiledResults.AddRange(exec.CompiledResults);
            freshResults.AddRange(exec.OrderedResults);

            var landingFailures = VerifyRunner.LandingRunFailuresWithResults(freshResults, [], parsedModules, modulePaths).ToList();
            if (landingFailures.Count > 0)
            {
                AddAttributedDiagnostics(landingFailures.Select(f => f.Diagnostic));
                firstFailureMs ??= sw.ElapsedMilliseconds;
                foreach (var (_, source) in landingFailures)
                    landingFailedKeys.Add(VerifyRun.ClaimKey(source.TargetFunction, source.EntryName));
            }
        }

        // Describe evaluator and compiled-fallback failures separately against their own BranchId tables so
        // independent 0-based BranchId sequences never overwrite each other.
        var freshFailures = new Dictionary<VerificationResult, FailedExample>();
        var reusedMinimal = reusedEntries.Select(ToMinimalResult).ToList();
        if (evaluatorResults.Count > 0)
        {
            var evalSet = evaluatorResults.ToHashSet(ReferenceEqualityComparer.Instance);
            var evalDescribed = FailedExample.Describe(parsedModules, [.. evaluatorResults, .. reusedMinimal], evaluatorBranchTables);
            foreach (var (k, v) in evalDescribed)
                if (evalSet.Contains(k))
                    freshFailures[k] = v;
        }
        if (compiledResults.Count > 0)
        {
            var compSet = compiledResults.ToHashSet(ReferenceEqualityComparer.Instance);
            var compDescribed = FailedExample.Describe(parsedModules, [.. compiledResults, .. reusedMinimal], compiledBranchTables);
            foreach (var (k, v) in compDescribed)
                if (compSet.Contains(k))
                    freshFailures[k] = v;
        }
        var withheldFresh = freshResults.Count == 0
            ? new Dictionary<VerificationResult, VerificationResult>()
            : FailedExample.WithheldClaims(parsedModules, freshResults);

        var freshByKey = new Dictionary<string, VerificationResult>(freshResults.Count, StringComparer.Ordinal);
        foreach (var r in freshResults)
            freshByKey[VerifyRun.ClaimKey(r.TargetFunction, r.EntryName)] = r;
        var redaction = new Lazy<DocDiagnosticRedaction>(() => DocDiagnosticRedaction.ForBoundModules(boundModules));
        var protectedBlocks = CheckSnapshotStore.FindProtectedBlocks(
            allExamples, redaction.Value, freshByKey, boundModules, reusedEntries);
        for (var i = 0; i < reusedEntries.Count; i++)
            reusedEntries[i] = CheckSnapshotStore.ApplyBlockProtection(reusedEntries[i], protectedBlocks);
        var (freshCached, protectedFreshKeys) = BuildFreshCacheAndProtection(
            freshDescriptors, freshByKey, freshFailures, withheldFresh, redaction.Value, boundModules,
            protectedBlocks, graph, ownExampleHashes, landingFailedKeys);
        if (artifacts is not null)
        {
            artifacts.FreshCached = freshCached;
            artifacts.ProtectedBlocks = protectedBlocks;
        }

        if (request.SaveSnapshot && libraryCs is not null && !implStampsChangedDuringRun)
        {
            var effectiveDiags = TrulicProjectConfigLoader.ApplyOverrides(moduleDiagnostics, config ?? TrulicProjectConfig.Empty).ToList();
            SaveUpdatedSnapshot(
                projectDirectory,
                loaded,
                trust,
                isFullOrAffectedSweep: !hasNamedTargets && request.ExampleFilter is null && request.LineFilter is null,
                hasOwnDiagnostics: effectiveDiags.Count > 0,
                configFingerprint,
                libraryCs,
                implStamps,
                precomputedFileHashes ?? ComputeFileHashes(modulePaths),
                parsedModules,
                modulePaths,
                analysisResult.Decisions.CitedFiles,
                inventory.OwnDeclsByModule,
                allDeclsByModule,
                graph,
                exampleHashes,
                allExamples,
                freshCached,
                reusedEntries,
                protectedBlocks);
        }

        var freshCountByRule = freshDescriptors.GroupBy(e => e.OwnerDecl, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var reusedCountByRule = reusedEntries.GroupBy(e => e.OwnerDecl, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var selectedReasons = selectedRuleSet
            .OrderBy(r => r, StringComparer.Ordinal)
            .Select(rule =>
            {
                var (path, kind) = ruleReasons.TryGetValue(rule, out var info) ? info : ([rule], SelectionReasonKind.Requested);
                return new CheckSelectionReason(
                    rule,
                    path,
                    kind,
                    freshCountByRule.GetValueOrDefault(rule),
                    reusedCountByRule.GetValueOrDefault(rule));
            })
            .ToList();

        var exampleExplanations = request.CollectExplanations
            ? BuildExampleExplanations(
                freshDescriptors,
                freshByKey,
                reusedEntries,
                loaded.Snapshot,
                trust,
                canReuse,
                request.ForceFresh,
                boundModules,
                graph,
                exampleHashes,
                ownExampleHashes,
                inventory,
                ruleReasons,
                redaction,
                protectedBlocks,
                trustPolicy)
            : [];

        return new FocusedCheckResult(moduleDiagnostics, moduleFiles, parsedModules, modulePaths, referenceModules, config)
        {
            SnapshotTrust = trust,
            WasWidened = wasWidened,
            WidenedReason = widenedReason,
            ScopeSummary = scopeSummary,
            SelectedRules = selectedReasons,
            ExampleExplanations = exampleExplanations,
            ProtectedFreshKeys = protectedFreshKeys,
            UnselectedRules = unselectedRules,
            UnselectedExampleCount = unselectedExamples.Count,
            FreshResults = freshResults,
            ReusedResults = reusedEntries,
            FreshFailures = freshFailures,
            WithheldFresh = withheldFresh,
            OmittedChecks = StandardOmittedChecks,
            ElapsedMs = sw.ElapsedMilliseconds,
            FirstActionableFailureMs = firstFailureMs,
            UsedCompiledFallback = usedCompiledFallback,
        };

        FocusedCheckResult SelectionErrorResult(SelectionErrorKind kind, string message) =>
            new(moduleDiagnostics, moduleFiles, parsedModules, modulePaths, referenceModules, config)
            {
                SelectionErrorKind = kind,
                SelectionError = message,
                OmittedChecks = StandardOmittedChecks,
                ElapsedMs = sw.ElapsedMilliseconds,
                FirstActionableFailureMs = sw.ElapsedMilliseconds,
            };
    }

    internal static (Dictionary<string, CachedCheckEntry> FreshCached, HashSet<string> ProtectedFreshKeys) BuildFreshCacheAndProtection(
        IReadOnlyList<CheckExampleDescriptor> freshDescriptors,
        IReadOnlyDictionary<string, VerificationResult> freshByKey,
        IReadOnlyDictionary<VerificationResult, FailedExample> freshFailures,
        IReadOnlyDictionary<VerificationResult, VerificationResult> withheldFresh,
        DocDiagnosticRedaction redaction,
        IReadOnlyList<BoundModule> boundModules,
        IReadOnlySet<(string TargetFunction, string BlockName)> protectedBlocks,
        LogicHasher.DeclarationGraph graph,
        IReadOnlyDictionary<string, ulong> ownExampleHashes,
        IReadOnlySet<string> landingFailedKeys)
    {
        var freshCached = new Dictionary<string, CachedCheckEntry>(freshDescriptors.Count, StringComparer.Ordinal);
        var protectedFreshKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var desc in freshDescriptors)
        {
            if (!freshByKey.TryGetValue(desc.EntryKey, out var result))
                continue;
            if (CheckSnapshotStore.IsProtectedEntry(desc, result, redaction, boundModules, protectedBlocks))
                protectedFreshKeys.Add(desc.EntryKey);
            if (result.Reason == VerificationFailureReason.OperationalResourceFailure)
                continue;
            var cachedEntry = CheckSnapshotStore.BuildCachedEntry(
                desc, result, freshFailures, withheldFresh, redaction, boundModules, protectedBlocks, graph, ownExampleHashes, landingFailedKeys.Contains(desc.EntryKey));
            freshCached[desc.EntryKey] = cachedEntry;
        }
        return (freshCached, protectedFreshKeys);
    }

    private static bool CanReuseEntry(CachedCheckEntry cached, CheckExampleDescriptor item) =>
        cached.RowHash == item.RowHash
        && !cached.HasLandingDiagnostic
        && (!item.IsValueJudgement || cached.State == VerificationState.Verified)
        && (cached.State == VerificationState.Verified
            || string.Equals(cached.BlockName, item.BlockName, StringComparison.Ordinal));

    private static CachedCheckEntry RefreshReusedEntry(CachedCheckEntry cached, CheckExampleDescriptor item) =>
        cached with
        {
            BlockName = item.BlockName,
            SourceFile = item.SourceFile,
            Line = item.Line,
            Column = item.Column,
        };

    private static SelectionInventory BuildInventoryFromSnapshot(CheckSnapshot snapshot)
    {
        var ownModules = snapshot.OwnModuleDeclarations.Keys.ToHashSet(StringComparer.Ordinal);
        var ownDecls = new HashSet<string>(StringComparer.Ordinal);
        var allDecls = new HashSet<string>(StringComparer.Ordinal);
        var ownByShort = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var allByShort = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var (mod, decls) in snapshot.AllModuleDeclarations)
        {
            var isOwn = ownModules.Contains(mod);
            foreach (var fqn in decls)
            {
                allDecls.Add(fqn);
                var shortName = fqn[(mod.Length + 1)..];
                AddMulti(allByShort, shortName, fqn);
                if (isOwn)
                {
                    ownDecls.Add(fqn);
                    AddMulti(ownByShort, shortName, fqn);
                }
            }
        }

        return new SelectionInventory(
            ownModules,
            snapshot.OwnModuleDeclarations,
            ownDecls,
            allDecls,
            ownByShort,
            allByShort,
            BuildReverseDependencyGraph(snapshot.ReferenceEdges));
    }

    private static SelectionInventory BuildInventoryFromBound(
        IReadOnlyList<BoundModule> boundModules,
        HashSet<string> referenceModules,
        LogicHasher.DeclarationGraph graph,
        out Dictionary<string, List<string>> allDeclsByModule)
    {
        var ownModules = new HashSet<string>(StringComparer.Ordinal);
        var allDecls = new HashSet<string>(StringComparer.Ordinal);
        var ownDecls = new HashSet<string>(StringComparer.Ordinal);
        var ownByShort = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var allByShort = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var ownDeclsByModule = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        allDeclsByModule = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var bound in boundModules)
        {
            var isOwn = !referenceModules.Contains(bound.Name);
            allDeclsByModule.TryAdd(bound.Name, []);
            if (isOwn)
            {
                ownModules.Add(bound.Name);
                ownDeclsByModule.TryAdd(bound.Name, []);
            }
            foreach (var decl in bound.Declarations)
            {
                if (LogicHasher.DeclName(decl) is not { } name) continue;
                var fqn = $"{bound.Name}.{name}";
                allDecls.Add(fqn);
                allDeclsByModule[bound.Name].Add(fqn);
                AddMulti(allByShort, name, fqn);
                if (isOwn)
                {
                    ownDecls.Add(fqn);
                    AddMulti(ownByShort, name, fqn);
                    ownDeclsByModule[bound.Name].Add(fqn);
                }
            }
        }

        // Reverse dependency graph from LogicHasher declaration references only,
        // keeping row-level references separate so verify-row helpers never leak as transitive body callers.
        return new SelectionInventory(
            ownModules,
            ownDeclsByModule,
            ownDecls,
            allDecls,
            ownByShort,
            allByShort,
            BuildReverseDependencyGraph(graph.References));
    }

    private static bool ResolveNamedSelection(
        SelectionInventory inventory,
        FocusedCheckRequest request,
        Func<string, bool> ruleHasExamples,
        out HashSet<string> selectedDecls,
        out Dictionary<string, (IReadOnlyList<string> Path, SelectionReasonKind Kind)> ruleReasons,
        out string scopeSummary,
        out SelectionErrorKind errorKind,
        out string? errorMessage)
    {
        selectedDecls = new HashSet<string>(StringComparer.Ordinal);
        ruleReasons = new Dictionary<string, (IReadOnlyList<string> Path, SelectionReasonKind Kind)>(StringComparer.Ordinal);
        scopeSummary = "";
        errorKind = SelectionErrorKind.None;
        errorMessage = null;

        var resolvedRoots = new HashSet<string>(StringComparer.Ordinal);
        var targetLabels = new List<string>(request.Targets.Count);

        foreach (var rawTarget in request.Targets)
        {
            if (inventory.OwnModules.Contains(rawTarget))
            {
                targetLabels.Add(rawTarget);
                foreach (var d in inventory.OwnDeclsByModule[rawTarget])
                    resolvedRoots.Add(d);
                continue;
            }
            if (inventory.OwnDecls.Contains(rawTarget))
            {
                targetLabels.Add(rawTarget);
                resolvedRoots.Add(rawTarget);
                continue;
            }
            if (request.IncludeCallers && inventory.AllDecls.Contains(rawTarget))
            {
                targetLabels.Add(rawTarget);
                resolvedRoots.Add(rawTarget);
                continue;
            }
            if (inventory.OwnDeclsByShort.TryGetValue(rawTarget, out var ownMatches))
            {
                var distinct = ownMatches.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
                if (distinct.Count == 1)
                {
                    targetLabels.Add(distinct[0]);
                    resolvedRoots.Add(distinct[0]);
                    continue;
                }
                errorKind = SelectionErrorKind.AmbiguousTarget;
                errorMessage = $"Ambiguous declaration '{rawTarget}'. Specify one of: {string.Join(", ", distinct)}.";
                return false;
            }
            if (request.IncludeCallers && inventory.AllDeclsByShort.TryGetValue(rawTarget, out var anyMatches))
            {
                var distinct = anyMatches.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
                if (distinct.Count == 1)
                {
                    targetLabels.Add(distinct[0]);
                    resolvedRoots.Add(distinct[0]);
                    continue;
                }
                errorKind = SelectionErrorKind.AmbiguousTarget;
                errorMessage = $"Ambiguous declaration '{rawTarget}'. Specify one of: {string.Join(", ", distinct)}.";
                return false;
            }
            if (inventory.AllDecls.Contains(rawTarget))
            {
                errorKind = SelectionErrorKind.ReferencedTargetNeedsCallers;
                errorMessage = $"'{rawTarget}' belongs to a referenced project. Use --callers to check its callers in this project.";
                return false;
            }
            errorKind = SelectionErrorKind.UnknownTarget;
            errorMessage = $"Unknown declaration or module '{rawTarget}'.";
            return false;
        }

        if (request.AdditionalCallerRoots is { Count: > 0 })
            resolvedRoots.UnionWith(request.AdditionalCallerRoots);

        selectedDecls.UnionWith(resolvedRoots);
        foreach (var root in resolvedRoots)
            ruleReasons[root] = ([root], SelectionReasonKind.Requested);

        if (request.IncludeCallers || request.AdditionalCallerRoots is { Count: > 0 })
        {
            foreach (var (decl, path) in ShortestPathsFrom(resolvedRoots, inventory.ReverseDeps))
            {
                if (!inventory.OwnDecls.Contains(decl)) continue;
                selectedDecls.Add(decl);
                if (!ruleReasons.ContainsKey(decl))
                    ruleReasons[decl] = (path, SelectionReasonKind.Caller);
            }
        }

        scopeSummary = targetLabels.Count > 0
            ? string.Join(", ", targetLabels) + (request.IncludeCallers ? " and callers" : "")
            : "callers of selected target";
        return true;
    }

    private static string BuildCallerHint(
        SelectionInventory inventory,
        FocusedCheckRequest request,
        HashSet<string> selectedDecls,
        Func<string, bool> ruleHasExamples)
    {
        if (request.IncludeCallers || selectedDecls.Count == 0)
            return "";
        var hasCallerExamples = ShortestPathsFrom(selectedDecls, inventory.ReverseDeps).Keys
            .Any(d => inventory.OwnDecls.Contains(d) && ruleHasExamples(d));
        return hasCallerExamples ? " Pass --callers to run examples of rules that depend on it." : "";
    }

    private static bool ApplyExampleAndLineFilters<T>(
        List<T> items,
        FocusedCheckRequest request,
        Func<T, string> getBlockName,
        Func<T, int> getLine,
        out List<T> filtered,
        out string? errorMessage)
    {
        filtered = items;
        if (request.ExampleFilter is { } exampleFilter)
            filtered = filtered.Where(e => string.Equals(getBlockName(e), exampleFilter, StringComparison.Ordinal)).ToList();
        if (request.LineFilter is { } lineFilter)
            filtered = filtered.Where(e => getLine(e) == lineFilter).ToList();
        if (filtered.Count > 0)
        {
            errorMessage = null;
            return true;
        }

        var filterDesc = new List<string>();
        if (request.ExampleFilter is not null) filterDesc.Add($"--example \"{request.ExampleFilter}\"");
        if (request.LineFilter is not null) filterDesc.Add($"--line {request.LineFilter}");
        errorMessage = $"No examples matched selection ({string.Join(", ", filterDesc)}).";
        return false;
    }

    private static ParsedSource ParseOne(string path, byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes, writable: false), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return ParsedSource.Parse(path, reader.ReadToEnd());
    }

    private static ParsedSource[] ParseFromBytes(string[] paths, byte[][] bytes, CancellationToken cancellationToken)
    {
        var parsed = new ParsedSource[paths.Length];
        if (paths.Length >= 4)
        {
            Parallel.For(0, paths.Length, new ParallelOptions { CancellationToken = cancellationToken }, i =>
                parsed[i] = ParseOne(paths[i], bytes[i]));
        }
        else
        {
            for (var i = 0; i < paths.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                parsed[i] = ParseOne(paths[i], bytes[i]);
            }
        }
        return parsed;
    }

    private static bool SameKeySet(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var key in a.Keys)
            if (!b.ContainsKey(key)) return false;
        return true;
    }

    private static Dictionary<string, string> ComputeFileHashes(List<string> paths)
    {
        var map = new Dictionary<string, string>(paths.Count, StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var canonical = ProjectFolders.Canonical(path);
            if (!map.ContainsKey(canonical))
                map[canonical] = HostSourceStamps.HashFile(canonical);
        }
        return map;
    }

    private static bool DefaultMustWiden(SnapshotTrustKind trust) => trust != SnapshotTrustKind.Trusted;

    internal static string DefaultWideningReason(SnapshotTrustKind trust) => trust switch
    {
        SnapshotTrustKind.Trusted => "",
        SnapshotTrustKind.Missing => "no prior check snapshot (cold run)",
        SnapshotTrustKind.Corrupt => "prior check snapshot could not be read",
        SnapshotTrustKind.PartialCoverage => "prior snapshot only covered a partial selection",
        SnapshotTrustKind.ToolchainChanged => "toolchain version changed since last snapshot",
        SnapshotTrustKind.GlobalizationChanged => "runtime globalization changed since last snapshot",
        SnapshotTrustKind.ConfigChanged => "project configuration changed since last snapshot",
        SnapshotTrustKind.ExternImplChanged => "host extern implementation changed since last snapshot",
        SnapshotTrustKind.StructureUncertain => "module or declaration structure is uncertain",
        _ => throw new ArgumentOutOfRangeException(nameof(trust), trust, null),
    };

    private static Func<CheckInvalidationKind, string> RequireReasonText(CheckTrustPolicy? trustPolicy) =>
        trustPolicy?.InvalidationReasonText
        ?? throw new InvalidOperationException("CollectExplanations requires a CheckTrustPolicy with InvalidationReasonText.");

    private static CheckExampleExplanation BuildReusedExplanation(
        CachedCheckEntry entry,
        string reusedReasonText,
        IReadOnlySet<(string TargetFunction, string BlockName)>? protectedBlocks = null)
    {
        var isProtected = entry.IsProtected
            || (protectedBlocks is not null && protectedBlocks.Contains((entry.TargetFunction, entry.BlockName)));
        var label = isProtected
            ? $"{entry.TargetFunction} ({entry.Line},{entry.Column})"
            : entry.DisplayTitle ?? entry.EntryName;
        return new CheckExampleExplanation(
            VerifyRun.ClaimKey(entry.TargetFunction, entry.EntryName),
            label,
            entry.OwnerDecl,
            entry.SourceFile,
            entry.Line,
            entry.Column,
            entry.State,
            CheckInvalidationKind.Reused,
            reusedReasonText,
            [],
            isProtected);
    }

    private static List<CheckExampleExplanation> BuildExampleExplanations(
        List<CheckExampleDescriptor> freshDescriptors,
        Dictionary<string, VerificationResult> freshByKey,
        List<CachedCheckEntry> reusedEntries,
        CheckSnapshot? snapshot,
        SnapshotTrustKind trust,
        bool canReuse,
        bool forceFresh,
        IReadOnlyList<BoundModule> boundModules,
        LogicHasher.DeclarationGraph graph,
        Dictionary<string, ulong> exampleHashes,
        Dictionary<string, ulong> ownExampleHashes,
        SelectionInventory inventory,
        Dictionary<string, (IReadOnlyList<string> Path, SelectionReasonKind Kind)> ruleReasons,
        Lazy<DocDiagnosticRedaction> redaction,
        IReadOnlySet<(string TargetFunction, string BlockName)> protectedBlocks,
        CheckTrustPolicy? trustPolicy)
    {
        var classifyGlobal = trustPolicy?.ClassifyGlobalInvalidation
            ?? throw new InvalidOperationException("CollectExplanations requires a CheckTrustPolicy with ClassifyGlobalInvalidation.");
        var classifyEntry = trustPolicy?.ClassifyEntryInvalidation
            ?? throw new InvalidOperationException("CollectExplanations requires a CheckTrustPolicy with ClassifyEntryInvalidation.");
        var reasonText = RequireReasonText(trustPolicy);

        var explanations = new List<CheckExampleExplanation>(freshDescriptors.Count + reusedEntries.Count);
        var reusedText = reasonText(CheckInvalidationKind.Reused);
        foreach (var entry in reusedEntries)
            explanations.Add(BuildReusedExplanation(entry, reusedText, protectedBlocks));

        if (freshDescriptors.Count > 0)
        {
            HashSet<string>? snapshotChangedDecls = null;
            Dictionary<string, IReadOnlyList<string>>? snapshotChangedPaths = null;

            void EnsureSnapshotDiffPaths()
            {
                if (snapshotChangedDecls is not null || snapshot is null) return;
                snapshotChangedDecls = FindDirectlyChanged(graph.OwnHashes, snapshot.OwnHashes);
                snapshotChangedPaths = ShortestPathsFrom(snapshotChangedDecls, inventory.ReverseDeps);
            }

            IReadOnlyList<string> ResolveDependencyPath(
                CheckExampleDescriptor item,
                bool targetChanged,
                HashSet<string>? entryChangedDecls)
            {
                HashSet<string> directDecls;
                Dictionary<string, IReadOnlyList<string>> changedPaths;
                if (entryChangedDecls is not null)
                {
                    directDecls = entryChangedDecls;
                    changedPaths = ShortestPathsFrom(entryChangedDecls, inventory.ReverseDeps);
                }
                else
                {
                    if (targetChanged
                        && ruleReasons.TryGetValue(item.OwnerDecl, out var ruleInfo)
                        && ruleInfo.Kind == SelectionReasonKind.Dependency
                        && ruleInfo.Path.Count > 1)
                    {
                        return ruleInfo.Path;
                    }
                    EnsureSnapshotDiffPaths();
                    directDecls = snapshotChangedDecls!;
                    changedPaths = snapshotChangedPaths!;
                }

                if (targetChanged)
                {
                    if (directDecls.Contains(item.OwnerDecl))
                        return [];
                    if (changedPaths.TryGetValue(item.OwnerDecl, out var path) && path.Count > 1)
                        return path;
                }

                return FindRowDependencyPath(item, directDecls, changedPaths) ?? [];
            }

            foreach (var item in freshDescriptors)
            {
                var state = freshByKey.TryGetValue(item.EntryKey, out var result)
                    ? result.State
                    : VerificationState.Unverified;

                var isProtected = CheckSnapshotStore.IsProtectedEntry(item, result, redaction.Value, boundModules, protectedBlocks);
                var displayLabel = isProtected
                    ? $"{item.TargetFunction} ({item.Line},{item.Column})"
                    : item.EntryName;

                CheckInvalidationKind kind;
                IReadOnlyList<string> depPath = [];
                string? detailSuffix = null;

                if (forceFresh)
                {
                    kind = classifyGlobal(trust, true);
                    detailSuffix = "--fresh";
                }
                else if (!canReuse && (trust != SnapshotTrustKind.PartialCoverage || snapshot is null))
                {
                    kind = classifyGlobal(trust, false);
                    detailSuffix = trust switch
                    {
                        SnapshotTrustKind.ConfigChanged => "project configuration",
                        SnapshotTrustKind.GlobalizationChanged => "runtime globalization",
                        SnapshotTrustKind.ExternImplChanged => "host extern implementation",
                        SnapshotTrustKind.Missing => "no prior result",
                        SnapshotTrustKind.Corrupt => "prior snapshot could not be read",
                        SnapshotTrustKind.StructureUncertain => "module or declaration structure is uncertain",
                        _ => null,
                    };
                }
                else
                {
                    var isPartial = !canReuse;
                    var hasPriorEntry = snapshot!.Entries.TryGetValue(item.EntryKey, out var cached);
                    var hasPriorTarget = false;
                    var prevTargetHash = 0UL;
                    if (hasPriorEntry && cached!.TargetHash is { } entryTargetHash)
                    {
                        hasPriorTarget = true;
                        prevTargetHash = entryTargetHash;
                    }
                    else if (snapshot.TargetHashes.TryGetValue(item.OwnerDecl, out var snapTargetHash))
                    {
                        hasPriorTarget = true;
                        prevTargetHash = snapTargetHash;
                    }

                    var targetChanged = hasPriorTarget
                        && (!graph.TargetHashes.TryGetValue(item.OwnerDecl, out var curTargetHash) || prevTargetHash != curTargetHash);

                    HashSet<string>? entryChangedDecls = null;
                    if (hasPriorEntry && cached!.DependencyOwnHashes is { } prevDepOwnHashes)
                    {
                        entryChangedDecls = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var (decl, prevOwn) in prevDepOwnHashes)
                        {
                            if (!graph.OwnHashes.TryGetValue(decl, out var curOwn) || curOwn != prevOwn)
                                entryChangedDecls.Add(decl);
                        }
                    }

                    var rowOwnChanged = hasPriorEntry && cached!.RowOwnHash != item.RowOwnHash;
                    var earlierStepEdited = rowOwnChanged
                        && item.ContinuesHistory
                        && cached!.DirectRowOwnHash is { } prevDirectRowOwn
                        && prevDirectRowOwn == item.DirectRowOwnHash;
                    var blockRenamed = hasPriorEntry
                        && cached!.State != VerificationState.Verified
                        && !string.Equals(cached.BlockName, item.BlockName, StringComparison.Ordinal);
                    var rowHashChanged = hasPriorEntry && cached!.RowHash != item.RowHash;
                    var priorDetailMissing = !isPartial
                        && hasPriorEntry
                        && (cached!.HasLandingDiagnostic || (item.IsValueJudgement && cached.State != VerificationState.Verified));

                    var changedExampleOwners = new List<string>();
                    if (hasPriorEntry && item.ExampleOwners.Count > 0)
                    {
                        var useOwnMap = cached!.ReferencedExampleHashes is not null;
                        var prevExMap = cached.ReferencedExampleHashes ?? snapshot.ExampleHashes;
                        var curExMap = useOwnMap ? ownExampleHashes : exampleHashes;
                        foreach (var exOwner in item.ExampleOwners.OrderBy(o => o, StringComparer.Ordinal))
                        {
                            if (prevExMap.TryGetValue(exOwner, out var prevEx)
                                && (!curExMap.TryGetValue(exOwner, out var curEx) || curEx != prevEx))
                            {
                                changedExampleOwners.Add(exOwner);
                            }
                        }
                    }
                    var referencedExampleChanged = changedExampleOwners.Count > 0;

                    var dependencyLogicHashChanged = false;
                    if (hasPriorEntry && !targetChanged && item.RowReferences.Count > 0)
                    {
                        depPath = ResolveDependencyPath(item, targetChanged: false, entryChangedDecls);
                        dependencyLogicHashChanged = depPath.Count > 0;
                    }

                    kind = classifyEntry(
                        hasPriorEntry,
                        hasPriorTarget,
                        targetChanged,
                        dependencyLogicHashChanged,
                        rowOwnChanged,
                        referencedExampleChanged,
                        blockRenamed,
                        priorDetailMissing);

                    if (kind == CheckInvalidationKind.ChangedLogicHash)
                    {
                        if (depPath.Count == 0)
                            depPath = ResolveDependencyPath(item, targetChanged, entryChangedDecls);
                    }
                    else if (kind == CheckInvalidationKind.EditedExample)
                    {
                        if (earlierStepEdited)
                            detailSuffix = "earlier step";
                        else if (!rowOwnChanged && !blockRenamed && referencedExampleChanged)
                            detailSuffix = $"referenced example {changedExampleOwners[0]}";
                    }
                    else if (kind == CheckInvalidationKind.MissingResult)
                    {
                        detailSuffix = hasPriorEntry ? "prior failure detail not cached" : "no prior result";
                    }
                    else if (kind == CheckInvalidationKind.Unknown)
                    {
                        if (isPartial && !rowHashChanged)
                            detailSuffix = "prior snapshot lacked full inputs";
                        else if (!hasPriorTarget)
                            detailSuffix = "prior Logic Hash unavailable";
                        else if (rowHashChanged && item.DependsOnExtern)
                            detailSuffix = "extern-dependent source changed";
                        else if (rowHashChanged && item.IsFlowRow)
                            detailSuffix = "flow handlers changed";
                    }
                }

                var baseText = reasonText(kind);
                string formattedReason;
                if (kind == CheckInvalidationKind.ChangedLogicHash && depPath.Count > 1)
                    formattedReason = $"{baseText} (via {string.Join(" -> ", depPath)})";
                else if (detailSuffix is not null)
                    formattedReason = $"{baseText} ({detailSuffix})";
                else
                    formattedReason = baseText;

                explanations.Add(new CheckExampleExplanation(
                    item.EntryKey,
                    displayLabel,
                    item.OwnerDecl,
                    item.SourceFile,
                    item.Line,
                    item.Column,
                    state,
                    kind,
                    formattedReason,
                    depPath,
                    isProtected));
            }
        }

        explanations.Sort(static (a, b) =>
        {
            var c = StringComparer.Ordinal.Compare(a.SourceFile, b.SourceFile);
            if (c != 0) return c;
            c = a.Line.CompareTo(b.Line);
            if (c != 0) return c;
            c = a.Column.CompareTo(b.Column);
            if (c != 0) return c;
            return StringComparer.Ordinal.Compare(a.EntryKey, b.EntryKey);
        });
        return explanations;
    }

    private sealed record ExecutionOutcome(
        IReadOnlyList<VerificationResult> OrderedResults,
        IReadOnlyList<VerificationResult> EvaluatorResults,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> EvaluatorBranchTables,
        IReadOnlyList<VerificationResult> CompiledResults,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> CompiledBranchTables,
        IReadOnlyList<CompilerDiagnostic> Diagnostics,
        bool UsedCompiledFallback,
        long? FirstFailureMs,
        IReadOnlyDictionary<string, string>? CompiledImplStamps);

    private static ExecutionOutcome ExecuteFreshEntries(
        List<CheckExampleDescriptor> freshDescriptors,
        List<ParsedModule> parsedModules,
        IReadOnlyList<BoundModule> boundModules,
        List<string> modulePaths,
        TrulicProjectConfig? config,
        IReadOnlyDictionary<string, ulong> targetHashes,
        Stopwatch watch,
        CancellationToken cancellationToken)
    {
        var resultsByKey = new Dictionary<string, VerificationResult>(freshDescriptors.Count, StringComparer.Ordinal);
        var evaluatorResults = new List<VerificationResult>();
        var compiledResults = new List<VerificationResult>();
        var evaluatorBranchTables = new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);
        var compiledBranchTables = new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);
        long? firstFailureMs = null;

        var selectedModules = freshDescriptors.Select(d => d.ModuleName).ToHashSet(StringComparer.Ordinal);
        var forwardClosure = ForwardImportClosure(parsedModules, selectedModules);
        var closureHasExtern = forwardClosure.Any(idx =>
            parsedModules[idx].ImplPaths.Count > 0
            || (parsedModules[idx].SyntaxTree is { } tree && ModuleSyntax.Of(tree)?.IsExtern == true));

        var needCompiled = new List<CheckExampleDescriptor>();

        if (!closureHasExtern)
        {
            IReadOnlyList<CoreRowEntry>? rowEntries = null;
            CoreEvaluator? evaluator = null;
            try
            {
                evaluator = CoreEvaluator.BuildLazy(boundModules, modulePaths, config, targetHashes: targetHashes);
                var desiredKeys = freshDescriptors
                    .Select(d => (d.TargetFunction, d.EntryName))
                    .ToHashSet();
                var targetFilter = freshDescriptors
                    .Select(d => d.TargetFunction)
                    .ToHashSet(StringComparer.Ordinal);
                rowEntries = evaluator.RowsFor(
                    (target, name) => desiredKeys.Contains((target, name)),
                    targetFilter,
                    selectedModules);
            }
#pragma warning disable CA1031 // Any lowering or branch-indexing limitation falls back to compiled execution (ADR-0049).
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                evaluator = null;
                rowEntries = null;
            }

            if (evaluator is not null && rowEntries is not null)
            {
                var evaluatorByKey = new Dictionary<string, CoreRowEntry>(rowEntries.Count, StringComparer.Ordinal);
                foreach (var entry in rowEntries)
                    evaluatorByKey[VerifyRun.ClaimKey(entry.Entry.TargetFunction, entry.Entry.Name)] = entry;

                foreach (var desc in freshDescriptors)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!evaluatorByKey.TryGetValue(desc.EntryKey, out var coreEntry))
                    {
                        needCompiled.Add(desc);
                        continue;
                    }

                    var result = VerificationExecutor.Run(
                        [coreEntry.Entry], recordCalls: true, captureTraceOnFailure: true, cancellationToken)[0];
                    if (coreEntry.Refusal is not null)
                    {
                        needCompiled.Add(desc);
                        continue;
                    }

                    resultsByKey[desc.EntryKey] = result;
                    evaluatorResults.Add(result);
                    if (result.State is VerificationState.Failed or VerificationState.Unverified)
                        firstFailureMs ??= watch.ElapsedMilliseconds;
                }

                foreach (var kv in evaluator.BranchTables)
                    evaluatorBranchTables[kv.Key] = kv.Value;
            }
            else
            {
                needCompiled.AddRange(freshDescriptors);
            }
        }
        else
        {
            needCompiled.AddRange(freshDescriptors);
        }

        if (needCompiled.Count == 0)
        {
            var ordered = freshDescriptors
                .Where(d => resultsByKey.ContainsKey(d.EntryKey))
                .Select(d => resultsByKey[d.EntryKey])
                .ToList();
            return new ExecutionOutcome(
                ordered, evaluatorResults, evaluatorBranchTables,
                compiledResults, compiledBranchTables, [], false, firstFailureMs, null);
        }

        var compiledModules = needCompiled.Select(d => d.ModuleName).ToHashSet(StringComparer.Ordinal);
        var compiledKeys = needCompiled.Select(d => (d.TargetFunction, d.EntryName)).ToHashSet();
        var hasFlowRows = needCompiled.Any(d => d.IsFlowRow);
        var references = VerificationPipeline.BuildReferences();

        // Extern host code can call emitted C# from any sibling module, and flow rows route across all project entities.
        var skipSubset = hasFlowRows || closureHasExtern;
        var closureIndices = skipSubset ? [] : ForwardImportClosure(parsedModules, compiledModules);
        ExecutionStage.RunFragment fragment;
        if (!skipSubset && closureIndices.Count > 0 && closureIndices.Count < parsedModules.Count)
        {
            var subModules = closureIndices.Select(i => parsedModules[i]).ToList();
            var subPaths = closureIndices.Select(i => modulePaths[i]).ToList();
            fragment = ExecutionStage.Run(
                subModules, subPaths, config, references,
                entry => compiledKeys.Contains((entry.TargetFunction, entry.Name)),
                cancellationToken);
            if (!fragment.Executed)
            {
                fragment = ExecutionStage.Run(
                    parsedModules, modulePaths, config, references,
                    entry => compiledKeys.Contains((entry.TargetFunction, entry.Name)),
                    cancellationToken);
            }
        }
        else
        {
            fragment = ExecutionStage.Run(
                parsedModules, modulePaths, config, references,
                entry => compiledKeys.Contains((entry.TargetFunction, entry.Name)),
                cancellationToken);
        }

        if (!fragment.Executed)
        {
            return new ExecutionOutcome(
                [], evaluatorResults, evaluatorBranchTables,
                compiledResults, compiledBranchTables, fragment.Diagnostics, true,
                firstFailureMs ?? watch.ElapsedMilliseconds, fragment.ImplStamps);
        }

        foreach (var kv in fragment.BranchTables)
            compiledBranchTables[kv.Key] = kv.Value;

        foreach (var r in fragment.Results)
        {
            resultsByKey[VerifyRun.ClaimKey(r.TargetFunction, r.EntryName)] = r;
            compiledResults.Add(r);
            if (r.State is VerificationState.Failed or VerificationState.Unverified)
                firstFailureMs ??= watch.ElapsedMilliseconds;
        }

        var merged = freshDescriptors
            .Where(d => resultsByKey.ContainsKey(d.EntryKey))
            .Select(d => resultsByKey[d.EntryKey])
            .ToList();
        return new ExecutionOutcome(
            merged, evaluatorResults, evaluatorBranchTables,
            compiledResults, compiledBranchTables, fragment.Diagnostics, true, firstFailureMs, fragment.ImplStamps);
    }

    private static List<int> ForwardImportClosure(List<ParsedModule> modules, HashSet<string> seedNames)
    {
        var indexByName = new Dictionary<string, int>(modules.Count, StringComparer.Ordinal);
        for (var i = 0; i < modules.Count; i++)
            indexByName.TryAdd(modules[i].Name, i);

        var visited = new HashSet<int>();
        var queue = new Queue<int>();
        foreach (var name in seedNames)
        {
            if (indexByName.TryGetValue(name, out var idx) && visited.Add(idx))
                queue.Enqueue(idx);
        }

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (modules[cur].SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
                continue;
            foreach (var imp in syntax.Imports)
            {
                if (imp.ModulePath is { } path && indexByName.TryGetValue(path, out var depIdx) && visited.Add(depIdx))
                    queue.Enqueue(depIdx);
            }
        }

        return visited.OrderBy(i => i).ToList();
    }

    private static void SaveUpdatedSnapshot(
        string projectDirectory,
        SnapshotLoadResult loaded,
        SnapshotTrustKind priorTrust,
        bool isFullOrAffectedSweep,
        bool hasOwnDiagnostics,
        string configFingerprint,
        string libraryCsFingerprint,
        Dictionary<string, string> implStamps,
        Dictionary<string, string> fileHashes,
        List<ParsedModule> parsedModules,
        List<string> modulePaths,
        IReadOnlyDictionary<string, List<CitedFile>> citedFiles,
        Dictionary<string, List<string>> ownDeclsByModule,
        Dictionary<string, List<string>> allDeclsByModule,
        LogicHasher.DeclarationGraph graph,
        Dictionary<string, ulong> exampleHashes,
        List<CheckExampleDescriptor> allExamples,
        Dictionary<string, CachedCheckEntry> freshCached,
        List<CachedCheckEntry> reusedEntries,
        IReadOnlySet<(string TargetFunction, string BlockName)> protectedBlocks)
    {
        var prior = loaded.Snapshot;
        var priorCompatible = loaded.Status == SnapshotLoadStatus.Ok
            && prior is not null
            && priorTrust is SnapshotTrustKind.Trusted or SnapshotTrustKind.PartialCoverage;

        Dictionary<string, string> BuildFileToModule()
        {
            var map = new Dictionary<string, string>(parsedModules.Count, StringComparer.Ordinal);
            for (var i = 0; i < parsedModules.Count && i < modulePaths.Count; i++)
                map[ProjectFolders.Canonical(modulePaths[i])] = parsedModules[i].Name;
            return map;
        }

        Dictionary<string, List<string>> BuildModuleLinks()
        {
            var map = new Dictionary<string, List<string>>(parsedModules.Count, StringComparer.Ordinal);
            foreach (var m in parsedModules)
                map[m.Name] = CheckSnapshotStore.ExtractLinks(m);
            return map;
        }

        Dictionary<string, List<string>> BuildRefEdges()
        {
            var map = new Dictionary<string, List<string>>(graph.References.Count, StringComparer.Ordinal);
            foreach (var (caller, callees) in graph.References)
                if (callees.Count > 0)
                    map[caller] = callees.OrderBy(c => c, StringComparer.Ordinal).ToList();
            return map;
        }

        if (isFullOrAffectedSweep)
        {
            var mergedEntries = new Dictionary<string, CachedCheckEntry>(allExamples.Count, StringComparer.Ordinal);
            if (priorCompatible)
            {
                foreach (var item in allExamples)
                {
                    if (prior!.Entries.TryGetValue(item.EntryKey, out var oldEntry) && CanReuseEntry(oldEntry, item))
                        mergedEntries[item.EntryKey] = CheckSnapshotStore.ApplyBlockProtection(RefreshReusedEntry(oldEntry, item), protectedBlocks);
                }
            }
            foreach (var reused in reusedEntries)
                mergedEntries[VerifyRun.ClaimKey(reused.TargetFunction, reused.EntryName)] =
                    CheckSnapshotStore.ApplyBlockProtection(reused, protectedBlocks);
            foreach (var kv in freshCached)
                mergedEntries[kv.Key] = CheckSnapshotStore.ApplyBlockProtection(kv.Value, protectedBlocks);

            var flowModules = parsedModules
                .Where(m => m.SyntaxTree is { } tree && TransitionFacts.Participates(ModuleSyntax.Of(tree)))
                .Select(m => m.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
            var hasFlowParticipations = flowModules.Count > 0;
            var snapshot = new CheckSnapshot
            {
                Version = CheckSnapshot.CurrentVersion,
                Complete = mergedEntries.Count == allExamples.Count,
                HasOwnDiagnostics = hasOwnDiagnostics,
                HasFlowParticipations = hasFlowParticipations,
                FlowModules = flowModules,
                ToolchainKey = TrulicVersion.ProofCacheKey,
                Globalization = CheckSnapshotStore.CurrentGlobalization,
                ConfigFingerprint = configFingerprint,
                LibraryCsFingerprint = libraryCsFingerprint,
                ImplStamps = implStamps,
                FileHashes = fileHashes,
                FileToModule = BuildFileToModule(),
                ModuleLinks = BuildModuleLinks(),
                CitedFiles = new(citedFiles, StringComparer.Ordinal),
                OwnModuleDeclarations = ownDeclsByModule,
                AllModuleDeclarations = allDeclsByModule,
                ReferenceEdges = BuildRefEdges(),
                OwnHashes = new Dictionary<string, ulong>(graph.OwnHashes, StringComparer.Ordinal),
                TargetHashes = new Dictionary<string, ulong>(graph.TargetHashes, StringComparer.Ordinal),
                ExampleHashes = exampleHashes,
                Entries = mergedEntries,
            };
            CheckSnapshotStore.Save(projectDirectory, snapshot);
            return;
        }

        // Narrow named/filtered run: upsert ONLY freshly executed entries so unrelated edits/failures stay visible.
        if (freshCached.Count == 0)
            return;

        if (priorCompatible)
        {
            var mergedEntries = new Dictionary<string, CachedCheckEntry>(prior!.Entries.Count, StringComparer.Ordinal);
            foreach (var kv in prior.Entries)
                mergedEntries[kv.Key] = CheckSnapshotStore.ApplyBlockProtection(kv.Value, protectedBlocks);
            foreach (var kv in freshCached)
                mergedEntries[kv.Key] = CheckSnapshotStore.ApplyBlockProtection(kv.Value, protectedBlocks);
            // Clear FileHashes if any file differs from prior.FileHashes so a later revert cannot falsely hit
            // the zero-change file-hash fast path with entries computed from a different file version.
            var sameFiles = SameKeySet(prior.FileHashes, fileHashes)
                && prior.FileHashes.All(kv => string.Equals(kv.Value, fileHashes[kv.Key], StringComparison.Ordinal));
            var updated = new CheckSnapshot
            {
                Version = prior.Version,
                Complete = prior.Complete,
                HasOwnDiagnostics = prior.HasOwnDiagnostics,
                HasFlowParticipations = prior.HasFlowParticipations,
                FlowModules = prior.FlowModules,
                ToolchainKey = prior.ToolchainKey,
                Globalization = prior.Globalization,
                ConfigFingerprint = prior.ConfigFingerprint,
                LibraryCsFingerprint = prior.LibraryCsFingerprint,
                ImplStamps = prior.ImplStamps,
                FileHashes = sameFiles ? prior.FileHashes : new Dictionary<string, string>(StringComparer.Ordinal),
                FileToModule = prior.FileToModule,
                ModuleLinks = prior.ModuleLinks,
                CitedFiles = prior.CitedFiles,
                OwnModuleDeclarations = prior.OwnModuleDeclarations,
                AllModuleDeclarations = prior.AllModuleDeclarations,
                ReferenceEdges = prior.ReferenceEdges,
                OwnHashes = prior.OwnHashes,
                TargetHashes = prior.TargetHashes,
                ExampleHashes = prior.ExampleHashes,
                Entries = mergedEntries,
            };
            CheckSnapshotStore.Save(projectDirectory, updated);
        }
        else
        {
            var flowModules = parsedModules
                .Where(m => m.SyntaxTree is { } tree && TransitionFacts.Participates(ModuleSyntax.Of(tree)))
                .Select(m => m.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
            var hasFlowParticipations = flowModules.Count > 0;
            var partial = new CheckSnapshot
            {
                Version = CheckSnapshot.CurrentVersion,
                Complete = false,
                HasOwnDiagnostics = hasOwnDiagnostics,
                HasFlowParticipations = hasFlowParticipations,
                FlowModules = flowModules,
                ToolchainKey = TrulicVersion.ProofCacheKey,
                Globalization = CheckSnapshotStore.CurrentGlobalization,
                ConfigFingerprint = configFingerprint,
                LibraryCsFingerprint = libraryCsFingerprint,
                ImplStamps = implStamps,
                FileHashes = fileHashes,
                FileToModule = BuildFileToModule(),
                ModuleLinks = BuildModuleLinks(),
                CitedFiles = new(citedFiles, StringComparer.Ordinal),
                OwnModuleDeclarations = ownDeclsByModule,
                AllModuleDeclarations = allDeclsByModule,
                ReferenceEdges = BuildRefEdges(),
                OwnHashes = new Dictionary<string, ulong>(graph.OwnHashes, StringComparer.Ordinal),
                TargetHashes = new Dictionary<string, ulong>(graph.TargetHashes, StringComparer.Ordinal),
                ExampleHashes = exampleHashes,
                Entries = freshCached,
            };
            CheckSnapshotStore.Save(projectDirectory, partial);
        }
    }

    internal static List<CheckExampleDescriptor> CollectOwnExamples(
        IReadOnlyList<BoundModule> boundModules,
        IReadOnlyList<ParsedModule> parsedModules,
        IReadOnlyList<string> modulePaths,
        IReadOnlySet<string> referenceModules,
        IReadOnlyDictionary<string, ulong> targetHashes,
        out Dictionary<string, ulong> exampleHashes,
        out Dictionary<string, ulong> ownExampleHashes)
    {
        var entries = new List<CheckExampleDescriptor>();
        exampleHashes = new Dictionary<string, ulong>(StringComparer.Ordinal);
        ownExampleHashes = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var flowHandlersHash = ComputeFlowHandlersHash(boundModules, parsedModules, targetHashes);
        var externDependentModules = ComputeExternDependentModules(parsedModules);

        // Compute attached record example hashes once across all modules before computing projectTrulicHash so
        // extern-dependent modules always fold the complete set of record example hashes regardless of module order.
        var precomputedExamplesByModule = new Dictionary<string, Dictionary<(string Owner, string ExampleName), (ulong Hash, ulong Own, HashSet<string> Refs, HashSet<string> ExOwners)>>(StringComparer.Ordinal);
        for (var m = 0; m < boundModules.Count && m < modulePaths.Count; m++)
        {
            var bound = boundModules[m];
            var isReference = referenceModules.Contains(bound.Name);
            Dictionary<(string Owner, string ExampleName), (ulong Hash, ulong Own, HashSet<string> Refs, HashSet<string> ExOwners)>? perMod = null;
            foreach (var record in bound.DeclarationsOf<BoundRecordDecl>())
            {
                if (record.Examples.Length == 0) continue;
                var fqn = $"{bound.Name}.{record.Name}";
                var combined = 0UL;
                var combinedOwn = 0UL;
                foreach (var example in record.Examples)
                {
                    var exHash = LogicHasher.ExampleJudgementHash(
                        example, fqn, bound.Analysis, targetHashes, out var exOwn, out var exRefs, out var exOwners);
                    combined = LogicHasher.Combine(combined, exHash);
                    combinedOwn = LogicHasher.Combine(combinedOwn, exOwn);
                    if (!isReference)
                    {
                        perMod ??= [];
                        perMod[(record.Name, example.Name)] = (exHash, exOwn, exRefs, exOwners);
                    }
                }
                exampleHashes[fqn] = combined;
                ownExampleHashes[fqn] = combinedOwn;
            }
            if (perMod is not null)
                precomputedExamplesByModule[bound.Name] = perMod;
        }

        var projectTrulicHash = externDependentModules.Count > 0
            ? ComputeProjectTrulicHash(parsedModules, targetHashes, exampleHashes)
            : 0UL;

        for (var m = 0; m < boundModules.Count && m < modulePaths.Count; m++)
        {
            var bound = boundModules[m];
            if (referenceModules.Contains(bound.Name)) continue;
            var file = modulePaths[m];
            var precomputedExamples = precomputedExamplesByModule.TryGetValue(bound.Name, out var cachedMap)
                ? cachedMap
                : null;
            var dependsOnExtern = externDependentModules.Contains(bound.Name);

            foreach (var func in bound.DeclarationsOf<BoundFunctionDecl>())
            {
                if (func.Verify.Length == 0) continue;
                var target = $"{bound.Name}.{func.Name}";
                targetHashes.TryGetValue(target, out var seed);
                foreach (var block in func.Verify)
                {
                    for (var i = 0; i < block.Rows.Length; i++)
                    {
                        var row = block.Rows[i];
                        var entryName = VerifyEntryNaming.EntryName(func.Name, block.Name, i, block.Rows.Length);
                        var rowHash = LogicHasher.RowHashWithDependencies(
                            seed, row, target, targetHashes, out var rowOwn, out var refs, out var exOwners);
                        if (dependsOnExtern)
                            rowHash = LogicHasher.Combine(rowHash, projectTrulicHash);
                        entries.Add(new CheckExampleDescriptor(
                            VerifyRun.ClaimKey(target, entryName),
                            entryName, target, target, bound.Name, block.Name, file,
                            row.Location.Line, row.Location.Column, rowHash, rowOwn, refs, exOwners,
                            IsValueJudgement: false, ContinuesHistory: false, IsFlowRow: false,
                            DirectRowOwnHash: rowOwn, DependsOnExtern: dependsOnExtern));
                    }
                }
            }

            foreach (var alias in bound.DeclarationsOf<BoundTypeAliasDecl>())
            {
                if (alias.Verify.Length == 0) continue;
                var ownerDecl = $"{bound.Name}.{alias.Name}";
                var target = CheckOwners.CheckTarget(bound.Name, alias.Name);
                targetHashes.TryGetValue(ownerDecl, out var seed);
                foreach (var block in alias.Verify)
                {
                    for (var i = 0; i < block.Rows.Length; i++)
                    {
                        var row = block.Rows[i];
                        var entryName = VerifyEntryNaming.AliasEntryName(alias.Name, block.Name, i, block.Rows.Length);
                        var rowHash = LogicHasher.RowHashWithDependencies(
                            seed, row, ownerDecl, targetHashes, out var rowOwn, out var refs, out var exOwners);
                        if (dependsOnExtern)
                            rowHash = LogicHasher.Combine(rowHash, projectTrulicHash);
                        entries.Add(new CheckExampleDescriptor(
                            VerifyRun.ClaimKey(target, entryName),
                            entryName, target, ownerDecl, bound.Name, block.Name, file,
                            row.Location.Line, row.Location.Column, rowHash, rowOwn, refs, exOwners,
                            IsValueJudgement: false, ContinuesHistory: false, IsFlowRow: false,
                            DirectRowOwnHash: rowOwn, DependsOnExtern: dependsOnExtern));
                    }
                }
            }

            foreach (var (host, transitions) in ManifestSurface.TransitionDeclsWithVerify(bound))
            {
                var target = $"{bound.Name}.{host.Name}";
                targetHashes.TryGetValue(target, out var baseSeed);
                foreach (var block in transitions.Verify)
                {
                    var prevHash = baseSeed;
                    var prevOwnHash = 0UL;
                    HashSet<string>? prevRefs = null;
                    HashSet<string>? prevExOwners = null;
                    var inFlow = false;
                    for (var i = 0; i < block.Rows.Length; i++)
                    {
                        var row = block.Rows[i];
                        var entryName = VerifyEntryNaming.EntryName(host.Name, block.Name, i, block.Rows.Length);
                        inFlow = row.ContinuesHistory ? inFlow : row.GivenCount is not null;
                        var seed = row.ContinuesHistory ? prevHash : baseSeed;
                        var rowHash = LogicHasher.RowHashWithDependencies(
                            seed, row, target, targetHashes, out var directRowOwn, out var refs, out var exOwners);
                        var rowOwn = row.ContinuesHistory ? LogicHasher.Combine(prevOwnHash, directRowOwn) : directRowOwn;
                        if (row.ContinuesHistory)
                        {
                            if (prevRefs is not null) refs.UnionWith(prevRefs);
                            if (prevExOwners is not null) exOwners.UnionWith(prevExOwners);
                        }
                        if (inFlow)
                            rowHash = LogicHasher.Combine(rowHash, flowHandlersHash);
                        if (dependsOnExtern)
                            rowHash = LogicHasher.Combine(rowHash, projectTrulicHash);
                        prevHash = rowHash;
                        prevOwnHash = rowOwn;
                        prevRefs = refs;
                        prevExOwners = exOwners;
                        entries.Add(new CheckExampleDescriptor(
                            VerifyRun.ClaimKey(target, entryName),
                            entryName, target, target, bound.Name, block.Name, file,
                            row.Location.Line, row.Location.Column, rowHash, rowOwn, refs, exOwners,
                            IsValueJudgement: false, ContinuesHistory: row.ContinuesHistory, IsFlowRow: inFlow,
                            DirectRowOwnHash: directRowOwn, DependsOnExtern: dependsOnExtern));
                    }
                }
            }

            foreach (var judged in ManifestSurface.ValueJudgements(bound))
            {
                var target = $"{bound.Name}.{judged.OwnerName}";
                var entryName = judged.ExampleName is { } exName
                    ? VerifyEntryNaming.ExampleEntryName(judged.OwnerName, exName)
                    : VerifyEntryNaming.SeedEntryName(judged.OwnerName);
                var blockName = judged.ExampleName ?? "init";

                ulong rowHash;
                ulong rowOwn;
                HashSet<string> refs;
                HashSet<string> exOwners;
                if (judged.ExampleName is { } exampleName)
                {
                    if (precomputedExamples is not null
                        && precomputedExamples.TryGetValue((judged.OwnerName, exampleName), out var cachedEx))
                    {
                        (rowHash, rowOwn, refs, exOwners) = cachedEx;
                    }
                    else
                    {
                        targetHashes.TryGetValue(target, out rowHash);
                        rowOwn = rowHash;
                        refs = new HashSet<string>(StringComparer.Ordinal);
                        exOwners = new HashSet<string>(StringComparer.Ordinal);
                    }
                }
                else
                {
                    var transitions = bound.Declarations.Select(d => d switch
                    {
                        BoundRecordDecl r when r.Name == judged.OwnerName => r.Transitions,
                        BoundUnionDecl u when u.Name == judged.OwnerName => u.Transitions,
                        _ => null,
                    }).FirstOrDefault(t => t is not null);
                    if (transitions?.InitRecord is { } initRecord)
                    {
                        rowHash = LogicHasher.InitSeedJudgementHash(
                            initRecord, target, bound.Analysis, targetHashes, out rowOwn, out refs, out exOwners);
                    }
                    else
                    {
                        targetHashes.TryGetValue(target, out rowHash);
                        rowOwn = rowHash;
                        refs = new HashSet<string>(StringComparer.Ordinal);
                        exOwners = new HashSet<string>(StringComparer.Ordinal);
                    }
                }

                if (dependsOnExtern)
                    rowHash = LogicHasher.Combine(rowHash, projectTrulicHash);
                entries.Add(new CheckExampleDescriptor(
                    VerifyRun.ClaimKey(target, entryName),
                    entryName, target, target, bound.Name, blockName, file,
                    judged.At.Line, judged.At.Column, rowHash, rowOwn, refs, exOwners,
                    IsValueJudgement: true, ContinuesHistory: false, IsFlowRow: false,
                    DirectRowOwnHash: rowOwn, DependsOnExtern: dependsOnExtern));
            }
        }
        return entries;
    }

    private static HashSet<string> ComputeExternDependentModules(IReadOnlyList<ParsedModule> parsedModules)
    {
        var externDirect = new HashSet<string>(StringComparer.Ordinal);
        var reverseImports = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var m in parsedModules)
        {
            if (m.IsExtern || m.ImplPaths.Count > 0)
                externDirect.Add(m.Name);
            foreach (var imp in CheckSnapshotStore.ExtractImports(m))
                AddMulti(reverseImports, imp, m.Name);
        }
        var dependent = new HashSet<string>(externDirect, StringComparer.Ordinal);
        var queue = new Queue<string>(externDirect);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!reverseImports.TryGetValue(cur, out var importers)) continue;
            foreach (var importer in importers)
                if (dependent.Add(importer))
                    queue.Enqueue(importer);
        }
        return dependent;
    }

    private static ulong ComputeProjectTrulicHash(
        IReadOnlyList<ParsedModule> parsedModules,
        IReadOnlyDictionary<string, ulong> targetHashes,
        Dictionary<string, ulong> exampleHashes)
    {
        static ulong FnvString(string value)
        {
            var h = 14695981039346656037UL;
            foreach (var ch in value)
                h = (h ^ ch) * 1099511628211UL;
            return h;
        }

        // Fold every module's full source text (covering emitted domain code, manifests, verify rows, and forall claims)
        // along with target and example hashes so any sibling emitted C# change invalidates extern-dependent rows.
        var combined = 0x243F6A8885A308D3UL;
        foreach (var module in parsedModules.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            combined = LogicHasher.Combine(combined, FnvString(module.Name));
            if (module.SyntaxTree is { } tree)
                combined = LogicHasher.Combine(combined, FnvString(tree.Text));
        }
        foreach (var (fqn, hash) in targetHashes.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            combined = LogicHasher.Combine(combined, FnvString(fqn));
            combined = LogicHasher.Combine(combined, hash);
        }
        foreach (var (fqn, hash) in exampleHashes.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            combined = LogicHasher.Combine(combined, FnvString(fqn));
            combined = LogicHasher.Combine(combined, hash);
        }
        return combined;
    }

    internal static ulong ComputeFlowHandlersHash(
        IReadOnlyList<BoundModule> boundModules,
        IReadOnlyList<ParsedModule> parsedModules,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var handlers = new List<(string Fqn, ulong Hash)>();
        var redacts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bound in boundModules)
        {
            foreach (var tag in bound.Analysis.RedactingTags)
                redacts.Add(tag);
            foreach (var entity in bound.DeclarationsOf<BoundEntityDecl>())
            {
                if (entity.Transitions is { Handles: { Length: > 0 } groups } && groups.Any(g => !g.Key.IsEmpty))
                {
                    var fqn = $"{bound.Name}.{entity.Name}";
                    targetHashes.TryGetValue(fqn, out var hash);
                    handlers.Add((fqn, hash));
                }
            }
        }
        var combined = TransitionFacts.ProtectsFlow(parsedModules, redacts) ? 0x9E3779B97F4A7C15UL : 0x517CC1B727220A95UL;
        foreach (var (fqn, hash) in handlers.OrderBy(h => h.Fqn, StringComparer.Ordinal))
        {
            var fqnHash = 14695981039346656037UL;
            foreach (var ch in fqn)
                fqnHash = (fqnHash ^ ch) * 1099511628211UL;
            combined = LogicHasher.Combine(combined, fqnHash);
            combined = LogicHasher.Combine(combined, hash);
        }
        return combined;
    }

    private static HashSet<string> FindDirectlyChanged(
        IReadOnlyDictionary<string, ulong> current, Dictionary<string, ulong> previous)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, hash) in current)
        {
            if (!previous.TryGetValue(key, out var oldHash) || oldHash != hash)
                changed.Add(key);
        }
        return changed;
    }

    private static Dictionary<string, List<string>> BuildReverseDependencyGraph<TCollection>(
        IReadOnlyDictionary<string, TCollection> references)
        where TCollection : IEnumerable<string>
    {
        var reverse = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (caller, callees) in references)
        {
            foreach (var callee in callees)
            {
                if (string.Equals(callee, caller, StringComparison.Ordinal)) continue;
                if (!reverse.TryGetValue(callee, out var set))
                    reverse[callee] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(caller);
            }
        }

        var sorted = new Dictionary<string, List<string>>(reverse.Count, StringComparer.Ordinal);
        foreach (var (callee, callers) in reverse)
            sorted[callee] = callers.OrderBy(c => c, StringComparer.Ordinal).ToList();
        return sorted;
    }

    private static Dictionary<string, IReadOnlyList<string>> ShortestPathsFrom(
        HashSet<string> roots,
        Dictionary<string, List<string>> reverseDeps)
    {
        var paths = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var root in roots.OrderBy(r => r, StringComparer.Ordinal))
        {
            paths[root] = [root];
            queue.Enqueue(root);
        }

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            var curPath = paths[cur];
            if (!reverseDeps.TryGetValue(cur, out var callers)) continue;
            foreach (var caller in callers)
            {
                if (paths.ContainsKey(caller)) continue;
                paths[caller] = [.. curPath, caller];
                queue.Enqueue(caller);
            }
        }
        return paths;
    }

    private static IReadOnlyList<string>? FindRowDependencyPath(
        CheckExampleDescriptor item,
        HashSet<string> directDecls,
        Dictionary<string, IReadOnlyList<string>> changedPaths,
        HashSet<string>? directExamples = null)
    {
        var deps = directExamples is not null
            ? item.RowReferences.Concat(item.ExampleOwners)
            : item.RowReferences;
        IReadOnlyList<string>? best = null;
        foreach (var dep in deps.OrderBy(s => s, StringComparer.Ordinal))
        {
            if (string.Equals(dep, item.OwnerDecl, StringComparison.Ordinal)) continue;
            IReadOnlyList<string>? candidate = null;
            if (changedPaths.TryGetValue(dep, out var path))
                candidate = [.. path, item.OwnerDecl];
            else if (directDecls.Contains(dep) || (directExamples is not null && directExamples.Contains(dep)))
                candidate = [dep, item.OwnerDecl];

            if (candidate is not null && (best is null || candidate.Count < best.Count))
                best = candidate;
        }
        return best;
    }

    private static VerificationResult ToMinimalResult(CachedCheckEntry entry) =>
        new(entry.EntryName, entry.SourceFile, entry.Line, entry.Column, entry.State,
            Message: entry.Message, Actual: entry.Actual, Expected: entry.Expected,
            TargetFunction: entry.TargetFunction, Help: entry.Help);

    private static void AddMulti(Dictionary<string, List<string>> map, string key, string value)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        list.Add(value);
    }
}
