using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Coverage;

/// <summary>One reported source line of a function: execution count plus, for decision lines, outcome counts.</summary>
/// <param name="Line">1-based .trulic source line.</param>
/// <param name="Hits">How many executed verify rows reached this line.</param>
/// <param name="CoveredOutcomes">Decision lines only: outcomes taken by at least one row.</param>
/// <param name="TotalOutcomes">Decision lines only: possible outcomes (arms / rows / then+else); 0 for plain lines.</param>
public sealed record LineCoverage(int Line, int Hits, int CoveredOutcomes, int TotalOutcomes)
{
    public bool IsBranchLine => TotalOutcomes > 0;
}

/// <summary>Coverage of one function body, attributed to its source file.</summary>
public sealed record FunctionCoverage(
    string Target, string ModuleName, string SourceFile, IReadOnlyList<LineCoverage> Lines);

/// <summary>
/// Computes source-level coverage of <c>.trulic</c> functions from a
/// verification run: which lines the executed <c>verify</c> rows reached and
/// which decision outcomes (match arms, table rows, if branches) they took.
///
/// <para>Semantics: a function's rows are its executed verify entries
/// (<c>Verified</c> or <c>Failed</c> — proofs are discharged symbolically and
/// conjectures are sampled outside the instrumented path, so neither counts).
/// A line is hit by a row when every decision outcome enclosing it was taken
/// by that row, joined through the emission-time branch table
/// (<see cref="EmittedBranchSite"/>) — authoritative because the emitter records it
/// as it allocates the runtime branch ids. A match guard is its own decision
/// (#403): each leaf of its short-circuit spine reports a false/true outcome,
/// and because a guard runs while its arm is probed, its outcomes are gated by
/// the chain enclosing the match rather than by the arm. Documented blind spot:
/// <c>&amp;&amp;</c>/<c>||</c> short-circuits inside an <c>if</c> condition are
/// not branch-instrumented — only the enclosing decision's outcome is
/// recorded.</para>
/// </summary>
public static class TrulicCoverage
{
    public static IReadOnlyList<FunctionCoverage> Compute(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyList<VerificationResult> results,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(branchTables);
        if (modules.Count != modulePaths.Count)
            throw new ArgumentException(
                $"modules ({modules.Count}) and modulePaths ({modulePaths.Count}) must have the same length.",
                nameof(modulePaths));

        // Executed verify rows per target: each row's branch path becomes a
        // per-row (branchId → outcomes) index so line hits can be counted per
        // row rather than smeared across the function.
        var rowsByTarget = results
            .Where(r => r.Claim == ModuleVcClaim.None
                && !r.EntryName.StartsWith("proof_", StringComparison.Ordinal)
                && !r.EntryName.StartsWith("conjecture_", StringComparison.Ordinal)
                && r.State is VerificationState.Verified or VerificationState.Failed)
            .ToLookup(r => r.TargetFunction, StringComparer.Ordinal);

        var coverage = new List<FunctionCoverage>();
        for (int i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            var path = modulePaths[i];
            foreach (var fn in module.Declarations.OfType<FunctionDecl>())
            {
                if (fn.Body is null) continue; // extern: no Trulic body to cover
                var target = $"{module.Name}.{fn.Name}";
                var rows = rowsByTarget[target].ToList();

                // A `rejects` verify row that tripped a `check` precondition
                // returned before the body ran, so it must not credit body
                // lines. A recorded branch proves the body executed (a body
                // `reject` inside a match arm), so those rows count normally;
                // rows are matched to their assertion by the (line, column)
                // the manifest stamps on each entry.
                var rejectAssertions = fn.VerifyBlocks
                    .SelectMany(v => v.Assertions)
                    .Where(a => a.Expected.RejectsValue is not null)
                    .Select(a => (a.Location.Line, a.Location.Column))
                    .ToHashSet();
                var bodyRowOutcomes = rows
                    .Where(r => r.BranchPath is { Count: > 0 }
                        || !rejectAssertions.Contains((r.Line, r.Column)))
                    .Select(r => IndexOutcomes(r.BranchPath))
                    .ToList();

                var sites = branchTables.GetValueOrDefault(target)
                    ?? Array.Empty<EmittedBranchSite>();
                coverage.Add(new FunctionCoverage(
                    target, module.Name, path,
                    CollectLines(fn, sites, bodyRowOutcomes, allRowCount: rows.Count)));
            }
        }
        return coverage;
    }

    private static Dictionary<int, HashSet<int>> IndexOutcomes(IReadOnlyList<BranchStep>? path)
    {
        var index = new Dictionary<int, HashSet<int>>();
        if (path is null) return index;
        foreach (var step in path)
        {
            if (!index.TryGetValue(step.BranchId, out var outcomes))
                index[step.BranchId] = outcomes = new HashSet<int>();
            outcomes.Add(step.OutcomeId);
        }
        return index;
    }

    private sealed class LineAccumulator
    {
        private readonly SortedDictionary<int, (int Hits, int Covered, int Total)> _lines = new();

        public void AddLine(int line, int hits)
        {
            if (line <= 0) return; // synthesized node without a real location
            _lines.TryGetValue(line, out var existing);
            _lines[line] = (Math.Max(existing.Hits, hits), existing.Covered, existing.Total);
        }

        public void AddBranchLine(int line, int hits, int covered, int total)
        {
            if (line <= 0) return;
            _lines.TryGetValue(line, out var existing);
            // Two decisions on one line (e.g. a nested match) merge their
            // outcome counts, the same way cobertura tools aggregate.
            _lines[line] = (Math.Max(existing.Hits, hits), existing.Covered + covered, existing.Total + total);
        }

        public List<LineCoverage> ToLines() =>
            _lines.Select(kv => new LineCoverage(kv.Key, kv.Value.Hits, kv.Value.Covered, kv.Value.Total)).ToList();
    }

    private sealed record WalkState(
        IReadOnlyDictionary<(int Line, int Column, string Kind), EmittedBranchSite> SiteByLocation,
        IReadOnlyList<Dictionary<int, HashSet<int>>> RowOutcomes,
        LineAccumulator Lines);

    private static List<LineCoverage> CollectLines(
        FunctionDecl fn,
        IReadOnlyList<EmittedBranchSite> sites,
        IReadOnlyList<Dictionary<int, HashSet<int>>> bodyRowOutcomes,
        int allRowCount)
    {
        // Keyed by kind as well as position: a guard whose whole condition is
        // a `match` sits at the same (line, column) as that match, and keying
        // by position alone let one silently shadow the other — dropping its
        // outcomes from the denominator while double-counting the survivor.
        var siteByLocation = new Dictionary<(int, int, string), EmittedBranchSite>();
        foreach (var site in sites)
            siteByLocation[(site.Location.Line, site.Location.Column, site.Kind)] = site;

        var state = new WalkState(siteByLocation, bodyRowOutcomes, new LineAccumulator());
        var chain = new List<(int BranchId, int OutcomeId)>();

        // `check` clauses evaluate at function entry, before the body — every
        // executed row reaches them, including check-rejection rows that never
        // enter the body.
        foreach (var check in fn.Checks)
            state.Lines.AddLine(check.Condition.Location.Line, allRowCount);

        Walk(fn.Body!, state, chain);
        return state.Lines.ToLines();
    }

    /// <summary>Rows that took every outcome on the enclosing decision chain.</summary>
    private static int HitCount(WalkState state, List<(int BranchId, int OutcomeId)> chain)
    {
        var count = 0;
        foreach (var row in state.RowOutcomes)
        {
            var allTaken = true;
            foreach (var (branchId, outcomeId) in chain)
            {
                if (!row.TryGetValue(branchId, out var taken) || !taken.Contains(outcomeId))
                {
                    allTaken = false;
                    break;
                }
            }
            if (allTaken) count++;
        }
        return count;
    }

    private static void Walk(AstNode node, WalkState state, List<(int, int)> chain)
    {
        switch (node)
        {
            case Block block:
                // The chain tightens as the block progresses: statements after
                // a guard-style `if` whose then-block always exits only run
                // when the else outcome was taken (and symmetrically), so they
                // are gated on it — otherwise a `(n > 10) { return ...; }`
                // guard would mark the fall-through path covered when only the
                // guard fired.
                var currentChain = chain;
                foreach (var stmt in block.Statements)
                {
                    state.Lines.AddLine(stmt.Location.Line, HitCount(state, currentChain));
                    Walk(stmt, state, currentChain);
                    if (stmt is IfStatement guard
                        && state.SiteByLocation.TryGetValue(
                            (guard.Location.Line, guard.Location.Column, "if"), out var guardSite))
                    {
                        var thenExits = AlwaysExits(guard.ThenBlock);
                        var elseExits = guard.ElseBlock is not null && AlwaysExits(guard.ElseBlock);
                        if (thenExits)
                            currentChain = Extend(currentChain, guardSite, 0);
                        if (elseExits)
                            currentChain = Extend(currentChain, guardSite, 1);
                    }
                }
                if (block.TrailingExpr is not null)
                {
                    state.Lines.AddLine(block.TrailingExpr.Location.Line, HitCount(state, currentChain));
                    Walk(block.TrailingExpr, state, currentChain);
                }
                break;

            case IfStatement ifs:
                WalkDecision(ifs.Location, "if", state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        Walk(ifs.Condition, state, ch);
                        WalkOutcome(ifs.ThenBlock, site, 1, state, ch);
                        if (ifs.ElseBlock is not null)
                            WalkOutcome(ifs.ElseBlock, site, 0, state, ch);
                    });
                break;

            case IfExpr ife:
                // Instrumented like the statement form (outcome 1 = then,
                // 0 = else); the condition evaluates for every row that
                // reaches the expression, each value side only under its
                // outcome. Branch value lines are reported like match arms,
                // so a multi-line if-expression's untaken side shows as an
                // unhit line rather than vanishing from the denominator (on
                // a single-line if-expression they collapse into the
                // decision line, whose Max-merge keeps the higher hits).
                WalkDecision(ife.Location, "if", state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        Walk(ife.Condition, state, ch);
                        var thenChain = Extend(ch, site, 1);
                        state.Lines.AddLine(ife.ThenBranch.Location.Line, HitCount(state, thenChain));
                        Walk(ife.ThenBranch, state, thenChain);
                        var elseChain = Extend(ch, site, 0);
                        state.Lines.AddLine(ife.ElseBranch.Location.Line, HitCount(state, elseChain));
                        Walk(ife.ElseBranch, state, elseChain);
                    });
                break;

            case MatchExpr match:
                WalkDecision(match.Location, "match", state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        Walk(match.Subject, state, ch);
                        for (int i = 0; i < match.Arms.Count; i++)
                        {
                            var arm = match.Arms[i];
                            var armChain = Extend(ch, site, i);
                            state.Lines.AddLine(arm.Location.Line, HitCount(state, armChain));
                            // A guard runs while the arm is being probed, so it
                            // is gated by the chain enclosing the match, not by
                            // the arm's outcome (#403) — a row that the guard
                            // vetoed still recorded the guard's outcomes.
                            if (arm.Guard is not null) WalkGuard(arm.Guard, state, ch);
                            Walk(arm.Body, state, armChain);
                        }
                    });
                break;

            case TableExpr table:
                WalkDecision(table.Location, "table", state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        foreach (var input in table.InputVars) Walk(input, state, ch);
                        for (int i = 0; i < table.Rows.Count; i++)
                        {
                            var row = table.Rows[i];
                            var rowChain = Extend(ch, site, i);
                            state.Lines.AddLine(row.Location.Line, HitCount(state, rowChain));
                            Walk(row.Result, state, rowChain);
                        }
                    });
                break;

            default:
                // Everything else (let/return/reject/emit bodies, call args,
                // lambdas, ...) may still contain a nested decision — recurse
                // through the shared child surface. Boolean operators are not
                // branch-instrumented (documented blind spot), so their
                // children inherit the current chain.
                foreach (var child in AstWalk.Children(node))
                    Walk(child, state, chain);
                break;
        }
    }

    /// <summary>
    /// Reports a match-arm guard as its own decision (#403). Its outcomes are
    /// the false/true pair of every leaf of the guard's short-circuit spine,
    /// so a guard is fully covered only when each conjunct has been observed
    /// both deciding and passing. Nested decisions inside a leaf inherit the
    /// guard's own chain — the leaf that reached them is not itself gated.
    /// </summary>
    private static void WalkGuard(AstNode guard, WalkState state, List<(int, int)> chain) =>
        WalkDecision(guard.Location, "guard", state, chain,
            walkOutcomes: (_, ch) => Walk(guard, state, ch));

    private static void WalkOutcome(
        Block block, EmittedBranchSite? site, int outcomeId, WalkState state, List<(int, int)> chain)
    {
        var outcomeChain = Extend(chain, site, outcomeId);
        Walk(block, state, outcomeChain);
    }

    /// <summary>
    /// Emits the decision line (with condition coverage when the emitter
    /// instrumented this construct) and delegates to the per-outcome walk.
    /// <paramref name="kind"/> is the emitter's site kind (<c>"if"</c>,
    /// <c>"match"</c>, <c>"table"</c>, <c>"guard"</c>) — part of the lookup key
    /// so two sites sharing a position resolve to the right one.
    /// A construct absent from the branch table — a function without verify
    /// blocks is emitted without instrumentation — degrades to plain line
    /// coverage with an unextended chain.
    /// </summary>
    private static void WalkDecision(
        SourceLocation location, string kind, WalkState state, List<(int, int)> chain,
        Action<EmittedBranchSite?, List<(int, int)>> walkOutcomes)
    {
        state.SiteByLocation.TryGetValue((location.Line, location.Column, kind), out var site);
        var hits = HitCount(state, chain);
        if (site is not null)
        {
            var covered = site.Outcomes.Count(o => AnyRowTook(state, chain, site.BranchId, o.OutcomeId));
            state.Lines.AddBranchLine(location.Line, hits, covered, site.Outcomes.Count);
        }
        else
        {
            state.Lines.AddLine(location.Line, hits);
        }
        walkOutcomes(site, chain);
    }

    private static bool AnyRowTook(
        WalkState state, List<(int, int)> chain, int branchId, int outcomeId)
    {
        var extended = new List<(int, int)>(chain) { (branchId, outcomeId) };
        return HitCount(state, extended) > 0;
    }

    private static List<(int, int)> Extend(List<(int, int)> chain, EmittedBranchSite? site, int outcomeId)
    {
        if (site is null) return chain;
        return new List<(int, int)>(chain) { (site.BranchId, outcomeId) };
    }

    /// <summary>
    /// Conservative exit analysis for the block-progress gating above: true
    /// only when every path through <paramref name="node"/> returns or
    /// rejects. Unsure means false, which degrades to the coarser
    /// hit-if-function-executed accounting rather than under-reporting.
    /// </summary>
    private static bool AlwaysExits(AstNode node) => node switch
    {
        ReturnStatement or RejectStatement => true,
        // A trailing expression is an implicit return — except a
        // statement-shaped match (BlockReturnSemantics), which lowers to a
        // switch statement whose arms drive control flow themselves and can
        // fall through.
        Block { TrailingExpr: MatchExpr trailing } when BlockReturnSemantics.IsStatementShaped(trailing) =>
            AlwaysExits(trailing),
        Block block => block.TrailingExpr is not null
            || (block.Statements.Count > 0 && AlwaysExits(block.Statements[^1])),
        IfStatement ifs => ifs.ElseBlock is not null
            && AlwaysExits(ifs.ThenBlock) && AlwaysExits(ifs.ElseBlock),
        MatchExpr match => match.Arms.Count > 0 && match.Arms.All(a => AlwaysExits(a.Body)),
        _ => false,
    };
}
