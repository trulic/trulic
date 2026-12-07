using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Runtime.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

/// <summary>
/// Long-lived in-process verification session that powers the LSP live
/// feedback path (ADR-0004). Owns a warm-state mirror of the workspace's
/// parsed modules, the transitive Logic-Hash map, and the most recently
/// loaded <see cref="Internal.ExecutionStage"/> (assembly + collectible
/// AssemblyLoadContext).
/// Accepts pre-parsed <see cref="ModuleDecl"/> edit deltas from the LSP
/// workspace (no double-parsing), recomputes target hashes on every edit,
/// publishes per-entry <see cref="EntryDescriptor"/> metadata for the
/// scheduler, and executes filtered batches of entries without re-running
/// the full <see cref="VerifyRunner"/> pipeline.
///
/// <para>The driver is tier-blind by design (ADR-0003): it publishes
/// <see cref="EntryDescriptor.Tier"/> as metadata, never branches on it
/// internally. Tier-based scheduling lives in the LSP-side
/// <c>VerificationScheduler</c>.</para>
///
/// <para>Threading: instances are NOT thread-safe. Calls to
/// <see cref="ApplyEdit"/>, <see cref="ListEntries"/>, and
/// <see cref="ExecuteEntries"/> must be serialised by the caller. The
/// LSP scheduler owns serialisation via its debounce + dispatch loop.</para>
/// </summary>
public sealed class IncrementalDriver : IIncrementalDriver, IMutationBaselineSource
{
    private readonly List<ModuleSnapshot> _modules;
    private IReadOnlyDictionary<string, ulong> _targetHashes;
    private IReadOnlyList<EntryDescriptor> _entries;
    private readonly Microsoft.CodeAnalysis.MetadataReference[] _references;
    private readonly string? _cacheRoot;
    private readonly bool _collectProofEvidence;
    // The project's trulic.json as of each run, read for its `diagnostics`
    // overrides only: an error the project lowers does not stop a run (#1276).
    private readonly Func<Trulic.Compiler.Config.TrulicProjectConfig?> _configuredSeverities;

    private LoadedStage? _loaded;
    private int _loadCount;
    private bool _stale = true;

    /// <summary>How many times this driver loaded a compiled execution stage.</summary>
    internal int BaselineLoadCount => Volatile.Read(ref _loadCount);

    int IMutationBaselineSource.BaselineLoadCount => BaselineLoadCount;

    private IncrementalDriver(
        List<ModuleSnapshot> modules,
        string? cacheRoot,
        bool collectProofEvidence,
        Func<Trulic.Compiler.Config.TrulicProjectConfig?>? configuredSeverities)
    {
        _modules = modules;
        _cacheRoot = cacheRoot;
        _collectProofEvidence = collectProofEvidence;
        _configuredSeverities = configuredSeverities ?? (static () => null);
        _references = VerificationPipeline.BuildReferences();
        _targetHashes = LogicHasher.ComputeTargetHashes(_modules.Select(m => m.Module).ToList());
        _entries = BuildEntries(_modules, _targetHashes, _collectProofEvidence);
    }

    /// <summary>
    /// Construct a driver from the initial workspace AST set. The driver
    /// does not parse — every <see cref="ModuleDecl"/> must come from the
    /// caller (the LSP workspace) already.
    /// </summary>
    /// <param name="modules">
    /// (filePath, parsed module) pairs. The file path is stamped onto every
    /// emitted <see cref="VerifyEntry"/> so failure renderers, hover, and
    /// diff-editor virtual documents resolve back to the right source.
    /// </param>
    /// <param name="cacheRoot">
    /// Optional proof-cache directory (#207). When non-null,
    /// forall discharge hits the cache keyed by the transitive
    /// Logic Hash and <see cref="TrulicVersion.ProofCacheKey"/>; when null, every
    /// discharge runs fresh and nothing is written to disk.
    /// </param>
    /// <param name="collectProofEvidence">
    /// Runs the separate proof-evidence solve after a verified discharge.
    /// </param>
    /// <param name="configuredSeverities">
    /// The project's <c>trulic.json</c>, read at each run for its
    /// <c>diagnostics</c> overrides: the run stops on an error only when the
    /// project leaves it an error, as <c>trulic compile</c> does (#1276).
    /// Null, or returning null, judges by the raw severities.
    /// </param>
    public static IncrementalDriver Create(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> modules,
        Func<Trulic.Compiler.Config.TrulicProjectConfig?>? configuredSeverities,
        string? cacheRoot = null,
        bool collectProofEvidence = false)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var snapshots = modules
            .Select(p => new ModuleSnapshot(p.FilePath, p.Module))
            .ToList();
        return new IncrementalDriver(snapshots, cacheRoot, collectProofEvidence, configuredSeverities);
    }

    /// <summary>
    /// Replace the parsed module at <paramref name="filePath"/> with
    /// <paramref name="newModule"/>. Recomputes the transitive Logic-Hash
    /// map and the entry descriptor list. The previous compilation +
    /// assembly stay loaded until the next <see cref="ExecuteEntries"/>
    /// call decides whether they're still good.
    ///
    /// <para>Adding a new module is supported by calling <see cref="ApplyEdit"/>
    /// with a previously-unknown <paramref name="filePath"/>; removing a
    /// module is <see cref="RemoveModule"/>.</para>
    /// </summary>
    public void ApplyEdit(string filePath, ModuleDecl newModule)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(newModule);

        var existing = _modules.FindIndex(m =>
            string.Equals(m.FilePath, filePath, StringComparison.Ordinal));
        if (existing >= 0)
            _modules[existing] = new ModuleSnapshot(filePath, newModule);
        else
            _modules.Add(new ModuleSnapshot(filePath, newModule));

        Reindex();
    }

    /// <summary>
    /// Drop the parsed module at <paramref name="filePath"/> from the
    /// driver's workspace mirror. No-op if the path is unknown.
    /// </summary>
    public void RemoveModule(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        var idx = _modules.FindIndex(m =>
            string.Equals(m.FilePath, filePath, StringComparison.Ordinal));
        if (idx < 0) return;
        _modules.RemoveAt(idx);
        Reindex();
    }

    private void Reindex()
    {
        _targetHashes = LogicHasher.ComputeTargetHashes(_modules.Select(m => m.Module).ToList());
        _entries = BuildEntries(_modules, _targetHashes, _collectProofEvidence);
        _stale = true;
    }

    /// <summary>
    /// True if any extern impl file compiled into the warm assembly has a
    /// different content hash now (edited, or deleted) than when it was last
    /// compiled. A newly-bound impl path is reached via a <c>.trulic</c> edit,
    /// which <see cref="Reindex"/> already marks stale, so only the
    /// already-bound set needs watching here.
    /// </summary>
    private bool ImplFilesChanged() =>
        _loaded is { ImplStamps.Count: > 0 } loaded && !HostSourceStamps.MatchesOnDisk(loaded.ImplStamps);

    /// <summary>
    /// Current per-entry metadata, one row per verify and
    /// per whole-module VC (ADR-0003, #311) across every module the driver
    /// holds. Module-VC rows carry <see cref="EntryKind.ModuleVc"/> and their
    /// <see cref="EntryDescriptor.Claim"/> family, so the scheduler routes,
    /// invalidates, and reconciles them individually — exactly like the other
    /// kinds — instead of running them as an undifferentiated whole-module batch.
    /// </summary>
    public IReadOnlyList<EntryDescriptor> ListEntries() => _entries;

    /// <summary>
    /// Read-only view of the current transitive Logic Hash per fully-qualified
    /// target name (<c>Module.Function</c>). The scheduler diffs this against
    /// its prior snapshot to drive cancel-by-Logic-Hash-diff: any FQN whose
    /// hash changed is the set of in-flight discharges to cancel and the set
    /// of cache hits to invalidate (ADR-0004).
    /// </summary>
    public IReadOnlyDictionary<string, ulong> CurrentTargetHashes() => _targetHashes;

    /// <summary>
    /// Execute the descriptors in <paramref name="requested"/>. Verify rows
    /// flow through <see cref="VerificationExecutor"/>; forall
    /// rows through <see cref="ProofConjectureDispatcher"/> (which itself
    /// short-circuits cache hits via <paramref name="requested"/>'s
    /// implicit <see cref="EntryDescriptor.LogicHash"/>); module-VC rows
    /// through <see cref="ModuleVcGenerator"/>. Returns one
    /// <see cref="VerificationResult"/> per requested descriptor plus any
    /// module-VC rows the generator synthesised.
    /// </summary>
    public DriverRun ExecuteEntries(
        IEnumerable<EntryDescriptor> requested,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requested);
        var requestedList = requested as IReadOnlyCollection<EntryDescriptor> ?? requested.ToList();
        // Identity is (EntryName, TargetFunction), not EntryName alone: row
        // names aren't module-qualified, so two modules can emit the same
        // name (e.g. F_Smoke). Keying on the target as well keeps execution
        // scoped to the dirty target instead of running/publishing a
        // same-named row from an unrelated module.
        var requestedKeys = new HashSet<(string Name, string Target)>(
            requestedList.Select(d => (d.Name, d.TargetFunction)));
        // Owning module of every requested descriptor, resolved by SOURCE FILE
        // (one module per file), never by stripping the target FQN. `ModuleOf`
        // is right for the 2-segment `Module.Fn` / `Module.Type` targets of
        // verify / forall / rejection / match / check-sat rows, but
        // an invariant VC targets `Module.Shape.Transformer` (3 segments) — so
        // `ModuleOf` there yields a bogus `Module.Shape`. That bogus name
        // narrows both this set and `requestedVcModules` below to a module that
        // doesn't exist; for a module-VC-only batch it would leave phase D with
        // no real module and an index of proven claims without the module's
        // claims (no discharge reads the index yet, ADR-0003). The file map is
        // exact for every kind, so use it uniformly (falling back to ModuleOf
        // only if a descriptor's file is somehow unknown to the driver).
        var moduleByFile = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var snapshot in _modules)
            moduleByFile[snapshot.FilePath] = snapshot.Module.Name;
        string ModuleForDescriptor(EntryDescriptor descriptor) =>
            moduleByFile.TryGetValue(descriptor.SourceFile, out var name)
                ? name : ModuleOf(descriptor.TargetFunction);

        // Module names whose forall rows are in scope this cycle. A
        // dead-outcome entry asks only its own function, so it puts no
        // module's proofs in scope.
        var requestedModules = new HashSet<string>(
            requestedList.Where(d => d.Kind != EntryKind.DeadOutcomes).Select(ModuleForDescriptor),
            StringComparer.Ordinal);
        var requestedDead = requestedList.Where(d => d.Kind == EntryKind.DeadOutcomes).ToList();
        var deadReports = new List<DeadOutcomeReport>();
        // The requested module-VC descriptors, identified like every other kind
        // by (EntryName, TargetFunction). Phase E discharges exactly these —
        // not the whole affected module — so an edit re-discharges only the
        // module VCs the scheduler actually dirtied (#311).
        var requestedModuleVcKeys = new HashSet<(string Name, string Target)>(
            requestedList.Where(d => d.Kind == EntryKind.ModuleVc)
                .Select(d => (d.Name, d.TargetFunction)));
        var requestedVcModules = new HashSet<string>(
            requestedList.Where(d => d.Kind == EntryKind.ModuleVc).Select(ModuleForDescriptor),
            StringComparer.Ordinal);
        // An Instant-only batch never runs the cold forall phase
        // (phase D), so a cold SMT/proof load never blocks the edit path —
        // those run on the Fast/Background lane. Instant-tier module VCs
        // (disjoint invariant, no-site rejection) still discharge in phase E,
        // but their discharge is solver-free by construction, so the edit lane
        // stays cold-SMT-free (ADR-0004).
        var wantsAsync = requestedList.Any(d => d.Tier != VcTier.Instant);

        var diagnostics = new List<CompilerDiagnostic>();
        var results = new List<VerificationResult>();

        var moduleList = _modules.Select(m => m.Module).ToList();
        var pathList = _modules.Select(m => m.FilePath).ToList();

        // Phase A: Semantic analysis. The cold runner short-circuits on
        // semantic errors; the LSP driver collects them as diagnostics
        // (the scheduler renders them) but still proceeds with whatever
        // entries the well-formed subset produces.
        // The gates judge each error at the severity the project's trulic.json
        // gives it, as the cold runner's do (#1276); the run's diagnostics stay
        // raw, and the editor applies the overrides when it publishes them.
        var severities = _configuredSeverities();
        if (!EnsureStageLoaded(moduleList, pathList, severities, diagnostics, out _, cancellationToken))
            return new DriverRun(diagnostics, results) { StoppedBy = StoppedBy(diagnostics, severities) };

        // Phase C: Filter verify entries and execute. Cache short-circuit
        // for verify rows is "the assembly hasn't changed since the last
        // successful run" — covered by the stale flag above.
        var stage = _loaded!.Stage;
        var manifestEntries = stage.DiscoverManifestEntries();
        var filteredVerify = manifestEntries
            .Where(e => requestedKeys.Contains((e.Name, e.TargetFunction)))
            .ToList();
        if (filteredVerify.Count > 0)
            results.AddRange(stage.Execute(filteredVerify, cancellationToken));

        IReadOnlyDictionary<string, IReadOnlyList<Coverage.OutcomeKey>> claimOutcomes =
            new Dictionary<string, IReadOnlyList<Coverage.OutcomeKey>>(StringComparer.Ordinal);

        // Phase E discharge, shared by both lanes. Enumerate the requested
        // modules' subjects with FULL cross-module context (a VC over a field
        // whose type is an alias imported from a sibling module must resolve to
        // its base sort), filter to the requested (EntryName, TargetFunction)
        // keys, and discharge only those — mirroring the per-descriptor filter
        // the verify kinds already use (#311). Diagnostics
        // stay unfiltered: TRULIC8001 encoder failures are pipeline-level and
        // surfaced through the run-diagnostics channel, not per target.
        void DischargeRequestedModuleVcs(
            IReadOnlyDictionary<string, VerificationResult>? verifiedProofs = null,
            IReadOnlySet<string>? witnessedVariants = null,
            ProofCache? proofCache = null)
        {
            // The landing proof gate (#751) replays from the per-function
            // proof cache while a root's Logic Hash is unchanged.
            var landingCache = proofCache is not null ? new LandingProofCache(proofCache, _targetHashes) : null;
            var subjects = ModuleVcGenerator
                .CollectSubjects(moduleList, pathList, requestedVcModules, landingCache, cancellationToken)
                .Where(s => requestedModuleVcKeys.Contains((s.EntryName, s.TargetFunction)))
                .ToList();
            if (subjects.Count == 0) return;
            var output = ModuleVcGenerator.Discharge(
                subjects, verifiedProofs, witnessedVariants,
                maxParallelSmt: 1, cancellationToken);
            if (landingCache is not null)
            {
                landingCache.Commit();
                proofCache!.Flush();
            }
            diagnostics.AddRange(output.Diagnostics);
            results.AddRange(output.Results);
        }

        if (wantsAsync && requestedDead.Count > 0)
            deadReports.AddRange(AskDeadOutcomes(
                requestedDead, moduleList, pathList, manifestEntries, results, filteredVerify, cancellationToken));

        if (wantsAsync && requestedModules.Count > 0)
        {
            // Phase D + E receive the *full* module set for context but discharge
            // and report only what was requested this cycle, so unaffected
            // modules keep their prior results in the LSP store, no unrelated
            // module's diagnostics leak into this run, and an edit to one module
            // never pays another's discharge cost.

            // Phase D: Forall dispatch. The dispatcher reads the
            // full AST set directly so cross-module context (extern-taint and
            // imported member field-type indexes) matches the cold runner and
            // cache entries cannot be poisoned by a requested-only module
            // subset — but limitToModules restricts discharge and reporting to
            // the requested modules, so an edit to one module pays only its own
            // forall cost. Its own cache hits (ProofCache)
            // short-circuit re-discharge when the entry's transitive Logic Hash
            // is unchanged. The token is observed between individual claims
            // (#425), not only between functions/modules, so a superseded
            // background cycle stops promptly instead of running out the rest of
            // the current function's proofs.
            var cache = _cacheRoot is not null ? ProofCache.ForRoot(_cacheRoot) : null;
            // The LSP scheduler already bounds SMT with maxParallelSmt across
            // shards. Degree 1 here keeps that pool from nesting inside one
            // ExecuteEntries call (#1014).
            var propOutput = ProofConjectureDispatcher.Run(
                moduleList, pathList, cache, _targetHashes, requestedModules,
                _collectProofEvidence, maxParallelSmt: 1, cancellationToken: cancellationToken);
            cache?.Flush();
            diagnostics.AddRange(propOutput.Diagnostics);
            results.AddRange(propOutput.Results.Where(r => requestedKeys.Contains((r.EntryName, r.TargetFunction))));
            claimOutcomes = propOutput.ClaimOutcomes;

            // Phase E (async lane): discharge the requested module VCs with full
            // proof / witness context.
            if (requestedModuleVcKeys.Count > 0)
            {
                // The index of proven claims is built from this run's proof
                // results. Every discharge gets it, but none reads it yet
                // (ADR-0003).
                var verifiedProofs = VerifyRunner.BuildVerifiedProofIndex(propOutput.Results);
                // ADR-0010: witness-first rejection completeness. A passing
                // `(args) rejects Err.V` verify row witnesses V, letting the VC
                // discharge without the solver. Phase C only executed the rows
                // in this batch's `requestedKeys`, but the async lane requests
                // VC / proof descriptors — not verify rows — so `results` alone
                // would miss the requested VC modules' witnesses and needlessly
                // degrade every rejection VC to the symbolic tier. Execute those
                // modules' remaining verify rows now (cache-cheap: the warm
                // assembly is unchanged) purely to source witnesses. These extra
                // rows feed the index only; they are NOT added to the returned
                // `results`, so the scheduler never reconciles or publishes
                // unrequested verify rows.
                var witnessResults = results;
                var alreadyExecuted = new HashSet<(string, string)>(
                    filteredVerify.Select(e => (e.Name, e.TargetFunction)));
                var witnessEntries = manifestEntries
                    .Where(e => requestedVcModules.Contains(ModuleOf(e.TargetFunction)) &&
                                !alreadyExecuted.Contains((e.Name, e.TargetFunction)))
                    .ToList();
                if (witnessEntries.Count > 0)
                {
                    witnessResults = new List<VerificationResult>(results);
                    witnessResults.AddRange(stage.Execute(witnessEntries, cancellationToken));
                }
                var witnessedVariants = RejectionWitnessIndex.Build(moduleList, witnessResults);
                DischargeRequestedModuleVcs(verifiedProofs, witnessedVariants, cache);
            }
        }
        else if (requestedModuleVcKeys.Count > 0)
        {
            // Phase E (Instant lane): the scheduler routes only Instant-tier
            // module VCs here — disjoint invariant preservation and no-site
            // rejection completeness — which discharge WITHOUT the solver and
            // without witness / proof context (a no-site variant is Dead
            // regardless of witnesses; a disjoint transformer is structurally
            // preserved). Discharging them with empty context keeps the edit
            // lane cold-SMT-free while still giving these VCs instant feedback.
            DischargeRequestedModuleVcs();
        }

        results.AddRange(deadReports.SelectMany(report => report.OperationalLosses));
        return new DriverRun(diagnostics, results)
        {
            DeadOutcomes = deadReports,
            ClaimOutcomes = claimOutcomes,
        };
    }

    /// <summary>
    /// The dead-outcome rule (TRULIC3022, #1276) over the requested
    /// functions, with the whole system as context, on the lane that runs
    /// proofs: the same cost and cancellation as a claim. As in
    /// <c>trulic compile</c>, an outcome one of the function's rows took is
    /// reachable and is not asked, so the rows run first (cheap: the warm
    /// assembly is unchanged). One report per requested entry, empty when
    /// nothing is dead, so a removed finding clears.
    /// </summary>
    private List<DeadOutcomeReport> AskDeadOutcomes(
        List<EntryDescriptor> requested,
        List<ModuleDecl> moduleList,
        List<string> pathList,
        IReadOnlyList<VerifyEntry> manifestEntries,
        List<VerificationResult> results,
        List<VerifyEntry> alreadyExecuted,
        CancellationToken cancellationToken)
    {
        var targets = requested.Select(d => d.TargetFunction).ToHashSet(StringComparer.Ordinal);
        var executed = alreadyExecuted.Select(e => (e.Name, e.TargetFunction)).ToHashSet();
        var rows = results.Where(r => targets.Contains(r.TargetFunction)).ToList();
        var pending = manifestEntries
            .Where(e => targets.Contains(e.TargetFunction) && !executed.Contains((e.Name, e.TargetFunction)))
            .ToList();
        var loaded = _loaded!;
        if (pending.Count > 0)
            rows.AddRange(loaded.Stage.Execute(pending, cancellationToken));
        var rowOutcomes = Coverage.RowOutcomes.Of(rows, loaded.BranchTables);
        var output = DeadOutcomeRule.Run(
            moduleList, VerifyRunner.OutcomesTakenByRows(rows, loaded.BranchTables),
            maxParallelSmt: 1, targets, cancellationToken);
        var reports = new List<DeadOutcomeReport>(requested.Count);
        var transitionHosts = TransitionDecoration.Expand(moduleList).SelectMany(TransitionOwners.Of)
            .GroupBy(owner => owner.Target, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Host, StringComparer.Ordinal);
        var losses = DeadOutcomeRule.ResourceResults(output, moduleList, pathList);
        foreach (var descriptor in requested)
        {
            var findings = output.Findings
                .Where(f => string.Equals(transitionHosts.GetValueOrDefault(
                    CheckOwners.Target(moduleList[f.ModuleIndex], f.Function), CheckOwners.Target(moduleList[f.ModuleIndex], f.Function)),
                    descriptor.TargetFunction, StringComparison.Ordinal))
                .ToList();
            var function = moduleList
                .Select((module, i) => (module, i))
                .Where(m => string.Equals(pathList[m.i], descriptor.SourceFile, StringComparison.Ordinal))
                .SelectMany(m => CheckOwners.Functions(m.module)
                    .Where(f => string.Equals(CheckOwners.Target(m.module, f), descriptor.TargetFunction, StringComparison.Ordinal)))
                .FirstOrDefault();
            reports.Add(new DeadOutcomeReport(
                descriptor.Name, descriptor.TargetFunction, descriptor.SourceFile, descriptor.LogicHash,
                function is null ? 0UL : DeadOutcomeRule.Fingerprint(function), findings)
            {
                Rows = [.. rowOutcomes.Where(r => string.Equals(r.Row.TargetFunction, descriptor.TargetFunction, StringComparison.Ordinal))],
                Sites = loaded.BranchTables,
                OperationalLosses = losses.Where(loss => transitionHosts.GetValueOrDefault(loss.TargetFunction, loss.TargetFunction) == descriptor.TargetFunction).ToArray(),
                Dead = output.Dead.GetValueOrDefault(descriptor.TargetFunction) ?? new HashSet<Coverage.OutcomeKey>(),
                OwnerDead = output.Dead.Where(pair => transitionHosts.GetValueOrDefault(pair.Key) == descriptor.TargetFunction)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            });
        }
        return reports;
    }

    // Module name from a target FQN (Module.Member → Module). Module names
    // may themselves contain dots, so strip only the final segment.
    private static string ModuleOf(string targetFunction)
    {
        targetFunction = CheckOwners.DeclarationTarget(targetFunction);
        var lastDot = targetFunction.LastIndexOf('.');
        return lastDot > 0 ? targetFunction.Substring(0, lastDot) : targetFunction;
    }

    private static List<EntryDescriptor> BuildEntries(
        IReadOnlyList<ModuleSnapshot> modules,
        IReadOnlyDictionary<string, ulong> targetHashes,
        bool collectProofEvidence)
    {
        var entries = new List<EntryDescriptor>();
        var evidenceLocationFingerprint = collectProofEvidence
            ? EvidenceLocationFingerprint.Compute(modules.Select(module => module.Module).ToList())
            : (ulong?)null;
        foreach (var snapshot in modules)
        {
            var module = snapshot.Module;
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case FunctionDecl fn:
                        // Verify rows: one descriptor per assertion (the
                        // manifest splits multi-assertion blocks with a
                        // _CaseN suffix), matching ManifestEmitter exactly.
                        AddVerifyEntries(entries, snapshot.FilePath, module.Name, fn.Name, fn.VerifyBlocks, targetHashes);
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, fn.Name, fn.ForallBlocks,
                            targetHashes, evidenceLocationFingerprint);
                        break;
                    case TypeAliasDecl alias when alias.VerifyBlocks.Count > 0:
                        AddAliasVerifyEntries(
                            entries, snapshot.FilePath, module.Name, alias, targetHashes);
                        break;

                    // Transition verifies group under the declaring shape /
                    // entity / union (TargetFunction = Module.Decl), as
                    // ManifestEmitter emits them.
                    case ShapeDecl s when s.Transitions is { } st:
                        if (st.VerifyBlocks.Count > 0)
                            AddVerifyEntries(entries, snapshot.FilePath, module.Name, s.Name, st.VerifyBlocks, targetHashes);
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, s.Name, st.ForallBlocks,
                            targetHashes, evidenceLocationFingerprint);
                        break;
                    case EntityDecl e when e.Transitions is { } et:
                        if (et.VerifyBlocks.Count > 0)
                            AddVerifyEntries(entries, snapshot.FilePath, module.Name, e.Name, et.VerifyBlocks, targetHashes);
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, e.Name, et.ForallBlocks,
                            targetHashes, evidenceLocationFingerprint);
                        break;
                    case UnionDecl u when u.Transitions is { } ut:
                        if (ut.VerifyBlocks.Count > 0)
                            AddVerifyEntries(entries, snapshot.FilePath, module.Name, u.Name, ut.VerifyBlocks, targetHashes);
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, u.Name, ut.ForallBlocks,
                            targetHashes, evidenceLocationFingerprint);
                        break;
                }
            }
        }

        AddModuleVcEntries(entries, modules, targetHashes);
        AddDeadOutcomeEntries(entries, modules, targetHashes);
        return entries;
    }

    /// <summary>The name of a function's dead-outcome entry.</summary>
    public static string DeadOutcomeEntryName(string function) => $"dead_outcomes_{function}";

    /// <summary>
    /// One <see cref="EntryKind.DeadOutcomes"/> entry per function with a
    /// body (#1276), on the Fast tier, so the editor asks Z3 for dead outcomes
    /// of every function <c>trulic compile</c> asks, proofs or not. Its hash
    /// is the target's transitive Logic Hash with the function's rows (they
    /// decide which outcomes are asked), the declarations those rows
    /// reference (the report carries what the rows ran) and
    /// <see cref="DeadOutcomeRule.Fingerprint"/> (a finding names lines), so
    /// any change to the function, or to what its rows call, asks again.
    /// <para>
    /// A <c>transitions</c> block gets one too, named for its
    /// declaration: its rows credit its outcomes and the helpers its guards
    /// and updates call, as in
    /// <c>trulic compile</c>, and the editor's obligation reads rows only from
    /// these reports. Its hash is the declaration's transitive Logic Hash
    /// with its rows and what they reference.
    /// </para>
    /// </summary>
    private static void AddDeadOutcomeEntries(
        List<EntryDescriptor> entries,
        IReadOnlyList<ModuleSnapshot> modules,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var rowHashes = BuildFunctionVerifyHashes(modules.Select(s => s.Module));
        foreach (var snapshot in modules)
        {
            // The function entries of this module, by target: a declaration
            // whose transitions carry rows and that shares a function's name
            // shares its rows' target, so it folds into that entry (review B8).
            var functionEntries = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var fn in CheckOwners.Functions(snapshot.Module))
            {
                if (fn.Body is null) continue;
                var fqn = CheckOwners.Target(snapshot.Module, fn);
                functionEntries.TryAdd(fqn, entries.Count);
                entries.Add(new EntryDescriptor(
                    Name: DeadOutcomeEntryName(CheckOwners.LocalTarget(fqn)),
                    SourceFile: snapshot.FilePath,
                    Line: fn.Location.Line,
                    Column: fn.Location.Column,
                    TargetFunction: fqn,
                    Kind: EntryKind.DeadOutcomes,
                    Tier: VcTier.Fast,
                    LogicHash: DeadOutcomeHash(targetHashes, rowHashes, fqn, fn)));
            }
            foreach (var (name, block, location) in TransitionRowOwners(snapshot.Module))
            {
                var fqn = $"{snapshot.Module.Name}.{name}";
                if (functionEntries.TryGetValue(fqn, out var shared))
                {
                    entries[shared] = entries[shared] with
                    {
                        LogicHash = LogicHasher.Combine(entries[shared].LogicHash, TransitionRowsHash(targetHashes, fqn, block)),
                    };
                    continue;
                }
                entries.Add(new EntryDescriptor(
                    Name: DeadOutcomeEntryName(name),
                    SourceFile: snapshot.FilePath,
                    Line: location.Line,
                    Column: location.Column,
                    TargetFunction: fqn,
                    Kind: EntryKind.DeadOutcomes,
                    Tier: VcTier.Fast,
                    LogicHash: TransitionRowsHash(targetHashes, fqn, block)));
            }
        }
    }

    /// <summary>The declarations of <paramref name="module"/> whose
    /// <c>transitions</c> block carries verify rows: the name its rows target
    /// (<c>Module.Decl</c>, as the manifest emits them), the
    /// block, and where the declaration is.</summary>
    internal static IEnumerable<(string Name, TransitionsBlock Block, SourceLocation Location)> TransitionRowOwners(
        ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            var (name, block) = decl switch
            {
                ShapeDecl s => (s.Name, s.Transitions),
                EntityDecl e => (e.Name, e.Transitions),
                UnionDecl u => (u.Name, u.Transitions),
                _ => (null, null),
            };
            if (name is not null && block is not null)
                yield return (name, block, decl.Location);
        }
    }

    private static ulong TransitionRowsHash(
        IReadOnlyDictionary<string, ulong> targetHashes, string owner, TransitionsBlock block)
    {
        targetHashes.TryGetValue(owner, out var hash);
        foreach (var verify in block.VerifyBlocks)
            foreach (var assertion in verify.Assertions)
                hash = LogicHasher.Combine(
                    LogicHasher.FoldReferencedDependencies(hash, assertion, owner, targetHashes),
                    LogicHasher.NodeHash(assertion));
        return LogicHasher.Combine(hash, EvidenceLocationFingerprint.Of(block));
    }

    private static ulong DeadOutcomeHash(
        IReadOnlyDictionary<string, ulong> targetHashes,
        IReadOnlyDictionary<string, ulong> rowHashes,
        string targetFunction,
        FunctionDecl fn)
    {
        targetHashes.TryGetValue(CheckOwners.DeclarationTarget(targetFunction), out var hash);
        hash = LogicHasher.Combine(hash, rowHashes.GetValueOrDefault(targetFunction));
        // The declarations the rows reference, as each row's own entry folds
        // them (AddVerifyEntries): a helper called only from a row's inputs
        // or expected side is outside the target's Logic Hash, and editing
        // it changes what the rows run, so the report's rows must run again
        // (Codex r4441000745).
        foreach (var block in fn.VerifyBlocks)
            foreach (var assertion in block.Assertions)
                hash = LogicHasher.FoldReferencedDependencies(hash, assertion, CheckOwners.DeclarationTarget(targetFunction), targetHashes);
        if (!fn.Visibility.EmitsPublic())
            hash = LogicHasher.Combine(hash, (ulong)fn.Visibility);
        return LogicHasher.Combine(hash, DeadOutcomeRule.Fingerprint(fn));
    }

    /// <summary>
    /// The hash each function's <see cref="EntryKind.DeadOutcomes"/> entry
    /// has over <paramref name="modules"/>, by <c>Module.Function</c>. The
    /// editor holds a report current while it equals the hash over the
    /// workspace's modules, whichever tabs are open (#302): the report's rows
    /// ran against that text, its callees' and its rows'.
    /// </summary>
    public static IReadOnlyDictionary<string, ulong> DeadOutcomeHashes(IReadOnlyList<ModuleDecl> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var targetHashes = LogicHasher.ComputeTargetHashes(modules);
        var rowHashes = BuildFunctionVerifyHashes(modules);
        var hashes = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var fn in CheckOwners.Functions(module))
                if (fn.Body is not null)
                    hashes.TryAdd(CheckOwners.Target(module, fn), DeadOutcomeHash(targetHashes, rowHashes, CheckOwners.Target(module, fn), fn));
            foreach (var (name, block, _) in TransitionRowOwners(module))
            {
                // One entry with a function of the same name (review B8).
                var fqn = $"{module.Name}.{name}";
                var rows = TransitionRowsHash(targetHashes, fqn, block);
                hashes[fqn] = hashes.TryGetValue(fqn, out var function) ? LogicHasher.Combine(function, rows) : rows;
            }
        }
        return hashes;
    }

    /// <summary>
    /// The hash the <see cref="EntryKind.DeadOutcomes"/> entry of
    /// <paramref name="targetFunction"/> (<c>Module.Function</c>) carries over
    /// <paramref name="modules"/>, as the driver lists it over the same
    /// modules, or null when no function of them, or more than one, is that
    /// target. The editor's quick fix compares it with the hash its finding
    /// was asked with, so it removes nothing that a change elsewhere in the
    /// import closure (an alias check, a callee) made live since
    /// (Copilot r4439292398).
    /// </summary>
    public static ulong? DeadOutcomeEntryHash(IReadOnlyList<ModuleDecl> modules, string targetFunction)
    {
        ArgumentNullException.ThrowIfNull(targetFunction);
        return DeadOutcomeEntryHashes(modules)(targetFunction);
    }

    /// <summary>
    /// <see cref="DeadOutcomeEntryHash"/> for any number of targets over one
    /// <paramref name="modules"/>: the transitive Logic Hash map, which is
    /// O(declarations²), is computed once, on the first target asked, so the
    /// quick fix pays it once per request and not once per finding
    /// (pass-9 review N26).
    /// </summary>
    public static Func<string, ulong?> DeadOutcomeEntryHashes(IReadOnlyList<ModuleDecl> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var hashes = new Lazy<(IReadOnlyDictionary<string, ulong> Targets, IReadOnlyDictionary<string, ulong> Rows)>(
            () => (LogicHasher.ComputeTargetHashes(modules), BuildFunctionVerifyHashes(modules)));
        return targetFunction =>
        {
            ArgumentNullException.ThrowIfNull(targetFunction);
            var functions = modules
                .SelectMany(m => CheckOwners.Functions(m)
                    .Where(f => f.Body is not null
                        && string.Equals(CheckOwners.Target(m, f), targetFunction, StringComparison.Ordinal)))
                .Take(2)
                .ToList();
            if (functions.Count != 1) return null;
            var hash = DeadOutcomeHash(hashes.Value.Targets, hashes.Value.Rows, targetFunction, functions[0]);
            // A declaration whose transitions carry rows and that shares the
            // function's name is one entry with it (review B8).
            foreach (var module in modules)
                foreach (var (name, block, _) in TransitionRowOwners(module))
                    if (string.Equals($"{module.Name}.{name}", targetFunction, StringComparison.Ordinal))
                        return LogicHasher.Combine(hash, TransitionRowsHash(hashes.Value.Targets, targetFunction, block));
            return hash;
        };
    }

    /// <summary>
    /// Enumerate the whole-module VCs (ADR-0003, #311) as first-class
    /// <see cref="EntryKind.ModuleVc"/> descriptors, using the generators'
    /// Z3-free <see cref="ModuleVcGenerator.CollectSubjects"/> walk so they can
    /// be listed, filtered, cancelled and reconciled like verify and forall
    /// rows without discharging any.
    /// <para>
    /// Guarded: enumeration runs on every edit, including transient states
    /// where a module does not yet analyse cleanly. A throw there must not
    /// crash the edit lane — the descriptors simply reappear on the next cycle
    /// once the source is well-formed again, exactly as the verify-row walk
    /// degrades to nothing on a malformed AST.
    /// </para>
    /// </summary>
    private static void AddModuleVcEntries(
        List<EntryDescriptor> entries,
        IReadOnlyList<ModuleSnapshot> modules,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        try
        {
            var moduleList = modules.Select(m => m.Module).ToList();
            var pathList = modules.Select(m => m.FilePath).ToList();
            // Per-function witness-verify content hash. A rejection VC
            // discharges witness-first (ADR-0010): a passing `(args) rejects E.V`
            // verify row on the target function decides whether the VC closes at
            // the Instant witness tier or the symbolic solver. Those verify
            // blocks are excluded from the function's transitive Logic Hash, so
            // an edit to a witness row (body unchanged) would leave the VC's
            // descriptor hash untouched and the LSP would keep publishing the
            // stale result — fold the verify content in for rejection VCs.
            var witnessVerifyHashes = BuildFunctionVerifyHashes(modules.Select(s => s.Module));
            foreach (var subject in ModuleVcGenerator.CollectSubjects(moduleList, pathList))
            {
                var logicHash = ResolveModuleVcHash(subject.TargetFunction, targetHashes);
                if (subject.Claim == ModuleVcClaim.RejectionCompleteness &&
                    witnessVerifyHashes.TryGetValue(subject.TargetFunction, out var witnessHash))
                {
                    logicHash = LogicHasher.Combine(logicHash, witnessHash);
                }
                entries.Add(new EntryDescriptor(
                    Name: subject.EntryName,
                    SourceFile: subject.SourceFile,
                    Line: subject.Line,
                    Column: subject.Column,
                    TargetFunction: subject.TargetFunction,
                    Kind: EntryKind.ModuleVc,
                    Tier: subject.Tier,
                    LogicHash: logicHash,
                    Claim: subject.Claim));
            }
        }
#pragma warning disable CA1031 // enumeration must never crash the edit lane; VCs reappear next cycle
        catch (Exception)
#pragma warning restore CA1031
        {
            // Malformed intermediate AST: emit no module-VC descriptors this
            // cycle. Their absence prunes stale rows via the normal
            // reconciliation path until the source analyses cleanly again.
        }
    }

    // Content hash of every function's verify blocks, keyed by Module.Fn. The
    // assertions (not the block labels) carry the witness expectation
    // `(args) rejects E.V`, so hashing them per assertion — mirroring the verify
    // descriptor's own hashing — moves the key whenever a witness row is added,
    // removed, or its expectation edited.
    private static Dictionary<string, ulong> BuildFunctionVerifyHashes(
        IEnumerable<ModuleDecl> modules)
    {
        var map = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var fn in CheckOwners.Functions(module))
            {
                ulong hash = 0;
                foreach (var block in fn.VerifyBlocks)
                    foreach (var assertion in block.Assertions)
                        hash = LogicHasher.Combine(hash, LogicHasher.NodeHash(assertion));
                map[CheckOwners.Target(module, fn)] = hash;
            }
        }
        return map;
    }

    // A module VC's dirtiness tracks the transitive Logic Hash (#207) of its
    // owning declaration. Rejection / match target a function and check-sat a
    // type — both direct keys in the target-hash map. Invariant targets
    // `Module.Shape.Transformer`, whose owning shape is the longest existing
    // prefix, so strip trailing dotted segments until a key resolves. Folding
    // this into the descriptor's LogicHash makes an edit to the shape / function
    // move the VC's per-entry hash even when its (nested) target FQN is not
    // itself a target-hash key, so the scheduler re-dispatches it.
    private static ulong ResolveModuleVcHash(
        string target, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var name = target;
        while (true)
        {
            if (targetHashes.TryGetValue(name, out var hash)) return hash;
            var dot = name.LastIndexOf('.');
            if (dot <= 0) return 0UL;
            name = name.Substring(0, dot);
        }
    }

    private static void AddVerifyEntries(
        List<EntryDescriptor> entries,
        string file,
        string moduleName,
        string ownerName,
        IReadOnlyList<VerifyBlock> blocks,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var fqn = $"{moduleName}.{ownerName}";
        targetHashes.TryGetValue(fqn, out var hash);
        foreach (var block in blocks)
        {
            for (int i = 0; i < block.Assertions.Count; i++)
            {
                var assertion = block.Assertions[i];
                entries.Add(new EntryDescriptor(
                    Name: VerifyEntryNaming.EntryName(ownerName, block.Name, i, block.Assertions.Count),
                    SourceFile: file,
                    // The manifest stamps each row at its assertion's own
                    // location so a failing row decorates the right line.
                    Line: assertion.Location.Line,
                    Column: assertion.Location.Column,
                    TargetFunction: fqn,
                    Kind: EntryKind.Verify,
                    Tier: VcTier.Instant,
                    // Combine the target's transitive Logic Hash with the
                    // assertion's own content hash. The function hash alone
                    // (which deliberately excludes spec blocks) makes an edit
                    // to the assertion text itself invisible to the
                    // scheduler's dirty detection — a stale "Verified"
                    // decoration for a row the user just changed. Fold in the
                    // declarations the assertion references too (mirroring
                    // ProofClaimKeys): those referenced only from spec blocks
                    // are outside the target's Logic Hash, so editing one would
                    // otherwise leave this descriptor unchanged and keep serving
                    // a stale result.
                    LogicHash: LogicHasher.Combine(
                        LogicHasher.FoldReferencedDependencies(hash, assertion, CheckOwners.DeclarationTarget(fqn), targetHashes),
                        LogicHasher.NodeHash(assertion))));
            }
        }
    }

    private static void AddAliasVerifyEntries(
        List<EntryDescriptor> entries, string file, string moduleName,
        TypeAliasDecl alias, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var fqn = CheckOwners.CheckTarget(moduleName, alias.Name);
        targetHashes.TryGetValue(CheckOwners.DeclarationTarget(fqn), out var hash);
        foreach (var block in alias.VerifyBlocks)
        {
            for (var i = 0; i < block.Assertions.Count; i++)
            {
                var assertion = block.Assertions[i];
                entries.Add(new EntryDescriptor(
                    Name: VerifyEntryNaming.AliasEntryName(
                        alias.Name, block.Name, i, block.Assertions.Count),
                    SourceFile: file,
                    Line: assertion.Location.Line,
                    Column: assertion.Location.Column,
                    TargetFunction: fqn,
                    Kind: EntryKind.Verify,
                    Tier: VcTier.Instant,
                    LogicHash: LogicHasher.Combine(
                        LogicHasher.FoldReferencedDependencies(hash, assertion, CheckOwners.DeclarationTarget(fqn), targetHashes),
                        LogicHasher.NodeHash(assertion))));
            }
        }
    }

    private static void AddProofConjectureEntries(
        List<EntryDescriptor> entries,
        string file,
        string moduleName,
        string owner,
        IReadOnlyList<ForallBlock> blocks,
        IReadOnlyDictionary<string, ulong> targetHashes,
        ulong? evidenceLocationFingerprint)
    {
        var fqn = $"{moduleName}.{owner}";

        // Claim descriptors mirror ProofClaimKeys' cache-key formula: editing
        // only the claim text, or a declaration the claim references (see
        // FoldReferencedDependencies), must register as a change or the live
        // path keeps showing the previous claim's outcome.
        foreach (var forall in blocks)
        {
            entries.Add(new EntryDescriptor(
                Name: VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, owner, forall.Name),
                SourceFile: file,
                Line: forall.Location.Line,
                Column: forall.Location.Column,
                TargetFunction: fqn,
                Kind: EntryKind.Forall,
                Tier: VcTier.Fast,
                LogicHash: evidenceLocationFingerprint is ulong locations
                    ? LogicHasher.Combine(ProofClaimKeys.For(moduleName, owner, forall, targetHashes), locations)
                    : ProofClaimKeys.For(moduleName, owner, forall, targetHashes)));
        }
    }

    private bool EnsureStageLoaded(
        List<ModuleDecl> moduleList,
        List<string> pathList,
        Trulic.Compiler.Config.TrulicProjectConfig? severities,
        List<CompilerDiagnostic> diagnostics,
        out bool didCompile,
        CancellationToken cancellationToken)
    {
        didCompile = false;
        // A bound impl `.cs` edited since the last compile invalidates the warm
        // assembly even when no `.trulic` changed.
        if (!_stale && ImplFilesChanged())
            _stale = true;

        if (!_stale && _loaded is { } cached)
        {
            diagnostics.AddRange(cached.Analysis.Diagnostics);
            return !VerificationPipeline.StopTheRun(diagnostics, severities);
        }

        var analysis = SemanticAnalyzer.Analyze(moduleList);
        diagnostics.AddRange(analysis.Diagnostics);
        if (VerificationPipeline.StopTheRun(diagnostics, severities))
            return false;

        DisposeLoadContext();
        var load = ExecutionStage.Load(
            moduleList, pathList, config: null, _references, cancellationToken);
        Interlocked.Increment(ref _loadCount);
        didCompile = true;
        diagnostics.AddRange(load.Diagnostics);
        if (load.Stage is null || VerificationPipeline.StopTheRun(diagnostics, severities))
        {
            load.Stage?.Dispose();
            return false;
        }

        var implStamps = load.ImplStamps is not null
            ? new Dictionary<string, string>(load.ImplStamps, StringComparer.Ordinal)
            : HostSourceStamps.ComputeForPaths(load.ImplFiles);
        _loaded = new LoadedStage(load.Stage, analysis, load.BranchTables, implStamps);
        _stale = false;
        return true;
    }

    /// <summary>
    /// Retain an already-loaded, current warm stage without triggering
    /// analysis or Roslyn compilation under the driver lock. Returns null
    /// when a reload is required so callers fall back off-lock without
    /// blocking the instant edit lane.
    /// </summary>
    internal IMutationBaselineLease? TryAcquireWarmMutationBaselineLease(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_stale || _loaded is not { } cached || ImplFilesChanged())
            return null;

        var severities = _configuredSeverities();
        var diagnostics = new List<CompilerDiagnostic>(cached.Analysis.Diagnostics);
        if (VerificationPipeline.StopTheRun(diagnostics, severities))
            return null;

        if (!cached.Stage.TryRetain())
            return null;

        var moduleList = _modules.Select(m => m.Module).ToList();
        var pathList = _modules.Select(m => m.FilePath).ToList();
        var moduleNames = moduleList.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        return new RetainedMutationBaselineLease(
            cached.Stage,
            cached.Analysis.Modules,
            pathList,
            cached.BranchTables,
            new Dictionary<string, string>(cached.ImplStamps, StringComparer.Ordinal),
            diagnostics,
            severities,
            configDirectory,
            runModuleNames,
            moduleNames,
            BaselineLoadCount,
            false,
            []);
    }

    /// <summary>
    /// Acquire a lease over this driver's warm instrumented
    /// <see cref="ExecutionStage"/> and emission-time branch tables. When the
    /// driver is already warm, zero baseline emit or Roslyn compile occurs;
    /// callers execute baseline rows through <see cref="IMutationBaselineLease.Execute"/>
    /// outside the driver lock so the instant edit lane is never blocked.
    /// </summary>
    internal IMutationBaselineLease AcquireMutationBaselineLease(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default)
    {
        var moduleList = _modules.Select(m => m.Module).ToList();
        var pathList = _modules.Select(m => m.FilePath).ToList();
        var severities = _configuredSeverities();
        var diagnostics = new List<CompilerDiagnostic>();
        var driverModuleNames = moduleList.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

        if (!EnsureStageLoaded(moduleList, pathList, severities, diagnostics, out var didCompile, cancellationToken))
        {
            var effectiveDiags = severities is null
                ? diagnostics
                : Trulic.Compiler.Config.TrulicProjectConfigLoader.ApplyOverrides(diagnostics, severities);
            var offenders = effectiveDiags
                .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}: {d.Message}")
                .ToList();
            var unavailable = new WarmMutationBaseline(
                Trulic.Runtime.Result.Error<MutationBaseline, MutationBaselineRejection>(
                    new MutationBaselineRejection("baseline run has error diagnostics", offenders)),
                moduleList,
                HostSourceStamps.ComputeForModules(moduleList, pathList),
                BaselineLoadCount,
                didCompile,
                didCompile ? driverModuleNames : []);
            return new ImmediateMutationBaselineLease(unavailable);
        }

        var loaded = _loaded!;
        ObjectDisposedException.ThrowIf(!loaded.Stage.TryRetain(), typeof(ExecutionStage));

        var moduleNames = moduleList.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        return new RetainedMutationBaselineLease(
            loaded.Stage,
            loaded.Analysis.Modules,
            pathList,
            loaded.BranchTables,
            new Dictionary<string, string>(loaded.ImplStamps, StringComparer.Ordinal),
            diagnostics,
            severities,
            configDirectory,
            runModuleNames,
            moduleNames,
            BaselineLoadCount,
            didCompile,
            didCompile ? driverModuleNames : []);
    }

    internal WarmMutationBaseline CaptureMutationBaseline(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default)
    {
        using var lease = AcquireMutationBaselineLease(runModuleNames, configDirectory, cancellationToken);
        return lease.Execute(cancellationToken);
    }

    IMutationBaselineLease? IMutationBaselineSource.TryAcquireWarmMutationBaselineLease(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken) =>
        TryAcquireWarmMutationBaselineLease(runModuleNames, configDirectory, cancellationToken);

    IMutationBaselineLease IMutationBaselineSource.AcquireMutationBaselineLease(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken) =>
        AcquireMutationBaselineLease(runModuleNames, configDirectory, cancellationToken);

    WarmMutationBaseline IMutationBaselineSource.CaptureMutationBaseline(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken) =>
        CaptureMutationBaseline(runModuleNames, configDirectory, cancellationToken);

    /// <summary>Optional test hook fired just before a warm mutation baseline
    /// lease executes its baseline rows outside <c>_driverLock</c>.</summary>
    internal static Action<IReadOnlyList<ModuleDecl>>? BeforeWarmBaselineRowsExecuteForTest { get; set; }

    private sealed class ImmediateMutationBaselineLease(WarmMutationBaseline result) : IMutationBaselineLease
    {
        public WarmMutationBaseline Execute(CancellationToken cancellationToken = default) => result;
        public void Dispose() { }
    }

    private sealed class RetainedMutationBaselineLease(
        ExecutionStage stage,
        IReadOnlyList<ModuleDecl> analyzedModules,
        List<string> pathList,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        Dictionary<string, string> implStamps,
        List<CompilerDiagnostic> diagnostics,
        Trulic.Compiler.Config.TrulicProjectConfig? severities,
        string? configDirectory,
        IReadOnlySet<string>? runModuleNames,
        HashSet<string> moduleNames,
        int baselineLoadCount,
        bool didCompile,
        IReadOnlyList<string> compiledModules) : IMutationBaselineLease
    {
        private int _disposed;

        public WarmMutationBaseline Execute(CancellationToken cancellationToken = default)
        {
            BeforeWarmBaselineRowsExecuteForTest?.Invoke(analyzedModules);
            cancellationToken.ThrowIfCancellationRequested();

            var manifestEntries = stage.DiscoverManifestEntries();
            var selectedEntries = runModuleNames is null
                ? manifestEntries
                : manifestEntries.Where(entry => BelongsToModules(entry.TargetFunction, runModuleNames, moduleNames)).ToList();

            var results = selectedEntries.Count > 0
                ? stage.Execute(selectedEntries, cancellationToken, recordCalls: true)
                : Array.Empty<VerificationResult>();

            var verifyRun = new VerifyRun(diagnostics, results)
            {
                Modules = analyzedModules,
                ModulePaths = pathList,
                BranchTables = branchTables,
            };
            var baseline = MutationBaseline.From(
                verifyRun, severities, configDirectory, skipFailedDeclarations: true);
            return new WarmMutationBaseline(
                baseline,
                analyzedModules,
                implStamps,
                baselineLoadCount,
                didCompile,
                compiledModules);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                stage.Release();
        }
    }

    private static bool BelongsToModules(
        string targetFunction,
        IReadOnlySet<string> includedModules,
        HashSet<string> knownModules)
    {
        var moduleName = MutationScope.ResolveModuleName(
            targetFunction, name => includedModules.Contains(name) || knownModules.Contains(name));
        return moduleName is not null && includedModules.Contains(moduleName);
    }

    private void DisposeLoadContext()
    {
        if (_loaded is not null)
        {
            _loaded.Stage.Dispose();
            _loaded = null;
        }
    }

    /// <inheritdoc/>
    public void Dispose() => DisposeLoadContext();

    private sealed record ModuleSnapshot(string FilePath, ModuleDecl Module);

    private sealed record LoadedStage(
        ExecutionStage Stage,
        AnalysisResult Analysis,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables,
        IReadOnlyDictionary<string, string> ImplStamps);

    /// <summary>
    /// The error that stopped a run: the first that stops one at the
    /// severity <paramref name="severities"/> gives it, or, when the stage
    /// did not load on an error the project lowered, the first raw error
    /// (#1276 pass 8, N19). A lowered error stops nothing, so it is never
    /// named while an error that stops the run stands.
    /// </summary>
    private static CompilerDiagnostic? StoppedBy(
        IReadOnlyList<CompilerDiagnostic> diagnostics, Trulic.Compiler.Config.TrulicProjectConfig? severities) =>
        diagnostics.FirstOrDefault(d => VerificationPipeline.StopsTheRun(d, severities))
        ?? diagnostics.FirstOrDefault(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
}

/// <summary>
/// Aggregate result of one <see cref="IncrementalDriver.ExecuteEntries"/>
/// call: the compiler diagnostics from semantic analysis + emission, plus
/// the per-entry results produced by the dispatched executions. Mirrors
/// <see cref="VerifyRun"/> from the cold-runner path so consumers don't
/// branch on which driver produced the row.
/// </summary>
public sealed record DriverRun(
    IReadOnlyList<CompilerDiagnostic> Diagnostics,
    IReadOnlyList<VerificationResult> Results)
{
    /// <summary>One report per requested <see cref="EntryKind.DeadOutcomes"/>
    /// entry the run answered (#1276).</summary>
    public IReadOnlyList<DeadOutcomeReport> DeadOutcomes { get; init; } = [];

    /// <summary>The outcomes each proven claim of the run reaches, by
    /// <see cref="VerifyRun.ClaimKey"/>, as <see cref="VerifyRun.ClaimOutcomes"/>:
    /// the editor credits them to the outcome obligation (#302).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Coverage.OutcomeKey>> ClaimOutcomes { get; init; } =
        new Dictionary<string, IReadOnlyList<Coverage.OutcomeKey>>(StringComparer.Ordinal);

    /// <summary>
    /// The error that stopped the run before it executed anything, or null
    /// when the run executed. Under a <c>trulic.json</c> that lowers an
    /// error, it is the first error the project leaves one, not the first
    /// raw one (#1276 pass 8, N19), so an entry the run could not run names
    /// what stopped it.
    /// </summary>
    public CompilerDiagnostic? StoppedBy { get; init; }
}

/// <summary>
/// The dead outcomes of one function, as the editor's
/// <see cref="EntryKind.DeadOutcomes"/> entry found them (#1276).
/// </summary>
/// <param name="EntryName">The entry, <see cref="IncrementalDriver.DeadOutcomeEntryName"/>.</param>
/// <param name="TargetFunction"><c>Module.Function</c>.</param>
/// <param name="SourceFile">The file that declares the function: the findings' locations are its.</param>
/// <param name="LogicHash">The entry's hash when it was asked; a later descriptor with another hash means the findings are stale.</param>
/// <param name="FunctionFingerprint"><see cref="DeadOutcomeRule.Fingerprint"/> of the function the findings were computed from.</param>
/// <param name="Findings">The reported dead outcomes, empty when none.</param>
public sealed record DeadOutcomeReport(
    string EntryName,
    string TargetFunction,
    string SourceFile,
    ulong LogicHash,
    ulong FunctionFingerprint,
    IReadOnlyList<DeadOutcomeRule.Finding> Findings)
{
    public IReadOnlyList<VerificationResult> OperationalLosses { get; init; } = [];

    /// <summary>
    /// The function's own verify rows, run against the build that asked, with
    /// the outcomes each took in every function it ran (#302, #1278). The
    /// editor judges the outcome obligation (TRULIC3005) from the current
    /// reports, so the rows it reads ran against the text the report names.
    /// </summary>
    public IReadOnlyList<Coverage.RowOutcomes> Rows { get; init; } = [];

    /// <summary>The decisions of every function that build emitted, by
    /// <c>Module.Function</c>.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> Sites { get; init; } =
        new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);

    /// <summary>Every outcome of the function Z3 proved dead, nested ones
    /// included: they owe no row.</summary>
    public IReadOnlySet<Coverage.OutcomeKey> Dead { get; init; } = new HashSet<Coverage.OutcomeKey>();

    /// <summary>Command and fact outcomes gated by this host's current report.</summary>
    public IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> OwnerDead { get; init; } =
        new Dictionary<string, IReadOnlySet<Coverage.OutcomeKey>>(StringComparer.Ordinal);
}
