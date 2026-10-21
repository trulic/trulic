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
public sealed class IncrementalDriver : IIncrementalDriver
{
    private readonly List<ModuleSnapshot> _modules;
    private IReadOnlyDictionary<string, ulong> _targetHashes;
    private IReadOnlyList<EntryDescriptor> _entries;
    private readonly Microsoft.CodeAnalysis.MetadataReference[] _references;
    private readonly string? _cacheRoot;
    private readonly bool _collectProofEvidence;

    private ExecutionStage? _stage;
    private bool _stale = true;

    // Last-write-time of each bound extern impl `.cs` at the time of the last
    // successful compile. `Reindex()` only marks the driver stale on `.trulic`
    // edits, so without this an edit to a bound impl file (changing behaviour or
    // adding an impure API) would keep serving the stale warm assembly and skip
    // the purity gate until an unrelated `.trulic` edit or restart.
    private Dictionary<string, DateTime> _implStamps = new(StringComparer.Ordinal);

    private IncrementalDriver(
        List<ModuleSnapshot> modules,
        string? cacheRoot,
        bool collectProofEvidence)
    {
        _modules = modules;
        _cacheRoot = cacheRoot;
        _collectProofEvidence = collectProofEvidence;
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
    /// proof/conjecture discharge hits the cache keyed by the transitive
    /// Logic Hash and <see cref="TrulicVersion.ProofCacheKey"/>; when null, every
    /// discharge runs fresh and nothing is written to disk.
    /// </param>
    /// <param name="collectProofEvidence">
    /// Runs the separate proof-evidence solve after a verified discharge.
    /// </param>
    public static IncrementalDriver Create(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> modules,
        string? cacheRoot = null,
        bool collectProofEvidence = false)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var snapshots = modules
            .Select(p => new ModuleSnapshot(p.FilePath, p.Module))
            .ToList();
        return new IncrementalDriver(snapshots, cacheRoot, collectProofEvidence);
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
    /// different last-write-time now (edited, or deleted) than when it was last
    /// compiled. A newly-bound impl path is reached via a <c>.trulic</c> edit,
    /// which <see cref="Reindex"/> already marks stale, so only the
    /// already-bound set needs watching here.
    /// </summary>
    private bool ImplFilesChanged() =>
        _implStamps.Any(kv => ImplStamp(kv.Key) != kv.Value);

    private static DateTime ImplStamp(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>
    /// Current per-entry metadata, one row per verify / proof / conjecture and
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
    /// flow through <see cref="VerificationExecutor"/>; proof / conjecture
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
        // verify / proof / conjecture / rejection / match / check-sat rows, but
        // an invariant VC targets `Module.Shape.Transformer` (3 segments) — so
        // `ModuleOf` there yields a bogus `Module.Shape`. That bogus name
        // narrows both this set and `requestedVcModules` below to a module that
        // doesn't exist; for a module-VC-only batch it would leave phase D with
        // no real module and starve proofs-as-axioms. The file map is exact for
        // every kind, so use it uniformly (falling back to ModuleOf only if a
        // descriptor's file is somehow unknown to the driver).
        var moduleByFile = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var snapshot in _modules)
            moduleByFile[snapshot.FilePath] = snapshot.Module.Name;
        string ModuleForDescriptor(EntryDescriptor descriptor) =>
            moduleByFile.TryGetValue(descriptor.SourceFile, out var name)
                ? name : ModuleOf(descriptor.TargetFunction);

        // Module names whose proof / conjecture rows are in scope this cycle.
        var requestedModules = new HashSet<string>(
            requestedList.Select(ModuleForDescriptor), StringComparer.Ordinal);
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
        // An Instant-only batch never runs the cold proof / conjecture phase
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
        var analysis = SemanticAnalyzer.Analyze(moduleList);
        diagnostics.AddRange(analysis.Diagnostics);
        if (VerificationPipeline.HasErrors(diagnostics))
            return new DriverRun(diagnostics, results);

        // A bound impl `.cs` edited since the last compile invalidates the warm
        // assembly even when no `.trulic` changed — otherwise the purity gate
        // and verify results would go stale against the new impl.
        if (!_stale && ImplFilesChanged())
            _stale = true;

        // Phase B: the ExecutionStage's load half (emit + Roslyn compile +
        // ALC load) when the warm state is stale. Re-using the loaded stage
        // across calls is what makes the steady-state typing case cheap.
        if (_stale)
        {
            DisposeLoadContext();
            var load = ExecutionStage.Load(
                moduleList, pathList, config: null, _references, cancellationToken);
            diagnostics.AddRange(load.Diagnostics);
            if (load.Stage is null || VerificationPipeline.HasErrors(diagnostics))
                return new DriverRun(diagnostics, results);
            _stage = load.Stage;
            _stale = false;
            // Snapshot the compiled impl files' mtimes for the next staleness check.
            _implStamps = load.ImplFiles.ToDictionary(p => p, ImplStamp, StringComparer.Ordinal);
        }

        // Phase C: Filter verify entries and execute. Cache short-circuit
        // for verify rows is "the assembly hasn't changed since the last
        // successful run" — covered by the stale flag above.
        var manifestEntries = _stage!.DiscoverManifestEntries();
        var filteredVerify = manifestEntries
            .Where(e => requestedKeys.Contains((e.Name, e.TargetFunction)))
            .ToList();
        if (filteredVerify.Count > 0)
            results.AddRange(_stage.Execute(filteredVerify, cancellationToken));

        // TRULIC3005: the cold VerifyRunner enforces distinct happy-path
        // trace coverage after executing verifies; mirror it here so the
        // incremental path doesn't report a function as passing when all
        // its verify rows exercise the same trace. Only functions whose
        // rows were actually executed are flagged (the check skips the rest),
        // so it is sound on the affected-only incremental path.
        diagnostics.AddRange(TraceCoverageChecker.Check(moduleList, results).Select(t => t.Diagnostic));

        // Phase E discharge, shared by both lanes. Enumerate the requested
        // modules' subjects with FULL cross-module context (a VC over a field
        // whose type is an alias imported from a sibling module must resolve to
        // its base sort), filter to the requested (EntryName, TargetFunction)
        // keys, and discharge only those — mirroring the per-descriptor filter
        // the verify / proof / conjecture kinds already use (#311). Diagnostics
        // stay unfiltered: TRULIC8001 encoder failures are pipeline-level and
        // surfaced through the run-diagnostics channel, not per target.
        void DischargeRequestedModuleVcs(
            IReadOnlyDictionary<string, VerificationResult>? verifiedProofs = null,
            IReadOnlySet<string>? witnessedVariants = null)
        {
            var subjects = ModuleVcGenerator
                .CollectSubjects(moduleList, pathList, requestedVcModules, cancellationToken)
                .Where(s => requestedModuleVcKeys.Contains((s.EntryName, s.TargetFunction)))
                .ToList();
            if (subjects.Count == 0) return;
            var output = ModuleVcGenerator.Discharge(
                subjects, verifiedProofs, witnessedVariants,
                maxParallelSmt: 1, cancellationToken);
            diagnostics.AddRange(output.Diagnostics);
            results.AddRange(output.Results);
        }

        if (wantsAsync)
        {
            // Phase D + E receive the *full* module set for context but discharge
            // and report only what was requested this cycle, so unaffected
            // modules keep their prior results in the LSP store, no unrelated
            // module's diagnostics leak into this run, and an edit to one module
            // never pays another's discharge cost.

            // Phase D: Proof + conjecture dispatch. The dispatcher reads the
            // full AST set directly so cross-module context (extern-taint and
            // imported member field-type indexes) matches the cold runner and
            // cache entries cannot be poisoned by a requested-only module
            // subset — but limitToModules restricts discharge and reporting to
            // the requested modules, so an edit to one module pays only its own
            // proof/conjecture cost. Its own cache hits (ProofCache)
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

            // Phase E (async lane): discharge the requested module VCs with full
            // proof / witness context.
            if (requestedModuleVcKeys.Count > 0)
            {
                // The verified-proof index is built from this run's proof
                // results so axioms admit only currently-Verified proofs
                // (ADR-0003 §Proofs as axioms).
                var verifiedProofs = BuildVerifiedProofIndex(propOutput.Results);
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
                    witnessResults.AddRange(_stage.Execute(witnessEntries, cancellationToken));
                }
                var witnessedVariants = RejectionWitnessIndex.Build(moduleList, witnessResults);
                DischargeRequestedModuleVcs(verifiedProofs, witnessedVariants);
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

        return new DriverRun(diagnostics, results);
    }

    // Module name from a target FQN (Module.Member → Module). Module names
    // may themselves contain dots, so strip only the final segment.
    private static string ModuleOf(string targetFunction)
    {
        var lastDot = targetFunction.LastIndexOf('.');
        return lastDot > 0 ? targetFunction.Substring(0, lastDot) : targetFunction;
    }

    private static Dictionary<string, VerificationResult> BuildVerifiedProofIndex(
        IReadOnlyList<VerificationResult> propertyResults)
    {
        var map = new Dictionary<string, VerificationResult>(StringComparer.Ordinal);
        foreach (var r in propertyResults)
        {
            if (r.State != VerificationState.Verified) continue;
            if (!r.EntryName.StartsWith("proof_", StringComparison.Ordinal)) continue;
            map[$"{r.TargetFunction}::{r.EntryName}"] = r;
        }
        return map;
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
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, fn, targetHashes,
                            evidenceLocationFingerprint);
                        break;
                    case TypeAliasDecl alias when alias.VerifyBlocks.Count > 0:
                        AddAliasVerifyEntries(
                            entries, snapshot.FilePath, module.Name, alias, targetHashes);
                        break;

                    // Transition verifies group under the declaring shape /
                    // entity (TargetFunction = Module.Decl), and projection
                    // verifies under the projection — both emitted by
                    // ManifestEmitter.
                    case ShapeDecl s when s.Transitions is { VerifyBlocks.Count: > 0 } st:
                        AddVerifyEntries(entries, snapshot.FilePath, module.Name, s.Name, st.VerifyBlocks, targetHashes);
                        break;
                    case EntityDecl e when e.Transitions is { VerifyBlocks.Count: > 0 } et:
                        AddVerifyEntries(entries, snapshot.FilePath, module.Name, e.Name, et.VerifyBlocks, targetHashes);
                        break;
                    case ProjectionDecl p when p.VerifyBlocks.Count > 0:
                        AddVerifyEntries(entries, snapshot.FilePath, module.Name, p.Name, p.VerifyBlocks, targetHashes);
                        break;
                }
            }
        }

        AddModuleVcEntries(entries, modules, targetHashes);
        return entries;
    }

    /// <summary>
    /// Enumerate the whole-module VCs (ADR-0003, #311) as first-class
    /// <see cref="EntryKind.ModuleVc"/> descriptors, using the generators'
    /// Z3-free <see cref="ModuleVcGenerator.CollectSubjects"/> walk so they can
    /// be listed, filtered, cancelled and reconciled like verify / proof /
    /// conjecture rows without discharging any.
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
            var witnessVerifyHashes = BuildFunctionVerifyHashes(modules);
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
        IReadOnlyList<ModuleSnapshot> modules)
    {
        var map = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var snapshot in modules)
        {
            foreach (var decl in snapshot.Module.Declarations)
            {
                if (decl is not FunctionDecl fn) continue;
                ulong hash = 0;
                foreach (var block in fn.VerifyBlocks)
                    foreach (var assertion in block.Assertions)
                        hash = LogicHasher.Combine(hash, LogicHasher.NodeHash(assertion));
                map[$"{snapshot.Module.Name}.{fn.Name}"] = hash;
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
                        LogicHasher.FoldReferencedDependencies(hash, assertion, fqn, targetHashes),
                        LogicHasher.NodeHash(assertion))));
            }
        }
    }

    private static void AddAliasVerifyEntries(
        List<EntryDescriptor> entries, string file, string moduleName,
        TypeAliasDecl alias, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var fqn = $"{moduleName}.{alias.Name}";
        targetHashes.TryGetValue(fqn, out var hash);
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
                        LogicHasher.FoldReferencedDependencies(hash, assertion, fqn, targetHashes),
                        LogicHasher.NodeHash(assertion))));
            }
        }
    }

    private static void AddProofConjectureEntries(
        List<EntryDescriptor> entries,
        string file,
        string moduleName,
        FunctionDecl fn,
        IReadOnlyDictionary<string, ulong> targetHashes,
        ulong? evidenceLocationFingerprint)
    {
        var fqn = $"{moduleName}.{fn.Name}";

        // Claim descriptors mirror ProofClaimKeys' cache-key formula: editing
        // only the claim text, or a declaration the claim references (see
        // FoldReferencedDependencies), must register as a change or the live
        // path keeps showing the previous claim's outcome.
        foreach (var proof in fn.ProofBlocks)
        {
            entries.Add(new EntryDescriptor(
                Name: $"proof_{fn.Name}_{SanitiseBlockName(proof.Name)}",
                SourceFile: file,
                Line: proof.Location.Line,
                Column: proof.Location.Column,
                TargetFunction: fqn,
                Kind: EntryKind.Proof,
                Tier: VcTier.Fast,
                LogicHash: evidenceLocationFingerprint is ulong locations
                    ? LogicHasher.Combine(ProofClaimKeys.For(moduleName, fn.Name, proof, targetHashes), locations)
                    : ProofClaimKeys.For(moduleName, fn.Name, proof, targetHashes)));
        }

        foreach (var conjecture in fn.ConjectureBlocks)
        {
            entries.Add(new EntryDescriptor(
                Name: $"conjecture_{fn.Name}_{SanitiseBlockName(conjecture.Name)}",
                SourceFile: file,
                Line: conjecture.Location.Line,
                Column: conjecture.Location.Column,
                TargetFunction: fqn,
                Kind: EntryKind.Conjecture,
                Tier: VcTier.Fast,
                LogicHash: ProofClaimKeys.For(moduleName, fn.Name, conjecture, targetHashes)));
        }
    }

    // Proof / conjecture entry names mirror ProofConjectureDispatcher's
    // sanitisation (every non-identifier char → '_'); verify entry names use
    // VerifyEntryNaming to mirror ManifestEmitter (which collapses spaces and
    // drops punctuation). The two conventions differ, so keep them distinct.
    private static string SanitiseBlockName(string raw)
    {
        // Mirror ManifestEmitter's identifier sanitisation: collapse
        // non-identifier characters into underscores so the entry name
        // matches what the source generator emitted for VerifyEntry.Name.
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_') sb.Append(ch);
            else sb.Append('_');
        }
        return sb.ToString();
    }

    private void DisposeLoadContext()
    {
        if (_stage is not null)
        {
            _stage.Dispose();
            _stage = null;
        }
    }

    /// <inheritdoc/>
    public void Dispose() => DisposeLoadContext();

    private sealed record ModuleSnapshot(string FilePath, ModuleDecl Module);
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
    IReadOnlyList<VerificationResult> Results);
