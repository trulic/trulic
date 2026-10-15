using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;
using Policy = Trulic.Verification.MutationPolicy;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The mutation orchestration layer (ADR-0019 §Layout, #82 item 4). For a
/// green <see cref="MutationBaseline"/>: enumerate every variant of every
/// module, filter each variant's oracle (closure entanglement, then the
/// coverage pre-filter), execute only the covering rows through the shared
/// <see cref="ExecutionStage"/> seam, and classify with the dogfooded
/// <c>MutationPolicy.trulic</c> fold. The per-variant pipeline is
/// analyze → (emit → compile → load → execute); the equivalence check runs
/// for indistinguishable variants by default. The proof tier and proof cache
/// do not — the stage seam has no cache parameter, so <c>cacheRoot: null</c>
/// holds by construction.
/// <para>
/// Concurrency: variants run in parallel (bounded by
/// <see cref="MutationRunOptions.MaxDegreeOfParallelism"/>) into
/// pre-ordered slots, so results are deterministic — module order, then
/// site location, then generation order — regardless of scheduling.
/// Lifecycle: <see cref="Dispose"/> cancels in-flight runs and DRAINS them
/// (blocks until every active <see cref="Run"/> returns); a disposed runner
/// refuses new runs loudly. Z3-bound tiers (proofs, equivalence) are
/// serialised on one gate — the native solver context is not a place to
/// discover parallelism.
/// </para>
/// </summary>
internal sealed class MutationRunner : IMutationRunner
{
    private readonly IVariantExecutionStage _stage;
    private readonly IMutationVariantSource _variantSource;
    private readonly IEquivalenceProver _equivalenceProver;
    private readonly object _gate = new();
    private readonly object _smtGate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private int _active;
    private bool _disposed;

    public MutationRunner(
        IVariantExecutionStage? stage = null,
        IMutationVariantSource? variantSource = null,
        IEquivalenceProver? equivalenceProver = null)
    {
        _stage = stage ?? new ExecutionStageAdapter();
        _variantSource = variantSource ?? new GeneratorVariantSource();
        _equivalenceProver = equivalenceProver ?? new SmtEquivalenceProver();
    }

    public MutationRunReport Run(
        MutationBaseline baseline,
        MutationRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var effectiveOptions = options ?? new MutationRunOptions();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _active++;
        }
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, _lifetime.Token);
            return RunCore(baseline, effectiveOptions, linked.Token);
        }
        finally
        {
            lock (_gate)
            {
                _active--;
                Monitor.PulseAll(_gate);
            }
        }
    }

    /// <summary>Cancel in-flight runs and block until they drain. Idempotent;
    /// a variant mid-stage cannot be aborted, so the drain waits it out —
    /// bounded by <see cref="MutationRunOptions.VariantWallClock"/>, so a
    /// non-returning stage call is abandoned rather than hanging Dispose.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                while (_active > 0) Monitor.Wait(_gate);
                return;
            }
            _disposed = true;
        }
        _lifetime.Cancel();
        lock (_gate)
        {
            while (_active > 0) Monitor.Wait(_gate);
        }
        _lifetime.Dispose();
    }

    private MutationRunReport RunCore(
        MutationBaseline baseline, MutationRunOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var ordered = OrderedVariants(baseline, options);
        var oracle = new MutationOracleIndex(baseline);
        var references = VerificationPipeline.BuildReferences();
        var variantConfig = VariantAnalysisConfig(baseline.Config);

        var results = new MutationVariantResult[ordered.Count];
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, options.MaxDegreeOfParallelism),
            CancellationToken = cancellationToken,
        };
        var timing = Environment.GetEnvironmentVariable("TRULIC_MUTATION_TIMING") == "1";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Phase(string name)
        {
            if (timing) Console.Error.WriteLine($"[mutation-timing] {name} {clock.Elapsed.TotalSeconds:F2}s");
            clock.Restart();
        }

        // Spike (#1201): prepare every variant first, so the execution stage can
        // serve them together. Analysis, oracle closure and coverage run as before.
        var prepared = new object[ordered.Count];
        Parallel.For(0, ordered.Count, parallelOptions, index =>
        {
            var (moduleIndex, variant) = ordered[index];
            prepared[index] = Prepare(
                baseline, options, oracle, references, variantConfig, moduleIndex, variant, cancellationToken);
        });
        var pending = new List<int>();
        for (var i = 0; i < prepared.Length; i++)
        {
            if (prepared[i] is MutationVariantResult done) results[i] = done;
            else pending.Add(i);
        }
        Phase($"prepare variants={ordered.Count} pending={pending.Count}");

        var fragments = new ExecutionStage.RunFragment?[ordered.Count];
        var cache = MutationOutcomeCache.FromEnvironment();
        var keys = new string?[ordered.Count];
        var toRun = new List<int>();
        foreach (var i in pending)
        {
            var p = (Pending)prepared[i];
            if (cache is not null)
            {
                keys[i] = MutationOutcomeCache.Key(p.Substituted, p.Variant.TargetFqn, p.Selected);
                if (cache.TryGet(keys[i]!, out var executed, out var loss, out var rows))
                {
                    var diagnostics = loss
                        ? new[] { new Trulic.Compiler.Diagnostics.Diagnostic(
                            Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratedCodeCompileFailure, "cached loss",
                            Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, new SourceLocation(0, 0)) }
                        : Array.Empty<Trulic.Compiler.Diagnostics.Diagnostic>();
                    fragments[i] = new ExecutionStage.RunFragment(diagnostics, rows,
                        new Dictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>>(), executed);
                    continue;
                }
            }
            toRun.Add(i);
        }
        if (cache is not null) Phase($"cache hits={cache.Hits} misses={cache.Misses}");

        var perVariant = toRun;
        if (Environment.GetEnvironmentVariable("TRULIC_MUTATION_ENGINE") == "schema" && toRun.Count > 0)
        {
            var schema = MutationSchemaStage.Run(
                baseline, variantConfig, references,
                toRun.Select(i => (Id: i + 1, Pending: (Pending)prepared[i])).Select(x =>
                    new MutationSchemaStage.Request(x.Id, x.Pending.AnalyzedModules, x.Pending.Selected)).ToList(),
                parallelOptions, cancellationToken, out var report);
            foreach (var i in toRun)
                if (schema.TryGetValue(i + 1, out var fragment)) fragments[i] = fragment;
            perVariant = toRun.Where(i => !schema.ContainsKey(i + 1)).ToList();
            Phase($"schema {report} spliced={schema.Count} fallback={perVariant.Count}");
        }

        Parallel.ForEach(perVariant, parallelOptions, i =>
        {
            fragments[i] = ExecutePerVariant(baseline, options, references, variantConfig, (Pending)prepared[i], cancellationToken);
        });
        Phase($"per-variant executions={perVariant.Count}");

        Parallel.ForEach(pending, parallelOptions, i =>
        {
            var p = (Pending)prepared[i];
            results[i] = Complete(baseline, options, p, fragments[i], cancellationToken);
            if (cache is not null && fragments[i] is { } f && toRun.Contains(i))
            {
                var loss = f.Diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
                cache.Put(keys[i]!, f.Executed, loss, f.Results);
            }
        });
        Phase("complete");

        cancellationToken.ThrowIfCancellationRequested();
        return new MutationRunReport(results, baseline.EffectiveOracleSize, baseline.RefusedVerifyRowCount);
    }

    /// <summary>Every variant of every module — scoped to
    /// <see cref="MutationRunOptions.TargetFqn"/> when set — pre-ordered
    /// deterministically: module order, then edited-site location, then
    /// generation order.</summary>
    private List<(int ModuleIndex, MutationVariant Variant)> OrderedVariants(
        MutationBaseline baseline, MutationRunOptions options)
    {
        var all = new List<(int ModuleIndex, int GeneratedIndex, MutationVariant Variant)>();
        for (var m = 0; m < baseline.Modules.Count; m++)
        {
            var variants = _variantSource.VariantsOf(baseline.Modules[m], baseline.Modules);
            for (var i = 0; i < variants.Count; i++)
            {
                if (options.TargetFqn is not null
                    && !string.Equals(variants[i].TargetFqn, options.TargetFqn, StringComparison.Ordinal))
                {
                    continue;
                }
                all.Add((m, i, variants[i]));
            }
        }
        return all
            .OrderBy(v => v.ModuleIndex)
            .ThenBy(v => v.Variant.Location.Line)
            .ThenBy(v => v.Variant.Location.Column)
            .ThenBy(v => v.GeneratedIndex)
            .Select(v => (v.ModuleIndex, v.Variant))
            .ToList();
    }

    private object Prepare(
        MutationBaseline baseline,
        MutationRunOptions options,
        MutationOracleIndex oracle,
        MetadataReference[] references,
        Trulic.Compiler.Config.TrulicProjectConfig? variantConfig,
        int moduleIndex,
        MutationVariant variant,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var target = variant.TargetFqn;

        // Oracle closure (ADR-0019): rows whose subject can reach the mutated
        // declaration are the candidate judges; among them, a row whose
        // input/expected expression closure contains the declaration — and
        // whose subject is not the declaration itself — is disqualified.
        var relevant = baseline.OracleRows
            .Where(r => oracle.SubjectReaches(r, variant))
            .ToList();
        var qualified = new List<VerificationResult>(relevant.Count);
        var disqualifiedCount = 0;
        foreach (var row in relevant)
        {
            if (oracle.RowEntangled(row, variant)) disqualifiedCount++;
            else qualified.Add(row);
        }

        // Analysis gate: a variant the type system rejects is Distinguished
        // (ByAnalysis) WITHOUT ever being compiled or executed — it is
        // evidence about the type system and leaves the denominator.
        var substituted = Substitute(baseline.Modules, moduleIndex, variant.Module);
        var analysis = SemanticAnalyzer.Analyze(
            substituted, variantConfig, baseline.AbsolutePaths, baseline.ConfigDirectory);
        var analysisRejected = analysis.Diagnostics.Any(
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        if (analysisRejected)
        {
            return Finish(
                variant, MutationOutcomePolicy.Classify(true, oracleEmpty: false, MutationOutcomePolicy.AgreesSignal),
                qualified.Count, disqualifiedCount, executedRowCount: 0, siteReached: false,
                equivalenceAssessment: null);
        }

        // Every candidate judge entangled → the mirroring tautology made
        // visible: "no independent oracle", a finding in its own right.
        if (qualified.Count == 0 && relevant.Count > 0)
        {
            return Finish(
                variant, MutationOutcomePolicy.Classify(false, oracleEmpty: true, MutationOutcomePolicy.AgreesSignal),
                oracleRowCount: 0, disqualifiedCount, executedRowCount: 0, siteReached: false,
                equivalenceAssessment: null);
        }

        // Coverage pre-filter: select only the oracle rows whose baseline
        // execution reaches the edited site. None → the variant is classified
        // Indistinguishable without compiling it (zero rows fold the
        // identity); baseline determinism makes the shortcut sound.
        var requiredSteps = oracle.RequiredSteps(variant);
        var covering = qualified
            .Where(r => oracle.RowCoversSite(r, requiredSteps, variant))
            .ToList();
        if (covering.Count == 0)
        {
            var uncoveredOutcome = MutationOutcomePolicy.Classify(
                false, oracleEmpty: false, MutationOutcomePolicy.AgreesSignal);
            var uncoveredAssessment = ApplyEquivalence(
                baseline, moduleIndex, variant, options, ref uncoveredOutcome, cancellationToken);
            return Finish(
                variant, uncoveredOutcome,
                qualified.Count, disqualifiedCount, executedRowCount: 0, siteReached: false,
                uncoveredAssessment);
        }

        // Execute the covering rows against the substituted module set. The
        // resolved-identity modules re-analyze to themselves, so the manifest
        // entry keys (target FQN + entry name) are stable across the runs.
        var selected = new HashSet<(string, string)>(
            covering.Select(r => (r.TargetFunction, r.EntryName)));
        // The stage call is bounded by the defensive wall clock (ADR-0019):
        // an extern host implementation is purity-gated but not
        // termination-checked, so a variant can drive a covering row into a
        // body that never returns. On expiry the call is abandoned (the
        // leaked thread is the documented cost of the pathological path) and
        // the variant classifies as infrastructure loss below — the run, and
        // the CI gate on it, always complete.
        return new Pending(moduleIndex, variant, substituted, analysis.Modules.ToList(), selected,
            qualified.Count, disqualifiedCount);
    }

    private sealed record Pending(
        int ModuleIndex,
        MutationVariant Variant,
        List<ModuleDecl> Substituted,
        List<ModuleDecl> AnalyzedModules,
        HashSet<(string, string)> Selected,
        int QualifiedCount,
        int DisqualifiedCount);

    private ExecutionStage.RunFragment? ExecutePerVariant(
        MutationBaseline baseline,
        MutationRunOptions options,
        MetadataReference[] references,
        Trulic.Compiler.Config.TrulicProjectConfig? variantConfig,
        Pending pending,
        CancellationToken cancellationToken)
    {
        var analysisModules = pending.AnalyzedModules;
        var selected = pending.Selected;
        var stageCall = Task.Run(() => _stage.Run(
            analysisModules, baseline.ModulePaths, variantConfig, references,
            e => selected.Contains((e.TargetFunction, e.Name)),
            cancellationToken));
        ExecutionStage.RunFragment? timedFragment = null;
        try
        {
            if (stageCall.Wait(options.VariantWallClock, cancellationToken))
                timedFragment = stageCall.Result;
        }
        catch (OperationCanceledException)
        {
            // Cancelled while waiting: preserve the drain contract — the
            // in-flight stage call is waited out (it observes cancellation
            // between entries), still bounded by the wall clock so a stuck
            // call cannot hang Dispose either. Its result is discarded.
            try
            {
                var drainMs = (int)Math.Min(options.VariantWallClock.TotalMilliseconds, int.MaxValue);
                stageCall.Wait(drainMs, CancellationToken.None);
            }
            catch (AggregateException)
            {
                // The drained call's own failure is irrelevant to the
                // cancellation being propagated.
            }
            throw;
        }
        catch (AggregateException aggregate) when (aggregate.InnerExceptions.Count == 1)
        {
            // Preserve the unwrapped exception contract the synchronous call
            // had (cancellation from the stage propagates raw).
            ExceptionDispatchInfo.Capture(aggregate.InnerExceptions[0]).Throw();
        }
        cancellationToken.ThrowIfCancellationRequested();

        return timedFragment;
    }

    private MutationVariantResult Complete(
        MutationBaseline baseline,
        MutationRunOptions options,
        Pending pending,
        ExecutionStage.RunFragment? timedFragment,
        CancellationToken cancellationToken)
    {
        var variant = pending.Variant;
        var moduleIndex = pending.ModuleIndex;
        var substituted = pending.Substituted;
        var disqualifiedCount = pending.DisqualifiedCount;
        var qualifiedCount = pending.QualifiedCount;
        if (timedFragment is null)
        {
            return Finish(
                variant,
                MutationOutcomePolicy.Classify(
                    false, oracleEmpty: false, MutationOutcomePolicy.InfrastructureLossSignal),
                qualifiedCount, disqualifiedCount, executedRowCount: 0, siteReached: true,
                equivalenceAssessment: null);
        }
        var fragment = timedFragment;

        var infrastructureLoss = !fragment.Executed || fragment.Diagnostics.Any(
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var folded = infrastructureLoss
            ? MutationOutcomePolicy.InfrastructureLossSignal
            : MutationOutcomePolicy.FoldRows(fragment.Results);
        var outcome = MutationOutcomePolicy.Classify(false, oracleEmpty: false, folded);

        if (options.IncludeProofTier && outcome is Policy.MutationOutcome.Variants.Indistinguishable)
        {
            outcome = MutationOutcomePolicy.ApplyProofTier(
                outcome, ProofTierDistinguishes(baseline, substituted, moduleIndex, variant, cancellationToken));
        }

        var equivalenceAssessment = ApplyEquivalence(
            baseline, moduleIndex, variant, options, ref outcome, cancellationToken);

        return Finish(
            variant, outcome, qualifiedCount, disqualifiedCount,
            executedRowCount: infrastructureLoss ? 0 : fragment.Results.Count,
            siteReached: true, equivalenceAssessment);
    }

    private EquivalenceAssessment? ApplyEquivalence(
        MutationBaseline baseline,
        int moduleIndex,
        MutationVariant variant,
        MutationRunOptions options,
        ref Policy.MutationOutcome outcome,
        CancellationToken cancellationToken)
    {
        if (!options.CheckEquivalence
            || outcome is not Policy.MutationOutcome.Variants.Indistinguishable)
        {
            return null;
        }

        EquivalenceAssessment assessment;
        lock (_smtGate)
        {
            assessment = _equivalenceProver.Check(
                baseline.Modules[moduleIndex], baseline.Modules, variant, cancellationToken);
        }
        outcome = MutationOutcomePolicy.ApplyEquivalence(outcome, assessment.Verdict);
        return assessment;
    }

    /// <summary>
    /// The opt-in proof tier: re-discharge the baseline-Verified proofs
    /// whose target is the mutated declaration against the variant module —
    /// proofs on other declarations are stripped and conjectures never
    /// participate, so the dispatcher discharges exactly the scoped set with
    /// no cache (<c>cache: null</c>; every variant Logic Hash is fresh, so a
    /// cache entry would be permanent garbage). A Verified→Failed/Refused
    /// flip distinguishes; solver loss (Unverified) is evidence of nothing.
    /// </summary>
    private bool ProofTierDistinguishes(
        MutationBaseline baseline,
        List<ModuleDecl> substituted,
        int moduleIndex,
        MutationVariant variant,
        CancellationToken cancellationToken)
    {
        if (variant.SubjectKind != MutationSubjectKind.Function) return false;
        var targetName = SimpleName(variant.TargetFqn);
        var baselineProofs = baseline.Results
            .Where(r => r.State == VerificationState.Verified
                && string.Equals(r.TargetFunction, variant.TargetFqn, StringComparison.Ordinal)
                && r.EntryName.StartsWith("proof_", StringComparison.Ordinal))
            .ToList();
        if (baselineProofs.Count == 0) return false;

        var scoped = new List<ModuleDecl>(substituted.Count);
        for (var i = 0; i < substituted.Count; i++)
        {
            scoped.Add(i == moduleIndex
                ? ScopeProofsToTarget(substituted[i], targetName)
                : substituted[i]);
        }

        ProofConjectureDispatcher.Output output;
        lock (_smtGate)
        {
            output = ProofConjectureDispatcher.Run(
                scoped, baseline.ModulePaths, cache: null, targetHashes: null,
                limitToModules: new HashSet<string>(StringComparer.Ordinal)
                {
                    substituted[moduleIndex].Name,
                },
                cancellationToken: cancellationToken);
        }

        var byEntry = output.Results.ToDictionary(r => r.EntryName, r => r, StringComparer.Ordinal);
        foreach (var baselineProof in baselineProofs)
        {
            if (byEntry.TryGetValue(baselineProof.EntryName, out var rerun)
                && MutationOutcomePolicy.ProofFlipDistinguishes(rerun.State))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The module with only the target function's proofs kept and
    /// every conjecture stripped, so the dispatcher's discharge scope IS the
    /// proof tier's contract.</summary>
    private static ModuleDecl ScopeProofsToTarget(ModuleDecl module, string targetName)
    {
        var declarations = new List<AstNode>(module.Declarations.Count);
        foreach (var decl in module.Declarations)
        {
            declarations.Add(decl is FunctionDecl fn
                ? fn with
                {
                    ProofBlocks = string.Equals(fn.Name, targetName, StringComparison.Ordinal)
                        ? fn.ProofBlocks
                        : Array.Empty<ProofBlock>(),
                    ConjectureBlocks = Array.Empty<ConjectureBlock>(),
                }
                : decl);
        }
        return module with { Declarations = declarations };
    }

    private static MutationVariantResult Finish(
        MutationVariant variant,
        Policy.MutationOutcome outcome,
        int oracleRowCount,
        int disqualifiedCount,
        int executedRowCount,
        bool siteReached,
        EquivalenceAssessment? equivalenceAssessment) =>
        new(variant,
            MutationOutcomePolicy.FromPolicy(outcome),
            oracleRowCount,
            disqualifiedCount,
            executedRowCount,
            siteReached,
            MutationOutcomePolicy.CountsInDenominator(outcome),
            equivalenceAssessment);

    /// <summary>
    /// The config variant re-analysis runs under: identical to the baseline's,
    /// except <c>module_names</c> coerced to declared mode. The baseline's
    /// modules already CARRY their folder-derived identities (ADR-0014 —
    /// <c>VerifyRunner</c> analyzes the raw parse and keeps the resolved
    /// modules), and derivation is not idempotent: re-deriving would prefix
    /// the resolved name's segments again, silently renaming every module so
    /// no baseline oracle row's manifest key matches — the covering filter
    /// would select nothing and every variant would fold the identity. The
    /// config directory stays threaded for any other analysis concern.
    /// </summary>
    private static Trulic.Compiler.Config.TrulicProjectConfig? VariantAnalysisConfig(
        Trulic.Compiler.Config.TrulicProjectConfig? config)
    {
        if (config?.ModuleNames is null
            || config.ModuleNames.Mode == Trulic.Compiler.Config.ModuleNamesMode.Declared)
        {
            return config;
        }
        return config with { ModuleNames = null };
    }

    private static List<ModuleDecl> Substitute(
        IReadOnlyList<ModuleDecl> modules, int index, ModuleDecl replacement)
    {
        var list = new List<ModuleDecl>(modules.Count);
        for (var i = 0; i < modules.Count; i++)
            list.Add(i == index ? replacement : modules[i]);
        return list;
    }

    private static string SimpleName(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx >= 0 ? qualified.Substring(idx + 1) : qualified;
    }
}
