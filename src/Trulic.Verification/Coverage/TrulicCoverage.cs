using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Coverage;

/// <summary>
/// The strongest evidence that establishes a decision outcome or a line
/// (#1276), strongest first. Each outcome is credited with the first kind
/// that holds for it. The report counts every kind but <see cref="Dead"/> and
/// <see cref="None"/>; an obligation is met only by <see cref="ByExample"/>,
/// <see cref="ByProofOnly"/> and <see cref="SampledOnly"/>
/// (<see cref="OutcomeCoverage.CountsInReport"/>,
/// <see cref="OutcomeCoverage.MeetsObligation"/>).
/// </summary>
public enum CoverageEvidence
{
    /// <summary>An executed (<c>Verified</c> or <c>Failed</c>) verify row took it.</summary>
    ByExample,

    /// <summary>No row took it; the domain of a proven <c>verify … forall</c>
    /// claim reaches it (Z3 finds an input of the claim's domain whose path
    /// takes it).</summary>
    ByProofOnly,

    /// <summary>No row took it and no proof reaches it; a run of a sampled
    /// <c>verify … forall</c> claim took it.</summary>
    SampledOnly,

    /// <summary>No row that finished, proof or sample establishes it; an
    /// <c>Unverified</c> row ran it (an exception left its run, or its result
    /// could not be judged, #1281). The report counts it; it meets no
    /// obligation, since such a run is no evidence of the outcome's
    /// result.</summary>
    UnverifiedOnly,

    /// <summary>Z3 proves that no legal input reaches it (TRULIC3022). A dead
    /// outcome or line is left out of every total.</summary>
    Dead,

    /// <summary>Nothing establishes it: no row, proof or sample reaches it,
    /// and Z3 did not prove it dead.</summary>
    None,
}

/// <summary>One outcome of a decision on a line, with its evidence.</summary>
/// <param name="Key">The outcome, as the emitter's branch table names it.</param>
/// <param name="Evidence">The strongest evidence that establishes it.</param>
public sealed record OutcomeCoverage(OutcomeKey Key, CoverageEvidence Evidence)
{
    /// <summary>Whether the report counts the outcome as covered: some row,
    /// proof or sample establishes it, or an <c>Unverified</c> row ran
    /// it.</summary>
    public bool CountsInReport => CoverageEvidencePolicy.CountsInReport(Evidence);

    /// <summary>Whether the outcome's evidence meets a coverage obligation:
    /// a row that finished, a proof or a sample, never an
    /// <c>Unverified</c> row alone.</summary>
    public bool MeetsObligation => CoverageEvidencePolicy.MeetsObligation(Evidence);
}

/// <summary>One reported source line of a function: execution count plus, for decision lines, outcome counts.</summary>
/// <param name="Line">1-based .trulic source line.</param>
/// <param name="Hits">How many executed (<c>Verified</c> or <c>Failed</c>) verify rows reached this line.</param>
/// <param name="ExampleOutcomes">Decision lines only: outcomes taken by at
/// least one such row, the examples' count alone (review N9). Neither the
/// report's figure, which also counts a proof, a sample and an
/// <c>Unverified</c> row (<see cref="ReportedOutcomes"/>), nor the obligation's,
/// which also counts a proof and a sample (<see cref="ObligedOutcomes"/>).</param>
/// <param name="TotalOutcomes">Decision lines only: possible outcomes (arms / rows / then+else / a false+true pair per guard leaf), dead ones left out; 0 for plain lines.</param>
public sealed record LineCoverage(int Line, int Hits, int ExampleOutcomes, int TotalOutcomes)
{
    public bool IsBranchLine => TotalOutcomes > 0;

    /// <summary>How many proven <c>forall</c> claims reach this line.</summary>
    public int ProofHits { get; init; }

    /// <summary>How many sampled <c>forall</c> claims ran this line.</summary>
    public int SampledHits { get; init; }

    /// <summary>How many <c>Unverified</c> verify rows ran this line (#1281).</summary>
    public int UnverifiedHits { get; init; }

    /// <summary>The strongest evidence that establishes the line:
    /// <see cref="CoverageEvidence.Dead"/> only when every decision path to it
    /// holds an outcome Z3 proves dead.</summary>
    public CoverageEvidence Evidence { get; init; } = CoverageEvidence.None;

    /// <summary>Decision lines only: every outcome of the decisions on the
    /// line, dead ones included, with its evidence.</summary>
    public IReadOnlyList<OutcomeCoverage> Outcomes { get; init; } = Array.Empty<OutcomeCoverage>();

    /// <summary>Decision lines only: the outcomes the report counts as
    /// covered (<see cref="OutcomeCoverage.CountsInReport"/>), an
    /// <c>Unverified</c> row's included. A report's figure, never an
    /// obligation's: that is <see cref="ObligedOutcomes"/>.</summary>
    public int ReportedOutcomes => Outcomes.Count(o => o.CountsInReport);

    /// <summary>Decision lines only: the outcomes whose evidence meets a
    /// coverage obligation (<see cref="OutcomeCoverage.MeetsObligation"/>); an
    /// outcome only an <c>Unverified</c> row ran is not one of them.</summary>
    public int ObligedOutcomes => Outcomes.Count(o => o.MeetsObligation);

    /// <summary>Whether the report counts the line as run
    /// (<see cref="CoverageEvidencePolicy.CountsInReport"/> of
    /// <see cref="Evidence"/>).</summary>
    public bool CountsInReport => CoverageEvidencePolicy.CountsInReport(Evidence);

    /// <summary>Whether the line's evidence meets a coverage obligation
    /// (<see cref="CoverageEvidencePolicy.MeetsObligation"/> of
    /// <see cref="Evidence"/>): false for a line only an <c>Unverified</c> row
    /// ran. A dead line owes none; its <see cref="Evidence"/> says so.</summary>
    public bool MeetsObligation => CoverageEvidencePolicy.MeetsObligation(Evidence);
}

/// <summary>
/// How a set of decision outcomes splits by the evidence that establishes
/// each (#1276): the counts per <see cref="CoverageEvidence"/> kind. The mix is
/// the figure a report shows; it adds no percentage.
/// </summary>
public sealed record EvidenceMix(int ByExample, int ByProofOnly, int SampledOnly, int UnverifiedOnly, int Dead, int None)
{
    /// <summary>The mix of no outcomes.</summary>
    public static EvidenceMix Empty { get; } = new(0, 0, 0, 0, 0, 0);

    /// <summary>Every outcome counted, dead ones included.</summary>
    public int Outcomes => ByExample + ByProofOnly + SampledOnly + UnverifiedOnly + Dead + None;

    /// <summary>The mix of <paramref name="outcomes"/>.</summary>
    public static EvidenceMix Of(IEnumerable<OutcomeCoverage> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        int example = 0, proof = 0, sampled = 0, unverified = 0, dead = 0, none = 0;
        foreach (var outcome in outcomes)
        {
            switch (outcome.Evidence)
            {
                case CoverageEvidence.ByExample: example++; break;
                case CoverageEvidence.ByProofOnly: proof++; break;
                case CoverageEvidence.SampledOnly: sampled++; break;
                case CoverageEvidence.UnverifiedOnly: unverified++; break;
                case CoverageEvidence.Dead: dead++; break;
                case CoverageEvidence.None: none++; break;
                default: throw new ArgumentOutOfRangeException(nameof(outcomes), outcome.Evidence, "unclassified evidence kind");
            }
        }
        return new EvidenceMix(example, proof, sampled, unverified, dead, none);
    }

    /// <summary>The sum of two mixes.</summary>
    public EvidenceMix Add(EvidenceMix other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new EvidenceMix(
            ByExample + other.ByExample, ByProofOnly + other.ByProofOnly,
            SampledOnly + other.SampledOnly, UnverifiedOnly + other.UnverifiedOnly,
            Dead + other.Dead, None + other.None);
    }
}

/// <summary>Coverage of one function body, attributed to its source file.</summary>
public sealed record FunctionCoverage(
    string Target, string ModuleName, string SourceFile, IReadOnlyList<LineCoverage> Lines)
{
    /// <summary>Every decision outcome of the body, with its evidence.</summary>
    public IEnumerable<OutcomeCoverage> Outcomes => Lines.SelectMany(l => l.Outcomes);

    /// <summary>How the body's outcomes split by evidence.</summary>
    public EvidenceMix Mix => EvidenceMix.Of(Outcomes);

    /// <summary>The body's outcomes that owe a coverage obligation and do
    /// not meet it (<see cref="OutcomeCoverage.MeetsObligation"/>): every
    /// outcome but a dead one whose evidence is not a row that finished, a
    /// proof or a sample. An outcome only an <c>Unverified</c> row ran is
    /// one of them.</summary>
    public IEnumerable<OutcomeCoverage> UnmetObligations() =>
        Outcomes.Where(o => o.Evidence != CoverageEvidence.Dead && !o.MeetsObligation);
}

/// <summary>
/// What a <c>verify … forall</c> claim reached of its function's body, for
/// coverage: the outcomes a proven claim's domain reaches
/// (<see cref="Sampled"/> false), or the outcomes a sampled claim's runs took
/// (true). <see cref="Reached"/> is null when the claim reaches no part of the
/// body; such a claim credits nothing.
/// </summary>
/// <param name="Target">The claim's function, <c>Module.Function</c>.</param>
/// <param name="Reached">The outcomes it reaches; empty when it reaches the
/// body but no decision in it.</param>
/// <param name="Sampled">True for a sampled claim, false for a proven one.</param>
public sealed record ClaimCredit(string Target, IReadOnlySet<OutcomeKey>? Reached, bool Sampled);

/// <summary>
/// Computes source-level coverage of <c>.trulic</c> functions from a
/// verification run: which lines the executed <c>verify</c> rows reached and
/// which decision outcomes (match arms, table rows, if branches) they took.
///
/// <para>Semantics: a function's rows are its verify entries that ran:
/// <c>Verified</c> and <c>Failed</c> ones, and <c>Unverified</c> ones, which
/// credit the report and no obligation
/// (<see cref="CoverageEvidence.UnverifiedOnly"/>). Each row's body-entry
/// record (<see cref="VerificationResult.Calls"/>, #1281) says how far it got:
/// a <c>check</c> line is credited only by the rows whose call reached that
/// clause, and the body's lines only by the rows whose call began the body,
/// up to the statement the call left from (a <c>return</c>, a rejection or a
/// throw). A <c>forall</c> claim is no row: it
/// credits what it reached (<see cref="ClaimCredit"/>), as proof or sample
/// evidence (<see cref="CoverageEvidence"/>), and a <c>Failed</c> one credits
/// nothing. A line is hit by a row when every decision outcome enclosing it
/// was taken by that row, joined through the emission-time branch table
/// (<see cref="EmittedBranchSite"/>) — authoritative because the emitter records it
/// as it allocates the runtime branch ids — and reached by a claim when the
/// claim reaches every such outcome. An outcome Z3 proves dead
/// (<c>deadOutcomes</c>) is left out of the totals, and so is a line every
/// path to which holds one. A match guard is its own decision
/// (#403): each leaf of its short-circuit spine reports a false/true outcome,
/// and because a guard runs while its arm is probed, its outcomes are gated by
/// the chain enclosing the match rather than by the arm. Documented blind spot:
/// <c>&amp;&amp;</c>/<c>||</c> short-circuits inside an <c>if</c> condition are
/// not branch-instrumented — only the enclosing decision's outcome is
/// recorded.</para>
/// </summary>
public static class TrulicCoverage
{
    /// <summary>
    /// Coverage of <paramref name="run"/>: its rows, the outcomes its proven
    /// claims reach (<see cref="VerifyRun.ClaimOutcomes"/>) and the outcomes Z3
    /// proves dead (<see cref="VerifyRun.DeadOutcomes"/>).
    /// </summary>
    public static IReadOnlyList<FunctionCoverage> Compute(VerifyRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables,
            ClaimCredits(run), run.DeadOutcomes);
    }

    /// <summary>
    /// The credit of each <c>verify … forall</c> claim of <paramref name="run"/>
    /// that holds: a proven claim reaches the outcomes Z3 found for it, and a
    /// sampled one the outcomes its samples ran. A failed, refused or
    /// unverified claim credits nothing.
    /// </summary>
    public static IReadOnlyList<ClaimCredit> ClaimCredits(VerifyRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var credits = new List<ClaimCredit>();
        foreach (var result in run.Results)
        {
            if (!VerificationStatePolicy.IsForall(result) || result.State != VerificationState.Verified) continue;
            var reached = run.ClaimOutcomes.GetValueOrDefault(VerifyRun.ClaimKey(result.TargetFunction, result.EntryName));
            credits.Add(new ClaimCredit(
                result.TargetFunction, reached?.ToHashSet(), Sampled: !VerificationStatePolicy.IsProven(result)));
        }
        return credits;
    }

    /// <summary>How the outcomes of each module's functions split by
    /// evidence, keyed by module name.</summary>
    public static IReadOnlyDictionary<string, EvidenceMix> MixByModule(IEnumerable<FunctionCoverage> functions)
    {
        ArgumentNullException.ThrowIfNull(functions);
        var mixes = new SortedDictionary<string, EvidenceMix>(StringComparer.Ordinal);
        foreach (var fn in functions)
            mixes[fn.ModuleName] = mixes.GetValueOrDefault(fn.ModuleName, EvidenceMix.Empty).Add(fn.Mix);
        return mixes;
    }

    public static IReadOnlyList<FunctionCoverage> Compute(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyList<VerificationResult> results,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        IReadOnlyList<ClaimCredit>? claims = null,
        IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>>? deadOutcomes = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(branchTables);
        if (modules.Count != modulePaths.Count)
            throw new ArgumentException(
                $"modules ({modules.Count}) and modulePaths ({modulePaths.Count}) must have the same length.",
                nameof(modulePaths));

        // Verify rows that ran, per target: each row's branch path becomes a
        // per-row (branchId → outcomes) index so line hits can be counted per
        // row rather than smeared across the function.
        var rowsByTarget = results
            .Where(r => r.Claim == ModuleVcClaim.None
                && !VerificationStatePolicy.IsForall(r)
                && r.State is VerificationState.Verified or VerificationState.Failed or VerificationState.Unverified)
            .ToLookup(r => r.TargetFunction, StringComparer.Ordinal);
        var claimsByTarget = (claims ?? Array.Empty<ClaimCredit>())
            .ToLookup(c => c.Target, StringComparer.Ordinal);
        var noDead = new HashSet<OutcomeKey>();

        var coverage = new List<FunctionCoverage>();
        for (int i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            var path = modulePaths[i];
            foreach (var fn in module.Declarations.OfType<FunctionDecl>())
            {
                if (fn.Body is null) continue; // extern: no Trulic body to cover
                var target = $"{module.Name}.{fn.Name}";
                var ends = StatementEnds(fn.Body);
                var rows = rowsByTarget[target].Select(r => RowRun.Of(r, target, ends)).ToList();

                var sites = branchTables.GetValueOrDefault(target)
                    ?? Array.Empty<EmittedBranchSite>();
                var evidence = new ClaimEvidence(
                    [.. claimsByTarget[target]],
                    deadOutcomes?.GetValueOrDefault(target) ?? noDead);
                coverage.Add(new FunctionCoverage(
                    target, module.Name, path,
                    CollectLines(fn, sites, rows, evidence)));
            }
        }
        return coverage;
    }

    /// <summary>The outcomes each branch site took in the steps
    /// [<paramref name="from"/>, <paramref name="to"/>) of the path.</summary>
    private static Dictionary<int, HashSet<int>> IndexOutcomes(IReadOnlyList<BranchStep> path, int from, int to)
    {
        var index = new Dictionary<int, HashSet<int>>();
        for (var i = from; i < to; i++)
        {
            var step = path[i];
            if (!index.TryGetValue(step.BranchId, out var outcomes))
                index[step.BranchId] = outcomes = new HashSet<int>();
            outcomes.Add(step.OutcomeId);
        }
        return index;
    }

    /// <summary>
    /// What one call of the target ran, read from its body-entry record: the
    /// last line of the statement it left the body from
    /// (<see cref="RanThrough"/>), the line that statement begins on
    /// (<see cref="LeftAt"/>), and the outcomes the call took, read from its
    /// own span of the row's path, callees' steps included (their branch ids
    /// never alias the target's, <see cref="EmittedBranchSite"/>).
    /// </summary>
    /// <param name="RanThrough">A body line on the call's path ran when it is
    /// at or before this line: statements on one path run in source order,
    /// and the call left from inside the statement that ends here. It is 0
    /// when the call did not begin the body, so it ran no body line.</param>
    /// <param name="LeftAt">The line the statement the call left from begins
    /// on. A decision after it and up to <see cref="RanThrough"/> lies inside
    /// that statement, where the call may have left before reaching it: the
    /// call ran such a decision only when it recorded one of its
    /// outcomes.</param>
    private sealed record CallRun(int RanThrough, int LeftAt, Dictionary<int, HashSet<int>> Outcomes)
    {
        /// <summary>The call ran <paramref name="line"/> and took every
        /// outcome on <paramref name="chain"/>; when <paramref name="site"/>
        /// names the decision on that line, the call also reached it.</summary>
        public bool Ran(int line, List<Step> chain, int? site)
        {
            if (line > RanThrough) return false;
            foreach (var step in chain)
            {
                if (!Outcomes.TryGetValue(step.BranchId, out var taken) || !taken.Contains(step.OutcomeId))
                    return false;
            }
            return site is not { } branchId || line <= LeftAt || Outcomes.ContainsKey(branchId);
        }
    }

    /// <summary>
    /// What one verify row ran of its target, read from its body-entry
    /// records: how many of the target's <c>check</c> clauses it reached (the
    /// most any call of the target reached), and what each call of the target
    /// ran (<see cref="Calls"/>). A row runs a line when one call ran it on
    /// that call's own outcomes: a row that calls the target twice, on two
    /// paths, runs no line neither call ran. A row whose run made no call of
    /// the target, as when its input fails an alias first, reached nothing.
    /// </summary>
    private sealed record RowRun(int ChecksReached, bool Unverified, IReadOnlyList<CallRun> Calls)
    {
        public static RowRun Of(VerificationResult row, string target, IReadOnlyDictionary<int, int> statementEnds)
        {
            var checks = 0;
            var calls = new List<CallRun>();
            var path = row.BranchPath ?? [];
            foreach (var call in row.Calls ?? [])
            {
                if (!string.Equals(call.Function, target, StringComparison.Ordinal)) continue;
                checks = Math.Max(checks, call.ChecksReached);
                var from = Math.Clamp(call.PathFrom, 0, path.Count);
                var to = Math.Clamp(call.PathTo, from, path.Count);
                // A call that did not begin the body records LastLine 0.
                calls.Add(new CallRun(
                    statementEnds.GetValueOrDefault(call.LastLine, call.LastLine),
                    call.LastLine,
                    IndexOutcomes(path, from, to)));
            }
            return new RowRun(checks, row.State == VerificationState.Unverified, calls);
        }

        /// <summary>One call of the target ran <paramref name="line"/> on
        /// <paramref name="chain"/> (<see cref="CallRun.Ran"/>).</summary>
        public bool Ran(int line, List<Step> chain, int? site)
        {
            foreach (var call in Calls)
            {
                if (call.Ran(line, chain, site)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The last line of each body statement, keyed by the line it starts on:
    /// the largest line any node inside it starts on. Two statements that
    /// start on one line keep the larger end. A statement is each node the
    /// emitter stores <c>__line</c> for (<c>ExpressionEmitter.EmitStatement</c>
    /// and a block's trailing expression): a block's statements and its
    /// trailing expression, nested blocks included, and each arm body that is
    /// not a block of a <c>match</c> the emitter lowers to a switch statement
    /// (<c>EmitMatchStatement</c> → <c>EmitArmBody</c>). Such a match is a
    /// block statement, a statement-shaped trailing match, or the arm body of
    /// another such match (review B2).
    /// </summary>
    internal static Dictionary<int, int> StatementEnds(Block body)
    {
        var ends = new Dictionary<int, int>();
        var statementMatches = new HashSet<MatchExpr>(ReferenceEqualityComparer.Instance);
        Visit(body);
        return ends;

        // The largest line a node inside `node` starts on.
        int Visit(AstNode node)
        {
            var last = node.Location.Line;
            var match = node as MatchExpr;
            var armsAreStatements = match is not null && statementMatches.Contains(match);
            foreach (var child in AstWalk.Children(node))
            {
                var statement = node is Block
                    || (armsAreStatements && child is not Block && match!.Arms.Any(a => ReferenceEquals(a.Body, child)));
                if (statement)
                    MarkStatementMatch(child, trailing: node is Block block && ReferenceEquals(child, block.TrailingExpr));
                var end = Visit(child);
                if (statement)
                    ends[child.Location.Line] = Math.Max(ends.GetValueOrDefault(child.Location.Line), end);
                last = Math.Max(last, end);
            }
            return last;
        }

        // A statement the emitter lowers through EmitMatchStatement: a match
        // in statement position, and in trailing position only when it is
        // statement-shaped (else it is the value a `return` carries).
        void MarkStatementMatch(AstNode statement, bool trailing)
        {
            switch (statement)
            {
                case MatchExpr m when !trailing || BlockReturnSemantics.IsStatementShaped(m):
                    statementMatches.Add(m);
                    break;
                case ExprStatement { Expression: MatchExpr m } when !trailing:
                    statementMatches.Add(m);
                    break;
            }
        }
    }

    /// <summary>The claims of one function and the outcomes of its body Z3 proves dead.</summary>
    private sealed record ClaimEvidence(IReadOnlyList<ClaimCredit> Claims, IReadOnlySet<OutcomeKey> Dead);

    /// <summary>What reaches one contribution to a line: the rows that
    /// finished, the <c>Unverified</c> rows, the proven and the sampled
    /// claims, and whether its path holds a dead outcome.</summary>
    private readonly record struct Reach(int Rows, int Unverified, int Proofs, int Samples, bool Dead)
    {
        // The ranking is CoveragePolicy.trulic's; this only passes it what reaches.
        public CoverageEvidence Evidence =>
            CoverageEvidencePolicy.EvidenceOf(Rows > 0, Proofs > 0, Samples > 0, Unverified > 0, Dead);
    }

    private sealed class LineAccumulator
    {
        private sealed class Entry
        {
            public int Hits, Unverified, Proofs, Samples, Covered, Total;
            public bool AllDead = true;
            public readonly List<OutcomeCoverage> Outcomes = new();
        }

        private readonly SortedDictionary<int, Entry> _lines = new();

        private Entry? Merge(int line, Reach reach)
        {
            if (line <= 0) return null; // synthesized node without a real location
            if (!_lines.TryGetValue(line, out var entry))
                _lines[line] = entry = new Entry();
            entry.Hits = Math.Max(entry.Hits, reach.Rows);
            entry.Unverified = Math.Max(entry.Unverified, reach.Unverified);
            entry.Proofs = Math.Max(entry.Proofs, reach.Proofs);
            entry.Samples = Math.Max(entry.Samples, reach.Samples);
            entry.AllDead &= reach.Dead;
            return entry;
        }

        public void AddLine(int line, Reach reach) => Merge(line, reach);

        public void AddBranchLine(int line, Reach reach, IReadOnlyList<OutcomeCoverage> outcomes)
        {
            if (Merge(line, reach) is not { } entry) return;
            // Two decisions on one line (e.g. a nested match) merge their
            // outcome counts, the same way cobertura tools aggregate. A dead
            // outcome is in no total.
            entry.Covered += outcomes.Count(o => o.Evidence == CoverageEvidence.ByExample);
            entry.Total += outcomes.Count(o => o.Evidence != CoverageEvidence.Dead);
            entry.Outcomes.AddRange(outcomes);
        }

        public List<LineCoverage> ToLines() =>
            _lines.Select(kv => new LineCoverage(kv.Key, kv.Value.Hits, kv.Value.Covered, kv.Value.Total)
            {
                ProofHits = kv.Value.Proofs,
                SampledHits = kv.Value.Samples,
                UnverifiedHits = kv.Value.Unverified,
                Evidence = new Reach(kv.Value.Hits, kv.Value.Unverified, kv.Value.Proofs, kv.Value.Samples, kv.Value.AllDead).Evidence,
                Outcomes = [.. kv.Value.Outcomes],
            }).ToList();
    }

    /// <summary>One outcome on a decision chain: the runtime branch id and
    /// outcome id the rows report, and the key the claims and the dead set
    /// name it by.</summary>
    private readonly record struct Step(int BranchId, int OutcomeId, OutcomeKey Key);

    private sealed record WalkState(
        IReadOnlyDictionary<(int Line, int Column, BranchSiteKind Kind), EmittedBranchSite> SiteByLocation,
        IReadOnlyList<RowRun> Rows,
        ClaimEvidence Evidence,
        LineAccumulator Lines);

    private static List<LineCoverage> CollectLines(
        FunctionDecl fn,
        IReadOnlyList<EmittedBranchSite> sites,
        IReadOnlyList<RowRun> rows,
        ClaimEvidence evidence)
    {
        // Keyed by kind as well as position: a guard whose whole condition is
        // a `match` sits at the same (line, column) as that match, and keying
        // by position alone let one silently shadow the other — dropping its
        // outcomes from the denominator while double-counting the survivor.
        var siteByLocation = new Dictionary<(int, int, BranchSiteKind), EmittedBranchSite>();
        foreach (var site in sites)
            siteByLocation[(site.Location.Line, site.Location.Column, site.Kind)] = site;

        var state = new WalkState(siteByLocation, rows, evidence, new LineAccumulator());
        var chain = new List<Step>();

        // `check` clauses evaluate in order before the body: a clause's line
        // is credited by the rows whose call reached it, so a row an earlier
        // clause rejected stops there. A claim that reaches the body passed
        // them all.
        // The claims reach the checks as they reach the body's start.
        var entry = ReachOf(state, chain, 0);
        for (var clause = 0; clause < fn.Checks.Count; clause++)
        {
            var reached = rows.Where(r => r.ChecksReached > clause).ToList();
            state.Lines.AddLine(fn.Checks[clause].Condition.Location.Line, entry with
            {
                Rows = reached.Count(r => !r.Unverified),
                Unverified = reached.Count(r => r.Unverified),
            });
        }

        Walk(fn.Body!, state, chain);
        return state.Lines.ToLines();
    }

    /// <summary>Rows with a call that ran on into the body as far as
    /// <paramref name="line"/> and took every outcome on the enclosing
    /// decision chain, and, when <paramref name="site"/> names the decision
    /// on the line, reached it (<see cref="CallRun.Ran"/>): those that
    /// finished, and the <c>Unverified</c> ones.</summary>
    private static (int Rows, int Unverified) HitCount(WalkState state, List<Step> chain, int line, int? site)
    {
        int rows = 0, unverified = 0;
        foreach (var row in state.Rows)
        {
            if (!row.Ran(line, chain, site)) continue;
            if (row.Unverified) unverified++;
            else rows++;
        }
        return (rows, unverified);
    }

    /// <summary>Claims of the given kind that reach every outcome on the
    /// chain. A claim that reaches no part of the body reaches nothing.</summary>
    private static int ClaimCount(WalkState state, List<Step> chain, bool sampled) =>
        state.Evidence.Claims.Count(claim =>
            claim.Sampled == sampled
            && claim.Reached is { } reached
            && chain.All(step => reached.Contains(step.Key)));

    /// <summary>What reaches <paramref name="line"/> on
    /// <paramref name="chain"/>, and the decision <paramref name="site"/>
    /// names there, if any.</summary>
    private static Reach ReachOf(WalkState state, List<Step> chain, int line, int? site = null)
    {
        var (rows, unverified) = HitCount(state, chain, line, site);
        return new(
            rows,
            unverified,
            ClaimCount(state, chain, sampled: false),
            ClaimCount(state, chain, sampled: true),
            chain.Any(step => state.Evidence.Dead.Contains(step.Key)));
    }

    private static void AddLine(WalkState state, int line, List<Step> chain) =>
        state.Lines.AddLine(line, ReachOf(state, chain, line));

    private static void Walk(AstNode node, WalkState state, List<Step> chain)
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
                    AddLine(state, stmt.Location.Line, currentChain);
                    Walk(stmt, state, currentChain);
                    if (stmt is IfStatement guard
                        && state.SiteByLocation.TryGetValue(
                            (guard.Location.Line, guard.Location.Column, BranchSiteKind.If), out var guardSite))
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
                    AddLine(state, block.TrailingExpr.Location.Line, currentChain);
                    Walk(block.TrailingExpr, state, currentChain);
                }
                break;

            case IfStatement ifs:
                WalkDecision(ifs.Location, BranchSiteKind.If, state, chain,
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
                WalkDecision(ife.Location, BranchSiteKind.If, state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        Walk(ife.Condition, state, ch);
                        var thenChain = Extend(ch, site, 1);
                        AddLine(state, ife.ThenBranch.Location.Line, thenChain);
                        Walk(ife.ThenBranch, state, thenChain);
                        var elseChain = Extend(ch, site, 0);
                        AddLine(state, ife.ElseBranch.Location.Line, elseChain);
                        Walk(ife.ElseBranch, state, elseChain);
                    });
                break;

            case MatchExpr match:
                WalkDecision(match.Location, BranchSiteKind.Match, state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        Walk(match.Subject, state, ch);
                        for (int i = 0; i < match.Arms.Count; i++)
                        {
                            var arm = match.Arms[i];
                            var armChain = Extend(ch, site, i);
                            AddLine(state, arm.Location.Line, armChain);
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
                WalkDecision(table.Location, BranchSiteKind.Table, state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        foreach (var input in table.InputVars) Walk(input, state, ch);
                        for (int i = 0; i < table.Rows.Count; i++)
                        {
                            var row = table.Rows[i];
                            var rowChain = Extend(ch, site, i);
                            AddLine(state, row.Location.Line, rowChain);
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
    private static void WalkGuard(AstNode guard, WalkState state, List<Step> chain) =>
        WalkDecision(guard.Location, BranchSiteKind.Guard, state, chain,
            walkOutcomes: (_, ch) => Walk(guard, state, ch));

    private static void WalkOutcome(
        Block block, EmittedBranchSite? site, int outcomeId, WalkState state, List<Step> chain)
    {
        var outcomeChain = Extend(chain, site, outcomeId);
        Walk(block, state, outcomeChain);
    }

    /// <summary>
    /// Emits the decision line (with condition coverage when the emitter
    /// instrumented this construct) and delegates to the per-outcome walk.
    /// <paramref name="kind"/> is part of the lookup key so two sites sharing
    /// a position resolve to the right one.
    /// A construct absent from the branch table — a function without verify
    /// blocks is emitted without instrumentation — degrades to plain line
    /// coverage with an unextended chain.
    /// </summary>
    private static void WalkDecision(
        SourceLocation location, BranchSiteKind kind, WalkState state, List<Step> chain,
        Action<EmittedBranchSite?, List<Step>> walkOutcomes)
    {
        state.SiteByLocation.TryGetValue((location.Line, location.Column, kind), out var site);
        // A row reaches the decision only by a call that recorded one of its
        // outcomes, when the call left from the statement the decision is
        // inside of, after that statement's first line (CallRun.LeftAt).
        var reach = ReachOf(state, chain, location.Line, site?.BranchId);
        if (site is not null)
        {
            // Each outcome takes the strongest evidence of the chain extended
            // by it: a row that took it, a claim that reaches it, or the dead
            // set naming it (or an outcome enclosing it).
            var outcomes = site.Outcomes
                .Select(o => new OutcomeCoverage(
                    OutcomeKey.At(site.Location, site.Kind, o.OutcomeId),
                    ReachOf(state, Extend(chain, site, o.OutcomeId), location.Line).Evidence))
                .ToList();
            state.Lines.AddBranchLine(location.Line, reach, outcomes);
        }
        else
        {
            state.Lines.AddLine(location.Line, reach);
        }
        walkOutcomes(site, chain);
    }

    private static List<Step> Extend(List<Step> chain, EmittedBranchSite? site, int outcomeId)
    {
        if (site is null) return chain;
        return new List<Step>(chain) { new(site.BranchId, outcomeId, OutcomeKey.At(site.Location, site.Kind, outcomeId)) };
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
