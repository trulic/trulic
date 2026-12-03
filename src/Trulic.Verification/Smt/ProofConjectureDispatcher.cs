using System.Collections.Generic;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Coverage;
using Trulic.Verification.VerificationPolicy;
using RuntimeClaimKind = Trulic.Runtime.Verification.ClaimKind;

namespace Trulic.Verification.Smt;

/// <summary>
/// Walks a set of parsed modules, dispatches every <c>verify … forall</c>
/// claim through the SMT discharge engine and, when Z3 refuses it, through the
/// randomised sampler, and returns one <see cref="VerificationResult"/> per
/// attached claim. The output set is appended to the manifest-derived results in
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
    /// Derive a seed for the sampler that is stable across runs
    /// of the same source. ADR-0002 calls for a seed derived from the
    /// claim's cache key; until <c>logicHash</c> ships (a follow-up tracked alongside #207),
    /// we hash the module + function + block name with FNV-1a, which gives
    /// us reproducibility per source location.
    /// </summary>
    private static bool HasForallBlocks(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl { ForallBlocks.Count: > 0 }:
                case UnionDecl { Transitions.ForallBlocks.Count: > 0 }:
                case ShapeDecl { Transitions.ForallBlocks.Count: > 0 }:
                case EntityDecl { Transitions.ForallBlocks.Count: > 0 }:
                    return true;
            }
        }
        return false;
    }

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
        IReadOnlyList<Diagnostic> Diagnostics)
    {
        /// <summary>The claims the run did not discharge, because their function's rows failed (Q48).</summary>
        public IReadOnlyList<SkippedClaim> Skipped { get; init; } = [];

        /// <summary>
        /// <see cref="Diagnostics"/>, each with the module of its claim, so
        /// that the build prints the claim's file beside its position.
        /// </summary>
        public IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics { get; init; } = [];

        /// <summary>
        /// The body outcomes each claim credits, keyed
        /// <c>TargetFunction::EntryName</c>: for a proven claim, those its
        /// domain reaches (<see cref="OutcomeReachability.ReachedByClaim"/>).
        /// A claim that credits nothing has no entry; an empty list credits
        /// the body's lines and no decision outcome.
        /// </summary>
        public IReadOnlyDictionary<string, IReadOnlyList<OutcomeKey>> ClaimOutcomes { get; init; } =
            new Dictionary<string, IReadOnlyList<OutcomeKey>>();
    }

    /// <summary>
    /// Discharge every <c>verify … forall</c> claim in the module set.
    /// <para>
    /// When <paramref name="targetHashes"/> is supplied (the transitive Logic
    /// Hash per target, from <see cref="LogicHasher.ComputeTargetHashes"/>),
    /// each claim's cache key combines the function's Logic Hash, the
    /// declarations the claim references, and the block content hash; the
    /// sampler seeds from that full key so sampling is reproducible
    /// per claim key (ADR-0002). When a non-null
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
    /// forall-claim diagnostics.
    /// </para>
    /// <para><paramref name="collectProofEvidence"/> requests a separate
    /// evidence solve only after a proof has verified.</para>
    /// <para><paramref name="skipTargets"/> names functions (<c>Module.Function</c>)
    /// whose claims are not discharged and are reported in
    /// <see cref="Output.Skipped"/> instead.</para>
    /// </summary>
    public static Output Run(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        ProofCache? cache = null,
        IReadOnlyDictionary<string, ulong>? targetHashes = null,
        IReadOnlySet<string>? limitToModules = null,
        bool collectProofEvidence = false,
        int maxParallelSmt = 1,
        IReadOnlySet<string>? skipTargets = null,
        CancellationToken cancellationToken = default)
        => RunCore(
            modules, modulePaths, cache, targetHashes, limitToModules,
            collectProofEvidence, verifiedProofQuerySink: null, maxParallelSmt, skipTargets, cancellationToken);

    internal static Output RunWithProofQueries(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        ProofCache? cache,
        IReadOnlyDictionary<string, ulong>? targetHashes,
        bool collectProofEvidence,
        Action<VerifiedProofQuery> verifiedProofQuerySink,
        int maxParallelSmt = 1,
        IReadOnlySet<string>? skipTargets = null,
        CancellationToken cancellationToken = default)
        => RunCore(
            modules, modulePaths, cache, targetHashes, limitToModules: null,
            collectProofEvidence, verifiedProofQuerySink, maxParallelSmt, skipTargets, cancellationToken);

    private static Output RunCore(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        ProofCache? cache,
        IReadOnlyDictionary<string, ulong>? targetHashes,
        IReadOnlySet<string>? limitToModules,
        bool collectProofEvidence,
        Action<VerifiedProofQuery>? verifiedProofQuerySink,
        int maxParallelSmt,
        IReadOnlySet<string>? skipTargets,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxParallelSmt, 1);
        var anyForall = false;
        for (int i = 0; i < modules.Count; i++)
        {
            if ((limitToModules is null || limitToModules.Contains(modules[i].Name)) && HasForallBlocks(modules[i]))
            {
                anyForall = true;
                break;
            }
        }
        if (!anyForall)
        {
            if (cache is not null)
            {
                var empty = new HashSet<ulong>(0);
                for (int i = 0; i < modules.Count; i++)
                {
                    if (limitToModules is null || limitToModules.Contains(modules[i].Name))
                        cache.ReconcileModule(modules[i].Name, empty);
                }
            }
            return new Output([], []);
        }

        var skipped = new List<SkippedClaim>();
        using var executionCancellation = SolverBounds.UseExecutionCancellation(cancellationToken);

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

        // Walk sequentially: cache reads, analysis, and claim-key collection
        // stay on the coordinating thread (ProofCache is not thread-safe).
        // Misses discharge in parallel into pre-ordered slots; write-back and
        // ReconcileModule stay sequential. See SmtWorkSchedulerTests and
        // ProofConjectureDispatcherParallelTests.
        var work = new List<ClaimWork>();
        var moduleKeys = new List<(string Name, HashSet<ulong> Keys)>();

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
            if (!HasForallBlocks(modules[i]))
            {
                moduleKeys.Add((modules[i].Name, new HashSet<ulong>(0)));
                continue;
            }
            // Lower UFCS calls before walking. The encoder / interpreter
            // only handle direct call targets (`IdentifierExpr` /
            // `QualifiedIdentifierExpr`); any `x.Foo(y)` form in a proof
            // body, conjecture body, function body, or shape check would
            // otherwise surface as Unverified even though codegen treats
            // it as a plain call. Using the same `UfcsRewriter` the
            // codegen path runs keeps property-tier semantics in lockstep
            // with what the runtime executes.
            // Normalize the subject keyword `it` (ADR-0012) to concrete
            // same-module calls before walking, so a forall row like
            // `it(a, b) == it(b, a)` discharges — the encoder and sampler both
            // inline a same-module call. Lowering runs BEFORE UFCS so a member
            // call on the subject (`it(x).Normalize()`) has a concrete receiver
            // when UFCS resolves it; the discharge tiers see only plain calls,
            // never `it`. The normalization is ProofClaimKeys' so the claim
            // key is computed over one lowering, against the import closure.
            var module = ProofClaimKeys.Normalize(modules, i, calleeEmits);
            var sourceFile = modulePaths[i];

            // Build per-module lookups once; every forall in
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

            // A transitions block's claims (#744) are answered through the
            // hidden function of the transition each is about, built here over
            // the normalized tree and never added to the module.
            var transitionClaims = new Dictionary<ForallBlock, TransitionClaimFunctions.Claim>(
                ReferenceEqualityComparer.Instance);
            foreach (var claim in TransitionClaimFunctions.Build(module, analysis))
                transitionClaims[claim.Source] = claim;

            foreach (var decl in module.Declarations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IEnumerable<(string Owner, ForallBlock Source, FunctionDecl? Fn, ForallBlock? Block, string? Refusal)> claims =
                    decl switch
                    {
                        FunctionDecl fn => fn.ForallBlocks.Select(b => (fn.Name, b, (FunctionDecl?)fn, (ForallBlock?)b, (string?)null)),
                        _ => TransitionClaims.Blocks(module)
                            .Where(t => ReferenceEquals(t.Declaration, decl))
                            .SelectMany(t => t.Transitions.ForallBlocks)
                            .Select(b => transitionClaims[b])
                            .Select(c => (c.Host, c.Source, c.Function, c.Block, c.Refusal)),
                    };

                foreach (var (owner, source, claimFn, claimBlock, refusal) in claims)
                {
                    // Observe cancellation between individual claims, not only
                    // between functions/modules (#425): in the LSP edit lane a
                    // function with many claims would otherwise keep discharging
                    // (cold SMT calls are slow) for the rest of its claims after
                    // the user has already edited again.
                    cancellationToken.ThrowIfCancellationRequested();
                    // The descriptor the manifest emits for this claim must
                    // carry the same name, so both sides ask the one owner
                    // (ADR-0024). A transitions block's claim is named and
                    // grouped under its host, as the block's verify rows are.
                    var entryName = VerifyEntryNaming.ClaimEntryName(
                        RuntimeClaimKind.Forall, owner, source.Name);
                    var targetFunction = $"{module.Name}.{owner}";
                    var claimKey = ClaimKey(module.Name, owner, source);
                    moduleClaimKeys.Add(claimKey);
                    if (skipTargets?.Contains(targetFunction) == true)
                    {
                        skipped.Add(new SkippedClaim(
                            entryName, targetFunction, RuntimeClaimKind.Forall, sourceFile,
                            source.Location.Line, source.Location.Column));
                        continue;
                    }

                    CachedClaim? hit = null;
                    if (verifiedProofQuerySink is null
                        && cache is not null
                        && cache.TryGetClaim(module.Name, claimKey, out var cached)
                        && (!collectProofEvidence
                            || cached.SampledCases is not null
                            || (cached.ProofEvidence is not null
                                && cached.ProofEvidenceLocationFingerprint == evidenceLocationFingerprint)))
                    {
                        hit = cached;
                    }

                    var capturedModule = module;
                    var capturedFn = claimFn;
                    var capturedBlock = claimBlock;
                    var capturedSource = source;
                    var seed = targetHashes is not null
                        ? claimKey
                        : SeedFor(module.Name, owner, source.Name);
                    Func<ClaimSlot> discharge = capturedFn is null || capturedBlock is null
                        ? () => new ClaimSlot(
                            new VerificationResult(
                                EntryName: entryName,
                                SourceFile: sourceFile,
                                Line: capturedSource.Location.Line,
                                Column: capturedSource.Location.Column,
                                State: VerificationState.Refused,
                                Message: $"refused by the proof tier: {refusal}",
                                TargetFunction: targetFunction,
                                Reason: VerificationFailureReason.RefusedOperator),
                            capturedSource.Name, VerifiedProofQuery: null, WasMiss: true)
                        : () => DischargeForall(
                            capturedBlock, capturedFn, capturedModule, analysis, externTaint,
                            collectProofEvidence, verifiedProofQuerySink is not null, seed,
                            entryName, sourceFile, targetFunction);
                    work.Add(new ClaimWork(
                        capturedFn,
                        capturedModule.Name,
                        claimKey,
                        capturedSource.Name,
                        owner,
                        sourceFile,
                        capturedSource.Location.Line,
                        capturedSource.Location.Column,
                        entryName,
                        targetFunction,
                        hit,
                        hit is not null ? null : discharge));
                }
            }

            moduleKeys.Add((module.Name, moduleClaimKeys));
        }

        var slots = new ClaimSlot[work.Count];
        var missIndices = new List<int>();
        for (var i = 0; i < work.Count; i++)
        {
            if (work[i].Hit is { } hit)
            {
                slots[i] = new ClaimSlot(
                    FromCache(hit, work[i].SourceFile, work[i].Line, work[i].Column, collectProofEvidence),
                    hit.BlockName,
                    VerifiedProofQuery: null,
                    WasMiss: false,
                    Reached: FromCache(hit.ReachedOutcomes, work[i].Function));
            }
            else
            {
                missIndices.Add(i);
            }
        }

        SmtWorkScheduler.For(missIndices.Count, maxParallelSmt, mi =>
        {
            var i = missIndices[mi];
            slots[i] = work[i].Discharge!();
        }, cancellationToken);

        var results = new List<VerificationResult>(work.Count);
        var diagnostics = new List<Diagnostic>();
        var moduleDiagnostics = new List<ModuleDiagnostic>();
        var claimOutcomes = new Dictionary<string, IReadOnlyList<OutcomeKey>>(StringComparer.Ordinal);
        for (var i = 0; i < work.Count; i++)
        {
            var slot = slots[i];
            var claim = work[i];
            if (slot.WasMiss && slot.Cacheable && IsCacheable(slot.Result.State))
            {
                cache?.PutClaim(
                    claim.ModuleName,
                    claim.ClaimKey,
                    ToCache(slot.Result, slot.BlockName, evidenceLocationFingerprint)
                        with { ReachedOutcomes = ToCache(slot.Reached, claim.Function) });
            }
            if (slot.Reached is { } reached)
                claimOutcomes[VerifyRun.ClaimKey(claim.TargetFunction, claim.EntryName)] = reached;

            if (slot.VerifiedProofQuery is not null)
            {
                verifiedProofQuerySink!(new VerifiedProofQuery(
                    claim.ModuleName, claim.FunctionName, claim.LiveBlockName,
                    claim.ClaimKey, slot.VerifiedProofQuery));
            }

            results.Add(slot.Result);
            var diag = DiagnosticFor(slot.Result, slot.BlockName);
            if (diag is not null)
            {
                diagnostics.Add(diag);
                moduleDiagnostics.Add(new ModuleDiagnostic(claim.ModuleName, diag));
            }
        }

        // Reconcile each walked module against the claims that actually exist
        // now (#427). Scoped to walked modules, so a `limitToModules` subset
        // never prunes an unrelated module whose claims this run did not
        // enumerate.
        foreach (var (name, keys) in moduleKeys)
            cache?.ReconcileModule(name, keys);

        return new Output(results, diagnostics) { Skipped = skipped, ClaimOutcomes = claimOutcomes, ModuleDiagnostics = moduleDiagnostics };
    }

    // The cache names an outcome by its decision's place in the body, not by
    // its line, because a hit can land on a body whose lines moved.
    private static IReadOnlyList<CachedOutcome>? ToCache(IReadOnlyList<OutcomeKey>? reached, FunctionDecl? fn)
    {
        if (reached is null || fn is null) return null;
        var sites = DecisionSites.Of(fn);
        return [.. reached.Select(k => (Index: sites.IndexOf(k), k))
            .Where(p => p.Index is not null)
            .Select(p => new CachedOutcome(p.Index!.Value, p.k.Kind, p.k.OutcomeId))];
    }

    private static IReadOnlyList<OutcomeKey>? FromCache(IReadOnlyList<CachedOutcome>? reached, FunctionDecl? fn)
    {
        if (reached is null || fn is null) return null;
        var sites = DecisionSites.Of(fn);
        return [.. reached
            .Select(c => (Cached: c, Key: sites.KeyAt(c.Decision, c.OutcomeId)))
            .Where(p => p.Key is { } key && key.Kind == p.Cached.Kind)
            .Select(p => p.Key!.Value)];
    }

    private readonly record struct ClaimWork(
        FunctionDecl? Function,
        string ModuleName,
        ulong ClaimKey,
        string LiveBlockName,
        string FunctionName,
        string SourceFile,
        int Line,
        int Column,
        string EntryName,
        string TargetFunction,
        CachedClaim? Hit,
        Func<ClaimSlot>? Discharge);

    private readonly record struct ClaimSlot(
        VerificationResult Result,
        string BlockName,
        string? VerifiedProofQuery,
        bool WasMiss,
        IReadOnlyList<OutcomeKey>? Reached = null,
        bool Cacheable = true);

    /// <summary>
    /// One forall claim: Z3 first; when Z3 refuses, the sampler answers
    /// instead and the row records how many cases it ran
    /// (<see cref="VerificationResult.SampledCases"/>). Every other Z3 outcome
    /// is the claim's answer.
    /// </summary>
    private static ClaimSlot DischargeForall(
        ForallBlock block,
        FunctionDecl fn,
        ModuleDecl module,
        ModuleAnalysis analysis,
        ExternTaintAnalyzer externTaint,
        bool collectProofEvidence,
        bool captureQuery,
        ulong seed,
        string entryName,
        string sourceFile,
        string targetFunction)
    {
        string? verifiedProofQuery = null;
        var dischargeResult = ProofDischargeEngine.Discharge(
            block, fn, module, analysis, externTaint, collectProofEvidence,
            captureQuery ? query => verifiedProofQuery = query : null);

        if (dischargeResult.Outcome == ProofDischargeEngine.Outcome.Refused)
        {
            // A sampled claim that holds credits the outcomes its samples ran
            // (#1276); one that fails or does not answer credits nothing.
            var (sampled, taken) = SampleAfterRefusal(block, fn, module, analysis, seed, dischargeResult,
                entryName, sourceFile, targetFunction);
            return new ClaimSlot(
                sampled, block.Name, VerifiedProofQuery: null, WasMiss: true,
                sampled.State == VerificationState.Verified ? taken : null);
        }

        var state = MapProofOutcome(dischargeResult.Outcome);
        var reason = dischargeResult.Outcome == ProofDischargeEngine.Outcome.ExternTainted
            ? VerificationFailureReason.ExternTaint
            : dischargeResult.Reason;
        var evidenceMessage = ProofEvidenceFormatter.HasReportableEvidence(dischargeResult.ProofEvidence)
            ? ProofEvidenceFormatter.Format(block.Name, targetFunction, dischargeResult.ProofEvidence!)
            : null;
        var message = dischargeResult.Detail ?? evidenceMessage;
        var witness = dischargeResult.Witness;

        // The run checks every answer Z3 gave (#1049).
        CrossCheck? crossCheck = dischargeResult.CrossCheck;
        // A domain query Z3 could not finish under load is not frozen into
        // the cache, as an Unverified claim is not (#392): a later run asks
        // again, and may find the domain empty (TRULIC3025).
        var cacheable = true;
        VerificationFailureReason? crossCheckLoss = null;
        if (dischargeResult.Outcome == ProofDischargeEngine.Outcome.Failed)
        {
            if (crossCheck is null)
                (crossCheck, crossCheckLoss) = ClaimCrossCheck.ReplayCounterexample(block, fn, analysis, witness);
        }
        else if (dischargeResult.Outcome == ProofDischargeEngine.Outcome.Verified)
        {
            var (check, sample) = ClaimCrossCheck.SampleProof(block, fn, module, analysis, seed);
            var unevaluatedPatternClaim = sample.Outcome == ConjectureSampler.Outcome.Unverified
                && block.Assertions.Any(assertion => assertion.Expected.PatternItems is { Count: > 0 });
            if (sample.Reason == VerificationFailureReason.OperationalResourceFailure)
            {
                crossCheckLoss = sample.Reason;
                crossCheck = check;
            }
            else if (unevaluatedPatternClaim
                || sample.Declined is ConjectureSampler.Decline.NoSampleReached or ConjectureSampler.Decline.BindingDomain)
            {
                var domain = ProofDischargeEngine.FindDomainInput(block, fn, module, analysis);
                (crossCheck, crossCheckLoss) = unevaluatedPatternClaim && domain.Answer == ProofDischargeEngine.DomainAnswer.Input
                    ? (check, null)
                    : ClaimCrossCheck.CheckDomain(block, fn, analysis, domain, sample.Detail);
            }
            else
            {
                crossCheck = check;
            }
        }
        if (crossCheckLoss is not null)
        {
            state = VerificationStatePolicy.FromPolicy(state.ToPolicy().StateAfterResourceLoss(true));
            reason = crossCheckLoss;
            message = crossCheck!.Detail;
            witness = null;
            cacheable = false;
            verifiedProofQuery = null;
        }
        if (crossCheck?.Kind == CrossCheckKind.Disputed)
        {
            // A disputed answer is the toolchain's: a counterexample that
            // holds leaves the claim unanswered, and a proof the run
            // falsifies fails. Neither Z3's text nor its witness is shown.
            state = dischargeResult.Outcome == ProofDischargeEngine.Outcome.Verified
                ? VerificationState.Failed
                : VerificationState.Unverified;
            reason = VerificationFailureReason.ToolchainDisagreement;
            message = crossCheck.Detail;
            witness = null;
        }

        var result = new VerificationResult(
            EntryName: entryName,
            SourceFile: sourceFile,
            Line: block.Location.Line,
            Column: block.Location.Column,
            State: state,
            Message: message,
            TargetFunction: targetFunction,
            Reason: reason,
            Witness: witness,
            ProofEvidence: state == VerificationState.Verified ? dischargeResult.ProofEvidence : null,
            CrossCheck: crossCheck);
        // A proof credits the outcomes its domain reaches (#1276); a failed
        // one credits nothing, its counterexample is a missing row.
        IReadOnlyList<OutcomeKey>? reached = null;
        if (state == VerificationState.Verified)
        {
            try { reached = OutcomeReachability.ReachedByClaim(block, fn, module, analysis); }
            catch (EncoderResourceException exception)
            {
                reached = null;
                cacheable = false;
                result = result with
                {
                    Reason = VerificationFailureReason.OperationalResourceFailure,
                    Message = $"the proof holds, and the outcome query stopped, so the claim credits no outcome: {exception.Message}",
                };
            }
        }
        return new ClaimSlot(result, block.Name, verifiedProofQuery, WasMiss: true, reached, cacheable);
    }

    /// <summary>
    /// The sampled answer to a claim Z3 refused (#922). The sampler can only
    /// add evidence (<c>VerificationPolicy.SampledForallState</c>): a held
    /// sample makes the claim Verified with its case count, and a
    /// counterexample makes it Failed. When the sampler refuses or cannot
    /// finish, Z3's refusal stands: the row is Refused with Z3's reason, and
    /// the message names both tiers' words. A held claim keeps the Z3 reason
    /// too, because that is why it is not proven.
    /// </summary>
    private static (VerificationResult Result, IReadOnlyList<OutcomeKey>? Taken) SampleAfterRefusal(
        ForallBlock block,
        FunctionDecl fn,
        ModuleDecl module,
        ModuleAnalysis analysis,
        ulong seed,
        ProofDischargeEngine.Result refusal,
        string entryName,
        string sourceFile,
        string targetFunction)
    {
        var sampleResult = ConjectureSampler.Sample(block, fn, module, analysis, seed);
        var sampled = MapConjectureOutcome(sampleResult.Outcome);
        var state = VerificationStatePolicy.FromPolicy(sampled.ToPolicy().SampledForallState()
            .StateAfterResourceLoss(sampleResult.Reason == VerificationFailureReason.OperationalResourceFailure));
        var (message, reason) = state switch
        {
            // The sampler met a defect Z3 named but the run did not meet at
            // Z3's input; the failure keeps Z3's words beside its own.
            VerificationState.Failed when refusal.Reason == VerificationFailureReason.DefectFreedomUnproven => (
                $"{sampleResult.Detail}{Z3RefusalMarker}{refusal.Detail})",
                ConjectureReason(sampleResult.Outcome, sampleResult.Declined)),
            VerificationState.Failed => (
                sampleResult.Detail,
                ConjectureReason(sampleResult.Outcome, sampleResult.Declined)),
            VerificationState.Verified => (
                $"{sampleResult.Detail}{Z3RefusalMarker}{refusal.Detail})",
                refusal.Reason),
            _ => (
                $"{refusal.Detail}; the sampler did not answer either: {sampleResult.Detail}",
                refusal.Reason),
        };
        return (new VerificationResult(
            EntryName: entryName,
            SourceFile: sourceFile,
            Line: block.Location.Line,
            Column: block.Location.Column,
            State: state,
            Message: message,
            TargetFunction: targetFunction,
            Reason: sampleResult.Reason ?? reason,
            SampledCases: sampleResult.CasesRun), state == VerificationState.Verified ? sampleResult.Taken : null);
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
    /// The <see cref="VerificationFailureReason"/> a sampled conjecture reports,
    /// or null when it verified.
    /// </summary>
    /// <remarks>
    /// <para>The result shape promises a reason on every non-<c>Verified</c>
    /// claim, and this row carried none until #897 read the census. The sampler
    /// is a different tier from the SMT encoder, so each outcome is mapped to
    /// the member that says what the SAMPLER did.</para>
    /// <para><c>Failed</c> is a counter-example, which is the claim disproven.
    /// <c>Unverified</c> is the interpreter meeting a construct it has no case
    /// for, which is a discharge path deferred rather than a claim decided.</para>
    /// <para><c>Refused</c> is FOUR declines, and one answer for all four would
    /// reproduce the defect this change fixes. Two of them are the very families
    /// the reason vocabulary separates: an <c>extern</c> target is the boundary
    /// a proof reports as extern taint, and a body-less target is a body the
    /// tier cannot read. The other two reach no verdict at all — a binding no
    /// generator covers, and a run where no sample reached the assertions — so
    /// they report a deferred discharge rather than a construct refused. The
    /// sampler names which one it hit, exactly as the refusal predicate names
    /// its kind.</para>
    /// <para>None of the three steers a diagnostic: only <c>ExternTaint</c>,
    /// <c>TimeoutInDischarge</c> and <c>DefectFreedomUnproven</c> reach
    /// <c>DiagnosticFor</c>, so TRULIC3008 and TRULIC3007 answer here exactly
    /// as they did.</para>
    /// </remarks>
    internal static VerificationFailureReason? ConjectureReason(
        ConjectureSampler.Outcome outcome, ConjectureSampler.Decline? declined) => outcome switch
    {
        ConjectureSampler.Outcome.Verified => null,
        ConjectureSampler.Outcome.Failed => VerificationFailureReason.ProofDisproven,
        ConjectureSampler.Outcome.Unverified => VerificationFailureReason.DischargeDeferred,
        ConjectureSampler.Outcome.Refused => declined switch
        {
            ConjectureSampler.Decline.ExternTarget => VerificationFailureReason.ExternTaint,
            ConjectureSampler.Decline.BodylessTarget => VerificationFailureReason.OutOfModuleCall,
            ConjectureSampler.Decline.BindingDomain => VerificationFailureReason.DischargeDeferred,
            ConjectureSampler.Decline.NoSampleReached => VerificationFailureReason.DischargeDeferred,
            // A refusal that names no decline is a site that forgot to, and a
            // silent default would put it back in one bucket.
            _ => throw new System.ArgumentOutOfRangeException(
                nameof(declined), declined, "a refused sampling names no decline"),
        },
        _ => throw new System.ArgumentOutOfRangeException(
            nameof(outcome), outcome, "unmapped conjecture-sampling outcome"),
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
    /// Joins the sampler's detail to Z3's refusal in a sampled row's message.
    /// <see cref="DiagnosticFor"/> splits on it, so the two stay one spelling.
    /// </summary>
    internal const string Z3RefusalMarker = " (Z3 refused to prove it: ";

    // The sampled message closes the marker's parenthesis once. Z3's own
    // detail may end in one too, `(ADR-0009)`, so exactly one is removed.
    private static string RefusalOf(string tail) =>
        tail.EndsWith(')') ? tail[..^1] : tail;

    /// <summary>
    /// Build the TRULIC3006/3007/3008 diagnostic for a forall row Z3 did not
    /// prove. Derived from the result alone so a cache hit and a
    /// fresh discharge of the same claim emit identical diagnostics. Verified
    /// and Failed rows stay result-only — Verified is a non-event, and Failed
    /// counter-examples render through the result-failure path.
    /// </summary>
    internal static Diagnostic? DiagnosticFor(VerificationResult r, string blockName)
    {
        // A sampled row keeps the sampler's detail in its message; its domain
        // notes print once, on the result row, so the warning names only why
        // Z3 refused and how many cases held.
        // Which code (if any) at which severity is the policy's decision
        // (VerificationPolicy.trulic, DiagnosticFor); the message wording per
        // selected code stays presentation-side here.
        var choice = VerificationStatePolicy.ClaimKindOf(r).DiagnosticFor(
            r.State.ToPolicy(),
            r.Reason == VerificationFailureReason.ExternTaint,
            r.Reason == VerificationFailureReason.TimeoutInDischarge,
            r.Reason == VerificationFailureReason.DefectFreedomUnproven,
            ProofEvidenceFormatter.HasReportableEvidence(r.ProofEvidence),
            r.SampledCases is not null,
            CrossCheckFindingOf(r));
        if (choice is not VerificationPolicy.DiagnosticChoice.Variants.Emit emit)
            return null;

        if (emit.Code == DiagnosticCodes.ProofAssumptionEvidence)
        {
            return new Diagnostic(
                emit.Code,
                r.Message ?? $"Forall claim '{blockName}' has unsat-core assumption evidence",
                VerificationDischargePolicy.FromPolicy(emit.Severity),
                new SourceLocation(r.Line, r.Column));
        }
        if (emit.Code == DiagnosticCodes.EmptyClaimDomain)
        {
            return new Diagnostic(
                emit.Code,
                $"Forall claim '{blockName}' {EmptyDomainText(r)}",
                VerificationDischargePolicy.FromPolicy(emit.Severity),
                new SourceLocation(r.Line, r.Column));
        }
        if (emit.Code == DiagnosticCodes.ToolchainDisagreement)
        {
            return new Diagnostic(
                emit.Code,
                $"Forall claim '{blockName}' {DisagreementText(r)}",
                VerificationDischargePolicy.FromPolicy(emit.Severity),
                new SourceLocation(r.Line, r.Column));
        }
        var verb = emit.Code switch
        {
            // Extern taint is reported distinctly: a permanent can't-ever,
            // pointing the author at verify rows.
            DiagnosticCodes.ProofTaintedByExtern => "cannot be proven",
            DiagnosticCodes.ProofUndischarged => "undischarged",
            // A transient resource/time abort, not a can't-decide (#482).
            DiagnosticCodes.ProofDischargeTimedOut => "timed out",
            DiagnosticCodes.ForallSamplingRefused => "refused",
            // Z3 refused and the sampler held: a refusal still warns.
            _ => "is sampled, not proven",
        };
        var detail = r.State == VerificationState.Verified
            && r.SampledCases is { } cases
            && r.Message is { } message
            && message.IndexOf(Z3RefusalMarker, StringComparison.Ordinal) is var at and >= 0
                ? $"Z3 refused to prove it: {RefusalOf(message[(at + Z3RefusalMarker.Length)..])}; it held on {cases} sampled case(s)"
                : r.Message;
        return new Diagnostic(
            emit.Code,
            $"Forall claim '{blockName}' on `{r.TargetFunction}` {verb}: {detail}",
            VerificationDischargePolicy.FromPolicy(emit.Severity),
            new SourceLocation(r.Line, r.Column));
    }

    /// <summary>What the run's check of Z3's answer found, as the diagnostic
    /// policy reads it (#1049).</summary>
    internal static VerificationPolicy.CrossCheckFinding CrossCheckFindingOf(VerificationResult r) => r.CrossCheck?.Kind switch
    {
        CrossCheckKind.Disputed => VerificationPolicy.CrossCheckFinding.Disputed,
        CrossCheckKind.EmptyDomain => VerificationPolicy.CrossCheckFinding.EmptyDomain,
        _ => VerificationPolicy.CrossCheckFinding.NoFinding,
    };

    /// <summary>The TRULIC3025 message after the claim's name, shared with the
    /// editor's Problems panel.</summary>
    internal static string EmptyDomainText(VerificationResult r) =>
        $"on `{r.TargetFunction}` holds vacuously: {r.CrossCheck?.Detail}. "
        + "Widen the `where` clause or the checks so that some input reaches a row";

    /// <summary>The TRULIC3024 message after the claim's name, shared with the
    /// editor's Problems panel.</summary>
    internal static string DisagreementText(VerificationResult r) =>
        $"on `{r.TargetFunction}`: Z3 and the run disagree, so the toolchain is wrong here: "
        + $"{r.CrossCheck?.Detail}. Report it with this claim; trulic.json cannot lower it";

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
            r.ProofEvidence, evidenceLocationFingerprint, r.SampledCases, CrossCheck: r.CrossCheck);

    // The location comes from the live AST, not the cached claim: the cache
    // key is location-independent (the Logic Hash strips locations), so a hit
    // can occur on a block whose lines moved since the entry was written. The
    // cached location is retained for a reader of the cache with no live AST
    // to consult.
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
            ProofEvidence: collectProofEvidence ? c.ProofEvidence : null,
            SampledCases: c.SampledCases,
            CrossCheck: c.CrossCheck);
    }
}
