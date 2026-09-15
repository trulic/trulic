using System.Collections.Generic;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

using Trulic.Verification.VerificationPolicy;
using RuntimeClaimKind = Trulic.Runtime.Verification.ClaimKind;

namespace Trulic.Verification.Smt;

/// <summary>
/// Walks a set of parsed modules, dispatches every <c>proof</c> through the
/// SMT discharge engine and every <c>conjecture</c> through the randomised
/// sampler, and returns one <see cref="VerificationResult"/> per attached
/// claim. The output set is appended to the manifest-derived results in
/// <see cref="VerifyRunner"/>, so every kind of verification flows through
/// the same four-state pipeline downstream.
///
/// <para>The dispatcher does not parse, compile, or emit C# — those phases
/// already ran. It reads the AST in-memory and uses the same logic the
/// stand-alone unit tests exercise, so behaviour parity between in-process
/// runs and CI is contractual.</para>
/// </summary>
public static class ProofConjectureDispatcher
{
    /// <summary>
    /// Derive a seed for the conjecture sampler that is stable across runs
    /// of the same source. ADR-0002 calls for <c>{logicHash, trulicVersion}</c>;
    /// until <c>logicHash</c> ships (a follow-up tracked alongside #207),
    /// we hash the module + function + block name with FNV-1a, which gives
    /// us reproducibility per source location.
    /// </summary>
    internal static ulong SeedFor(string moduleName, string functionName, string blockName)
    {
        unchecked
        {
            ulong h = 0xcbf29ce484222325UL;
            foreach (var c in moduleName) { h ^= c; h *= 0x100000001b3UL; }
            h ^= 0x2eUL; h *= 0x100000001b3UL; // '.'
            foreach (var c in functionName) { h ^= c; h *= 0x100000001b3UL; }
            h ^= 0x2fUL; h *= 0x100000001b3UL; // '/'
            foreach (var c in blockName) { h ^= c; h *= 0x100000001b3UL; }
            return h;
        }
    }

    /// <summary>
    /// Bundles the per-claim <see cref="VerificationResult"/>s with the
    /// <see cref="Diagnostic"/>s emitted for non-verified outcomes. The
    /// dispatcher emits the documented TRULIC3006 / TRULIC3007 / TRULIC3008
    /// codes alongside the result rows so trulic.json severity overrides
    /// (#194) and LSP/diagnostic consumers see the four-state outcomes
    /// through the same channel the rest of the compiler uses.
    /// </summary>
    public readonly record struct Output(
        IReadOnlyList<VerificationResult> Results,
        IReadOnlyList<Diagnostic> Diagnostics);

    /// <summary>
    /// Discharge every <c>proof</c> and <c>conjecture</c> in the module set.
    /// <para>
    /// When <paramref name="targetHashes"/> is supplied (the transitive Logic
    /// Hash per target, from <see cref="LogicHasher.ComputeTargetHashes"/>),
    /// each claim's cache key combines the function's Logic Hash, the
    /// declarations the claim references, and the block content hash; the
    /// conjecture sampler seeds from that full key so sampling is reproducible
    /// per <c>{logicHash, trulicVersion}</c> (ADR-0002). When a non-null
    /// <paramref name="cache"/> is also supplied, a key hit returns the cached
    /// outcome and skips re-discharge; a miss discharges and stores.
    /// </para>
    /// <para>
    /// <paramref name="limitToModules"/> restricts which modules are actually
    /// discharged and reported without narrowing the context the dispatcher
    /// builds: <c>externTaint</c> and each module's <see cref="ModuleAnalysis"/>
    /// field-type index are always computed over the full <paramref name="modules"/>
    /// set, so imported members type correctly and cache keys match a cold
    /// full-workspace run — but claims (and their diagnostics) are emitted only
    /// for modules named in the set. Supplying <c>null</c> discharges every
    /// module. The incremental LSP path passes the requested module subset so it
    /// pays only their discharge cost and never surfaces an unrelated module's
    /// proof/conjecture diagnostics.
    /// </para>
    /// <para><paramref name="collectProofEvidence"/> requests a separate
    /// evidence solve only after a proof has verified.</para>
    /// </summary>
    public static Output Run(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        ProofCache? cache = null,
        IReadOnlyDictionary<string, ulong>? targetHashes = null,
        IReadOnlySet<string>? limitToModules = null,
        bool collectProofEvidence = false,
        CancellationToken cancellationToken = default)
        => RunCore(
            modules, modulePaths, cache, targetHashes, limitToModules,
            collectProofEvidence, verifiedProofQuerySink: null, cancellationToken);

    internal static Output RunWithProofQueries(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        ProofCache? cache,
        IReadOnlyDictionary<string, ulong>? targetHashes,
        bool collectProofEvidence,
        Action<VerifiedProofQuery> verifiedProofQuerySink,
        CancellationToken cancellationToken)
        => RunCore(
            modules, modulePaths, cache, targetHashes, limitToModules: null,
            collectProofEvidence, verifiedProofQuerySink, cancellationToken);

    private static Output RunCore(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        ProofCache? cache,
        IReadOnlyDictionary<string, ulong>? targetHashes,
        IReadOnlySet<string>? limitToModules,
        bool collectProofEvidence,
        Action<VerifiedProofQuery>? verifiedProofQuerySink,
        CancellationToken cancellationToken)
    {
        var results = new List<VerificationResult>();
        var diagnostics = new List<Diagnostic>();
        var evidenceLocationFingerprint = collectProofEvidence
            ? EvidenceLocationFingerprint.Compute(modules)
            : (ulong?)null;

        // Cross-module extern-taint set, computed once over the whole module
        // set: a proof whose call graph reaches an extern can never be
        // discharged symbolically (TRULIC3013). Built from the original
        // (pre-UFCS) modules — CallGraph handles both call forms.
        var externTaint = ExternTaintAnalyzer.Analyze(modules);

        // The emitted-shape oracle, once per project: the normalization below
        // rewrites each module against the closure, and letting that rewrite
        // rebuild this map per module is a whole-project inference in a
        // per-module loop (ProjectWideWorkPlacementTests).
        var calleeEmits = UfcsRewriter.BuildCalleeEmits(modules);

        ulong ClaimKey(string moduleName, string fnName, AstNode block) =>
            ProofClaimKeys.For(moduleName, fnName, block, targetHashes);

        for (int i = 0; i < modules.Count; i++)
        {
            // Observe cancellation between modules so a cancelled background
            // cycle (the edit that dispatched it was superseded) stops
            // discharging promptly and releases the driver lock instead of
            // blocking the next edit for the whole batch.
            cancellationToken.ThrowIfCancellationRequested();
            // Skip discharge/reporting for modules outside the requested subset.
            // externTaint above and the ModuleAnalysis below are still built from
            // the full `modules` set, so context (extern taint, imported member
            // types) and cache keys are unchanged — only the discharge cost and
            // the emitted claims/diagnostics are narrowed to the requested set.
            if (limitToModules is not null && !limitToModules.Contains(modules[i].Name))
                continue;
            // Lower UFCS calls before walking. The encoder / interpreter
            // only handle direct call targets (`IdentifierExpr` /
            // `QualifiedIdentifierExpr`); any `x.Foo(y)` form in a proof
            // body, conjecture body, function body, or shape check would
            // otherwise surface as Unverified even though codegen treats
            // it as a plain call. Using the same `UfcsRewriter` the
            // codegen path runs keeps property-tier semantics in lockstep
            // with what the runtime executes.
            // Normalize the subject keyword `it` (ADR-0012) to concrete
            // same-module calls before walking, so a proof/conjecture row like
            // `it(a, b) == it(b, a)` discharges — the encoder and sampler both
            // inline a same-module call. Lowering runs BEFORE UFCS so a member
            // call on the subject (`it(x).Normalize()`) has a concrete receiver
            // when UFCS resolves it; the discharge tiers see only plain calls,
            // never `it`. Must match ProofClaimKeys.ForSource so verify and
            // `proof status` agree on the claim key — which is why both call
            // the SAME normalization rather than each spelling it, and why the
            // rewrite there runs against the import closure.
            var module = ProofClaimKeys.Normalize(modules, i, calleeEmits);
            var sourceFile = modulePaths[i];

            // Build per-module lookups once; every proof and conjecture in
            // this module reuses them. Without this hoist the dispatcher
            // rebuilt the same dictionaries inside each `Discharge` /
            // `Sample` call — O(N·K) for N declarations and K blocks. The full
            // module set is passed so member projections on imported
            // shapes/entities are typed correctly (#364, cross-module);
            // field types are rewrite-invariant, so the original modules serve.
            var analysis = ModuleAnalysis.Build(module, modules);

            // Every claim key computed for this module, so the cache can be
            // reconciled against the live set once the module is walked (#427):
            // any on-disk entry whose key is absent here is superseded (logic
            // drifted) or orphaned (the claim was renamed/deleted).
            var moduleClaimKeys = new HashSet<ulong>();

            foreach (var decl in module.Declarations)
            {
                if (decl is not FunctionDecl fn) continue;
                cancellationToken.ThrowIfCancellationRequested();

                foreach (var proof in fn.ProofBlocks)
                {
                    // Observe cancellation between individual claims, not only
                    // between functions/modules (#425): in the LSP edit lane a
                    // function with many proofs would otherwise keep discharging
                    // (cold SMT calls are slow) for the rest of its claims after
                    // the user has already edited again, bounding cancellation
                    // latency by "rest of this function's proofs".
                    cancellationToken.ThrowIfCancellationRequested();
                    // The descriptor the manifest emits for this claim must
                    // carry the same name, so both sides ask the one owner
                    // (ADR-0024).
                    var entryName = VerifyEntryNaming.ClaimEntryName(
                        RuntimeClaimKind.Proof, fn.Name, proof.Name);
                    var targetFunction = $"{module.Name}.{fn.Name}";
                    var claimKey = ClaimKey(module.Name, fn.Name, proof);
                    moduleClaimKeys.Add(claimKey);

                    VerificationResult result;
                    var blockName = proof.Name;
                    if (verifiedProofQuerySink is null
                        && cache is not null
                        && cache.TryGetClaim(module.Name, claimKey, out var cached)
                        && (!collectProofEvidence
                            || (cached.ProofEvidence is not null
                                && cached.ProofEvidenceLocationFingerprint == evidenceLocationFingerprint)))
                    {
                        // Use the current AST location, not the cached one: the
                        // Logic Hash strips locations, so a content-identical
                        // block hits the cache even after its lines shifted.
                        // Reusing the stored location would point the diagnostic
                        // at a stale line.
                        result = FromCache(
                            cached,
                            sourceFile,
                            proof.Location.Line,
                            proof.Location.Column,
                            collectProofEvidence);
                        blockName = cached.BlockName;
                    }
                    else
                    {
                        string? verifiedProofQuery = null;
                        var dischargeResult = ProofDischargeEngine.Discharge(
                            proof, fn, module, analysis, externTaint, collectProofEvidence,
                            verifiedProofQuerySink is null ? null : query => verifiedProofQuery = query);
                        var state = MapProofOutcome(dischargeResult.Outcome);
                        // Extern taint owns its reason (it is not a discharge
                        // outcome); otherwise carry the engine's classification —
                        // ProofDisproven on Failed, and timeout / incomplete /
                        // encoder-error on Unverified (#482), which DiagnosticFor
                        // reads to pick the transient-vs-hard severity.
                        var reason = dischargeResult.Outcome == ProofDischargeEngine.Outcome.ExternTainted
                            ? VerificationFailureReason.ExternTaint
                            : dischargeResult.Reason;
                        var evidenceMessage = ProofEvidenceFormatter.HasReportableEvidence(dischargeResult.ProofEvidence)
                            ? ProofEvidenceFormatter.Format(blockName, targetFunction, dischargeResult.ProofEvidence!)
                            : null;
                        result = new VerificationResult(
                            EntryName: entryName,
                            SourceFile: sourceFile,
                            Line: proof.Location.Line,
                            Column: proof.Location.Column,
                            State: state,
                            Message: dischargeResult.Detail ?? evidenceMessage,
                            TargetFunction: targetFunction,
                            Reason: reason,
                            Witness: dischargeResult.Witness,
                            ProofEvidence: dischargeResult.ProofEvidence);
                        if (IsCacheable(result.State))
                            cache?.PutClaim(module.Name, claimKey,
                                ToCache(result, blockName, evidenceLocationFingerprint));

                        if (verifiedProofQuery is not null)
                        {
                            verifiedProofQuerySink!(new VerifiedProofQuery(
                                module.Name, fn.Name, proof.Name, claimKey, verifiedProofQuery));
                        }
                    }

                    results.Add(result);
                    var proofDiag = DiagnosticFor(result, blockName);
                    if (proofDiag is not null) diagnostics.Add(proofDiag);
                }

                foreach (var conjecture in fn.ConjectureBlocks)
                {
                    // Observe cancellation between claims (#425), as in the
                    // proof loop above.
                    cancellationToken.ThrowIfCancellationRequested();
                    var entryName = VerifyEntryNaming.ClaimEntryName(
                        RuntimeClaimKind.Conjecture, fn.Name, conjecture.Name);
                    var targetFunction = $"{module.Name}.{fn.Name}";
                    var claimKey = ClaimKey(module.Name, fn.Name, conjecture);
                    moduleClaimKeys.Add(claimKey);

                    VerificationResult result;
                    var blockName = conjecture.Name;
                    if (cache is not null && cache.TryGetClaim(module.Name, claimKey, out var cached))
                    {
                        // Use the current AST location for the same reason as
                        // the proof path above — cached locations go stale when
                        // lines shift but the block content (and its hash) does
                        // not.
                        result = FromCache(cached, sourceFile, conjecture.Location.Line, conjecture.Location.Column);
                        blockName = cached.BlockName;
                    }
                    else
                    {
                        // Seed from the claim key (Logic Hash ⊕ block hash)
                        // when available so sampling is reproducible per
                        // {logicHash, trulicVersion}; fall back to the
                        // name-derived seed when no hash context is supplied.
                        var seed = targetHashes is not null
                            ? claimKey
                            : SeedFor(module.Name, fn.Name, conjecture.Name);
                        var sampleResult = ConjectureSampler.Sample(conjecture, fn, module, analysis, seed);
                        var state = MapConjectureOutcome(sampleResult.Outcome);
                        result = new VerificationResult(
                            EntryName: entryName,
                            SourceFile: sourceFile,
                            Line: conjecture.Location.Line,
                            Column: conjecture.Location.Column,
                            State: state,
                            Message: sampleResult.Detail,
                            TargetFunction: targetFunction);
                        if (IsCacheable(result.State))
                            cache?.PutClaim(module.Name, claimKey, ToCache(result, blockName));
                    }

                    results.Add(result);
                    var conjectureDiag = DiagnosticFor(result, blockName);
                    if (conjectureDiag is not null) diagnostics.Add(conjectureDiag);
                }
            }

            // Reconcile this module's on-disk cache against the claims that
            // actually exist now, dropping superseded/orphaned entries and
            // persisting the prune on the next Flush (#427). Scoped to the
            // module just walked, so a `limitToModules` subset never prunes an
            // unrelated module whose claims this run did not enumerate.
            cache?.ReconcileModule(module.Name, moduleClaimKeys);
        }

        return new Output(results, diagnostics);
    }

    /// <summary>
    /// Map a proof-discharge <see cref="ProofDischargeEngine.Outcome"/> onto the
    /// four-state <see cref="VerificationState"/> vocabulary. The classification
    /// (including ExternTainted → Unverified, ADR-0002) lives in
    /// <c>VerificationPolicy.trulic</c>; this bridge only translates the engine
    /// enum into the policy union. Exhaustive by design: a new engine outcome
    /// added later must be classified explicitly rather than silently bucketing
    /// into <c>Unverified</c> — the unmatched arm throws so the gap surfaces as
    /// a test/CI failure (the N→M mapping rule in AGENTS.md).
    /// </summary>
    internal static VerificationState MapProofOutcome(ProofDischargeEngine.Outcome outcome) =>
        VerificationStatePolicy.FromPolicy(ToPolicy(outcome).ProofOutcomeState());

    private static VerificationPolicy.ProofEngineOutcome ToPolicy(ProofDischargeEngine.Outcome outcome) => outcome switch
    {
        ProofDischargeEngine.Outcome.Verified => VerificationPolicy.ProofEngineOutcome.Verified,
        ProofDischargeEngine.Outcome.Failed => VerificationPolicy.ProofEngineOutcome.Failed,
        ProofDischargeEngine.Outcome.Refused => VerificationPolicy.ProofEngineOutcome.Refused,
        ProofDischargeEngine.Outcome.Unverified => VerificationPolicy.ProofEngineOutcome.Unverified,
        ProofDischargeEngine.Outcome.ExternTainted => VerificationPolicy.ProofEngineOutcome.ExternTainted,
        _ => throw new System.ArgumentOutOfRangeException(
            nameof(outcome), outcome, "unmapped proof-discharge outcome"),
    };

    /// <summary>
    /// Map a conjecture-sampling <see cref="ConjectureSampler.Outcome"/> onto the
    /// four-state <see cref="VerificationState"/> vocabulary. Exhaustive for the
    /// same reason as <see cref="MapProofOutcome"/>: a new sampler outcome must
    /// be classified explicitly, not absorbed by a catch-all.
    /// </summary>
    internal static VerificationState MapConjectureOutcome(ConjectureSampler.Outcome outcome) => outcome switch
    {
        ConjectureSampler.Outcome.Verified => VerificationState.Verified,
        ConjectureSampler.Outcome.Failed => VerificationState.Failed,
        ConjectureSampler.Outcome.Refused => VerificationState.Refused,
        ConjectureSampler.Outcome.Unverified => VerificationState.Unverified,
        _ => throw new System.ArgumentOutOfRangeException(
            nameof(outcome), outcome, "unmapped conjecture-sampling outcome"),
    };

    /// <summary>
    /// Build the TRULIC3006/3007/3008 diagnostic for a non-verified proof /
    /// conjecture row. Derived from the result alone so a cache hit and a
    /// fresh discharge of the same claim emit identical diagnostics. Verified
    /// and Failed rows stay result-only — Verified is a non-event, and Failed
    /// counter-examples render through the result-failure path.
    /// </summary>
    internal static Diagnostic? DiagnosticFor(VerificationResult r, string blockName)
    {
        // Which code (if any) at which severity is the policy's decision
        // (VerificationPolicy.trulic, DiagnosticFor); the message wording per
        // selected code stays presentation-side here.
        var choice = VerificationStatePolicy.ClaimKindOf(r).DiagnosticFor(
            r.State.ToPolicy(),
            r.Reason == VerificationFailureReason.ExternTaint,
            r.Reason == VerificationFailureReason.TimeoutInDischarge,
            r.Reason == VerificationFailureReason.DefectFreedomUnproven,
            ProofEvidenceFormatter.HasReportableEvidence(r.ProofEvidence));
        if (choice is not VerificationPolicy.DiagnosticChoice.Variants.Emit emit)
            return null;

        var kind = r.EntryName.StartsWith("conjecture_", System.StringComparison.Ordinal) ? "Conjecture" : "Proof";
        if (emit.Code == DiagnosticCodes.ProofAssumptionEvidence)
        {
            return new Diagnostic(
                emit.Code,
                r.Message ?? $"{kind} '{blockName}' has unsat-core assumption evidence",
                VerificationDischargePolicy.FromPolicy(emit.Severity),
                new SourceLocation(r.Line, r.Column));
        }
        var verb = emit.Code switch
        {
            // Extern taint is reported distinctly: a permanent can't-ever,
            // pointing the author at verify / conjecture.
            DiagnosticCodes.ProofTaintedByExtern => "cannot be discharged",
            DiagnosticCodes.ProofUndischarged => "undischarged",
            // A transient resource/time abort, not a can't-decide (#482).
            DiagnosticCodes.ProofDischargeTimedOut => "timed out",
            _ => "refused",
        };
        return new Diagnostic(
            emit.Code,
            $"{kind} '{blockName}' on `{r.TargetFunction}` {verb}: {r.Message}",
            VerificationDischargePolicy.FromPolicy(emit.Severity),
            new SourceLocation(r.Line, r.Column));
    }

    /// <summary>
    /// Whether a claim outcome may be cached — decided by
    /// <c>VerificationPolicy.trulic</c> (IsCacheable): <c>Unverified</c> is
    /// excluded because it can be transient/environment-dependent (a Z3
    /// timeout under load, #392), so freezing it under the logic-hash key
    /// would stop an idle machine ever retrying it until the logic changes.
    /// </summary>
    internal static bool IsCacheable(VerificationState state) =>
        state.ToPolicy().IsCacheable();

    private static CachedClaim ToCache(
        VerificationResult r,
        string blockName,
        ulong? evidenceLocationFingerprint = null) =>
        new(r.EntryName, r.SourceFile, r.Line, r.Column, r.State, r.Message, r.TargetFunction, blockName, r.Reason,
            r.ProofEvidence, evidenceLocationFingerprint);

    // The location comes from the live AST, not the cached claim: the cache
    // key is location-independent (the Logic Hash strips locations), so a hit
    // can occur on a block whose lines moved since the entry was written. The
    // cached location is retained only for `compile proof status`, which reads
    // the cache with no live AST to consult.
    private static VerificationResult FromCache(
        CachedClaim c,
        string sourceFile,
        int line,
        int column,
        bool collectProofEvidence = false)
    {
        var evidenceMessage = c.ProofEvidence is not null
            && ProofEvidenceFormatter.HasReportableEvidence(c.ProofEvidence)
                ? ProofEvidenceFormatter.Format(c.BlockName, c.TargetFunction, c.ProofEvidence)
                : null;
        return new(
            EntryName: c.EntryName,
            SourceFile: sourceFile,
            Line: line,
            Column: column,
            State: c.State,
            Message: !collectProofEvidence
                && string.Equals(c.Message, evidenceMessage, System.StringComparison.Ordinal)
                    ? null
                    : c.Message,
            TargetFunction: c.TargetFunction,
            Reason: c.Reason,
            ProofEvidence: collectProofEvidence ? c.ProofEvidence : null);
    }
}
