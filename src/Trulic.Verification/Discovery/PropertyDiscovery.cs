using System.Collections.Immutable;
using System.Diagnostics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Runtime;
using Trulic.Verification.DiscoveryPolicy;
using Trulic.Verification.Smt;

namespace Trulic.Verification.Discovery;

/// <summary>What the two engines answered about a candidate. <paramref name="Cases"/> counts the inputs that the
/// interpreter ran for a confirmed one. <paramref name="Detail"/> says why another one is not confirmed, without the
/// values that a tag protects. An answer that a build saves has none.</summary>
internal sealed record DiscoveredProperty(DiscoveryCandidate Candidate, Answer Answer, int Cases, string? Detail)
{
    internal object?[]? Counterexample { get; init; }

    /// <summary>The result type alone gives the confirmed limit, so it says nothing about the rule.</summary>
    internal bool OfType { get; init; }

    /// <summary>An engine stopped for a reason that can pass, so the next build asks again.</summary>
    internal bool Interrupted { get; init; }
}

/// <summary>One search of a project. <paramref name="Left"/> counts the candidates past the project limit, and
/// <paramref name="Protected"/> the rules that the search skips because a tag protects them.</summary>
internal sealed record DiscoveryRun(IReadOnlyList<DiscoveredProperty> Properties, int Candidates, int Left, int Protected)
{
    internal static readonly DiscoveryRun Empty = new([], 0, 0, 0);

    /// <summary>The candidates that the engines answered in this run, and not from the saved answers.</summary>
    internal int Checked { get; init; }

    /// <summary>The limits that follow from a result type or from a stronger limit, and that <see cref="Properties"/>
    /// leaves out.</summary>
    internal int Implied { get; init; }

    internal IEnumerable<DiscoveredProperty> Confirmed => Properties.Where(p => p.Answer == Answer.Confirmed);
}

/// <param name="Wide">Also asks about the inputs of each rule and about zero.</param>
/// <param name="Rule">The full name of the only rule to search, or null for the project.</param>
/// <param name="Cache">The saved answers to reuse and to update, or null to check every candidate.</param>
internal sealed record DiscoverySearch(bool Wide = false, string? Rule = null, DiscoveryCache? Cache = null)
{
    internal const int DefaultLimit = 1_000;

    internal int Limit { get; init; } = DefaultLimit;

    /// <summary>A later revision can change the result type along with the rule.</summary>
    internal bool IncludeTypeLimits { get; init; }

    /// <summary>The solver steps for each request, or 0 for the steps that a claim gets.</summary>
    internal uint Steps { get; init; }

    /// <summary>The search of an ordinary build. A tenth of the steps of a claim settles the same limits in this
    /// repository, and it bounds the cost of a rule that the solver cannot decide.</summary>
    internal static DiscoverySearch OfBuild(DiscoveryCache? cache) => new(Cache: cache) { Steps = SolverBounds.DefaultRlimit / 10 };
}

/// <summary>Looks for limits that a rule keeps and that its author does not state. A limit describes the current code.
/// It is no claim, so it changes no verdict, coverage or mutation result (ADR-0133).</summary>
internal static class PropertyDiscovery
{
    private sealed record Question(DiscoveryCandidate Candidate, int Index, ulong Key);

    /// <summary>Why the search cannot ask about the rule with the full name <paramref name="rule"/>, or null when it can.</summary>
    internal static string? Unsupported(VerifyRun run, string rule)
    {
        foreach (var module in run.Analysis!.Bound!)
            foreach (var function in module.DeclarationsOf<BoundFunctionDecl>().Where(f => module.Name + "." + f.Name == rule))
                return DiscoveryCandidates.Unsupported(module, function, () => ExternTaintAnalyzer.Analyze(run.Modules))
                    ?? (new ConjectureSampler.ComparedRule(module, function).Protected ? "a tag protects its evidence" : null);
        return "the project does not declare it";
    }

    internal static DiscoveryRun Run(VerifyRun run, DiscoverySearch search, CancellationToken token)
    {
        if (run.Analysis?.Bound is not { } bound) return DiscoveryRun.Empty;
        var taint = new Lazy<ExternTaintAnalyzer>(() => ExternTaintAnalyzer.Analyze(run.Modules));
        var hidden = 0;
        var queues = new List<Queue<DiscoveryCandidate>>();
        foreach (var module in bound.Where(m => !m.IsExtern && !run.ReferenceModules.Contains(m.Name)).OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var found = new Queue<DiscoveryCandidate>();
            foreach (var function in module.DeclarationsOf<BoundFunctionDecl>().Where(f => !f.Synthesized))
            {
                if (search.Rule is { } only && only != module.Name + "." + function.Name
                    || DiscoveryCandidates.Unsupported(module, function, () => taint.Value) is not null) continue;
                if (new ConjectureSampler.ComparedRule(module, function).Protected)
                {
                    hidden++;
                    continue;
                }
                foreach (var candidate in DiscoveryCandidates.Of(module, function, search.Wide)) found.Enqueue(candidate);
            }
            queues.Add(found);
        }

        var total = queues.Sum(queue => queue.Count);
        var chosen = new List<DiscoveryCandidate>(Math.Min(total, search.Limit));
        // Each module gets its first candidate before any module gets a second.
        while (chosen.Count < search.Limit && chosen.Count < total)
            foreach (var queue in queues)
                if (chosen.Count < search.Limit && queue.TryDequeue(out var next)) chosen.Add(next);
        var answers = Answers(run, chosen, search, taint, token, out var fresh);

        // A stronger limit on the same side already gives a weaker one, such as 0 for -1.
        var visible = answers.Where(p => search.IncludeTypeLimits || !p.OfType);
        var limits = visible.Where(p => p is { Answer: Answer.Confirmed, Candidate.Number: not null })
            .ToLookup(p => p.Candidate.Target + p.Candidate.Operator, StringComparer.Ordinal);
        var kept = visible.Where(p => !(p.Answer == Answer.Confirmed && p.Candidate.Number is { } number
            && limits[p.Candidate.Target + p.Candidate.Operator].Any(other => p.Candidate.Side == Side.AtMost
                ? other.Candidate.Number < number : other.Candidate.Number > number))).ToList();
        return new(kept, chosen.Count, total - chosen.Count, hidden) { Checked = fresh, Implied = answers.Count - kept.Count };
    }

    internal static DiscoveredProperty[] Recheck(RevisionRule rule, List<DiscoveryCandidate> limits, CancellationToken token)
    {
        var run = rule.Project;
        var seed = LogicHasher.ComputeTargetHashes(run.Modules, run.Analysis!.Analyses)[rule.Name];
        using var scope = SolverBounds.UseExecutionCancellation(token);
        return Check(limits, SampleProgram.OfRun(run) ?? SampleProgram.For(rule.Module), seed,
            ExternTaintAnalyzer.Analyze(run.Modules), token, retainInputs: true);
    }

    private static IReadOnlyList<DiscoveredProperty> Answers(VerifyRun run, List<DiscoveryCandidate> chosen, DiscoverySearch search,
        Lazy<ExternTaintAnalyzer> taint, CancellationToken token, out int fresh)
    {
        fresh = 0;
        var cache = search.Cache;
        if (chosen.Count == 0)
        {
            cache?.Commit();
            return [];
        }
        using var steps = search.Steps == 0 ? null : SolverBounds.UseRlimitCeiling(search.Steps);
        var hashes = LogicHasher.ComputeTargetHashes(run.Modules, run.Analysis!.Analyses);
        var answers = new DiscoveredProperty?[chosen.Count];
        var work = new List<Question>();
        var solver = LogicHasher.Combine(SolverBounds.EffectiveRlimit(), (ulong)SolverBounds.EffectiveSolverMode);
        var parallelism = SmtParallelism.Resolve(run.Config?.Verify?.MaxParallelSmt);
        var keys = new ulong[chosen.Count];
        SmtWorkScheduler.For(chosen.Count, parallelism, i => keys[i] = LogicHasher.Combine(
            ProofClaimKeys.For(chosen[i].Module.Name, chosen[i].Function, chosen[i].Claim(), hashes).Key, solver), token);
        for (var i = 0; i < chosen.Count; i++)
        {
            if (cache is not null && cache.TryGet(chosen[i], keys[i], out var saved)) answers[i] = saved;
            else work.Add(new(chosen[i], i, keys[i]));
        }
        fresh = work.Count;

        // The checks share the lowered program of the project, so it is built once and before they start.
        var project = work.Count > 0 ? SampleProgram.OfRun(run) : null;
        if (project is null)
            foreach (var question in work) SampleProgram.For(question.Candidate.Module);
        var reach = work.Count > 0 ? taint.Value : null;
        var rules = work.GroupBy(question => question.Candidate.Target, StringComparer.Ordinal).Select(rule => rule.ToList()).ToList();
        var results = new DiscoveredProperty[rules.Count][];
        using (SolverBounds.UseExecutionCancellation(token))
            SmtWorkScheduler.For(rules.Count, parallelism, n =>
            {
                var limits = rules[n].Select(question => question.Candidate).ToList();
                try
                {
                    // The logic of the rule alone picks the inputs, so each of its limits counts the same ones.
                    results[n] = Check(limits, project ?? SampleProgram.For(limits[0].Module), hashes.GetValueOrDefault(limits[0].Target), reach!, token);
                }
                // One rule that stops an engine must not stop the others, and a cancelled engine can throw anything.
                catch (Exception failure) when (!token.IsCancellationRequested)
                {
                    results[n] = [.. limits.Select(limit => Stopped(limit, failure))];
                }
                catch (Exception) { }
                token.ThrowIfCancellationRequested();
            }, token);
        DocDiagnosticRedaction? redaction = null;
        for (var n = 0; n < rules.Count; n++)
            for (var i = 0; i < results[n].Length; i++)
            {
                var (question, property) = (rules[n][i], results[n][i]);
                if (cache is not null && DiscoveryPolicyFunctions.Saves(property.Answer, property.Interrupted))
                {
                    // The next build reads this answer without a detail, so this build does too.
                    property = property with { Detail = null };
                    cache.Put(property, question.Key);
                }
                answers[question.Index] = Printable(property);
            }
        cache?.Commit();

        return [.. answers.OfType<DiscoveredProperty>()];

        // An input of an open rule can hold a field that a tag protects.
        DiscoveredProperty Printable(DiscoveredProperty property)
        {
            var (limit, detail) = (property.Candidate, property.Detail);
            if (detail is null || !(redaction ??= DocDiagnosticRedaction.ForBoundModules(run.Analysis!.Bound!))
                .ProtectsResult(limit.Module.Name, limit.Function.Location, detail, null, null, generated: true)) return property;
            return property with { Detail = (property.Answer == Answer.Disproved ? "counter-example: " : "") + DocRedaction.Placeholder };
        }
    }

    private static DiscoveredProperty Stopped(DiscoveryCandidate limit, Exception failure) =>
        new(limit, Answer.Undecided, 0, "the check stopped: " + failure.Message) { Interrupted = true };

    /// <summary>Asks about the limits of one rule. They share its lowered program, and limits that all have a proof share
    /// one set of runs.</summary>
    private static DiscoveredProperty[] Check(
        List<DiscoveryCandidate> limits, SampleProgram project, ulong seed, ExternTaintAnalyzer taint, CancellationToken token, bool retainInputs = false)
    {
        var (module, function) = (limits[0].Module, limits[0].Function);
        var watch = Stopwatch.StartNew();
        ImmutableArray<BoundForall> claims = [.. limits.Select((limit, n) => limit.Claim(n))];
        using var program = Overlay(project, module, function, claims);

        var answers = new DiscoveredProperty?[limits.Count];
        var proofs = new ProofDischargeEngine.Result[limits.Count];
        for (var n = 0; n < limits.Count; n++)
            Try(n, () => proofs[n] = ProofDischargeEngine.Discharge(claims[n], function, module, taint, resolveRecordWitnesses: true));
        var verified = new List<DiscoveryCandidate>(limits.Count);
        for (var n = 0; n < limits.Count; n++)
            if (answers[n] is null && proofs[n].Outcome == ProofDischargeEngine.Outcome.Verified)
                verified.Add(limits[n]);
        var shared = verified.Count > 1 ? Together(verified, project, seed, token) : null;
        for (var n = 0; n < limits.Count; n++)
            if (answers[n] is null)
                Try(n, () => answers[n] = Conclude(limits[n], claims[n], proofs[n],
                    proofs[n].Outcome == ProofDischargeEngine.Outcome.Verified ? shared : null, project, seed, taint, watch, retainInputs));
        return answers!;

        void Try(int n, Action ask)
        {
            try
            {
                ask();
            }
            catch (Exception failure) when (!token.IsCancellationRequested)
            {
                answers[n] = Stopped(limits[n], failure);
            }
        }
    }

    /// <summary>Runs the rule once for each input and tests each result against all <paramref name="limits"/>. Null when a
    /// limit is not confirmed: the joined runs cannot say which one, so each limit then runs alone.</summary>
    internal static CrossCheck? Together(IReadOnlyList<DiscoveryCandidate> limits, SampleProgram project, ulong seed, CancellationToken token)
    {
        var (module, function, claim) = (limits[0].Module, limits[0].Function, DiscoveryCandidate.Joined(limits));
        try
        {
            using var program = Overlay(project, module, function, [claim]);
            var run = ClaimCrossCheck.CheckProof(claim, function, module, seed);
            return run is { Loss: null, Check: { Kind: CrossCheckKind.Confirmed, Cases: > 0 } } ? run.Check : null;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    private static DiscoveredProperty Conclude(DiscoveryCandidate candidate, BoundForall claim, ProofDischargeEngine.Result proof,
        CrossCheck? shared, SampleProgram project, ulong seed, ExternTaintAnalyzer taint, Stopwatch watch, bool retainInputs)
    {
        var (module, function) = (candidate.Module, candidate.Function);
        object?[]? counterexample = null;
        var (check, detail, reason, defect) = (shared ?? proof.CrossCheck, proof.Detail, proof.Reason, proof.Defect);
        if (proof.Outcome == ProofDischargeEngine.Outcome.Verified)
        {
            if (shared is null) (check, reason, _, _) = ClaimCrossCheck.CheckProof(claim, function, module, seed);
            detail = check!.Detail;
        }
        else if (proof.Outcome == ProofDischargeEngine.Outcome.Failed && (check is null || retainInputs && defect is null))
        {
            var replay = ClaimCrossCheck.ReplayCounterexample(claim, function, module, proof.Witness);
            if (retainInputs) counterexample = replay.Arguments;
            (check, reason, defect) = (replay.Check, replay.Reason, replay.Defect);
            detail = check.Kind == CrossCheckKind.Confirmed ? replay.Told(detail) : check.Detail;
        }
        var answer = DiscoveryPolicyFunctions.Judge(
            proof.Outcome switch
            {
                ProofDischargeEngine.Outcome.Verified => ProofAnswer.Holds,
                // A rule that overflows gives no result there, so the input says nothing about the limit.
                ProofDischargeEngine.Outcome.Failed when defect is null => ProofAnswer.Fails,
                _ => ProofAnswer.Open,
            },
            check?.Kind switch
            {
                CrossCheckKind.Confirmed when proof.Outcome == ProofDischargeEngine.Outcome.Failed || reason is null => RunAnswer.Supports,
                CrossCheckKind.Disputed => RunAnswer.Contradicts,
                _ => RunAnswer.Silent,
            });
        if (answer == Answer.Undecided && reason == VerificationFailureReason.TimeoutInDischarge) detail = "the solver reached its limit";
        // The text of a claim names a row of the source, and a candidate has none.
        if (answer == Answer.Disproved && detail?.IndexOf("counter-example", StringComparison.Ordinal) is > 0 and var at) detail = detail[at..];
        var confirmed = answer == Answer.Confirmed;
        var property = new DiscoveredProperty(candidate, answer, confirmed ? check?.Cases ?? 0 : 0, confirmed ? null : detail)
        {
            Counterexample = counterexample,
            Interrupted = Interrupted(reason),
        };
        // The candidates already leave out the ends of a built-in type.
        if (retainInputs || !confirmed || candidate.Number is null || function.ReturnType.Type?.Identity is BoundTypeIdentity.BuiltIn)
            return property;

        var typeClaim = candidate.TypeClaim();
        using var typeProgram = Overlay(project, module, function, [typeClaim]);
        var ofType = ProofDischargeEngine.Discharge(typeClaim, function, module, taint);
        return property with { OfType = ofType.Outcome == ProofDischargeEngine.Outcome.Verified, Interrupted = Interrupted(ofType.Reason) };

        // The solver gives one reason for its step limit and its clock. The step limit repeats, and the clock runs for longer.
        bool Interrupted(VerificationFailureReason? reason) => reason == VerificationFailureReason.OperationalResourceFailure
            || reason == VerificationFailureReason.TimeoutInDischarge && watch.Elapsed >= SolverBounds.WatchdogTimeout;
    }

    /// <summary>The interpreter finds a claim through the function that declares it, so it runs over <paramref name="project"/> with
    /// <paramref name="claims"/> as the only claims of <paramref name="function"/>.</summary>
    private static IDisposable Overlay(SampleProgram project, BoundModule module, BoundFunctionDecl function, ImmutableArray<BoundForall> claims)
    {
        var probe = function with { Forall = claims };
        return SampleProgram.UseShared(SampleProgram.FromCoreProgram(
            project.Program.WithReplacedFunction(module.Name, module, probe, CoreLowerer.LowerFunction(module, probe)), project.Sites));
    }
}
