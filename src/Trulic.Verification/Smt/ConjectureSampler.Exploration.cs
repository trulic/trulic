using System.Collections;
using System.Diagnostics.CodeAnalysis;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    [Flags]
    internal enum InputSource
    {
        Example = 1, Witness = 2, Trace = 4, Mutation = 8, Outcome = 16,
        Enumeration = 32, Boundary = 64, Draw = 128,
    }

    internal sealed class SearchInput(InputSource source, IReadOnlyDictionary<string, object> values)
    {
        internal InputSource Source { get; set; } = source;
        internal IReadOnlyDictionary<string, object> Values { get; } = values;

        internal static SearchInput? FromWitness(BoundFunctionDecl function, BoundModule hir, WitnessModel model)
        {
            var slots = function.Parameters.Select(p => (p.Name, ScopeType.Of(p.Type)));
            var (arguments, complete) = EquivalenceWitness.Values(slots, hir.Analysis, model, readCases: true);
            return complete && arguments is not null ? new(InputSource.Witness, arguments) : null;
        }
    }

    internal sealed class Trial(SearchInput input)
    {
        internal SearchInput Input { get; } = input;
        internal string? Origin { get; set; }
        internal List<bool>? Rejections { get; set; }
        internal bool ProvenClaim { get; set; }
        internal SubjectOutcome? Result { get; set; }
        internal EngineComparison? Engines { get; set; }
        internal SubjectOutcome? Variant { get; set; }
        internal CaseVerdict? Assertion { get; set; }
        internal IReadOnlyList<OutcomeKey> Taken { get; set; } = [];
        internal IReadOnlyList<MissedOutcome> Hits { get; set; } = [];
        internal bool Excluded { get; set; }
        internal bool Lost { get; set; }
        internal bool Differs => Result is { } left && Variant is { } right && !Lost && !SameOutcome(left, right);
    }

    // Each search makes its own admission decisions and counts distinct inputs.
    internal sealed class Search(int budget, ulong seed)
    {
        internal const int GeneratorVersion = 3;
        internal bool? HistoryClaims { get; init; }
        internal string? HistoryDraft { get; set; }
        internal int Executions { get; set; }
        internal int Emitted { get; set; }
        internal int Reused { get; set; }
        internal int Independent { get; set; }
        internal int Budget { get; } = budget;
        internal ulong Seed { get; } = seed;
        internal bool Withheld { get; set; } = true;
        internal long? Population { get; set; }
        internal SearchStop Stop { get; set; } = SearchStop.Unavailable;
        internal string? Reason { get; set; }
        internal List<Trial> Trials { get; } = [];
        internal int Checked => Trials.Count(t => !t.Excluded && !t.Lost && t.Assertion is not { Counted: false });
        internal int Excluded => Trials.Count(t => t.Excluded);
    }

    internal sealed record SearchOptions(int Budget, ulong Seed, bool Guided = true)
    {
        internal IReadOnlyList<SearchInput> Prior { get; init; } = [];
        internal IReadOnlyList<OutcomeKey> Missing { get; init; } = [];
        internal IReadOnlyList<OutcomeKey> Dead { get; init; } = [];
        internal BoundModule? Variant { get; init; }
        internal EquivalenceAssessment? Comparison { get; init; }
        internal BoundForall? Claim { get; init; }
        internal int Assertion { get; init; }
        internal Action<Trial>? Observe { get; init; }
        internal SearchInput? Replay { get; init; }
        internal bool PriorOnly { get; init; }
        internal IndependentInputs? Control { get; init; }
    }

    internal static Search Explore(BoundFunctionDecl function, BoundModule hir, SearchOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.Budget);
        cancellationToken.ThrowIfCancellationRequested();
        var search = new Search(options.Budget, options.Seed);
        try
        {
            ExploreCore(function, hir, options, search, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (OperationalReason(ex) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            search.Stop = SearchStop.Incomplete;
            search.Reason = "resource limit";
        }
        return search;
    }

    internal static Search NewSearch(BoundFunctionDecl function, BoundModule hir, SearchOptions options) =>
        new(options.Budget, options.Seed) { Withheld = Disclosure(hir).ProtectsGeneratedInputs(hir, function) };

    private static bool Supported(BoundFunctionDecl function, BoundModule hir) =>
        function is { Body: not null, Kind: FunctionKind.Pure, Capabilities.Length: 0, Synthesized: false }
        && !ExternTaintAnalyzer.Analyze(SampleProgram.ModulesFor(hir)).ReachesExtern(hir.Name + "." + function.Name);

    private static string? HostInAssertion(BoundModule module, BoundForall? claim, int assertion)
    {
        if (claim is null) return null;
        var modules = SampleProgram.ModulesFor(module);
        if (!modules.Any(m => m.IsExtern)) return null;
        var taint = ExternTaintAnalyzer.Analyze(modules);
        foreach (var call in AssertionRoots(claim, assertion).SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundCall>())
        {
            if (call.Target is not BoundDeclarationSymbol target) continue;
            var name = target.Module + "." + target.Name;
            if (module.Analysis.FunctionIn(target.Module, target.Name)?.Kind == FunctionKind.Extern) return name;
            if (taint.ReachedExtern(name) is { } host) return host;
        }
        return null;
    }

    private static DocRedaction Disclosure(BoundModule hir) =>
        new([.. SampleProgram.ModulesFor(hir).Select(m => hir.Declaring(m))]);

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "A seed reproduces the order of verification inputs.")]
    private static void ExploreCore(BoundFunctionDecl function, BoundModule hir, SearchOptions options,
        Search search, CancellationToken token)
    {
        var disclosure = Disclosure(hir);
        search.Withheld = disclosure.ProtectsGeneratedInputs(hir, function);
        if (!hir.DeclarationsOf<BoundFunctionDecl>().Any(f => ReferenceEquals(f, function)) || !Supported(function, hir)) { search.Reason = "unsupported function"; return; }
        var claim = options.Claim;
        if (claim is not null && (options.Variant is not null || !function.Forall.Any(c => ReferenceEquals(c, claim))
            || (uint)options.Assertion >= claim.Rows.Length || claim.Bindings.Any(b => b.UsedAtTwoTypes)))
        {
            search.Reason = "the claim needs different bindings";
            return;
        }
        if (HostInAssertion(hir, claim, options.Assertion) is { } host)
        {
            search.Reason = "host call " + host;
            return;
        }
        var parameters = claim is null
            ? function.Parameters.Select(p => (p.Name, Type: p.Type.Type)).ToArray()
            : claim.Bindings.Select(b => (b.Name, b.Type)).ToArray();

        EquivalenceSide? variant = null;
        if (options.Variant is { } other)
        {
            if (other.Name != hir.Name || other.Declaration<BoundFunctionDecl>(function.Name) is not { } changed
                || !Supported(changed, other) || changed.Parameters.Length != parameters.Length
                || function.Parameters.Zip(changed.Parameters).Any(pair => pair.First.Name != pair.Second.Name
                    || pair.First.Type.Type is not { } a || pair.Second.Type.Type is not { } b || !ModuleAnalysis.SameType(a, b)))
            {
                search.Reason = "incompatible variant";
                return;
            }
            search.Withheld |= Disclosure(other).ProtectsGeneratedInputs(other, changed);
            if (options.Comparison?.Verdict is EquivalenceVerdict.Proved or EquivalenceVerdict.EquivalentByExhaustion)
            {
                search.Stop = SearchStop.Equivalent;
                return;
            }
            variant = new EquivalenceSide(changed, other, null, token);
            search.Reason = options.Comparison?.DiagnosticCode ?? (search.Withheld ? null : options.Comparison?.Cause);
        }

        var assertion = AssertionRoots(claim, options.Assertion).ToArray();
        var seeds = EquivalenceChecker.SeedsFor(hir, function, assertion);
        var roots = assertion.Concat(function.Checks.Select(c => c.Condition)).Append(function.Body!);
        var targets = options.Guided ? new TargetSet([.. roots.SelectMany(HirWalk.DescendantsAndSelf)], disclosure.Results, claim?.Where) : null;
        var axes = new Axis[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (parameters[i].Type is not { } type
                || Domain(type, hir, 0, seeds, parameters[i].Name, targets) is not { Values.Length: > 0 } axis)
            {
                search.Reason = "no generator for " + parameters[i].Type?.Name.Head;
                return;
            }
            axes[i] = axis;
        }
        var values = axes.Select(axis => axis.Values).ToArray();
        if (axes.All(axis => axis.Finite)) search.Population = Population(values);

        var subject = new EquivalenceSide(function, hir, null, token);
        var judge = claim is null ? null : EvaluatedForall.Of(claim, function, hir, cancellationToken: token);
        var seen = new Hashtable(Math.Min(search.Budget, 256), StructuralComparisons.StructuralEqualityComparer);
        var remaining = options.Missing.Except(options.Dead).ToHashSet();
        bool Full() => search.Trials.Count >= search.Budget || search.Trials.Count == search.Population
            || search.Stop == SearchStop.Distinguished;

        void Visit(object[] tuple, InputSource source)
        {
            token.ThrowIfCancellationRequested();
            var key = Array.ConvertAll(tuple, Identity);
            if (seen[key] is Trial prior) { prior.Input.Source |= source; return; }
            if (Full()) return;
            var arguments = new Dictionary<string, object>(parameters.Length, StringComparer.Ordinal);
            for (var i = 0; i < parameters.Length; i++) arguments.Add(parameters[i].Name, tuple[i]);
            var trial = new Trial(new SearchInput(source, arguments));
            seen.Add(key, trial);
            search.Trials.Add(trial);
            trial.Lost = true;
            try
            {
                Evaluate(trial, arguments);
            }
            catch (Exception ex) when (CoreEvaluationRefusal.Within(ex) is not null || DefectOf(ex) is not null)
            {
                search.Reason = "input evaluation failed";
            }
        }

        void Evaluate(Trial trial, Dictionary<string, object> arguments)
        {
            if (judge is not null)
            {
                CaseVerdict verdict;
                try { verdict = judge.Judge(arguments, options.Assertion); }
                finally { search.Executions = judge.Executions; }
                trial.Assertion = verdict;
                trial.Excluded = verdict.Kind is CaseKind.Excluded or CaseKind.Unreached;
                trial.Lost = !trial.Excluded && verdict.Kind is not (CaseKind.Held or CaseKind.Fails or CaseKind.LandingThrew)
                    && (verdict.Escape is null || DefectOf(verdict.Escape) is null);
                return;
            }
            if (!subject.Admits(arguments) || variant is not null && !variant.Admits(arguments))
            {
                trial.Lost = false;
                trial.Excluded = true;
                return;
            }
            if (options.Observe is { } observe)
            {
                observe(trial);
                if (!trial.Lost && remaining.Count != 0) remaining.ExceptWith(trial.Taken);
                return;
            }
            trial.Result = subject.Observe(arguments, completed: run =>
            {
                run.CommitRow();
                trial.Taken = run.Taken(function) ?? [];
            });
            trial.Variant = variant?.Observe(arguments);
            trial.Lost = trial.Result.Value.Kind == SubjectOutcomeKind.Unknown || trial.Variant?.Kind == SubjectOutcomeKind.Unknown;
            if (!trial.Lost && remaining.Count != 0) remaining.ExceptWith(trial.Taken);
            if (trial.Differs)
            {
                search.Stop = SearchStop.Distinguished;
                search.Reason = null;
            }
        }

        void Propose(IReadOnlyDictionary<string, object> arguments, InputSource source, string[]? slots = null)
        {
            if (slots is null && arguments.Count != axes.Length) return;
            var tuple = new object[axes.Length];
            for (var i = 0; i < axes.Length; i++)
            {
                if (!arguments.TryGetValue(slots?[i] ?? parameters[i].Name, out var item) || !axes[i].Fits(item)) return;
                tuple[i] = item;
            }
            Visit(tuple, source);
        }

        if (options.Replay is { } replay)
        {
            Propose(replay.Values, replay.Source);
            search.Stop = SearchStop.Incomplete;
            return;
        }
        if (options.Control is { Capacity: > 0 } control && search.Budget > 0)
        {
            var reserve = Math.Max(1, search.Budget / 10);
            var independent = new Random(unchecked((int)search.Seed ^ 0x51ed270b));
            Draw(independent, reserve, control.Draw);
            search.Independent = search.Trials.Count;
        }
        if (options.Guided && search.Budget > 0)
        {
            if (!options.PriorOnly)
            {
                foreach (var example in subject.Examples(search.Budget)) Propose(example, InputSource.Example);
                if (judge is not null)
                    foreach (var example in Examples(claim!, judge, search.Budget)) Propose(example, InputSource.Example);
            }
            string[]? slots = null;
            if (options.PriorOnly && claim is not null)
            {
                var names = ParameterSlots(claim, claim.Rows[options.Assertion], includeNamed: true);
                slots = parameters.Select(p => names.FirstOrDefault(pair => pair.Value == p.Name).Key ?? p.Name).ToArray();
            }
            foreach (var input in options.Prior) Propose(input.Values, input.Source, slots);
            if (variant is not null && options.Comparison is { ArgumentsComplete: true, Arguments: { } args })
                Propose(args, InputSource.Mutation);
        }
        if (!options.PriorOnly && options.Guided && search.Population is { } size)
        {
            for (long i = 0; i < size && !Full(); i++)
                Visit(TupleAt(values, i), InputSource.Enumeration);
        }
        else if (!options.PriorOnly && options.Guided && !Full())
        {
            var boundaries = parameters.Select((p, i) => Targets(p.Name, p.Type!, hir, targets, axes[i])).ToArray();
            using var neighbours = Neighbours(boundaries).GetEnumerator();
            if (judge is null && remaining.Count != 0)
            {
                while (!Full() && search.Trials.Count < Math.Max(1, search.Budget / 2) && neighbours.MoveNext())
                    Visit(neighbours.Current, InputSource.Boundary);
                if (!Full() && remaining.Count != 0) AskSolver();
            }
            while (!Full() && neighbours.MoveNext()) Visit(neighbours.Current, InputSource.Boundary);

            void AskSolver()
            {
                using var scope = SolverBounds.UseExecutionCancellation(token);
                var keys = options.Missing.Where(remaining.Contains).Distinct().Take(search.Budget - search.Trials.Count).ToArray();
                var models = OutcomeReachability.InputsReaching(function, hir,
                    ExternTaintAnalyzer.Analyze(SampleProgram.ModulesFor(hir)), keys);
                foreach (var key in keys)
                    if (remaining.Contains(key) && models.TryGetValue(key, out var model)
                        && ModelArguments(function, hir, model) is { } input) Propose(input, InputSource.Outcome);
            }
        }
        if (!options.PriorOnly && !Full())
        {
            var random = new Random(unchecked((int)(search.Seed ^ (search.Seed >> 32))));
            Draw(random, search.Budget, (rng, retry) => DrawTuple(axes, rng, retry));
            if (!Full()) search.Reason ??= "draw limit reached";
        }
        if (search.Stop == SearchStop.Distinguished) return;
        search.Stop = ExplorationPolicyFunctions.AfterTraversal(search.Trials.Any(t => t.Lost),
            search.Trials.Count == search.Population,
            search.Checked > 0 || search.Trials.Any(t => t.Assertion?.Kind == CaseKind.FilterDefect),
            options.PriorOnly || search.Trials.Count == search.Budget);

        void Draw(Random random, int limit, Func<Random, bool, object[]> next)
        {
            var retry = false;
            for (long draw = 0; !Full() && search.Trials.Count < limit && draw < 4L * limit; draw++)
            {
                var before = search.Trials.Count;
                Visit(next(random, retry), InputSource.Draw);
                retry = search.Trials.Count == before;
            }
        }
    }
}
