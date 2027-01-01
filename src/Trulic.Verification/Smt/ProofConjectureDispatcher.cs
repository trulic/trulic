using System.Collections.Generic;
using System.Threading;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Coverage;
using Trulic.Verification.VerificationPolicy;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using RuntimeClaimKind = Trulic.Runtime.Internal.Verification.ClaimKind;
using Trulic.Verification.ProofPolicy;

namespace Trulic.Verification.Smt;

public static class ProofConjectureDispatcher
{
    private static bool HasForallBlocks(BoundModule module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl { Forall.Length: > 0 }:
                case BoundUnionDecl { Transitions.Forall.Length: > 0 }:
                case BoundRecordDecl { Transitions.Forall.Length: > 0 }:
                    return true;
            }
        }
        return false;
    }

    private static (bool OwnForall, bool DecoratingForall) ScanForallSyntax(ParsedModule module)
    {
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            return (false, false);
        var own = false;
        var decorating = false;
        foreach (var decl in syntax.Declarations)
        {
            switch (decl)
            {
                case FunctionDeclarationSyntax { ForallBlocks.Count: > 0 }:
                case UnionDeclarationSyntax { Transitions.ForallBlocks.Count: > 0 }:
                    own = true;
                    break;
                case RecordDeclarationSyntax { Transitions: { ForallBlocks.Count: > 0 } transitions }:
                    own = true;
                    if (transitions.TargetField is not null)
                        decorating = true;
                    break;
            }
        }
        return (own, decorating);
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

    public readonly record struct Output(
        IReadOnlyList<VerificationResult> Results,
        IReadOnlyList<Diagnostic> Diagnostics)
    {
        public IReadOnlyList<SkippedClaim> Skipped { get; init; } = [];

        public IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics { get; init; } = [];

        public IReadOnlyDictionary<string, IReadOnlyList<OutcomeKey>> ClaimOutcomes { get; init; } =
            new Dictionary<string, IReadOnlyList<OutcomeKey>>();
    }

    public static Output Run(
        IReadOnlyList<ParsedModule> modules,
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
            collectProofEvidence, proofClaimSink: null, maxParallelSmt, skipTargets, cancellationToken);

    internal static Output Run(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        ProofCache? cache,
        IReadOnlyDictionary<string, ulong>? targetHashes,
        IReadOnlySet<string>? limitToModules,
        bool collectProofEvidence,
        int maxParallelSmt,
        IReadOnlySet<string>? skipTargets,
        ModuleAnalysisSet? precomputedAnalyses,
        IReadOnlyList<BoundModule>? preboundModules = null,
        CancellationToken cancellationToken = default)
        => RunCore(
            modules, modulePaths, cache, targetHashes, limitToModules,
            collectProofEvidence, proofClaimSink: null, maxParallelSmt, skipTargets, cancellationToken,
            precomputedAnalyses: precomputedAnalyses, preboundModules: preboundModules);

    internal static Output RunWithProofQueries(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        ProofCache? cache,
        IReadOnlyDictionary<string, ulong>? targetHashes,
        bool collectProofEvidence,
        Action<ProofExportClaim> proofClaimSink,
        int maxParallelSmt = 1,
        IReadOnlySet<string>? skipTargets = null,
        IReadOnlySet<string>? limitToModules = null,
        ModuleAnalysisSet? precomputedAnalyses = null,
        IReadOnlyList<BoundModule>? preboundModules = null,
        CancellationToken cancellationToken = default)
        => RunCore(
            modules, modulePaths, cache, targetHashes, limitToModules,
            collectProofEvidence, proofClaimSink, maxParallelSmt, skipTargets, cancellationToken,
            precomputedAnalyses: precomputedAnalyses, preboundModules: preboundModules);

    internal static Output RunSelected(IReadOnlyList<ParsedModule> modules, IReadOnlyList<string> modulePaths,
        ProofCache? cache, IReadOnlySet<string>? limitToModules, int maxParallelSmt, DecisionSelection selection,
        CancellationToken cancellationToken) =>
        RunCore(modules, modulePaths, cache, null, limitToModules, false, null, maxParallelSmt, null,
            cancellationToken, selection: selection);

    internal static Output RunForVariant(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        string moduleName,
        string targetName,
        IReadOnlySet<string>? verified,
        IReadOnlyDictionary<string, ulong>? targetHashes = null,
        CancellationToken cancellationToken = default)
        => RunCore(
            modules, modulePaths, cache: null, targetHashes,
            limitToModules: new HashSet<string>(StringComparer.Ordinal) { moduleName },
            collectProofEvidence: false, proofClaimSink: null, maxParallelSmt: 1,
            skipTargets: null, cancellationToken, variantTarget: $"{moduleName}.{targetName}", verified);

    private static Output RunCore(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        ProofCache? cache,
        IReadOnlyDictionary<string, ulong>? targetHashes,
        IReadOnlySet<string>? limitToModules,
        bool collectProofEvidence,
        Action<ProofExportClaim>? proofClaimSink,
        int maxParallelSmt,
        IReadOnlySet<string>? skipTargets,
        CancellationToken cancellationToken,
        string? variantTarget = null,
        IReadOnlySet<string>? verified = null, DecisionSelection? selection = null,
        ModuleAnalysisSet? precomputedAnalyses = null,
        IReadOnlyList<BoundModule>? preboundModules = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxParallelSmt, 1);

        var ownForall = new bool[modules.Count];
        var anyDecoratingForall = false;
        var anySyntaxForall = false;
        for (int i = 0; i < modules.Count; i++)
        {
            var (own, decorating) = ScanForallSyntax(modules[i]);
            ownForall[i] = own;
            if (decorating) anyDecoratingForall = true;
            if (own && (limitToModules is null || limitToModules.Contains(modules[i].Name)))
                anySyntaxForall = true;
        }

        if (!anySyntaxForall && !anyDecoratingForall)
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

        var analyses = precomputedAnalyses ?? ModuleAnalysisSet.Build(modules);
        IReadOnlyList<BoundModule>? resolvedBound = preboundModules is { Count: > 0 } && preboundModules.Count == modules.Count
            ? preboundModules
            : null;
        IReadOnlyList<BoundModule> GetAllBound() => resolvedBound ??= HirBinder.Bind(modules, analyses, static () => []);

        var moduleHasForall = new bool[modules.Count];
        var anyForall = false;
        if (!anyDecoratingForall)
        {
            for (int i = 0; i < modules.Count; i++)
            {
                if (ownForall[i] && (limitToModules is null || limitToModules.Contains(modules[i].Name)))
                {
                    moduleHasForall[i] = true;
                    anyForall = true;
                }
            }
        }
        else
        {
            var allBound = GetAllBound();
            for (int i = 0; i < allBound.Count; i++)
            {
                if ((limitToModules is null || limitToModules.Contains(modules[i].Name)) && HasForallBlocks(allBound[i]))
                {
                    moduleHasForall[i] = true;
                    anyForall = true;
                }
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

        if (cache is not null)
            targetHashes ??= LogicHasher.ComputeBoundTargetHashes(GetAllBound());

        var skipped = new List<SkippedClaim>();
        using var executionCancellation = SolverBounds.UseExecutionCancellation(cancellationToken);

        var locations = new Lazy<ulong>(() => EvidenceLocationFingerprint.Compute(GetAllBound()));

        var externTaint = ExternTaintAnalyzer.Analyze(modules);

        (ulong Key, ulong Seed) ClaimKey(string moduleName, BoundDecl declaration, string owner, BoundForall block)
        {
            if (declaration is BoundFunctionDecl function)
                return ProofClaimKeys.For(moduleName, function, block, targetHashes);
            if (declaration is BoundRecordDecl { Transitions: { } recordTransitions })
                return ProofClaimKeys.For(moduleName, owner, recordTransitions, block, targetHashes);
            if (declaration is BoundUnionDecl { Transitions: { } unionTransitions })
                return ProofClaimKeys.For(moduleName, owner, unionTransitions, block, targetHashes);
            var key = ProofClaimKeys.For(moduleName, owner, block, targetHashes);
            return (key, key);
        }

        var work = new List<ClaimWork>();
        var moduleKeys = new List<(string Name, HashSet<ulong> Keys)>();

        for (int i = 0; i < modules.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (limitToModules is not null && !limitToModules.Contains(modules[i].Name))
                continue;
            if (!moduleHasForall[i])
            {
                moduleKeys.Add((modules[i].Name, new HashSet<ulong>(0)));
                continue;
            }
            var hir = ProofClaimKeys.Bind(modules, i, analyses);
            var sourceFile = modulePaths[i];

            var moduleClaimKeys = new HashSet<ulong>();

            var transitionClaims = new Dictionary<BoundForall, TransitionClaimFunctions.Claim>(
                ReferenceEqualityComparer.Instance);
            foreach (var claim in TransitionClaimFunctions.Build(hir))
                transitionClaims[claim.Source] = claim;

            foreach (var decl in hir.Declarations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IEnumerable<(string Owner, BoundForall Source, BoundFunctionDecl? Fn, BoundForall? Block, string? Refusal)> claims =
                    decl switch
                    {
                        BoundFunctionDecl fn => fn.Forall.Select(b => (fn.Name, b, (BoundFunctionDecl?)fn, (BoundForall?)b, (string?)null)),
                        BoundRecordDecl { Transitions: { } transitions } => transitions.Forall
                            .Select(b => transitionClaims[b])
                            .Select(c => (c.Host, c.Source, c.Function, c.Block, c.Refusal)),
                        BoundUnionDecl { Transitions: { } transitions } => transitions.Forall
                            .Select(b => transitionClaims[b])
                            .Select(c => (c.Host, c.Source, c.Function, c.Block, c.Refusal)),
                        _ => [],
                    };

                foreach (var (owner, source, claimFn, claimBlock, refusal) in claims)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var targetFunction = $"{hir.Name}.{owner}";
                    if (variantTarget is not null && !string.Equals(targetFunction, variantTarget, StringComparison.Ordinal))
                        continue;
                    var entryName = VerifyEntryNaming.ClaimEntryName(
                        RuntimeClaimKind.Forall, owner, source.Name);
                    if (verified is not null && !verified.Contains(entryName)) continue;
                    var (claimKey, claimSeed) = ClaimKey(hir.Name, decl, owner, source);
                    moduleClaimKeys.Add(claimKey);
                    if (selection is not null && !selection.Includes(targetFunction, source.Location.Line, source.Location.Column)) continue;
                    if (skipTargets?.Contains(targetFunction) == true)
                    {
                        proofClaimSink?.Invoke(new ProofExportClaim(
                            hir.Name, owner, source.Name, claimKey, source.Location.Line, source.Location.Column,
                            new Compiler.Docs.ClaimResult.Skipped(), null));
                        skipped.Add(new SkippedClaim(
                            entryName, targetFunction, RuntimeClaimKind.Forall, sourceFile,
                            source.Location.Line, source.Location.Column));
                        continue;
                    }

                    CachedClaim? hit = null;
                    if (proofClaimSink is null
                        && cache is not null
                        && cache.TryGetClaim(hir.Name, claimKey, out var cached)
                        && (cached.SampledCases is null || cached.Sample?.Observations is not null ||
                            cached.Sample?.ReviewCounterexample is not null || !DecisionEvidence.Marked(source))
                        && (!collectProofEvidence || cached.SampledCases is not null || cached.ProofEvidence is not null)
                        && (cached.ProofEvidenceLocationFingerprint is not { } provedAt || provedAt == locations.Value))
                    {
                        hit = cached;
                    }

                    var capturedModuleName = hir.Name;
                    var capturedFn = claimFn;
                    var capturedBlock = claimBlock;
                    var capturedSource = source;
                    var seed = targetHashes is not null
                        ? claimSeed
                        : SeedFor(hir.Name, owner, source.Name);
                    Func<ClaimSlot> discharge = capturedFn is null || capturedBlock is null
                        ? () => new ClaimSlot(
                            new VerificationResult(
                                EntryName: entryName,
                                SourceFile: sourceFile,
                                Line: capturedSource.Location.Line,
                                Column: capturedSource.Location.Column,
                                State: VerificationState.Refused,
                                Message: $"neither Z3 nor the sampler reads the transition: {refusal}",
                                TargetFunction: targetFunction,
                                Reason: VerificationFailureReason.RefusedOperator,
                                SampledCases: 0,
                                ClaimKind: Trulic.Runtime.Internal.Verification.ClaimKind.Forall),
                            capturedSource.Name, VerifiedProofQuery: null, WasMiss: true)
                        : () => DischargeForall(
                            capturedBlock, capturedFn, hir, externTaint,
                            collectProofEvidence, proofClaimSink is not null, seed,
                            entryName, sourceFile, targetFunction, creditOutcomes: variantTarget is null);
                    work.Add(new ClaimWork(
                        capturedFn,
                        hir,
                        capturedModuleName,
                        claimKey,
                        capturedSource.Name,
                        owner,
                        sourceFile,
                        capturedSource.Location.Line,
                        capturedSource.Location.Column,
                        capturedSource.Where?.Location,
                        entryName,
                        targetFunction,
                        hit,
                        hit is not null ? null : discharge));
                }
            }

            moduleKeys.Add((hir.Name, moduleClaimKeys));
        }

        var slots = new ClaimSlot[work.Count];
        var missIndices = new List<int>();
        for (var i = 0; i < work.Count; i++)
        {
            if (work[i].Hit is { } hit)
            {
                VerificationWork.Current.Value?.Count("claimHit");
                slots[i] = new ClaimSlot(
                    FromCache(hit, work[i].SourceFile, work[i].Line, work[i].Column, work[i].Filter, collectProofEvidence),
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

        if (variantTarget is not null)
        {
            // A variant has no claim cache. Only the first flip can change its classification.
            for (var i = 0; i < work.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                slots[i] = work[i].Discharge!();
                if (!Mutation.MutationOutcomePolicy.ProofFlipDistinguishes(slots[i].Result.State)) continue;
                work.RemoveRange(i + 1, work.Count - i - 1);
                break;
            }
        }
        else
        {
            SmtWorkScheduler.For(missIndices.Count, maxParallelSmt, mi =>
            {
                var i = missIndices[mi];
                slots[i] = work[i].Discharge!();
            }, cancellationToken);
        }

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
                    ToCache(slot.Result, slot.BlockName, QuotesALine(slot.Result) ? locations.Value : null)
                        with { ReachedOutcomes = ToCache(slot.Reached, claim.Function) });
            }
            if (slot.Reached is { } reached)
                claimOutcomes[VerifyRun.ClaimKey(claim.TargetFunction, claim.EntryName)] = reached;

            proofClaimSink?.Invoke(new ProofExportClaim(
                claim.ModuleName, claim.FunctionName, claim.LiveBlockName, claim.ClaimKey, claim.Line, claim.Column,
                DocClaimStatusMap.ForallResult(slot.Result.State, slot.Result.SampledCases),
                VerificationStatePolicy.IsProven(slot.Result) ? slot.VerifiedProofQuery : null));

            results.Add(slot.Result);
            var diag = DiagnosticFor(slot.Result, slot.BlockName);
            if (diag is not null)
            {
                diagnostics.Add(diag);
                moduleDiagnostics.Add(new VerificationDiagnostic(claim.ModuleName, diag, slot.Result.TargetFunction, slot.Result));
            }
        }

        foreach (var (name, keys) in moduleKeys)
            cache?.ReconcileModule(name, keys);

        return new Output(results, diagnostics) { Skipped = skipped, ClaimOutcomes = claimOutcomes, ModuleDiagnostics = moduleDiagnostics };
    }

    private static IReadOnlyList<CachedOutcome>? ToCache(IReadOnlyList<OutcomeKey>? reached, BoundFunctionDecl? fn)
    {
        if (reached is null || fn is null) return null;
        var sites = BoundDecisionSites.Of(fn);
        return [.. reached.Select(k => (Index: sites.IndexOf(k), k))
            .Where(p => p.Index is not null)
            .Select(p => new CachedOutcome(p.Index!.Value, p.k.Kind, p.k.OutcomeId))];
    }

    private static IReadOnlyList<OutcomeKey>? FromCache(IReadOnlyList<CachedOutcome>? reached, BoundFunctionDecl? fn)
    {
        if (reached is null || fn is null) return null;
        var sites = BoundDecisionSites.Of(fn);
        return [.. reached
            .Select(c => (Cached: c, Key: sites.KeyAt(c.Decision, c.OutcomeId)))
            .Where(p => p.Key is { } key && key.Kind == p.Cached.Kind)
            .Select(p => p.Key!.Value)];
    }

    private readonly record struct ClaimWork(
        BoundFunctionDecl? Function,
        BoundModule Hir,
        string ModuleName,
        ulong ClaimKey,
        string LiveBlockName,
        string FunctionName,
        string SourceFile,
        int Line,
        int Column,
        SourceLocation? Filter,
        string EntryName,
        string TargetFunction,
        CachedClaim? Hit,
        Func<ClaimSlot>? Discharge);

    private readonly record struct ClaimSlot(
        VerificationResult Result,
        string BlockName,
        PrimaryProofQuery? VerifiedProofQuery,
        bool WasMiss,
        IReadOnlyList<OutcomeKey>? Reached = null,
        bool Cacheable = true);

    private static ClaimSlot DischargeForall(
        BoundForall block,
        BoundFunctionDecl fn,
        BoundModule hir,
        ExternTaintAnalyzer externTaint,
        bool collectProofEvidence,
        bool captureQuery,
        ulong seed,
        string entryName,
        string sourceFile,
        string targetFunction,
        bool creditOutcomes)
    {
        PrimaryProofQuery? verifiedProofQuery = null;
        var dischargeResult = ProofDischargeEngine.Discharge(
            block, fn, hir, externTaint, collectProofEvidence,
            captureQuery ? query => verifiedProofQuery = query : null);

        if (dischargeResult.Outcome == ProofDischargeEngine.Outcome.Refused)
        {
            VerificationWork.Current.Value?.Decision(targetFunction, "sampleAfterRefusal");
            var (sampled, taken) = SampleAfterRefusal(block, fn, hir, seed, dischargeResult,
                entryName, sourceFile, targetFunction, creditOutcomes);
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
        var defect = dischargeResult.Defect;

        // The run checks every answer Z3 gave (#1049).
        SampleMeasurement? measurement = null;
        IReadOnlyList<int>? solverInputs = null;
        CrossCheck? crossCheck = dischargeResult.CrossCheck;
        var cacheable = true;
        VerificationFailureReason? crossCheckLoss = null;
        if (dischargeResult.Outcome == ProofDischargeEngine.Outcome.Failed)
        {
            if (crossCheck is null)
            {
                var replay = ClaimCrossCheck.ReplayCounterexample(block, fn, hir, witness);
                (crossCheck, crossCheckLoss, defect, message) = (replay.Check, replay.Reason, replay.Defect, replay.Told(message));
            }
        }
        else if (dischargeResult.Outcome == ProofDischargeEngine.Outcome.Verified)
        {
            VerificationWork.Current.Value?.Decision(targetFunction, "checkProof");
            (crossCheck, crossCheckLoss, measurement, solverInputs) = ClaimCrossCheck.CheckProof(block, fn, hir, seed);
        }

        var correction = ProofPolicyFunctions.AfterCrossCheck(dischargeResult.Outcome == ProofDischargeEngine.Outcome.Verified,
            crossCheck?.Kind == CrossCheckKind.EmptyDomain, crossCheckLoss is not null, crossCheck?.Kind == CrossCheckKind.Disputed);
        if (correction != Correction.Keep)
        {
            (state, reason) = correction switch
            {
                Correction.FailDisputedProof => (VerificationState.Failed, VerificationFailureReason.ToolchainDisagreement),
                Correction.UnverifiedDispute => (VerificationState.Unverified, VerificationFailureReason.ToolchainDisagreement),
                Correction.UnverifiedLoss => (VerificationState.Unverified, crossCheckLoss),
                Correction.UnverifiedEmpty => (VerificationState.Unverified, VerificationFailureReason.TypeUninhabited),
                _ => throw new InvalidOperationException("Unmapped cross-check correction."),
            };
            message = crossCheck!.Detail;
            witness = null;
            cacheable = crossCheckLoss is null;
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
            CrossCheck: crossCheck,
            Defect: defect,
            ClaimKind: Trulic.Runtime.Internal.Verification.ClaimKind.Forall) { Sample = measurement, SolverInputs = solverInputs };
        IReadOnlyList<OutcomeKey>? reached = null;
        if (state == VerificationState.Verified && !creditOutcomes)
            VerificationWork.Current.Value?.Decision(targetFunction, "variantNeedsVerdictOnly");
        if (state == VerificationState.Verified && creditOutcomes)
        {
            try { reached = OutcomeReachability.ReachedByClaim(block, fn, hir); }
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
        return new ClaimSlot(result, block.Name, state == VerificationState.Verified ? verifiedProofQuery : null,
            WasMiss: true, reached, cacheable);
    }

    private static (VerificationResult Result, IReadOnlyList<OutcomeKey>? Taken) SampleAfterRefusal(
        BoundForall block,
        BoundFunctionDecl fn,
        BoundModule hir,
        ulong seed,
        ProofDischargeEngine.Result refusal,
        string entryName,
        string sourceFile,
        string targetFunction,
        bool creditOutcomes)
    {
        using var workScope = VerificationWork.Current.Value?.Scope("sample");
        var sampleResult = ConjectureSampler.Sample(block, fn, hir, seed, creditOutcomes: creditOutcomes);
        var sampled = MapConjectureOutcome(sampleResult.Outcome);
        var state = VerificationStatePolicy.FromPolicy(sampled.ToPolicy().SampledForallState(
                ProofPolicyFunctions.MissingEvidence(ToPolicy(sampleResult.Declined),
                    sampleResult.Reason == VerificationFailureReason.SolverIncomplete, refusal.UnreadCheck is not null))
            .StateAfterResourceLoss(sampleResult.Reason == VerificationFailureReason.OperationalResourceFailure));
        var measurement = sampleResult.Measurement;
        if (state == VerificationState.Verified && measurement is not null && DecisionEvidence.Marked(block))
            measurement = ConjectureSampler.ReviewSample(block, fn, hir, measurement);
        var report = ProofPolicyFunctions.ReportSample(state == VerificationState.Failed, state == VerificationState.Verified,
            refusal.Reason == VerificationFailureReason.DefectFreedomUnproven);
        var (message, reason, solverRefusal) = report switch
        {
            SampleReport.FailureWithRefusal => (
                $"{sampleResult.Detail}{Z3RefusalMarker}{refusal.Detail})",
                ConjectureReason(sampleResult.Outcome, sampleResult.Declined),
                refusal.Detail),
            SampleReport.Failure => (
                sampleResult.Detail,
                ConjectureReason(sampleResult.Outcome, sampleResult.Declined),
                (string?)null),
            SampleReport.Held => (
                $"{sampleResult.Detail}{Z3RefusalMarker}{refusal.Detail})",
                refusal.Reason,
                refusal.Detail),
            _ => (
                $"{refusal.Detail}; the sampler did not answer either: {sampleResult.Detail}",
                refusal.Reason,
                refusal.Detail),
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
            SampledCases: sampleResult.CasesRun,
            ClaimKind: Trulic.Runtime.Internal.Verification.ClaimKind.Forall,
            SolverRefusal: solverRefusal,
            Defect: ClaimCrossCheck.DefectAt(block, sampleResult.Defect, sampleResult.InFilter),
            ThrownValidation: sampleResult.ThrownValidation) { Sample = measurement }, state == VerificationState.Verified ? sampleResult.Taken : null);
    }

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

    internal static VerificationFailureReason? ConjectureReason(
        ConjectureSampler.Outcome outcome, ConjectureSampler.Decline? declined) =>
        ProofPolicyFunctions.Reason(ToPolicy(outcome), ToPolicy(declined)) switch
        {
            SampleReason.NoFailure => null,
            SampleReason.ProofDisproven => VerificationFailureReason.ProofDisproven,
            SampleReason.DischargeDeferred => VerificationFailureReason.DischargeDeferred,
            SampleReason.ExternTaint => VerificationFailureReason.ExternTaint,
            SampleReason.OutOfModuleCall => VerificationFailureReason.OutOfModuleCall,
            _ => throw new ArgumentOutOfRangeException(nameof(declined), declined, "a refused sampling names no decline"),
        };

    private static Decline ToPolicy(ConjectureSampler.Decline? declined) => declined switch
    {
        null => Decline.Absent,
        ConjectureSampler.Decline.ExternTarget => Decline.ExternTarget,
        ConjectureSampler.Decline.BodylessTarget => Decline.BodylessTarget,
        ConjectureSampler.Decline.BindingDomain => Decline.BindingDomain,
        ConjectureSampler.Decline.NoSampleReached => Decline.NoSampleReached,
        ConjectureSampler.Decline.AssertionUnreached => Decline.AssertionUnreached,
        _ => throw new ArgumentOutOfRangeException(nameof(declined)),
    };

    internal static SampleOutcome ToPolicy(ConjectureSampler.Outcome outcome) => outcome switch
    {
        ConjectureSampler.Outcome.Verified => SampleOutcome.Verified,
        ConjectureSampler.Outcome.Failed => SampleOutcome.Failed,
        ConjectureSampler.Outcome.Refused => SampleOutcome.Refused,
        ConjectureSampler.Outcome.Unverified => SampleOutcome.Unverified,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };

    internal static VerificationState MapConjectureOutcome(ConjectureSampler.Outcome outcome) => outcome switch
    {
        ConjectureSampler.Outcome.Verified => VerificationState.Verified,
        ConjectureSampler.Outcome.Failed => VerificationState.Failed,
        ConjectureSampler.Outcome.Refused => VerificationState.Refused,
        ConjectureSampler.Outcome.Unverified => VerificationState.Unverified,
        _ => throw new System.ArgumentOutOfRangeException(
            nameof(outcome), outcome, "unmapped conjecture-sampling outcome"),
    };

    internal const string Z3RefusalMarker = " (Z3 refused to prove it: ";

    private static string RefusalOf(string tail) =>
        tail.EndsWith(')') ? tail[..^1] : tail;

    internal static DiagnosticChoice ChoiceFor(VerificationResult r) =>
        VerificationStatePolicy.ClaimKindOf(r).DiagnosticFor(
            r.State.ToPolicy(),
            r.Reason == VerificationFailureReason.ExternTaint,
            r.Reason == VerificationFailureReason.TimeoutInDischarge,
            r.Reason == VerificationFailureReason.DefectFreedomUnproven,
            ProofEvidenceFormatter.HasReportableEvidence(r.ProofEvidence),
            r.SampledCases is not null,
            CrossCheckFindingOf(r));

    internal static Diagnostic? DiagnosticFor(VerificationResult r, string blockName)
    {
        var choice = ChoiceFor(r);
        if (choice is not VerificationPolicy.DiagnosticChoice.Variants.Emit emit)
            return null;

        if (emit.Code == DiagnosticCodes.ConfirmedDefect)
            return new Diagnostic(emit.Code, $"Forall claim '{blockName}' on `{r.TargetFunction}`: {r.Message}",
                VerificationDischargePolicy.FromPolicy(emit.Severity), DiagnosticLocation(r));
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
            DiagnosticCodes.ProofTaintedByExtern => "cannot be proven",
            DiagnosticCodes.ProofUndischarged => "undischarged",
            // A transient resource/time abort, not a can't-decide (#482).
            DiagnosticCodes.ProofDischargeTimedOut => "timed out",
            DiagnosticCodes.ForallSamplingRefused => "refused",
            // Z3 refused and the sampler held: a refusal still warns.
            _ => "is sampled, not proven",
        };
        var refusalDetail = r.SolverRefusal ?? ExtractLegacyRefusal(r.Message);
        var detail = r.State == VerificationState.Verified
            && r.SampledCases is { } cases
            && refusalDetail is not null
                ? $"Z3 refused to prove it: {refusalDetail}; it held on {cases} sampled case(s)"
                : r.Message;
        return new Diagnostic(
            emit.Code,
            $"Forall claim '{blockName}' on `{r.TargetFunction}` {verb}: {detail}",
            VerificationDischargePolicy.FromPolicy(emit.Severity),
            new SourceLocation(r.Line, r.Column));
    }

    internal static string? ExtractLegacyRefusal(string? message)
    {
        if (message is null) return null;
        var at = message.IndexOf(Z3RefusalMarker, StringComparison.Ordinal);
        return at < 0 ? null : RefusalOf(message[(at + Z3RefusalMarker.Length)..]);
    }

    internal static SourceLocation DiagnosticLocation(VerificationResult result) =>
        result.Defect is { FilterLine: { } line, FilterColumn: { } column }
            ? new SourceLocation(line, column) : new SourceLocation(result.Line, result.Column);

    internal static VerificationPolicy.CrossCheckFinding CrossCheckFindingOf(VerificationResult r) =>
        ProofPolicyFunctions.FindingOf(r.CrossCheck?.Kind == CrossCheckKind.Disputed,
            r.CrossCheck?.Kind == CrossCheckKind.EmptyDomain, r.Defect is not null) switch
        {
            Finding.Disputed => VerificationPolicy.CrossCheckFinding.Disputed,
            Finding.EmptyDomain => VerificationPolicy.CrossCheckFinding.EmptyDomain,
            Finding.ConfirmedDefect => VerificationPolicy.CrossCheckFinding.ConfirmedDefect,
            Finding.NoFinding => VerificationPolicy.CrossCheckFinding.NoFinding,
            _ => throw new InvalidOperationException("Unmapped cross-check finding."),
        };

    internal static string EmptyDomainText(VerificationResult r) =>
        $"on `{r.TargetFunction}`: {r.CrossCheck?.Detail}. "
        + "Check the assertion's arguments, the `where` clause and the function's checks";

    internal static string DisagreementText(VerificationResult r) =>
        $"on `{r.TargetFunction}`: Z3 and the run disagree, so the toolchain is wrong here: "
        + $"{r.CrossCheck?.Detail}. Report it with this claim; trulic.json cannot lower it";

    internal static bool IsCacheable(VerificationState state) =>
        state.ToPolicy().IsCacheable();

    /// <summary>Whether the answer names a line of the source, so that it holds only while the source keeps its
    /// lines.</summary>
    private static bool QuotesALine(VerificationResult r) =>
        r.ProofEvidence is not null
        || new[] { r.Message, r.CrossCheck?.Detail }.Any(text => text is not null && Regex.IsMatch(text, @"\bline [0-9]"));

    private static CachedClaim ToCache(
        VerificationResult r,
        string blockName,
        ulong? evidenceLocationFingerprint) =>
        new(r.EntryName, r.SourceFile, r.Line, r.Column, r.State, r.Message, r.TargetFunction, blockName, r.Reason,
            r.ProofEvidence, evidenceLocationFingerprint, r.SampledCases, CrossCheck: r.CrossCheck, Defect: r.Defect,
            Sample: r.Sample, SolverInputs: r.SolverInputs);

    private static VerificationResult FromCache(
        CachedClaim c,
        string sourceFile,
        int line,
        int column,
        SourceLocation? filter,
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
            CrossCheck: c.CrossCheck,
            Defect: c.Defect is { FilterLine: not null } defect
                ? defect with { FilterLine = filter?.Line, FilterColumn = filter?.Column }
                : c.Defect) { Sample = c.Sample, SolverInputs = c.SolverInputs };
    }
}
