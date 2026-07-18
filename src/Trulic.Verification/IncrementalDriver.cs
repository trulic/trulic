using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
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
/// loaded assembly + collectible <see cref="AssemblyLoadContext"/>.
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

    private Assembly? _assembly;
    private AssemblyLoadContext? _loadContext;
    private bool _stale = true;

    // Last-write-time of each bound extern impl `.cs` at the time of the last
    // successful compile. `Reindex()` only marks the driver stale on `.trulic`
    // edits, so without this an edit to a bound impl file (changing behaviour or
    // adding an impure API) would keep serving the stale warm assembly and skip
    // the purity gate until an unrelated `.trulic` edit or restart.
    private Dictionary<string, DateTime> _implStamps = new(StringComparer.Ordinal);

    private IncrementalDriver(
        List<ModuleSnapshot> modules,
        string? cacheRoot)
    {
        _modules = modules;
        _cacheRoot = cacheRoot;
        _references = VerificationPipeline.BuildReferences();
        _targetHashes = LogicHasher.ComputeTargetHashes(_modules.Select(m => m.Module).ToList());
        _entries = BuildEntries(_modules, _targetHashes);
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
    /// proof/conjecture discharge hits the cache identified by
    /// <c>{transitive Logic Hash, trulicVersion}</c>; when null, every
    /// discharge runs fresh and nothing is written to disk.
    /// </param>
    public static IncrementalDriver Create(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> modules,
        string? cacheRoot = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var snapshots = modules
            .Select(p => new ModuleSnapshot(p.FilePath, p.Module))
            .ToList();
        return new IncrementalDriver(snapshots, cacheRoot);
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
        _entries = BuildEntries(_modules, _targetHashes);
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
    /// Current per-entry metadata, one row per verify / proof / conjecture
    /// across every module the driver holds. Module-VC rows are not
    /// enumerated here for v0.2 — they execute as a batch under
    /// <see cref="ExecuteEntries"/> when any descriptor is requested
    /// (a follow-up slice exposes them individually).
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
        // Module names whose VCs are in scope this cycle, derived from the
        // requested targets' FQNs (Module.Member → Module).
        var requestedModules = new HashSet<string>(
            requestedList.Select(d => ModuleOf(d.TargetFunction)), StringComparer.Ordinal);
        // The requested target FQNs themselves (Module.Member). Module-VC rows
        // (Phase E) are not enumerated as descriptors, so they can't be matched
        // by the (Name, Target) requestedKeys used for verify/proof/conjecture
        // rows; instead they are scoped to targets the caller requested via
        // TargetCoveredBy below.
        var requestedTargets = new HashSet<string>(
            requestedList.Select(d => d.TargetFunction), StringComparer.Ordinal);
        // The Instant lane requests verify rows only. Skip the cold
        // proof/conjecture (phase D) and module-VC (phase E) work entirely
        // for such a batch so a cold SMT/proof load never blocks the edit
        // path — those phases run on the Fast/Background lane.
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

        // Phase B: Emit + Roslyn compile + ALC load when the warm state is
        // stale. Re-using the assembly across calls is what makes the
        // steady-state typing case cheap.
        if (_stale)
        {
            DisposeLoadContext();
            var sources = VerificationPipeline.EmitAll(moduleList, pathList);
            var implSources = VerificationPipeline.CollectExternImplSources(
                moduleList, pathList, out var implDiagnostics, out var implHintNames);
            sources.AddRange(implSources);
            diagnostics.AddRange(implDiagnostics);
            if (VerificationPipeline.HasErrors(diagnostics))
                return new DriverRun(diagnostics, results);
            var (asm, alc, compileDiagnostics) = VerificationPipeline.CompileInMemory(
                sources, _references, cancellationToken, implHintNames);
            diagnostics.AddRange(compileDiagnostics);
            if (asm is null || alc is null || VerificationPipeline.HasErrors(diagnostics))
                return new DriverRun(diagnostics, results);
            _assembly = asm;
            _loadContext = alc;
            _stale = false;
            // Snapshot the compiled impl files' mtimes for the next staleness check.
            _implStamps = implHintNames.ToDictionary(p => p, ImplStamp, StringComparer.Ordinal);
        }

        // Phase C: Filter verify entries and execute. Cache short-circuit
        // for verify rows is "the assembly hasn't changed since the last
        // successful run" — covered by the stale flag above.
        var manifestEntries = ManifestLoader.DiscoverEntries(_assembly!);
        var filteredVerify = manifestEntries
            .Where(e => requestedKeys.Contains((e.Name, e.TargetFunction)))
            .ToList();
        if (filteredVerify.Count > 0)
            results.AddRange(VerificationExecutor.Run(filteredVerify, cancellationToken));

        // TRULIC3005: the cold VerifyRunner enforces distinct happy-path
        // trace coverage after executing verifies; mirror it here so the
        // incremental path doesn't report a function as passing when all
        // its verify rows exercise the same trace. Only functions whose
        // rows were actually executed are flagged (the check skips the rest),
        // so it is sound on the affected-only incremental path.
        diagnostics.AddRange(TraceCoverageChecker.Check(moduleList, results).Select(t => t.Diagnostic));

        if (wantsAsync)
        {
            // Both phases receive the *full* module set for context but discharge
            // and report only the modules whose targets were requested this cycle
            // (via limitToModules), so unaffected modules keep their prior results
            // in the LSP store, no unrelated module's diagnostics leak into this
            // run, and an edit to one module never pays another's discharge cost.
            // (Per-VC descriptor enumeration / individual scheduling remains the
            // #201 follow-up; this is the module-grained step toward it.)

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
            var propOutput = ProofConjectureDispatcher.Run(
                moduleList, pathList, cache, _targetHashes, requestedModules, cancellationToken);
            cache?.Flush();
            diagnostics.AddRange(propOutput.Diagnostics);
            results.AddRange(propOutput.Results.Where(r => requestedKeys.Contains((r.EntryName, r.TargetFunction))));

            // Phase E: Module-VC synthesis + dispatch. Like Phase D, the full
            // module set is passed for context (a VC over a field whose type is
            // an alias imported from a sibling module must resolve to its base
            // sort) while limitToModules narrows synthesis to the requested set.
            // The verified-proof index is built from this run's proof results so
            // axioms admit only currently-Verified proofs (ADR-0003 §Proofs as
            // axioms).
            var verifiedProofs = BuildVerifiedProofIndex(propOutput.Results);
            // ADR-0010: witness-first rejection completeness. A passing
            // `(args) rejects Err.V` verify row witnesses V, letting the VC
            // discharge without the solver. Phase C only executed the rows in
            // this batch's `requestedKeys`, but the async lane requests VC/proof
            // descriptors — not verify rows — so `results` alone would miss the
            // requested modules' witnesses and needlessly degrade every
            // rejection VC to the symbolic tier. Execute the requested modules'
            // remaining verify rows now (cache-cheap: the warm assembly is
            // unchanged) purely to source witnesses. These extra rows feed the
            // index only; they are NOT added to the returned `results`, so the
            // scheduler never reconciles or publishes unrequested verify rows.
            var witnessResults = results;
            var alreadyExecuted = new HashSet<(string, string)>(
                filteredVerify.Select(e => (e.Name, e.TargetFunction)));
            var witnessEntries = manifestEntries
                .Where(e => requestedModules.Contains(ModuleOf(e.TargetFunction)) &&
                            !alreadyExecuted.Contains((e.Name, e.TargetFunction)))
                .ToList();
            if (witnessEntries.Count > 0)
            {
                witnessResults = new List<VerificationResult>(results);
                witnessResults.AddRange(VerificationExecutor.Run(witnessEntries, cancellationToken));
            }
            var witnessedVariants = RejectionWitnessIndex.Build(moduleList, witnessResults);
            if (requestedModules.Count > 0)
            {
                var moduleOutput = ModuleVcGenerator.Run(
                    moduleList, pathList, verifiedProofs, requestedModules,
                    witnessedVariants, cancellationToken);
                diagnostics.AddRange(moduleOutput.Diagnostics);
                // Filter Phase E results to the requested targets, mirroring the
                // Phase D filter above (#426). Synthesis is whole-module (a VC
                // over a field aliased from a sibling module needs full context),
                // so without this a targeted re-verify of one function would
                // surface module-VC rows for every other function/shape in the
                // same module — decorating unrelated lines and confusing the
                // scheduler's per-entry result reconciliation. Diagnostics stay
                // unfiltered: TRULIC8001 encoder failures are pipeline-level and
                // surfaced through the run-diagnostics channel, not per target.
                results.AddRange(moduleOutput.Results.Where(
                    r => TargetCoveredBy(r.TargetFunction, requestedTargets)));
            }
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

    // Whether a module-VC row's target is covered by the requested target set.
    // A VC is in scope when its target equals a requested target
    // (match-exhaustiveness / rejection-completeness on `Module.Fn`) or is
    // nested under one on a '.' boundary (invariant-preservation on
    // `Module.Shape.Transformer` under a requested `Module.Shape` transition).
    // Type-level check-satisfiability VCs target a type (`Module.Type`) which is
    // never itself a requested descriptor, so they are consequently scoped to
    // the whole-workspace cold `compile verify` path rather than the incremental
    // live path; per-VC descriptor enumeration (the #201 follow-up) will let them
    // be requested and reconciled individually.
    private static bool TargetCoveredBy(string vcTarget, HashSet<string> requestedTargets)
    {
        if (requestedTargets.Contains(vcTarget)) return true;
        foreach (var target in requestedTargets)
        {
            if (vcTarget.StartsWith(target + ".", StringComparison.Ordinal)) return true;
        }
        return false;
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
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var entries = new List<EntryDescriptor>();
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
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, fn, targetHashes);
                        break;

                    // Transition verifies group under the declaring shape /
                    // entity (TargetFunction = Module.Decl), and projection
                    // verifies under the projection — both emitted by
                    // ManifestEmitter but previously invisible to the driver.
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
        return entries;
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

    private static void AddProofConjectureEntries(
        List<EntryDescriptor> entries,
        string file,
        string moduleName,
        FunctionDecl fn,
        IReadOnlyDictionary<string, ulong> targetHashes)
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
                LogicHash: ProofClaimKeys.For(moduleName, fn.Name, proof, targetHashes)));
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
        if (_loadContext is not null)
        {
            _loadContext.Unload();
            _loadContext = null;
            _assembly = null;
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
