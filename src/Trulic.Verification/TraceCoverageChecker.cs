using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

/// <summary>
/// Post-execution TRULIC3005 enforcement (distinct happy-path trace
/// coverage). Shared by the cold <see cref="VerifyRunner"/> and the live
/// <see cref="IncrementalDriver"/> so both paths report the same diagnostic:
/// a function whose executed <c>verify</c> rows all exercise the same trace
/// fails its TCC-scaled distinct-trace requirement.
/// </summary>
public static class TraceCoverageChecker
{
    /// <summary>
    /// Group the <see cref="VerificationState.Verified"/> verify results by
    /// target function, count distinct trace-hash sequences, and emit a
    /// diagnostic for each function whose count falls short of
    /// <see cref="ComplexityAnalyzer.RequiredDistinctTraces"/>. Each result
    /// carries the source file of the offending function (taken from the
    /// executed rows) so callers can attribute it to a document. Functions
    /// with no executed rows are skipped, so the check is sound on the
    /// incremental path where only affected functions run.
    /// <para>
    /// When the requirement exceeds
    /// <see cref="BranchSites.AchievableDistinctTraces"/>, the message adds
    /// that modelled limit as a hint that the obligation may be unreachable.
    /// It is a hint, not a verdict: that counter models the recorded decision
    /// points and can undercount what the body really records.
    /// </para>
    /// <para>
    /// <paramref name="modules"/> need not close over every import. A function
    /// whose requirement an absent module leaves undetermined is skipped
    /// (<see cref="ComplexityAnalyzer.RequiredTracesAreDetermined"/>); one it
    /// has no bearing on is still reported, so a partial set costs exactly the
    /// checks it actually prevents and no others.
    /// </para>
    /// </summary>
    public static IReadOnlyList<(string File, CompilerDiagnostic Diagnostic)> Check(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<VerificationResult> results)
    {
        var extra = new List<(string, CompilerDiagnostic)>();
        if (results.Count == 0) return extra;

        // Only Verified rows can claim to "exercise" a real trace; Failed /
        // Unverified rows don't count toward coverage.
        var byTarget = results
            .Where(r => r.State == VerificationState.Verified)
            .Where(r => !string.IsNullOrEmpty(r.TargetFunction))
            .GroupBy(r => r.TargetFunction)
            .ToDictionary(g => g.Key, g => g.ToList());
        if (byTarget.Count == 0) return extra;

        // FIRST-wins on a duplicate module name, matching `ImportGraphAnalyzer`
        // and `UfcsRewriter.BuildModuleLookup`, and applied at every site in
        // this method that asks "which duplicate is the real module?" — the
        // index, the rewrite's `allModules`, and the list walked below. Two
        // `ModuleDecl`s sharing a name were each rewritten and walked, so one
        // function produced two identical TRULIC3005 diagnostics for one FQN;
        // that is reachable from the LSP, which passes every tracked document
        // and can hold two files declaring the same module mid-edit.
        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var m in modules)
            if (!byName.ContainsKey(m.Name))
                byName[m.Name] = m;
        var canonical = byName.Values.ToList();

        // Compute the requirement over the SAME AST the emitter lowered:
        // callers hand this checker the parsed modules, while the emitter holds
        // the UfcsRewriter-rewritten ones, which carry the resolved
        // match-subject types. Reading the parsed tree made the requirement
        // count arms the emitted switch had dropped, so TRULIC3005 demanded
        // more distinct traces than the emitted code could produce, on a legal
        // program. Rewriting HERE means no call site can forget;
        // `ModuleVcGenerator` does its own rewrite for the same reason.
        //
        // Only the modules that can OWE a diagnostic are rewritten. A module
        // with no executed row is skipped by the walk below whatever its arms
        // say, so rewriting it buys nothing — and this runs on the LSP's
        // per-publish path, where the whole workspace was being lowered to
        // report on one file. The rewrite of a kept module is unchanged: it
        // still resolves against the full `canonical` set.
        var targetedModules = canonical
            .Where(m => m.Declarations.OfType<FunctionDecl>()
                .Any(f => byTarget.ContainsKey($"{m.Name}.{f.Name}")))
            .ToList();
        if (targetedModules.Count == 0) return extra;

        // `moduleLookup` and `calleeEmits` are passed rather than left to be
        // rebuilt: without them `RewriteModule` runs a WHOLE-PROJECT
        // computation once per module, which is quadratic over the module set.
        // Both are built by the same functions over the same list they would
        // have built from, so these are the identical maps, computed once.
        // EVERY argument below is an instance bound HERE, so no project-wide
        // call can hide inside a lambda that makes per-item and per-project
        // work look alike at the call site.
        var canonicalLookup = UfcsRewriter.BuildModuleLookup(canonical);
        var canonicalEmits = UfcsRewriter.BuildCalleeEmits(canonical);

        modules = targetedModules
            .Select(m => UfcsRewriter.RewriteModule(
                m, allModules: canonical, moduleLookup: canonicalLookup,
                calleeEmits: canonicalEmits))
            .ToList();

        foreach (var module in modules)
        {
            foreach (var decl in module.Declarations)
            {
                if (decl is not FunctionDecl func) continue;
                if (func.VerifyBlocks.Count == 0) continue;

                // Declining, rather than answering from a partial set. Rewriting
                // here stops a caller forgetting the transformation; it does NOT
                // stop one supplying an input the transformation cannot work
                // with. The LSP hands this checker its parsed documents, which
                // need not close over every import — a match subject typed
                // through an absent module then stays unresolved, the
                // requirement counts arms the emitter drops, and the editor
                // shows an unsatisfiable TRULIC3005 on a file the CLI verifies
                // clean. CLI and editor must agree about a given file.
                //
                // The question is asked of the ANSWER, not of the input set:
                // `RequiredTracesAreDetermined` reports whether this function's
                // arm-derived count turned on a Boolean typing the rewrite did
                // not record. A membership predicate over the import closure
                // cannot express that — it skips every module behind an absent
                // import, including the functions whose count the absent module
                // has no bearing on, and reports nothing for them with no
                // marker separating "no shortfall" from "not evaluated".
                if (!ComplexityAnalyzer.RequiredTracesAreDetermined(func)) continue;

                var required = ComplexityAnalyzer.RequiredDistinctTraces(func);
                if (required <= 1) continue;

                var fqn = $"{module.Name}.{func.Name}";
                if (!byTarget.TryGetValue(fqn, out var resultsForFunc)) continue;

                // A null trace list means the verify exercised no branches —
                // coerce to the single "no-branches" trace so it hashes
                // consistently.
                var distinctTraces = resultsForFunc
                    .Select(r => HashTraceSequence(r.TraceHashes))
                    .Distinct()
                    .Count();

                if (distinctTraces < required)
                {
                    // Surface the modelled limit when the requirement exceeds
                    // it, as a possibility rather than a verdict (#403):
                    // AchievableDistinctTraces models the recorded decision
                    // points and is neither an upper nor a lower bound on what
                    // the body can really record, so an impossibility claim
                    // could tell an author to rewrite working code. The
                    // actionable advice stays first either way, and the count is
                    // reported as the model's own figure — not "at most", which
                    // would smuggle the upper-bound claim back into the wording.
                    var achievable = BranchSites.AchievableDistinctTraces(func);
                    var advice = achievable < required
                        ? $"; add row(s) that exercise different paths — though the decision points this checker models for '{func.Name}' account for {achievable} distinct trace(s), so the requirement may not be reachable at all"
                        : "; add row(s) that exercise different paths";
                    extra.Add((resultsForFunc[0].SourceFile, new CompilerDiagnostic(
                        Code: DiagnosticCodes.InsufficientHappyPathDistinctTraces,
                        Message: $"Function '{func.Name}' requires {required} distinct happy-path execution trace(s) (TCC-scaled) but the executed verify rows produced only {distinctTraces}{advice}",
                        Severity: DiagnosticSeverity.Error,
                        Location: func.Location)));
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
}
