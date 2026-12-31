using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Verification.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Internal;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

internal sealed record ExplorationCheck(string Target, SourceLocation Location, int? Assertion, bool Proved,
    Search Search, Finding? Finding, Trial? Witness, int Spent, Focus Focus)
{
    /// <summary>What the search establishes about the machine itself, before the severities of <c>trulic.json</c> apply.</summary>
    internal IReadOnlyList<Diagnostic> Diagnostics { get; init; } = [];

    internal string? Reason => Search.Reason ?? Search.Trials.FirstOrDefault(t => t.Lost)?.Engines?.Reason;
    internal bool Failed => Finding is ExplorationPolicy.Finding.ToolchainError or ExplorationPolicy.Finding.Defect
        or ExplorationPolicy.Finding.Violation;
}

internal static partial class ProjectExploration
{
    private sealed record Question(BoundModule Module, BoundFunctionDecl Function,
        BoundForall? Claim, int Row, bool Proved)
    {
        internal IndependentInputs? Control { get; set; }
        internal int Budget { get; set; }
        internal Focus Focus { get; set; }
        internal SourceLocation Location => Claim?.Location ?? Function.Location;
        internal int? Assertion => Claim is null ? null : Row + 1;
        internal string Target => Module.Name + "." + Function.Name;
    }

    private static IEnumerable<Question> Questions(VerifyRun run, ExplorationConfig config)
    {
        Dictionary<string, BoundModule>? prebound = null;
        if (run.Analysis?.Bound is { Count: > 0 } boundList)
        {
            prebound = new Dictionary<string, BoundModule>(boundList.Count, StringComparer.Ordinal);
            foreach (var b in boundList)
                prebound.TryAdd(b.Name, b);
        }
        foreach (var source in run.OwnModules.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            var module = prebound is not null && prebound.TryGetValue(source.Name, out var existing) && ReferenceEquals(existing.Syntax, source)
                ? existing
                : EngineModules.Bind(source, run.Modules);
            BoundModule? claims = null;
            foreach (var fn in module.DeclarationsOf<BoundFunctionDecl>())
            {
                if (fn.Synthesized || fn.Kind is not (FunctionKind.Pure or FunctionKind.Contextual) || fn.Body is null) continue;
                var target = module.Name + "." + fn.Name;
                if (config.Rule is not null && target != config.Rule) continue;
                yield return new(module, fn, null, 0, false);
                if (!config.Claims || fn.Forall.IsEmpty) continue;
                claims ??= run.Analysis?.Analyses is { } analyses
                    ? EngineModules.BindForPropertyClaims(source, analyses)
                    : EngineModules.BindForPropertyClaims(source, run.Modules);
                var owner = claims.Declaration<BoundFunctionDecl>(fn.Name)!;
                foreach (var claim in owner.Forall)
                {
                    var proved = run.Results.Any(r => r.TargetFunction == target && VerificationStatePolicy.IsForall(r)
                        && r.Line == claim.Location.Line && r.Column == claim.Location.Column
                        && r.State == VerificationState.Verified && r.SampledCases is null);
                    for (var row = 0; row < claim.Rows.Length; row++)
                        yield return new(claims, owner, claim, row, proved);
                }
            }
        }
    }

    private static (CoreProgram? Program, CoreBranchSites? Sites) TryBuildSharedProgram(VerifyRun run)
    {
        if (run.Modules.Count == 0 || run.Modules.Any(m => m.IsExtern))
            return (null, null);
        var allBound = run.Analysis?.Bound is { Count: > 0 } existingBound && existingBound.Count == run.Modules.Count
            ? existingBound
            : HirBinder.Bind(run.Modules);
        var program = CoreProgram.Build(allBound, extraFunctions: null, run.ModulePaths, run.Config);
        return (program, CoreBranchSites.Of(program));
    }

    internal static IReadOnlyList<ExplorationCheck> Run(VerifyRun run, ExplorationConfig config, CancellationToken token,
        MutationRatchet.Stored? baseline = null)
    {
        var questions = Questions(run, config).ToArray();
        var (sharedProgram, sharedSites) = questions.Length > 0 ? TryBuildSharedProgram(run) : (null, null);
        using var sharedScope = SampleProgram.UseShared(
            sharedProgram is not null ? SampleProgram.FromCoreProgram(sharedProgram, sharedSites) : null);
        var open = PrepareQuestions(questions, run, baseline, sharedProgram, current: null, token);
        DistributeBudget(open, config);
        return RunPrepared(questions, run, config, sharedProgram, sharedSites, token);
    }

    private static List<ExplorationCheck> RunPrepared(
        Question[] questions,
        VerifyRun run,
        ExplorationConfig config,
        CoreProgram? sharedProgram,
        CoreBranchSites? sharedSites,
        CancellationToken token)
    {
        var witnesses = run.Results.Where(r => r.Witness is not null && VerificationStatePolicy.IsForall(r))
            .ToLookup(r => r.TargetFunction, StringComparer.Ordinal);
        var released = 0;
        var results = new List<ExplorationCheck>();
        var groups = questions.GroupBy(q => q.Module.Name).ToArray();
        ExecutionStage.LoadResult? sharedStage = null;
        var canShareStage = config.Engines == "both" && groups.Length > 1 && !run.Modules.Any(m => m.IsExtern);
        Func<ExecutionStage.LoadResult>? sharedCompile = canShareStage
            ? () => sharedStage ??= ExecutionStage.Load(
                run.Modules, run.ModulePaths, run.Config, VerificationPipeline.BuildReferences(), token,
                precomputedAnalyses: run.Analysis?.Analyses)
            : null;
        try
        {
        foreach (var group in groups)
        {
            using var batch = new EngineBatch(group.First().Module, run.ModulePaths, run.Config,
                compile: sharedCompile, ownsStage: !canShareStage,
                sharedProgram: sharedProgram, sharedSites: sharedSites, token: token);
            Search? calls = null;
            foreach (var q in group)
            {
                token.ThrowIfCancellationRequested();
                var budget = q.Proved ? calls!.Trials.Count : Math.Min(q.Control!.Capacity, q.Budget + released);
                var options = new SearchOptions(budget, (ulong)config.Seed)
                {
                    Claim = q.Claim, Assertion = q.Row, Control = q.Control,
                };
                if (q.Proved)
                {
                    // A proof gets no new search. Check only assignments already present in the public calls.
                    options = options with { PriorOnly = true, Prior = calls!.Trials.Select(t => t.Input).ToArray() };
                }
                else
                {
                    var prior = ExplorationInputs.Witnesses(witnesses[q.Target], q.Module, q.Function, q.Claim);
                    if (q.Claim is null && run.Inputs is { } inputs) prior = prior.Concat(inputs.For(q.Target, budget));
                    options = options with { Prior = prior.ToArray() };
                }
                if (q.Claim is null)
                {
                    options = options with
                    {
                        Missing = run.UntakenOutcomes.GetValueOrDefault(q.Target)?.ToArray() ?? [],
                        Dead = run.DeadOutcomes.GetValueOrDefault(q.Target)?.ToArray() ?? [],
                    };
                }

                Search Execute(SearchOptions settings) => q.Claim is null
                    ? batch.Run(q.Function, settings, compare: config.Engines == "both")
                    : Explore(q.Function, q.Module, settings, token);
                var before = (batch.Evaluations, batch.EmittedCalls, batch.Hits);
                var search = budget == 0 && q.Control?.Capacity != 0 ? NewSearch(q.Function, q.Module, options) : Execute(options);
                if (budget == 0) search.Reason ??= q.Proved ? "no inputs from the rule" : "no budget";
                if (q.Claim is null)
                {
                    calls = search;
                    search.Executions = batch.Evaluations - before.Evaluations;
                    search.Emitted = batch.EmittedCalls - before.EmittedCalls;
                    search.Reused = batch.Hits - before.Hits;
                }
                var spent = q.Proved ? 0 : search.Trials.Count;
                released += q.Budget - spent;
                var (finding, witness) = Confirm(search, q.Proved, input =>
                    Execute(options with { Budget = 1, Replay = input }).Trials.SingleOrDefault());
                results.Add(new(q.Target, q.Location, q.Assertion, q.Proved, search, finding, witness, spent, q.Focus));
            }
        }
        }
        finally
        {
            sharedStage?.Stage?.Dispose();
        }
        return results;
    }

    internal static (Finding? Finding, Trial? Witness) Confirm(Search search, bool proved, Func<SearchInput, Trial?> replay)
    {
        (Finding? Finding, Trial? Witness) best = default;
        foreach (var trial in search.Trials)
        {
            var failure = Failure(trial);
            if (failure is null) continue;
            if (best.Finding == Finding.Defect && trial.Engines?.State != ComparisonState.Disagreement
                && trial.Assertion?.Kind != CaseKind.Fails) continue;
            var fresh = replay(trial.Input);
            var reproduced = ReplayObservation.Of(trial) is { } original && ReplayObservation.Of(fresh) == original;
            var finding = ExplorationPolicyFunctions.Confirm(reproduced,
                trial.Engines?.State == ComparisonState.Disagreement, proved || trial.ProvenClaim, trial.Assertion?.Kind == CaseKind.Fails);
            if (finding is Finding.ToolchainError or Finding.Violation) return (finding, trial);
            if (best.Finding is null or Finding.Incomplete) best = (finding, trial);
        }
        return best;
    }

    internal static string? Failure(Trial trial)
    {
        if (trial.Engines?.State == ComparisonState.Disagreement) return "engine disagreement";
        if (trial.Result is { Kind: SubjectOutcomeKind.Faulted } fault) return fault.Value.ToString();
        return trial.Assertion switch
        {
            { Kind: CaseKind.Fails } => "assertion failed",
            { Kind: CaseKind.LandingThrew } => "validation failed",
            { Kind: CaseKind.FilterDefect, Escape: { } error } => "filter " + DefectOf(error),
            { Escape: { } error } when DefectOf(error) is { } defect => defect.ToString(),
            _ => null,
        };
    }
}
