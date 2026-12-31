using System.Globalization;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Mutation;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

internal static partial class ProjectExploration
{
    internal static IReadOnlyList<ExplorationCheck> RunProject(VerifyRun run, ExplorationConfig config, CancellationToken token,
        MutationRatchet.Stored? baseline = null)
    {
        var machines = Machines(run, config.Rule).ToArray();
        if (machines.Length == 0) return Run(run, config, token, baseline);
        var (sharedProgram, sharedSites) = TryBuildSharedProgram(run);
        using var sharedScope = SampleProgram.UseShared(
            sharedProgram is not null ? SampleProgram.FromCoreProgram(sharedProgram, sharedSites) : null);
        var current = baseline?.Catalog == MutationRatchet.CatalogVersion
            ? MutationRatchet.Current(run.Modules, run.UntakenOutcomes, run.Analysis)
            : null;
        var questions = Questions(run, config).ToArray();
        var open = PrepareQuestions(questions, run, baseline, sharedProgram, current, token);
        var rules = questions.Count(q => q.Control is { Capacity: > 0 });
        var left = config.Budget;
        var results = new List<ExplorationCheck>();
        foreach (var machine in machines)
        {
            token.ThrowIfCancellationRequested();
            var share = Math.Min(128, left / (machines.Length - results.Count + rules));
            var prior = current is null || MutationRatchet.IsChanged(machine.Target, current, baseline!.Entries)
                ? null : baseline.Entries.GetValueOrDefault(machine.Target);
            using var batch = new EngineBatch(machine.Module, run.ModulePaths, run.Config, reuse: false,
                sharedProgram: sharedProgram, sharedSites: sharedSites, token: token);
            var history = new History(run, machine, batch, config, token);
            var check = history.Search(share, prior);
            results.Add(check);
            left -= check.Spent;
        }
        DistributeBudget(open, config with { Budget = left });
        results.AddRange(RunPrepared(questions, run, config with { Budget = left }, sharedProgram, sharedSites, token));
        return results;
    }

    private sealed record Machine(BoundModule Module, BoundDecl Owner, BoundTransitions Block)
    {
        internal string Target => Module.Name + "." + Owner.Name;

        internal IEnumerable<EngineBatch.Move> Moves()
        {
            for (var i = 0; i < Block.Entries.Length; i++)
            {
                var entry = Block.Entries[i];
                if (Block.Entries.Count(e => e.Name == entry.Name) > 1) continue;
                yield return new(entry.Name, Block.CommandTarget(Target, entry), i, false, entry.IsCreation,
                    [.. entry.Parameters.Select(p => p.Type.Type!)]);
            }
            for (var i = 0; i < Block.Handles.Length; i++)
            {
                var group = Block.Handles[i];
                var target = BoundTransitions.FactTarget(Target, group);
                yield return new(target, target, i, true, false, [group.Union.Type!]);
            }
        }

        /// <summary>Whether a caller can enter the machine without a saved state.</summary>
        internal bool HasStart => Block.InitRecord is not null || Block.InitState is not null || Block.Entries.Any(e => e.IsCreation);

        /// <summary>The starts that the source names.</summary>
        internal IEnumerable<object> Entries()
        {
            if (Block.InitRecord is not null || Owner is BoundUnionDecl && Block.InitState is not null) yield return new VariantValue(Owner.Name, "");
            else if (Owner is BoundRecordDecl record && Block.InitState is not null)
                foreach (var example in record.Examples) yield return new VariantValue(Owner.Name, example.Name);
            if (Block.Entries.Any(e => e.IsCreation)) yield return new VariantValue(Owner.Name, "$create");
        }

        /// <summary>The declared states, or none when the whole record is the state.</summary>
        internal IReadOnlyList<string> States()
        {
            if (Block.WholeRecord) return [];
            return (Owner is BoundRecordDecl record ? Module.GovernedUnion(record) : Owner as BoundUnionDecl)?.States ?? [];
        }

        /// <summary>A part of the machine that <see cref="Moves"/> leaves out, as a reader of the guide knows it.</summary>
        internal string? Omitted() => Block.Entries.Length != Moves().Count(m => !m.Fact) ? "it does not take commands that share a name"
            : Block.Decorating ? "it does not take commands from another `transitions` block"
            : Block.Handles.Any(group => group.CanCreate) ? "it does not deliver a fact that creates its recipient" : null;
    }

    private static IEnumerable<Machine> Machines(VerifyRun run, string? selector)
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
            foreach (var owner in module.Declarations)
            {
                var block = owner switch
                {
                    BoundRecordDecl record => record.Transitions,
                    BoundUnionDecl union => union.Transitions,
                    _ => null,
                };
                if (block is not null && (selector is null || selector == module.Name + "." + owner.Name))
                    yield return new(module, owner, block);
            }
        }
    }

    private sealed class History(VerifyRun run, Machine machine, EngineBatch batch, ExplorationConfig config, CancellationToken token)
    {
        // The longest history of the sample.
        private const int Depth = 4;
        // A machine without a named start gives the sample this many of its starts.
        private const int MaxStarts = 4;
        // The guide counts the steps of a longer history and does not list them.
        private const int MaxShownSteps = 100;
        private readonly EngineBatch.Move[] _moves = machine.Moves().ToArray();
        private object[] _entries = machine.Entries().ToArray();
        private readonly HashSet<string> _unsupported = new(StringComparer.Ordinal);
        private readonly bool _hidden = UsesRedactingTag(machine.Module);
        private readonly BoundModule? _claims = config.Claims && !machine.Block.Forall.IsEmpty
            ? (run.Analysis?.Analyses is { } analyses
                ? EngineModules.BindForPropertyClaims(machine.Module.Syntax, analyses)
                : EngineModules.BindForPropertyClaims(machine.Module.Syntax, run.Modules))
            : null;
        private IReadOnlyList<TransitionClaimFunctions.Claim>? _checks;
        private readonly Dictionary<TransitionClaimFunctions.Claim, HistoryClaimChecker> _claimCheckers = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<(SourceLocation Claim, int Row), int> _assertions = [];
        private int _depth;
        private int _rejected;

        internal ExplorationCheck Search(int budget, MutationRatchet.Entry? prior)
        {
            var search = new Search(budget, (ulong)config.Seed) { Withheld = _hidden, HistoryClaims = config.Claims };
            // A protected machine spends its whole share, so what the other searches get does not tell how many histories it took.
            ExplorationCheck Report(Finding? finding = null, Trial? witness = null) =>
                new(machine.Target, machine.Block.Location, null, false, search, finding, witness,
                    _hidden && search.Trials.Count > 0 ? budget : search.Trials.Count, Focus.History)
                {
                    Diagnostics = search.Reach is { } reach ? [.. Impossible(reach)] : [],
                };
            if (budget == 0 || !machine.HasStart)
            {
                (search.Reason, var reason) = budget == 0 ? ("no budget", "the exploration budget is spent")
                    : machine.Block.Decorating ? ("inherited commands", machine.Omitted())
                    : ("no initial entry", "the machine declares no `init`");
                search.Reach = Unsearched(reason);
                return Report();
            }

            if (machine.Block.Entries.Length != _moves.Count(m => !m.Fact)) _unsupported.Add("overloaded commands");
            if (machine.Block.Decorating) _unsupported.Add("inherited commands");
            if (machine.Block.Handles.Any(group => group.CanCreate)) _unsupported.Add("facts for absent recipients");
            var missed = new HashSet<MissedOutcome>();
            var owners = machine.Block.Entries.Select(e => machine.Block.CommandTarget(machine.Target, e))
                .Concat(machine.Block.Handles.Select(g => BoundTransitions.FactTarget(machine.Target, g)));
            foreach (var owner in owners)
                if (run.UntakenOutcomes.TryGetValue(owner, out var keys))
                    foreach (var key in keys)
                        if (run.DeadOutcomes.GetValueOrDefault(owner)?.Contains(key) != true) missed.Add(new(owner, key));
            batch.TrackOutcomes(missed);

            var states = VisitStates(out var refused);
            if (states is not null)
            {
                if (_entries.Length == 0) _entries = [.. states.Starts.Take(MaxStarts)];
                Cover(states, search, budget);
            }
            // One replay for each path is enough when the search took every step. Emitted code and claims need more inputs.
            var full = states is { Complete: true } && _claims is null && config.Engines == "evaluator";
            var sampled = !full && machine.Block.CapabilitiesInForce.IsEmpty ? Sample(search, budget, prior, missed) : [];
            if (!_hidden)
                search.HistoryDraft = search.Trials.Where(t => t is { Lost: false, Excluded: false } && Failure(t) is null)
                    .OrderByDescending(t => t.Hits.Count)
                    .ThenByDescending(t => t.Rejections?.Distinct().Count())
                    .ThenByDescending(t => t.Rejections?.Count(r => !r))
                    .Select(Draft).FirstOrDefault(draft => draft is not null);
            search.Reach = states is null ? Unsearched(refused) : Reached(states, sampled);
            search.Executions = batch.Evaluations;
            search.Emitted = batch.EmittedCalls;
            var lost = search.Trials.Any(t => t.Lost) || full && search.Reach is { Search: not DocReachSearch.Complete };
            search.Stop = search.Trials.Count == 0 ? SearchStop.Unavailable
                : full ? lost ? SearchStop.Incomplete : SearchStop.Exhausted
                : lost || _hidden || _unsupported.Count > 0 || search.Trials.Count < budget ? SearchStop.Incomplete : SearchStop.Budget;
            missed.ExceptWith(search.Trials.Where(t => !t.Lost && !t.Excluded).SelectMany(t => t.Hits));
            search.Reason = _entries.Length == 0 ? "no start value found" : (full ? $"every history, {states!.States} states, {states.Steps} steps, {missed.Count} missed outcomes not reached"
                    : !machine.Block.CapabilitiesInForce.IsEmpty ? "unsupported capabilities"
                    : $"depth {_depth} of {Depth}, {search.Executions} steps, {_rejected} rejections, {_assertions.Values.Sum()} assertion checks, {missed.Count} missed outcomes not reached, longer histories unchecked")
                + (_unsupported.Count == 0 ? "" : ", unsupported: " + string.Join(", ", _unsupported));
            search.HistoryClaimInputs = [.. _assertions.Select(a => (a.Key.Claim.Line, a.Key.Claim.Column, a.Value))];
            var (finding, witness) = Confirm(search, false, input => Execute(input, out _));
            return Report(finding, witness);
        }

        private StateSearch? VisitStates(out string? refused)
        {
            refused = null;
            // The record is the whole state here. It has no name to report, and most of these machines count without a limit.
            if (machine.Block.WholeRecord) return null;
            try
            {
                return StateSearch.Run(batch, machine.Module, machine.Owner, machine.Block, _moves, machine.Omitted(), token);
            }
            catch (CoreEvaluationRefusal refusal)
            {
                refused = machine.Omitted() ?? $"it cannot run the machine ({refusal.Reason})";
                return null;
            }
        }

        // Runs one concrete history for each path that the search took, so each engine sees the path and the guide can cite it.
        private void Cover(StateSearch states, Search search, int budget)
        {
            var routes = new HashSet<(RouteSite, bool)>();
            var hits = new HashSet<MissedOutcome>();
            // A long history repeats many steps. The replays cost no more than the search.
            var limit = batch.Work + StateSearch.WorkLimit;
            foreach (var (entry, steps) in states.Histories())
            {
                if (search.Trials.Count == budget || batch.Work > limit) return;
                token.ThrowIfCancellationRequested();
                var trial = Execute(Input(entry, steps), out _);
                var news = trial.Routes!.Count(routes.Add) + trial.Hits.Count(hits.Add);
                if (news > 0 || trial.Lost || Failure(trial) is not null) search.Trials.Add(trial);
            }
        }

        private Dictionary<string, SearchInput> Sample(Search search, int budget, MutationRatchet.Entry? prior, HashSet<MissedOutcome> missed)
        {
            var reached = new Dictionary<string, SearchInput>(StringComparer.Ordinal);
            var taken = search.Trials.Select(t => t.Input.Values.Values.ToArray()).ToHashSet(TupleIdentityComparer.Instance);
            var survivors = prior?.Variants?.Where(v => v.Verdict == DocMutationVerdict.Indistinguishable)
                .SelectMany(v => v.Owners).ToHashSet(StringComparer.Ordinal) ?? [];
            int Priority(EngineBatch.Move move) => survivors.Contains(move.Target) ? 0
                : missed.Any(gap => gap.Target == move.Target) ? 1
                : !move.Fact && machine.Block.Entries[move.Index].Arrows.Any(a => a.Guard is not null || !a.Checks.IsEmpty) ? 2 : 3;
            var ordered = _moves.OrderBy(Priority).ToArray();
            var pending = new PriorityQueue<(object Entry, object[] Path), (int Cost, int Order)>();
            var order = 0;
            foreach (var entry in _entries) pending.Enqueue((entry, []), (0, order++));
            while (search.Trials.Count < budget && pending.TryDequeue(out var next, out var priority))
            {
                token.ThrowIfCancellationRequested();
                var (entry, path) = next;
                var input = Input(entry, path);
                var trial = Execute(input, out var route);
                if ((path.Length > 0 || Failure(trial) is not null) && taken.Add([.. input.Values.Values]))
                {
                    search.Trials.Add(trial);
                    _depth = Math.Max(_depth, path.Length);
                }
                if (trial.Lost || trial.Excluded || route is null || Failure(trial) is not null) continue;
                var state = route.State;
                var current = state is RecordValue record && machine.Block.TargetField is { } field
                    ? record.Fields.GetValueOrDefault(field) : state;
                var status = (current as VariantValue)?.Variant;
                if (status is not null && (!reached.TryGetValue(status, out var known) || StepsOf(known).Count > path.Length)) reached[status] = input;
                if (path.Length == Depth) continue;
                var previous = path.LastOrDefault() as VariantValue;
                var rank = 0;
                foreach (var move in ordered.Where(m => m.Creation == (state is null)))
                {
                    var tuples = HistoryArguments(machine.Module, move, machine.Block, state).Take(path.Length == 0 ? 12 : 2).ToArray();
                    if (tuples.Length == 0)
                    {
                        _unsupported.Add(move.Name);
                        continue;
                    }
                    var allowed = move.Fact || status is null || machine.Block.Entries[move.Index].Arrows
                        .Any(a => a.FromAny || a.Sources.Contains(status));
                    var repeat = previous?.Variant == move.Name;
                    var cost = !allowed && !(repeat && !route.Rejected) ? 6 : rank++;
                    for (var i = 0; i < tuples.Length; i++)
                    {
                        var call = new VariantValue(move.Fact ? "fact" : "command", move.Name, tuples[i]);
                        var price = priority.Cost + 1 + cost + (i > 1 ? i + 4 : i);
                        pending.Enqueue((entry, [.. path, call]), (price, order++));
                    }
                }
            }
            return reached;
        }

        // A state without an arrow from a start has its own diagnostic (TRULIC2021), which needs no search.
        private IEnumerable<Diagnostic> Impossible(DocReach reach)
        {
            var never = reach.States.Where(s => s.Answer == DocReachAnswer.CannotOccur).Select(s => s.State).ToArray();
            if (never.Length == 0) yield break;
            var entered = TransitionTargets.EnteredCasesOf(machine.Module.Analysis);
            var drawn = TransitionGraph.Of(machine.Block, machine.States(), entered).ReachableFromEntry();
            var arrows = machine.Block.Entries.SelectMany(entry => entry.Arrows.Select(arrow => (entry.Name, Arrow: arrow)))
                .Concat(machine.Block.Handles.SelectMany(group => group.Facts).SelectMany(fact => fact.Arrows.Select(arrow => (fact.Name, Arrow: arrow)))).ToArray();
            var kind = machine.Owner switch { BoundUnionDecl => "union", BoundEntityDecl => "entity", _ => "shape" };
            foreach (var state in never.Where(drawn.Contains))
            {
                var into = arrows.Where(a => (entered.Of(a.Arrow) ?? a.Arrow.TargetState) == state).ToArray();
                var names = into.Select(a => $"'{a.Name}'").Distinct(StringComparer.Ordinal).ToArray();
                yield return new(DiagnosticCodes.StateCannotOccur,
                    $"State '{state}' in {kind} '{machine.Owner.Name}' cannot occur: no history from `init` enters it"
                    + (names.Length == 0 ? "" : " through " + string.Join(" or ", names)),
                    DiagnosticSeverity.Warning, into.Length == 0 ? machine.Block.Location : into[0].Arrow.Location)
                {
                    Help = $"correct the guards, checks or updates that keep it out, or remove '{state}'",
                };
            }
        }

        private DocReach? Unsearched(string? reason) =>
            machine.States() is { Count: > 0 } states ? DocReach.NotRun(_hidden ? null : reason, states) : null;

        private DocReach? Reached(StateSearch states, Dictionary<string, SearchInput> sampled)
        {
            var declared = machine.States();
            if (declared.Count == 0) return null;
            var found = new Dictionary<string, DocReachedState>(StringComparer.Ordinal);
            // A sample that reaches more than a full search shows a defect in Trulic. No state is ruled out then.
            var missed = states.Complete && sampled.Keys.Except(states.Reached).Any();
            var gap = states.Problem is not null || states.OpenInput is not null || missed;
            var differs = false;
            foreach (var name in declared)
            {
                var input = states.Reached.Contains(name) ? Input(states.PathTo(name)) : null;
                if (sampled.TryGetValue(name, out var other) && (input is null || StepsOf(other).Count < StepsOf(input).Count)) input = other;
                if (input is null) continue;
                if (Show(name, input) is { } state) found[name] = state;
                else differs = true;
            }
            var search = DocReach.Extent(states.Steps > 0 || found.Count > 0, states.Complete, gap || differs, states.CompleteSteps);
            var reason = search switch
            {
                DocReachSearch.Complete => null,
                _ when states.OpenInput is { } input => $"a rule reads `{input}`, which has too many values to list",
                _ => states.Problem ?? (search == DocReachSearch.NotRun ? "no record in the start state passes its checks"
                    : missed ? "a sampled history reached a state that the search missed"
                    : differs ? "it could not repeat a history with the same result" : states.Limit),
            };
            // The length of a history can tell a protected limit.
            return new(search, _hidden ? null : reason, _hidden ? null : states.States, _hidden ? null : states.Steps,
                _hidden || search != DocReachSearch.Bounded ? null : states.CompleteSteps,
                [.. declared.Select(name => found.GetValueOrDefault(name) ?? new(name, DocReach.Answer(search, reached: false)))])
            {
                // A sample leaves open whether a rule reads the input.
                StoredInputs = _hidden || search == DocReachSearch.Sampled ? [] : states.StoredInputs,
            };
        }

        // Takes the history again from its start. Null when it does not enter the state.
        private DocReachedState? Show(string name, SearchInput input)
        {
            var trial = Execute(input, out var route, show: true);
            if (trial.Lost || trial.Excluded || Failure(trial) is not null || HistoryObservations.State(machine.Block, route?.PriorState) != name) return null;
            var steps = StepsOf(input).Count;
            if (_hidden) return new(name, DocReachAnswer.Occurs);
            return new(name, DocReachAnswer.Occurs)
            {
                Steps = steps,
                Start = input.Values["entry"] switch
                {
                    VariantValue { Variant: "" or "$create" } => null,
                    var start => ReplayValue.Text(start),
                },
                Route = steps <= MaxShownSteps ? trial.History : [],
            };
        }

        private static IReadOnlyList<object> StepsOf(SearchInput input) => (IReadOnlyList<object>)input.Values["steps"];

        private static SearchInput Input((object Entry, object[] Steps) history) => Input(history.Entry, history.Steps);

        private static SearchInput Input(object entry, object[] steps) =>
            new(InputSource.Boundary, new Dictionary<string, object> { ["entry"] = entry, ["steps"] = steps });

        private string? Draft(Trial trial)
        {
            var steps = StepsOf(trial.Input);
            if (steps.Count < 2 || trial.Input.Values["entry"] is not VariantValue { Variant: not ("" or "$create") } entry) return null;
            var lines = new List<string>();
            foreach (var call in steps.Cast<VariantValue>())
            {
                if (call.Union != "command") return null;
                var move = _moves.First(m => m.Name == call.Variant);
                var args = call.Payload!.Select((value, i) => EquivalenceWitness.Literal(value, move.Types[i], machine.Module.Analysis)).ToList();
                if (args.Contains(null)) return null;
                if (lines.Count == 0) args.Insert(0, machine.Owner.Name + "." + entry.Variant);
                var prefix = lines.Count == 0 ? "" : "then ";
                lines.Add($"{prefix}{move.Name}({string.Join(", ", args)}) == ___");
            }
            return string.Join(Environment.NewLine, lines);
        }

        private bool CheckClaims(EngineBatch.Move move, IReadOnlyList<object> args, object? state, Trial trial)
        {
            if (_claims is null || move.Fact) return true;
            if (_checks is null)
            {
                _checks = TransitionClaimFunctions.Build(_claims).Where(c => c.Host == machine.Owner.Name).ToArray();
                foreach (var claim in _checks)
                    for (var i = 0; i < claim.Source.Rows.Length; i++) _assertions[(claim.Source.Location, i)] = 0;
            }
            foreach (var claim in _checks)
            {
                var name = TransitionClaimFunctions.FunctionName(machine.Owner.Name, machine.Block.OverloadName(machine.Block.Entries[move.Index]));
                if (claim.Function is null)
                {
                    _unsupported.Add("claim " + claim.Source.Name);
                    continue;
                }
                if (claim.Function.Name != name) continue;
                if (!_claimCheckers.TryGetValue(claim, out var checker))
                    _claimCheckers[claim] = checker = new HistoryClaimChecker(_claims, claim, token);
                for (var i = 0; i < claim.Source.Rows.Length; i++)
                {
                    var verdict = checker.Check(i, state, args);
                    if (verdict is { Counted: true }) _assertions[(claim.Source.Location, i)]++;
                    if (verdict is { Kind: CaseKind.Held or CaseKind.Excluded or CaseKind.Unreached }) continue;
                    trial.Assertion = verdict;
                    if (Failure(trial) is null)
                    {
                        _unsupported.Add("claim " + claim.Source.Name);
                        trial.Assertion = null;
                        continue;
                    }
                    var site = claim.Source.Location;
                    var cause = verdict?.Escape is { } error ? ReplayObservation.FaultOf(error) : verdict?.Rejection;
                    trial.Origin = $"{move.Target} at {site} assertion {i + 1}: {cause}";
                    trial.ProvenClaim = run.Results.Any(r => r.TargetFunction == machine.Target && r.Line == site.Line
                        && r.Column == site.Column && r.State == VerificationState.Verified && r.SampledCases is null);
                    return false;
                }
            }
            return true;
        }

        internal Trial? Replay(SearchInput input) => _hidden ? null : Execute(input, out _);

        /// <param name="show">Record each step for the guide. The run checks no claim then.</param>
        private Trial Execute(SearchInput input, out EngineBatch.Route? route, bool show = false)
        {
            var trial = new Trial(input) { Rejections = [], Routes = [] };
            List<(VariantValue Call, object? Before, object? After, object? Error, IEnumerable<IDomainEvent> Events, RouteSite? Site, bool Rejected)>? recorded =
                _hidden ? null : [];
            route = null;
            try
            {
                if (input.Values.Count != 2 || !Starts(input.Values.GetValueOrDefault("entry"), out var example, out var start)
                    || input.Values.GetValueOrDefault("steps") is not IReadOnlyList<object> { Count: <= StateSearch.StepLimit } steps)
                    throw new CoreEvaluationRefusal("invalid history entry");
                route = batch.BeginRoute(machine.Owner.Name, config.Engines == "both");
                if (example != "$create" && !route.Enter(example, start, trial)) return trial;
                foreach (var step in steps)
                {
                    token.ThrowIfCancellationRequested();
                    if (step is not VariantValue { Payload: { } args } call
                        || _moves.FirstOrDefault(m => m.Name == call.Variant && call.Union == (m.Fact ? "fact" : "command")) is not { } move
                        || move.Types.Length != args.Count || !move.Types.Select((type, i) => FitsHistory(machine.Module, type, args[i])).All(valid => valid))
                        throw new CoreEvaluationRefusal("invalid history step");
                    var state = route.PriorState;
                    var completed = route.Advance(move, args, trial);
                    recorded?.Add((call, state, completed ? route.PriorState : null, completed ? route.Refusal : null,
                        completed ? route.Events : [], route.Site, completed && route.Rejected));
                    if (!completed) break;
                    trial.Rejections.Add(route.Rejected);
                    if (route.Rejected) _rejected++;
                    if (!show && !CheckClaims(move, args, state, trial)) break;
                }
            }
            catch (Exception ex) when (ex is AliasValidationException or RecordValidationException)
            {
                trial.Excluded = true;
            }
            catch (Exception ex) when (ex is CoreEvaluationRefusal or ArgumentException or TargetInvocationException or AmbiguousMatchException
                || DefectOf(ex) is not null || OperationalReason(ex) is not null)
            {
                token.ThrowIfCancellationRequested();
                _unsupported.Add(ex is CoreEvaluationRefusal refusal ? refusal.Reason : DefectOf(ex) is not null
                    ? "argument construction failed" : "unsupported operation");
                trial.Lost = true;
            }
            var failure = Failure(trial);
            if (recorded is { Count: > 0 } && (show || failure is not null))
                trial.History = [.. recorded.Select((step, index) =>
                    new DocExplorationStep(show ? Written(step.Call) : ReplayValue.Text(step.Call), HistoryObservations.Document(
                        HistoryObservations.Capture(machine.Owner, machine.Block, step.Before, step.After,
                            step.Error is null ? null : HistoryObservations.Show(step.Error), step.Events,
                            index + 1 == recorded.Count ? failure : null)), step.Rejected) { Site = step.Site })];
            return trial;
        }

        // A command as its caller writes it, and a fact as its event.
        private static string Written(VariantValue call) =>
            call.Union == "fact" ? ReplayValue.Text(call.Payload![0]) : ReplayValue.Text(call)["command.".Length..];

        private bool Starts(object? entry, out string example, out RecordValue? start)
        {
            (example, start) = ("", entry as RecordValue);
            if (start is not null)
                return start.TypeName == machine.Owner.Name && machine.Block is { InitRecord: null, InitState: not null, WholeRecord: false };
            if (entry is not VariantValue { Payload: null } named || named.Union != machine.Owner.Name
                || !machine.Entries().OfType<VariantValue>().Any(e => e.Variant == named.Variant)) return false;
            example = named.Variant;
            return true;
        }
    }
}
