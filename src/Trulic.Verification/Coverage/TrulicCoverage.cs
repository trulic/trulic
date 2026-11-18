using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Mutation;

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
    public bool RequiresEvidence { get; init; } = true;
    /// <summary>The evidence the obligation reads: <see cref="Evidence"/>
    /// with a <c>Failed</c> row read as a row that ran with no judged result,
    /// as an <c>Unverified</c> one is (#302). It differs from
    /// <see cref="Evidence"/> only where a <c>Failed</c> row is the only row
    /// that took the outcome.</summary>
    public CoverageEvidence ObligationEvidence { get; init; } = Evidence;

    /// <summary>Whether the report counts the outcome as covered: some row,
    /// proof or sample establishes it, or an <c>Unverified</c> row ran
    /// it.</summary>
    public bool CountsInReport => CoverageEvidencePolicy.CountsInReport(Evidence);

    /// <summary>Whether the outcome's evidence meets a coverage obligation:
    /// a <c>Verified</c> row, a proof or a sample, never a <c>Failed</c> or
    /// <c>Unverified</c> row alone (<see cref="ObligationEvidence"/>).</summary>
    public bool MeetsObligation => CoverageEvidencePolicy.MeetsObligation(ObligationEvidence);

    /// <summary>The rows of other functions that took the outcome, when its
    /// evidence is <see cref="CoverageEvidence.ByExample"/> and no row of the
    /// function's own took it: the credit came through callers (#1278 D).
    /// Empty otherwise. A sub-count of by example, not a kind of its own.</summary>
    public IReadOnlyList<VerificationResult> ThroughCallers { get; init; } = [];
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
    /// <summary>Of <see cref="ByExample"/>, the outcomes only rows of other
    /// functions took (<see cref="OutcomeCoverage.ThroughCallers"/>, #1278 D).</summary>
    public int ThroughCallers { get; init; }

    /// <summary>The mix of no outcomes.</summary>
    public static EvidenceMix Empty { get; } = new(0, 0, 0, 0, 0, 0);

    /// <summary>Every outcome counted, dead ones included.</summary>
    public int Outcomes => ByExample + ByProofOnly + SampledOnly + UnverifiedOnly + Dead + None;

    /// <summary>The mix of <paramref name="outcomes"/>.</summary>
    public static EvidenceMix Of(IEnumerable<OutcomeCoverage> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        int example = 0, proof = 0, sampled = 0, unverified = 0, dead = 0, none = 0, callers = 0;
        foreach (var outcome in outcomes)
        {
            if (outcome.ThroughCallers.Count > 0) callers++;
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
        return new EvidenceMix(example, proof, sampled, unverified, dead, none) { ThroughCallers = callers };
    }

    /// <summary>The sum of two mixes.</summary>
    public EvidenceMix Add(EvidenceMix other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new EvidenceMix(
            ByExample + other.ByExample, ByProofOnly + other.ByProofOnly,
            SampledOnly + other.SampledOnly, UnverifiedOnly + other.UnverifiedOnly,
            Dead + other.Dead, None + other.None)
        {
            ThroughCallers = ThroughCallers + other.ThroughCallers,
        };
    }
}

/// <summary>Coverage of one outcome owner, attributed to its source file.</summary>
public sealed record FunctionCoverage(
    string Target, string ModuleName, string SourceFile, IReadOnlyList<LineCoverage> Lines)
{
    /// <summary>Source CC over the arms and rows the emitter keeps (§6.6.2), absent when the
    /// coverage was computed with no semantic analysis to measure it on.</summary>
    public int? CyclomaticComplexity { get; init; }

    /// <summary>Source metadata without a modeled body measurement.</summary>
    public bool IsMetadataOnly { get; init; }

    /// <summary>Every decision outcome of the body, with its evidence.</summary>
    public IEnumerable<OutcomeCoverage> Outcomes => Lines.SelectMany(l => l.Outcomes);

    /// <summary>How the body's outcomes split by evidence.</summary>
    public EvidenceMix Mix => EvidenceMix.Of(Outcomes);

    /// <summary>How many rows began the body, its own and its callers'
    /// (#1278 D), retained as report metadata.</summary>
    public int RowsThatRanBody { get; init; }

    /// <summary>Every row that ran the body, by the row and the calls of this
    /// function it made, each with the outcomes of this function it took,
    /// own rows first: what a doc page quotes for the outcomes callers
    /// took.</summary>
    public IReadOnlyList<(VerificationResult Row, IReadOnlyList<(CallRecord Call, IReadOnlySet<OutcomeKey> Took)> Calls)> Runs { get; init; } = [];

    /// <summary>The body's outcomes that owe a coverage obligation and do
    /// not meet it (<see cref="OutcomeCoverage.MeetsObligation"/>): every
    /// outcome but a dead one whose evidence is not a row that finished, a
    /// proof or a sample. An outcome only an <c>Unverified</c> row ran is
    /// one of them.</summary>
    public IEnumerable<OutcomeCoverage> UnmetObligations() =>
        Outcomes.Where(o => o.RequiresEvidence && o.Evidence != CoverageEvidence.Dead && !o.MeetsObligation);
}

/// <summary>
/// What a <c>verify … forall</c> claim reached of its function's body, for
/// coverage: the outcomes a proven claim's domain reaches
/// (<see cref="Sampled"/> false), or the outcomes a sampled claim's runs took
/// (true). <see cref="Reached"/> is null when the claim reaches no part of the
/// body; such a claim credits nothing.
/// </summary>
/// <param name="Target">The executable owner whose outcomes receive the credit.</param>
/// <param name="Reached">The outcomes it reaches; empty when it reaches the
/// body but no decision in it.</param>
/// <param name="Sampled">True for a sampled claim, false for a proven one.</param>
public sealed record ClaimCredit(string Target, IReadOnlySet<OutcomeKey>? Reached, bool Sampled)
{
    public string Name { get; init; } = "";
    /// <summary>The recorded claim host, paired with <see cref="Name"/>.</summary>
    public string ClaimTarget { get; init; } = Target;
}

/// <summary>
/// A verify row with the outcomes its run took, by the function whose body
/// holds each (<c>Module.Function</c>): its branch path joined to the
/// emitted branch table of the build that ran it. Named by location, so it
/// stays valid while that source is unchanged, whichever build ran it.
/// </summary>
/// <param name="Row">The row.</param>
/// <param name="Taken">The outcomes it took, by function.</param>
public sealed record RowOutcomes(VerificationResult Row, IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>> Taken)
{
    /// <summary>The outcomes each recorded call took in its own function,
    /// read from the call's span of the row's path
    /// (<see cref="CallRecord.PathFrom"/> to <see cref="CallRecord.PathTo"/>),
    /// aligned with the row's <see cref="VerificationResult.Calls"/>. Empty
    /// for a row built without them, which then credits no call.</summary>
    public IReadOnlyList<IReadOnlySet<OutcomeKey>> CallTaken { get; init; } = [];

    /// <summary>Whether <paramref name="row"/> is a verify row that ran:
    /// <c>Verified</c>, <c>Failed</c> or <c>Unverified</c>.</summary>
    public static bool Ran(VerificationResult row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Claim == ModuleVcClaim.None
            && !VerificationStatePolicy.IsForall(row)
            && row.State is VerificationState.Verified or VerificationState.Failed or VerificationState.Unverified;
    }

    /// <summary>The verify rows of <paramref name="results"/> that ran, each
    /// joined to <paramref name="branchTables"/> by branch id.</summary>
    public static IReadOnlyList<RowOutcomes> Of(
        IReadOnlyList<VerificationResult> results,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(branchTables);
        var siteById = new Dictionary<int, (string Target, EmittedBranchSite Site)>();
        foreach (var (target, sites) in branchTables)
            foreach (var site in sites)
                siteById[site.BranchId] = (target, site);
        var rows = new List<RowOutcomes>();
        foreach (var row in results)
        {
            if (!Ran(row)) continue;
            var taken = new Dictionary<string, HashSet<OutcomeKey>>(StringComparer.Ordinal);
            foreach (var step in row.BranchPath ?? [])
            {
                if (!siteById.TryGetValue(step.BranchId, out var at)) continue;
                if (!taken.TryGetValue(at.Target, out var set))
                    taken[at.Target] = set = new HashSet<OutcomeKey>();
                set.Add(OutcomeKey.At(at.Site.Location, at.Site.Kind, step.OutcomeId));
            }
            var path = row.BranchPath ?? [];
            var callTaken = new List<IReadOnlySet<OutcomeKey>>();
            foreach (var call in row.Calls ?? [])
            {
                var from = Math.Clamp(call.PathFrom, 0, path.Count);
                var to = Math.Clamp(call.PathTo, from, path.Count);
                var own = new HashSet<OutcomeKey>();
                for (var i = from; i < to; i++)
                {
                    // A callee's steps inside the span belong to the callee.
                    if (siteById.TryGetValue(path[i].BranchId, out var at)
                        && string.Equals(at.Target, call.Function, StringComparison.Ordinal))
                        own.Add(OutcomeKey.At(at.Site.Location, at.Site.Kind, path[i].OutcomeId));
                }
                callTaken.Add(own);
            }
            rows.Add(new RowOutcomes(row, taken.ToDictionary(
                kv => kv.Key, kv => (IReadOnlySet<OutcomeKey>)kv.Value, StringComparer.Ordinal))
            {
                CallTaken = callTaken,
            });
        }
        return rows;
    }
}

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
/// the chain enclosing the match rather than by the arm. If conditions and
/// checks record the same short-circuit leaf pairs.</para>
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
            ClaimCredits(run), run.DeadOutcomes, run.Analysis);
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
            var transition = run.Modules.SelectMany(module => TransitionOwners.Of(module))
                .FirstOrDefault(owner => owner.Command is not null && owner.Host == result.TargetFunction
                    && owner.Block.ForallBlocks.Any(block =>
                        VerifyEntryNaming.ClaimEntryName(Trulic.Runtime.Verification.ClaimKind.Forall,
                            owner.Host.Substring(owner.Host.LastIndexOf('.') + 1), block.Name) == result.EntryName
                        && ReferenceEquals(TransitionClaims.EntryOf(block, owner.Block), owner.Command)));
            if (transition is null)
            {
                credits.Add(new ClaimCredit(result.TargetFunction, reached?.ToHashSet(), Sampled: !VerificationStatePolicy.IsProven(result)) { Name = result.EntryName });
                continue;
            }
            var mapped = new HashSet<OutcomeKey>();
            foreach (var key in reached ?? [])
                foreach (var arrow in transition.Arrows)
                {
                    if (key.Kind == BranchSiteKind.If && key.OutcomeId == 1
                        && arrow.Location == new SourceLocation(key.Line, key.Column))
                        mapped.Add(OutcomeKey.At(arrow.Location, BranchSiteKind.Arrow, 0));
                    if (arrow.Guard is { } guard) Map(guard, BranchSiteKind.Guard);
                    foreach (var check in arrow.Checks) Map(check.Condition, BranchSiteKind.Check);
                    void Map(AstNode condition, BranchSiteKind kind)
                    {
                        var compound = condition is BinaryExpr { Operator: "&&" or "||" };
                        var location = compound ? condition.Location : Smt.TransitionClaimFunctions.ConditionSite(condition);
                        if (location != new SourceLocation(key.Line, key.Column)) return;
                        if (key.Kind == (compound ? BranchSiteKind.Condition : BranchSiteKind.If))
                            mapped.Add(OutcomeKey.At(condition.Location, kind, key.OutcomeId));
                    }
                }
            var emitted = (run.BranchTables.GetValueOrDefault(transition.Target) ?? [])
                .SelectMany(site => site.Outcomes.Select(outcome => OutcomeKey.At(site.Location, site.Kind, outcome.OutcomeId))).ToHashSet();
            mapped.UnionWith((reached ?? []).Where(emitted.Contains));
            credits.Add(new ClaimCredit(transition.Target, reached is null ? null : mapped,
                Sampled: !VerificationStatePolicy.IsProven(result)) { Name = result.EntryName, ClaimTarget = result.TargetFunction });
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
        IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>>? deadOutcomes = null,
        AnalysisResult? semantic = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(branchTables);
        return Compute(modules, modulePaths, RowOutcomes.Of(results, branchTables), branchTables, claims, deadOutcomes, semantic);
    }

    /// <summary>
    /// Coverage over rows whose outcomes are already named by location
    /// (<see cref="RowOutcomes"/>): the editor's form, whose rows ran against
    /// different builds, each with its own branch ids. <paramref name="sites"/>
    /// names each function's decisions and their outcomes.
    /// </summary>
    public static IReadOnlyList<FunctionCoverage> Compute(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyList<RowOutcomes> rows,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> sites,
        IReadOnlyList<ClaimCredit>? claims = null,
        IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>>? deadOutcomes = null,
        AnalysisResult? semantic = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        modules = TransitionDecoration.Expand(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(sites);
        if (modules.Count != modulePaths.Count)
            throw new ArgumentException(
                $"modules ({modules.Count}) and modulePaths ({modulePaths.Count}) must have the same length.",
                nameof(modulePaths));

        // Verify rows that ran, per function they ran, so line hits are
        // counted per row rather than smeared across the function. A row runs
        // its own target and every function its subject called, and credits
        // each (#1278 D): a row counts wherever its subject runs. The records
        // cover the row's input and expected side too, so only the calls the
        // row's run marked as its subject's credit (review B2, B4, B6).
        var rowsByTarget = new Dictionary<string, List<(RowOutcomes Row, bool[] Credited)>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!RowOutcomes.Ran(row.Row)) continue;
            var credited = SubjectCalls(row.Row);
            var ran = new HashSet<string>(StringComparer.Ordinal) { row.Row.TargetFunction };
            var calls = row.Row.Calls ?? [];
            for (var i = 0; i < calls.Count; i++)
                if (credited[i]) ran.Add(calls[i].Function);
            foreach (var target in ran)
            {
                if (!rowsByTarget.TryGetValue(target, out var list))
                    rowsByTarget[target] = list = [];
                list.Add((row, credited));
            }
        }
        var claimsByTarget = (claims ?? Array.Empty<ClaimCredit>())
            .ToLookup(c => c.Target, StringComparer.Ordinal);
        var noDead = new HashSet<OutcomeKey>();
        // Complexity is measured on the rewritten tree the semantic analysis
        // holds (DocOutcomeOwners.Complexities); without one it is not measured.
        var measured = semantic is null ? null : DocOutcomeOwners.Complexities(semantic);
        int? Complexity(string target) => measured is null ? null : DocOutcomeOwners.ComplexityOf(measured, target);

        var coverage = new List<FunctionCoverage>();
        for (int i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            var analysis = ModuleAnalysis.Build(module, modules);
            var path = modulePaths[i];
            var owners = DocOutcomeOwners.Of(module, analysis).Select(owner => owner.Target).ToHashSet(StringComparer.Ordinal);
            foreach (var fn in CheckOwners.Functions(module))
            {
                var target = CheckOwners.Target(module, fn);
                if (fn.Body is null)
                {
                    if (owners.Contains(target))
                        coverage.Add(new FunctionCoverage(target, module.Name, path, [])
                        {
                            CyclomaticComplexity = Complexity(target),
                            IsMetadataOnly = true,
                        });
                    continue;
                }
                var ends = StatementEnds(fn.Body);
                var runs = (rowsByTarget.GetValueOrDefault(target) ?? [])
                    .Select(r => RowRun.Of(r.Row, r.Credited, target, ends, fn.Checks))
                    .OrderBy(r => r.Own ? 0 : 1)
                    .ToList();

                var decisions = sites.GetValueOrDefault(target)
                    ?? Array.Empty<EmittedBranchSite>();
                // Z3's dead outcomes, and the guard sides that leave a match
                // with no arm (FallOffOutcomes): neither is a path a row can take.
                var dead = new HashSet<OutcomeKey>(deadOutcomes?.GetValueOrDefault(target) ?? noDead);
                dead.UnionWith(FallOffOutcomes.Of(fn, analysis, decisions));
                var evidence = new ClaimEvidence([.. claimsByTarget[target]], dead);
                coverage.Add(new FunctionCoverage(
                    target, module.Name, path,
                    CollectLines(fn, decisions, runs, evidence))
                {
                    CyclomaticComplexity = Complexity(target),
                    RowsThatRanBody = runs.Count(r => r.Calls.Any(call => call.BodyEntered)),
                    Runs = [.. runs.Select(r => (r.Row, (IReadOnlyList<(CallRecord, IReadOnlySet<OutcomeKey>)>)
                        [.. r.Calls.Zip(r.CallRuns, (call, ran) => (call, ran.Outcomes))]))],
                });
            }
            foreach (var owner in TransitionOwners.Of(module))
            {
                var decisions = sites.GetValueOrDefault(owner.Target) ?? [];
                var ownerRows = rows.Select(row =>
                {
                    var credited = SubjectCalls(row.Row);
                    var took = new HashSet<OutcomeKey>();
                    for (var call = 0; call < (row.Row.Calls?.Count ?? 0); call++)
                        if (credited[call] && row.Row.Calls![call].Function == owner.Target)
                            took.UnionWith(row.CallTaken[call]);
                    var calls = (row.Row.Calls ?? []).Select((call, index) => (Call: call, Index: index))
                        .Where(item => credited[item.Index] && item.Call.Function == owner.Target).ToArray();
                    return (row.Row, Took: took, Calls: calls.Select(item => item.Call).ToList(),
                        CallRuns: (IReadOnlyList<(CallRecord, IReadOnlySet<OutcomeKey>)>)calls
                            .Select(item => (item.Call, row.CallTaken[item.Index])).ToArray());
                }).Where(r => r.Calls.Count > 0).ToList();
                var plain = owner.Arrows.Where(TransitionOwners.IsPlain).Select(a => a.Location).ToHashSet();
                var lines = new LineAccumulator();
                foreach (var site in decisions)
                    foreach (var outcome in site.Outcomes)
                    {
                        var key = OutcomeKey.At(site.Location, site.Kind, outcome.OutcomeId);
                        var taken = ownerRows.Where(r => r.Took.Contains(key)).ToList();
                        var proof = claimsByTarget[owner.Target].Count(c => !c.Sampled && c.Reached?.Contains(key) == true);
                        var sampled = claimsByTarget[owner.Target].Count(c => c.Sampled && c.Reached?.Contains(key) == true);
                        var reach = new Reach(taken.Count(r => r.Row.State != VerificationState.Unverified),
                            taken.Count(r => r.Row.State == VerificationState.Failed),
                            taken.Count(r => r.Row.State == VerificationState.Unverified), proof, sampled,
                            deadOutcomes?.GetValueOrDefault(owner.Target)?.Contains(key) == true);
                        var covered = new OutcomeCoverage(key, reach.Evidence)
                        {
                            ObligationEvidence = reach.ObligationEvidence,
                            RequiresEvidence = site.Kind != BranchSiteKind.Arrow || !plain.Contains(site.Location),
                            ThroughCallers = reach.Evidence == CoverageEvidence.ByExample
                                && !taken.Any(row => row.Row.TargetFunction == owner.Host && row.Row.State != VerificationState.Unverified)
                                    ? taken.Where(row => row.Row.State != VerificationState.Unverified).Select(row => row.Row).ToList() : [],
                        };
                        lines.AddBranchLine(outcome.Location.Line, reach, [covered]);
                    }
                foreach (var site in decisions)
                {
                    var entered = ownerRows.Where(r => r.Calls.Any(c => c.LastLine == site.Location.Line)).ToList();
                    if (entered.Count == 0) continue;
                    lines.AddLine(site.Location.Line, new Reach(
                        entered.Count(r => r.Row.State != VerificationState.Unverified),
                        entered.Count(r => r.Row.State == VerificationState.Failed),
                        entered.Count(r => r.Row.State == VerificationState.Unverified), 0, 0, false));
                }
                var roots = Trulic.Compiler.Analysis.Binding.CodeRootEnumerator.Enumerate(module, modules)
                    .Where(root => root.Kind is Trulic.Compiler.Analysis.Binding.CodeRootKind.TransitionTarget
                        or Trulic.Compiler.Analysis.Binding.CodeRootKind.TransitionWithUpdate).ToList();
                foreach (var arrow in owner.Arrows)
                {
                    var values = roots.Where(root => ReferenceEquals(root.Node, arrow.TargetVariant)
                        || arrow.WithUpdates.Any(update => ReferenceEquals(update.Value, root.Node))).Select(root => root.Node).ToList();
                    var positions = values.Select(value => value.Location.Line).ToHashSet();
                    var selected = OutcomeKey.At(arrow.Location, BranchSiteKind.Arrow, 0);
                    foreach (var value in values)
                    {
                        var entered = ownerRows.Where(row => row.Took.Contains(selected)
                            && row.Calls.Any(call => positions.Contains(call.LastLine) && call.LastLine >= value.Location.Line)).ToList();
                        var proof = claimsByTarget[owner.Target].Count(c => !c.Sampled && c.Reached?.Contains(selected) == true);
                        var samples = claimsByTarget[owner.Target].Count(c => c.Sampled && c.Reached?.Contains(selected) == true);
                        lines.AddLine(value.Location.Line, new Reach(
                            entered.Count(r => r.Row.State != VerificationState.Unverified),
                            entered.Count(r => r.Row.State == VerificationState.Failed),
                            entered.Count(r => r.Row.State == VerificationState.Unverified), proof, samples,
                            deadOutcomes?.GetValueOrDefault(owner.Target)?.Contains(selected) == true));
                    }
                }
                coverage.Add(new FunctionCoverage(owner.Target, module.Name, path, lines.ToLines())
                {
                    CyclomaticComplexity = Complexity(owner.Target),
                    RowsThatRanBody = ownerRows.Count(r => r.Calls.Any(call => call.BodyEntered)),
                    Runs = ownerRows.Select(row => (row.Row, row.CallRuns)).ToArray(),
                });
            }
        }
        return coverage;
    }

    /// <summary>
    /// What one call of the target ran, read from its function progress or
    /// independent clause: the last line of the statement or clause it left
    /// (<see cref="RanThrough"/>), the line that statement begins on
    /// (<see cref="LeftAt"/>), and the target's outcomes the call took, read
    /// from its own span of the row's path (<see cref="RowOutcomes.CallTaken"/>).
    /// </summary>
    /// <param name="RanThrough">A body line on the call's path ran when it is
    /// at or before this line: statements on one path run in source order,
    /// and the call left from inside the statement that ends here. Independent
    /// clauses use their own source span; this value does not imply body entry.</param>
    /// <param name="LeftAt">The line the statement the call left from begins
    /// on. A decision after it and up to <see cref="RanThrough"/> lies inside
    /// that statement, where the call may have left before reaching it: the
    /// call ran such a decision only when it recorded one of its
    /// outcomes.</param>
    private sealed record CallRun(int RanThrough, int LeftAt, IReadOnlySet<OutcomeKey> Outcomes, int? Clause, int From, int To)
    {
        /// <summary>The call ran <paramref name="line"/> and took every
        /// outcome on <paramref name="chain"/>; when <paramref name="site"/>
        /// names the decision on that line, the call also reached it.</summary>
        public bool Ran(int line, List<Step> chain, (int Line, int Column, BranchSiteKind Kind)? site)
        {
            if (Clause is not null && (line < From || line > To)) return false;
            if (line > RanThrough && !(site is { } recorded && Outcomes.Any(k => k.Line == recorded.Line && k.Column == recorded.Column && k.Kind == recorded.Kind))
                && !chain.Any(s => s.Key.Kind == BranchSiteKind.Check)
                && !(RanThrough == 0 && Outcomes.Any(k => k.Kind == BranchSiteKind.Check) && chain.Any(s => Outcomes.Contains(s.Key)))) return false;
            foreach (var step in chain)
            {
                if (!Outcomes.Contains(step.Key)) return false;
            }
            return site is not { } at || line <= LeftAt
                || Outcomes.Any(k => k.Line == at.Line && k.Column == at.Column && k.Kind == at.Kind);
        }
    }

    /// <summary>
    /// Which of <paramref name="row"/>'s recorded calls its subject made: those
    /// inside the span its run marked (<see cref="VerificationResult.Subject"/>,
    /// review B6). A function row's span is its call of the function and the
    /// calls that call made; a transition row's is the calls the transition's
    /// guards and updates made. A call the row's input or expected side makes
    /// lies outside, and credits nothing, whatever function it calls. A row
    /// whose run marked no span credits no call.
    /// </summary>
    internal static bool[] SubjectCalls(VerificationResult row)
    {
        var calls = row.Calls ?? [];
        var credited = new bool[calls.Count];
        if (row.Subject is { } span)
            for (var i = Math.Max(span.From, 0); i < Math.Min(span.To, calls.Count); i++)
                credited[i] = true;
        return credited;
    }

    /// <summary>
    /// What one verify row ran of its target, read from each call
    /// and its independent clause identity (<see cref="CallRuns"/>). A row runs a line when one call ran it on
    /// that call's own outcomes: a row that calls the target twice, on two
    /// paths, runs no line neither call ran. A row whose run made no call of
    /// the target, as when its input fails an alias first, reached nothing.
    /// </summary>
    /// <param name="Own">Whether the row is one of the target's own rows,
    /// rather than a row of a function that calls it.</param>
    /// <param name="Calls">The row's calls of the target its subject made, as recorded.</param>
    private sealed record RowRun(
        bool Unverified, bool Failed,
        VerificationResult Row, bool Own, IReadOnlyList<CallRecord> Calls, IReadOnlyList<CallRun> CallRuns)
    {
        private static readonly IReadOnlySet<OutcomeKey> NoOutcomes = new HashSet<OutcomeKey>();

        public static RowRun Of(
            RowOutcomes outcomes, bool[] credited, string target, IReadOnlyDictionary<int, int> statementEnds, IReadOnlyList<CheckClause> clauses)
        {
            var row = outcomes.Row;
            var calls = new List<CallRecord>();
            var runs = new List<CallRun>();
            var recorded = row.Calls ?? [];
            for (var i = 0; i < recorded.Count; i++)
            {
                var call = recorded[i];
                if (!credited[i] || !string.Equals(call.Function, target, StringComparison.Ordinal)) continue;
                calls.Add(call);
                var clause = call.CheckClause is { } index && index >= 0 && index < clauses.Count ? clauses[index] : null;
                var from = clause?.Condition.Location.Line ?? -1;
                var to = clause?.Condition.End?.Line ?? from;
                // A call that did not begin the body records LastLine 0.
                runs.Add(new CallRun(
                    call.CheckClause is not null ? call.Exit == Runtime.Verification.CallExit.Returned ? to : call.Exit is null ? 0 : from
                        : statementEnds.GetValueOrDefault(call.LastLine, call.LastLine),
                    call.CheckClause is not null ? from : call.LastLine,
                    i < outcomes.CallTaken.Count ? outcomes.CallTaken[i] : NoOutcomes,
                    call.CheckClause, from, to));
            }
            return new RowRun(
                row.State == VerificationState.Unverified, row.State == VerificationState.Failed,
                row, string.Equals(row.TargetFunction, target, StringComparison.Ordinal), calls, runs);
        }

        /// <summary>One call of the target ran <paramref name="line"/> on
        /// <paramref name="chain"/> (<see cref="CallRun.Ran"/>).</summary>
        public bool Ran(int line, List<Step> chain, (int Line, int Column, BranchSiteKind Kind)? site)
        {
            foreach (var call in CallRuns)
            {
                if (call.Ran(line, chain, site)) return true;
            }
            return false;
        }

        public bool ReachedCheck(int clause) => Calls.Any(call => call.CheckClause is { } own
            ? own == clause && call.Exit is not null : call.ChecksReached > clause);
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
    /// finished (<c>Failed</c> ones among them), the <c>Unverified</c> rows,
    /// the proven and the sampled claims, and whether its path holds a dead
    /// outcome.</summary>
    private readonly record struct Reach(int Rows, int Failed, int Unverified, int Proofs, int Samples, bool Dead)
    {
        // The ranking is CoveragePolicy.trulic's; this only passes it what reaches.
        public CoverageEvidence Evidence =>
            CoverageEvidencePolicy.EvidenceOf(Rows > 0, Proofs > 0, Samples > 0, Unverified > 0, Dead);

        /// <summary>The evidence the obligation reads: a <c>Failed</c> row
        /// ran the outcome and judged nothing in its favour.</summary>
        public CoverageEvidence ObligationEvidence =>
            CoverageEvidencePolicy.EvidenceOf(Rows - Failed > 0, Proofs > 0, Samples > 0, Unverified + Failed > 0, Dead);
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
                Evidence = new Reach(kv.Value.Hits, 0, kv.Value.Unverified, kv.Value.Proofs, kv.Value.Samples, kv.Value.AllDead).Evidence,
                Outcomes = [.. kv.Value.Outcomes],
            }).ToList();
    }

    /// <summary>One outcome on a decision chain, by the key the rows, the
    /// claims and the dead set name it by.</summary>
    private readonly record struct Step(OutcomeKey Key);

    private sealed record WalkState(
        IReadOnlyDictionary<(int Line, int Column, BranchSiteKind Kind), EmittedBranchSite> SiteByLocation,
        IReadOnlyList<RowRun> Rows,
        ClaimEvidence Evidence,
        LineAccumulator Lines,
        DecisionSites Decisions);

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

        var state = new WalkState(siteByLocation, rows, evidence, new LineAccumulator(), DecisionSites.Of(fn));
        var chain = new List<Step>();

        // `check` clauses evaluate in order before the body: a clause's line
        // is credited by the rows whose call reached it, so a row an earlier
        // clause rejected stops there. A claim that reaches the body passed
        // them all.
        // The claims reach the checks as they reach the body's start.
        var entry = ReachOf(state, chain, 0);
        for (var clause = 0; clause < fn.Checks.Count; clause++)
        {
            var reached = rows.Where(r => r.ReachedCheck(clause)).ToList();
            WalkDecision(fn.Checks[clause].Condition.Location, BranchSiteKind.Check, state, chain,
                walkOutcomes: (_, ch) => Walk(fn.Checks[clause].Condition, state, ch));
            state.Lines.AddLine(fn.Checks[clause].Condition.Location.Line, entry with
            {
                Rows = reached.Count(r => !r.Unverified),
                Failed = reached.Count(r => r.Failed),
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
    private static (int Rows, int Failed, int Unverified) HitCount(
        WalkState state, List<Step> chain, int line, (int Line, int Column, BranchSiteKind Kind)? site)
    {
        int rows = 0, failed = 0, unverified = 0;
        foreach (var row in Reaching(state, chain, line, site))
        {
            if (row.Unverified) unverified++;
            else rows++;
            if (row.Failed) failed++;
        }
        return (rows, failed, unverified);
    }

    /// <summary>The rows <see cref="HitCount"/> counts.</summary>
    private static IEnumerable<RowRun> Reaching(
        WalkState state, List<Step> chain, int line, (int Line, int Column, BranchSiteKind Kind)? site = null)
    {
        foreach (var row in state.Rows)
        {
            if (row.Ran(line, chain, site)) yield return row;
        }
    }

    /// <summary>The rows of other functions that took the outcome
    /// <paramref name="chain"/> ends in, when its credit is by example and no
    /// row of the function's own took it (#1278 D); otherwise none.</summary>
    private static IReadOnlyList<VerificationResult> ThroughCallers(
        WalkState state, List<Step> chain, int line, CoverageEvidence evidence)
    {
        if (evidence != CoverageEvidence.ByExample) return [];
        var finished = Reaching(state, chain, line).Where(r => !r.Unverified).ToList();
        return finished.Any(r => r.Own) ? [] : [.. finished.Select(r => r.Row)];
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
    private static Reach ReachOf(
        WalkState state, List<Step> chain, int line, (int Line, int Column, BranchSiteKind Kind)? site = null)
    {
        var (rows, failed, unverified) = HitCount(state, chain, line, site);
        return new(
            rows,
            failed,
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
                        var thenExits = AlwaysExits(guard.ThenBlock, state);
                        var elseExits = guard.ElseBlock is not null && AlwaysExits(guard.ElseBlock, state);
                        if (thenExits)
                            currentChain = Extend(currentChain, guardSite, 0);
                        if (elseExits)
                            currentChain = Extend(currentChain, guardSite, 1);
                        foreach (var decision in state.Decisions.Ifs.Values)
                            if (decision is IfStatement { ElseBlock: null } continuation
                                && !ReferenceEquals(continuation, guard)
                                && ReferenceEquals(state.Decisions.After(continuation,
                                    then => Coverage.EmittedArms.Exits(then, match => MatchSite(match, state))).Owner, guard)
                                && state.SiteByLocation.TryGetValue(
                                    (continuation.Location.Line, continuation.Location.Column, BranchSiteKind.If), out var site))
                                currentChain = Extend(currentChain, site, 0);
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
                        WalkCondition(ifs.Condition, state, ch);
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
                        WalkCondition(ife.Condition, state, ch);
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
                            // An arm the emitted code leaves out (the site's
                            // outcomes are MatchArmSubsumption.LiveArms) records
                            // no outcome, so it is no line of the program, as
                            // a dropped table row is not.
                            if (site is not null && !site.Outcomes.Any(outcome => outcome.OutcomeId == i))
                                continue;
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
                            // A row the emitted code leaves out (it follows
                            // the closing row) records no outcome, so it is no
                            // line of the program.
                            if (site is not null && !site.Outcomes.Any(outcome => outcome.OutcomeId == i))
                                continue;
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
                // through the shared child surface. The condition walker
                // records short-circuit sites before visiting their children.
                foreach (var child in AstWalk.Children(node))
                    Walk(child, state, chain);
                break;
        }
    }

    private static void WalkCondition(AstNode condition, WalkState state, List<Step> chain)
    {
        if (condition is BinaryExpr { Operator: "&&" or "||" })
            WalkDecision(condition.Location, BranchSiteKind.Condition, state, chain,
                walkOutcomes: (_, ch) => Walk(condition, state, ch));
        else Walk(condition, state, chain);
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
    /// A construct absent from the branch table degrades to plain line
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
        var reach = ReachOf(
            state, chain, location.Line, site is null ? null : (site.Location.Line, site.Location.Column, site.Kind));
        if (site is not null)
        {
            // Each outcome takes the strongest evidence of the chain extended
            // by it: a row that took it, a claim that reaches it, or the dead
            // set naming it (or an outcome enclosing it).
            var outcomes = site.Outcomes
                .Select(o =>
                {
                    var outcomeChain = Extend(chain, site, o.OutcomeId);
                    var taken = ReachOf(state, outcomeChain, location.Line);
                    return new OutcomeCoverage(OutcomeKey.At(site.Location, site.Kind, o.OutcomeId), taken.Evidence)
                    {
                        ObligationEvidence = taken.ObligationEvidence,
                        ThroughCallers = ThroughCallers(state, outcomeChain, location.Line, taken.Evidence),
                    };
                })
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
        return new List<Step>(chain) { new(OutcomeKey.At(site.Location, site.Kind, outcomeId)) };
    }

    /// <summary>
    /// Conservative exit analysis for the block-progress gating above: true
    /// only when every path through <paramref name="node"/> returns or
    /// rejects. Unsure means false, which degrades to the coarser
    /// hit-if-function-executed accounting rather than under-reporting.
    /// A match exits when every arm its emitted site records exits: an arm
    /// the emitter drops never runs (MatchArmSubsumption.LiveArms).
    /// </summary>
    private static bool AlwaysExits(AstNode node, WalkState state) => node switch
    {
        ReturnStatement or RejectStatement => true,
        // A trailing expression is an implicit return — except a
        // statement-shaped match (BlockReturnSemantics), which lowers to a
        // switch statement whose arms drive control flow themselves and can
        // fall through.
        Block { TrailingExpr: MatchExpr trailing } when BlockReturnSemantics.IsStatementShaped(trailing) =>
            AlwaysExits(trailing, state),
        Block block => block.TrailingExpr is not null
            || (block.Statements.Count > 0 && AlwaysExits(block.Statements[^1], state)),
        IfStatement ifs => ifs.ElseBlock is not null
            && AlwaysExits(ifs.ThenBlock, state) && AlwaysExits(ifs.ElseBlock, state),
        MatchExpr match => EmittedArms(match, state) is { Count: > 0 } arms && arms.All(arm => AlwaysExits(arm.Body, state)),
        _ => false,
    };

    /// <summary>The arms of <paramref name="match"/> its emitted site records an
    /// outcome for, or every arm when no site is known.</summary>
    private static List<MatchArm> EmittedArms(MatchExpr match, WalkState state) =>
        Coverage.EmittedArms.Recorded(match, MatchSite(match, state))?.Select(live => live.Arm).ToList()
            ?? [.. match.Arms];

    private static EmittedBranchSite? MatchSite(MatchExpr match, WalkState state) =>
        state.SiteByLocation.GetValueOrDefault((match.Location.Line, match.Location.Column, BranchSiteKind.Match));
}
