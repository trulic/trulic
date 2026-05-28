using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

/// <summary>
/// End-to-end runner the <c>compile verify</c> CLI consumes. Reads
/// <c>.trulic</c> files from a directory, runs the full pipeline
/// (parse → semantic analysis → emit → Roslyn compile → manifest load
/// → execute) entirely in process, and returns a
/// <see cref="VerifyRun"/> aggregating compiler diagnostics and
/// per-entry verification results.
/// </summary>
public static class VerifyRunner
{
    /// <summary>
    /// Test-only hook: fired with the collectible <see cref="AssemblyLoadContext"/>
    /// the runner creates per <see cref="RunFiles"/> invocation, before
    /// <c>Unload</c> is called. Lets tests assert IsCollectible and capture
    /// a <see cref="WeakReference"/> to verify GC reclamation.
    /// </summary>
    internal static event Action<AssemblyLoadContext>? __LoadContextCreatedForTests;

    /// <summary>
    /// Runs the full verification pipeline over every <c>.trulic</c>
    /// file recursively found under <paramref name="inputDir"/>.
    /// </summary>
    public static VerifyRun Run(
        string inputDir,
        string? cacheRoot = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputDir);

        var files = Directory.GetFiles(inputDir, "*.trulic", SearchOption.AllDirectories);
        return RunFiles(files, cacheRoot, cancellationToken);
    }

    /// <summary>
    /// Runs the pipeline on an explicit set of source file paths.
    /// Exposed primarily for tests.
    /// <para>
    /// When <paramref name="cacheRoot"/> is supplied, the proof / conjecture
    /// discharge cache (#207) is read and written under
    /// <c>&lt;cacheRoot&gt;/.trulic/proof-cache/</c>; a cache hit skips
    /// re-discharge. When null (the default, and what direct callers / tests
    /// use), discharge always runs and nothing is written to disk.
    /// </para>
    /// </summary>
    public static VerifyRun RunFiles(
        IReadOnlyList<string> filePaths,
        string? cacheRoot = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var diagnostics = new List<CompilerDiagnostic>();
        var parsedModules = new List<ModuleDecl>();
        var modulePaths = new List<string>();

        // Phase 1: Parse. Track the originating file path alongside each
        // module so the emitter can stamp it on every VerifyEntry —
        // failure renderers, TRX descriptions, and JUnit `file` attrs all
        // depend on this for IDE/CI navigation.
        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = File.ReadAllText(path);
            var (module, fileDiagnostics) = TrulicParser.TryParse(source);
            diagnostics.AddRange(fileDiagnostics);
            if (module is not null)
            {
                parsedModules.Add(module);
                modulePaths.Add(path);
            }
        }

        if (HasErrors(diagnostics)) return new VerifyRun(diagnostics, Array.Empty<VerificationResult>());

        // Phase 2: Analyze
        var analysis = SemanticAnalyzer.Analyze(parsedModules);
        diagnostics.AddRange(analysis.Diagnostics);
        if (HasErrors(diagnostics)) return new VerifyRun(diagnostics, Array.Empty<VerificationResult>());

        // Phase 3: Emit C# (domain + manifests). Materialise into syntax
        // trees so Phase 4 can hand them to Roslyn.
        var sources = VerificationPipeline.EmitAll(parsedModules, modulePaths);

        // Phase 4: Compile in-memory and load the resulting assembly into a
        // collectible AssemblyLoadContext so repeated runs (LSP, watch mode,
        // long-lived hosts) don't accumulate in the default ALC.
        var references = VerificationPipeline.BuildReferences();
        var (assembly, loadContext, compileDiagnostics) = VerificationPipeline.CompileInMemory(
            sources, references, cancellationToken);
        diagnostics.AddRange(compileDiagnostics);
        if (assembly is null || loadContext is null || HasErrors(diagnostics))
            return new VerifyRun(diagnostics, Array.Empty<VerificationResult>());

        __LoadContextCreatedForTests?.Invoke(loadContext);

        IReadOnlyList<VerificationResult> results;
        try
        {
            // Phase 5 + 6: Discover manifest entries and execute. Kept in a
            // NoInlining helper so the JIT doesn't keep loaded-ALC references
            // alive on the RunFiles stack frame past Unload (otherwise the
            // collectible ALC can't actually be reclaimed by GC).
            results = DiscoverAndExecute(assembly, cancellationToken);
        }
        finally
        {
            loadContext.Unload();
        }

        // Phase 7: TRULIC3005 runtime check. The analyzer guarantees there
        // are at least RequiredDistinctTraces verify rows per function; the
        // runtime verifies the rows actually exercised that many DISTINCT
        // execution traces (#42, ADR-0002). Without this step a function
        // satisfies the static check with N identical rows.
        diagnostics.AddRange(CheckDistinctTraceCoverage(parsedModules, results));

        // Phase 8: Property-based verification (#200, #268). Walk every
        // `proof` and `conjecture` attached to a function and discharge it
        // through the SMT engine (proof) or the randomised sampler
        // (conjecture). Results join the manifest-derived list so every
        // outcome flows through the same four-state pipeline downstream;
        // the parallel diagnostic stream carries the TRULIC3006/7/8 codes
        // so trulic.json severity overrides and LSP consumers see them.
        // The transitive Logic Hash per target keys the discharge cache and
        // seeds the conjecture sampler reproducibly; it is computed even when
        // caching is off so sampling outcomes don't depend on the cache flag.
        var targetHashes = LogicHasher.ComputeTargetHashes(parsedModules);
        var cache = cacheRoot is not null ? ProofCache.ForRoot(cacheRoot) : null;
        var propertyOutput = ProofConjectureDispatcher.Run(parsedModules, modulePaths, cache, targetHashes);
        cache?.Flush();
        diagnostics.AddRange(propertyOutput.Diagnostics);
        if (propertyOutput.Results.Count > 0)
        {
            var merged = new List<VerificationResult>(results.Count + propertyOutput.Results.Count);
            merged.AddRange(results);
            merged.AddRange(propertyOutput.Results);
            results = merged;
        }

        // Phase 9: Whole-module verification conditions (#201, ADR-0003).
        // Walk every module and synthesize VCs across the four claim families
        // (rejection completeness, invariant preservation, check
        // satisfiability, match exhaustiveness under guards). Results join
        // the existing pipeline; TRULIC8xxx tool-internal-error diagnostics
        // ride the same channel as TRULIC3xxx outcomes. The verified-proof
        // index lets each claim family cite proof conclusions as axioms
        // (ADR-0003 §Proofs as axioms — verified only).
        var verifiedProofs = BuildVerifiedProofIndex(propertyOutput.Results);
        var moduleVcOutput = ModuleVcGenerator.Run(parsedModules, modulePaths, verifiedProofs);
        diagnostics.AddRange(moduleVcOutput.Diagnostics);
        if (moduleVcOutput.Results.Count > 0)
        {
            var merged = new List<VerificationResult>(results.Count + moduleVcOutput.Results.Count);
            merged.AddRange(results);
            merged.AddRange(moduleVcOutput.Results);
            results = merged;
        }

        return new VerifyRun(diagnostics, results);
    }

    /// <summary>
    /// Build the index that ModuleVcGenerator consumes for proofs-as-axioms.
    /// Only Verified proof rows participate — Failed / Unverified / Refused
    /// proofs cannot be cited as axioms without poisoning the cluster
    /// (ADR-0003 §Proofs as axioms — verified only).
    ///
    /// <para>The key is qualified by <c>TargetFunction</c> (module-qualified
    /// <c>Module.Function</c>) so multi-module runs with same-named proofs
    /// in different modules don't collide and overwrite each other.</para>
    /// </summary>
    private static Dictionary<string, VerificationResult> BuildVerifiedProofIndex(
        IReadOnlyList<VerificationResult> propertyResults)
    {
        var map = new Dictionary<string, VerificationResult>(StringComparer.Ordinal);
        foreach (var r in propertyResults)
        {
            if (r.State != VerificationState.Verified) continue;
            // ProofConjectureDispatcher prefixes every proof row's EntryName
            // with `proof_`; conjectures get `conjecture_`. The cluster only
            // promotes proofs to axioms — conjectures are intentionally
            // excluded (they are sampled, not proven).
            if (!r.EntryName.StartsWith("proof_", StringComparison.Ordinal)) continue;
            // Qualify with TargetFunction (Module.Function) so two modules
            // can each host a `proof_MyFn_MyProof` without one overwriting
            // the other.
            var key = $"{r.TargetFunction}::{r.EntryName}";
            map[key] = r;
        }
        return map;
    }

    /// <summary>
    /// Post-execution TRULIC3005 enforcement: group results by
    /// <see cref="VerificationResult.EntryName"/>'s target function (via
    /// the per-module function lookup), count distinct trace hashes for
    /// each function's happy-path entries, and emit a diagnostic if the
    /// count falls short of <see cref="ComplexityAnalyzer.RequiredDistinctTraces"/>.
    /// </summary>
    private static List<CompilerDiagnostic> CheckDistinctTraceCoverage(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<VerificationResult> results)
    {
        var extra = new List<CompilerDiagnostic>();
        if (results.Count == 0) return extra;

        // Map TargetFunction → all the Verified-state results for it. We
        // intentionally only count Verified entries because Failed /
        // Unverified rows can't claim to "exercise" a real trace.
        var byTarget = results
            .Where(r => r.State == VerificationState.Verified)
            .Where(r => !string.IsNullOrEmpty(r.TargetFunction))
            .GroupBy(r => r.TargetFunction)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var module in modules)
        {
            foreach (var decl in module.Declarations)
            {
                if (decl is not FunctionDecl func) continue;
                if (func.VerifyBlocks.Count == 0) continue;
                var required = ComplexityAnalyzer.RequiredDistinctTraces(func);
                if (required <= 1) continue;

                var fqn = $"{module.Name}.{func.Name}";
                if (!byTarget.TryGetValue(fqn, out var resultsForFunc)) continue;

                // A null trace list means the verify exercised no branches —
                // typically a function with no branch sites (single trace).
                // Coerce to an empty list so it hashes consistently and
                // contributes as the single "no-branches" trace.
                var distinctTraces = resultsForFunc
                    .Select(r => HashTraceSequence(r.TraceHashes))
                    .Distinct()
                    .Count();

                if (distinctTraces < required)
                {
                    extra.Add(new CompilerDiagnostic(
                        Code: Trulic.Compiler.Diagnostics.DiagnosticCodes.InsufficientHappyPathDistinctTraces,
                        Message: $"Function '{func.Name}' requires {required} distinct happy-path execution trace(s) (TCC-scaled) but the executed verify rows produced only {distinctTraces}; add row(s) that exercise different paths",
                        Severity: Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                        Location: func.Location));
                }
            }
        }

        return extra;
    }

    /// <summary>
    /// Hash an ordered trace-hash sequence to a single value so distinct
    /// sequences (even those of equal length) get grouped separately.
    /// Two entries that recorded identical (branchId, outcomeId) sequences
    /// produce equal hashes; reordering changes the result.
    /// </summary>
    private static ulong HashTraceSequence(IReadOnlyList<ulong>? hashes)
    {
        if (hashes is null || hashes.Count == 0) return 0UL;
        // FNV-1a over the 64-bit segments — cheap and deterministic.
        unchecked
        {
            ulong h = 0xcbf29ce484222325UL;
            foreach (var v in hashes)
            {
                h ^= v;
                h *= 0x100000001b3UL;
            }
            return h;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IReadOnlyList<VerificationResult> DiscoverAndExecute(
        Assembly assembly, CancellationToken cancellationToken)
    {
        var entries = ManifestLoader.DiscoverEntries(assembly);
        return VerificationExecutor.Run(entries, cancellationToken);
    }

    private static bool HasErrors(IEnumerable<CompilerDiagnostic> diagnostics) =>
        VerificationPipeline.HasErrors(diagnostics);
}
