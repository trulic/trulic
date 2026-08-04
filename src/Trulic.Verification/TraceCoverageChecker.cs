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
    /// </summary>
    public static IReadOnlyList<(string File, CompilerDiagnostic Diagnostic)> Check(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<VerificationResult> results)
    {
        var extra = new List<(string, CompilerDiagnostic)>();
        if (results.Count == 0) return extra;

        // Compute the requirement over the SAME AST the emitter lowered (#602
        // review rounds 2 and 4). Callers hand this checker the parsed modules;
        // the emitter holds the UfcsRewriter-rewritten ones, which carry the
        // resolved match-subject types. Reading the parsed tree made the
        // requirement count arms the emitted switch had dropped, and TRULIC3005
        // demanded more distinct traces than the emitted code could produce — on
        // a legal program. Rewriting HERE rather than asking every caller to
        // means no call site can forget; `ModuleVcGenerator` does its own
        // rewrite for the same reason. Measured inert on the existing corpus:
        // across examples, stdlib, patterns and the four dogfooded directories,
        // 80 functions and 22 matches produce identical required-trace counts
        // and identical live-arm sets either way, so this moves only the shapes
        // whose subject type the parsed tree could not answer for.
        // Declining, rather than answering from a partial set (#602 review
        // round 5). Rewriting HERE stops a caller forgetting the transformation;
        // it does NOT stop one supplying an input the transformation cannot work
        // with. The LSP handed this checker a single open document, so a match
        // subject typed by an IMPORTED alias stayed unresolved, the requirement
        // counted arms the emitter drops, and the editor showed an unsatisfiable
        // TRULIC3005 on a file the CLI verifies clean. CLI and editor must agree
        // about a given file; a checker that quietly downgrades on partial input
        // is how they stopped agreeing. So the requirement is now visible in the
        // checker's behaviour: a module whose imports are not all present is
        // skipped, and reports nothing rather than a number it cannot stand
        // behind.
        // TRANSITIVELY, to a fixed point (#602 review round 6). A one-level
        // predicate — "are this module's direct imports present" — answers
        // "resolvable" for a module whose present import is itself missing one,
        // so the rewrite stops mid-chain and the requirement is again computed
        // over arms codegen drops. That is the partial-input problem this guard
        // exists to refuse, one level further down; a predicate that cannot tell
        // when it is unable to stand behind an answer is not a guard.
        // FIRST-wins on a duplicate module name, matching `ImportGraphAnalyzer`
        // and `UfcsRewriter.BuildModuleLookup` (#602 review round 8). This map
        // was last-wins, which made two components answer "which duplicate is
        // the real module?" differently — the two-models-of-one-question shape
        // this PR has now removed four times, and there is no reason to leave a
        // fifth behind in the code it just added.
        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var m in modules)
            if (!byName.ContainsKey(m.Name))
                byName[m.Name] = m;

        var resolvable = new HashSet<string>(byName.Keys, StringComparer.Ordinal);
        bool changed;
        do
        {
            changed = false;
            // The DEDUPED modules, not the input list (#602 review round 9).
            // Reading the raw list let a discarded duplicate's imports decide
            // the shared name's fate: a missing import on a copy `byName` threw
            // away removed the name from `resolvable`, so the canonical first
            // copy — with a real shortfall — was skipped entirely. Round 8
            // applied first-wins to the index and the rewrite and left this
            // predicate on the raw list, which is the same defect one line
            // further down the method it was fixing.
            foreach (var m in byName.Values)
            {
                if (!resolvable.Contains(m.Name))
                    continue;
                // Unresolvable as soon as ANY import is absent, or is itself
                // unresolvable. Shrinking a set monotonically terminates: each
                // pass either removes a name or stops.
                if (m.Imports.Any(i => !resolvable.Contains(i.ModulePath)))
                {
                    resolvable.Remove(m.Name);
                    changed = true;
                }
            }
        }
        while (changed);

        // Iterate the DEDUPED modules, not the input list. Two `ModuleDecl`s
        // sharing a name were each rewritten and walked, so one function
        // produced two identical TRULIC3005 diagnostics for one FQN — reachable
        // from the LSP, which passes every tracked document and can hold two
        // files declaring the same module mid-edit.
        // Materialise the canonical set BEFORE rewriting, and feed that to the
        // rewrite as well (#602 review round 9, Copilot). `allModules: modules`
        // inside the `Select` lambda read the ORIGINAL list: `modules` is only
        // reassigned once `ToList()` completes, so every rewrite resolved its
        // imports against the un-deduped, unfiltered input while the modules
        // being rewritten were the deduped ones. First-wins therefore needed
        // applying at FOUR sites in this method, not one — the index (round 8),
        // the resolvability predicate, this list, and this lambda's argument —
        // and each was found by a different reviewer.
        //
        // `moduleLookup` and `calleeEmits` are passed rather than left to be
        // rebuilt: without them `RewriteModule` runs a WHOLE-PROJECT computation
        // once per module, which is quadratic over the module set. Both are
        // built by the same functions over the same list they would have built
        // from, so these are the identical maps, computed once.
        //
        // EVERY argument below is an instance bound HERE, and that is the point
        // rather than a coincidence (#602 review round 22). This `Select` has
        // now produced two defects of one kind — round 9's `allModules: modules`
        // reading the pre-dedupe list, and round 21's `BuildCalleeEmits(...)`
        // called per item — because a lambda makes per-item and per-project work
        // look identical at the call site. With nothing project-wide left to
        // call inside it, the third instance has nowhere to happen.
        var canonical = byName.Values
            .Where(m => resolvable.Contains(m.Name))
            .ToList();
        var canonicalLookup = UfcsRewriter.BuildModuleLookup(canonical);
        var canonicalEmits = UfcsRewriter.BuildCalleeEmits(canonical);

        modules = canonical
            .Select(m => UfcsRewriter.RewriteModule(
                m, allModules: canonical, moduleLookup: canonicalLookup,
                calleeEmits: canonicalEmits))
            .ToList();

        // Only Verified rows can claim to "exercise" a real trace; Failed /
        // Unverified rows don't count toward coverage.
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
