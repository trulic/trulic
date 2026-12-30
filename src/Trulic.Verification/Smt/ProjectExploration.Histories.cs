using System.Reflection;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr.Evaluation;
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

        internal IEnumerable<string> Entries()
        {
            if (Block.InitRecord is not null || Owner is BoundUnionDecl && Block.InitState is not null) yield return "";
            else if (Owner is BoundRecordDecl record && Block.InitState is not null)
                foreach (var example in record.Examples) yield return example.Name;
            if (Block.Entries.Any(e => e.IsCreation)) yield return "$create";
        }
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
        private const int Depth = 4;
        private readonly EngineBatch.Move[] _moves = machine.Moves().ToArray();
        private readonly string[] _entries = machine.Entries().ToArray();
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
            ExplorationCheck Report(Finding? finding = null, Trial? witness = null) =>
                new(machine.Target, machine.Block.Location, null, false, search, finding, witness, search.Trials.Count, Focus.History);
            if (budget == 0 || _entries.Length == 0 || !machine.Block.CapabilitiesInForce.IsEmpty)
            {
                search.Reason = budget == 0 ? "no budget" : _entries.Length == 0 ? "no initial entry" : "unsupported capabilities";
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
            var survivors = prior?.Variants?.Where(v => v.Verdict == DocMutationVerdict.Indistinguishable)
                .SelectMany(v => v.Owners).ToHashSet(StringComparer.Ordinal) ?? [];
            int Priority(EngineBatch.Move move) => survivors.Contains(move.Target) ? 0
                : missed.Any(gap => gap.Target == move.Target) ? 1
                : !move.Fact && machine.Block.Entries[move.Index].Arrows.Any(a => a.Guard is not null || !a.Checks.IsEmpty) ? 2 : 3;
            var ordered = _moves.OrderBy(Priority).ToArray();
            var pending = new PriorityQueue<(string Entry, object[] Path), (int Cost, int Order)>();
            var order = 0;
            foreach (var entry in _entries) pending.Enqueue((entry, []), (0, order++));
            while (search.Trials.Count < budget && pending.TryDequeue(out var next, out var priority))
            {
                token.ThrowIfCancellationRequested();
                var (entry, path) = next;
                var input = new SearchInput(InputSource.Boundary, new Dictionary<string, object>
                {
                    ["entry"] = new VariantValue(machine.Owner.Name, entry),
                    ["steps"] = path,
                });
                var trial = Execute(input, out var route);
                if (path.Length > 0 || Failure(trial) is not null)
                {
                    search.Trials.Add(trial);
                    _depth = Math.Max(_depth, path.Length);
                }
                if (trial.Lost || trial.Excluded || route is null || path.Length == Depth || Failure(trial) is not null) continue;
                var state = route.State;
                var current = state is RecordValue record && machine.Block.TargetField is { } field
                    ? record.Fields.GetValueOrDefault(field) : state;
                var status = (current as VariantValue)?.Variant;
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
            if (!_hidden)
                search.HistoryDraft = search.Trials.Where(t => t is { Lost: false, Excluded: false } && Failure(t) is null)
                    .OrderByDescending(t => t.Hits.Count)
                    .ThenByDescending(t => t.Rejections?.Distinct().Count())
                    .ThenByDescending(t => t.Rejections?.Count(r => !r))
                    .Select(Draft).FirstOrDefault(draft => draft is not null);
            search.Executions = batch.Evaluations;
            search.Emitted = batch.EmittedCalls;
            search.Stop = search.Trials.Count == 0 ? SearchStop.Unavailable
                : search.Trials.Any(t => t.Lost) || _unsupported.Count > 0 || search.Trials.Count < budget
                    ? SearchStop.Incomplete : SearchStop.Budget;
            missed.ExceptWith(search.Trials.Where(t => !t.Lost && !t.Excluded).SelectMany(t => t.Hits));
            search.Reason = $"depth {_depth} of {Depth}, {search.Executions} steps, {_rejected} rejections, {_assertions.Values.Sum()} assertion checks, {missed.Count} missed outcomes not reached, longer histories unchecked"
                + (_unsupported.Count == 0 ? "" : ", unsupported: " + string.Join(", ", _unsupported));
            search.HistoryClaimInputs = [.. _assertions.Select(a => (a.Key.Claim.Line, a.Key.Claim.Column, a.Value))];
            var (finding, witness) = Confirm(search, false, input => Execute(input, out _));
            return Report(finding, witness);
        }

        private string? Draft(Trial trial)
        {
            var entry = (VariantValue)trial.Input.Values["entry"];
            var steps = (IReadOnlyList<object>)trial.Input.Values["steps"];
            if (steps.Count < 2 || entry.Variant is "" or "$create") return null;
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

        private Trial Execute(SearchInput input, out EngineBatch.Route? route)
        {
            var trial = new Trial(input) { Rejections = [], Routes = _hidden ? null : [] };
            List<(VariantValue Call, object? Before, object? After, object? Error, IEnumerable<IDomainEvent> Events, RouteSite? Site, bool Rejected)>? recorded =
                _hidden ? null : [];
            route = null;
            try
            {
                if (input.Values.Count != 2 || input.Values.GetValueOrDefault("entry") is not VariantValue { Payload: null } start
                    || start.Union != machine.Owner.Name || !_entries.Contains(start.Variant)
                    || input.Values.GetValueOrDefault("steps") is not IReadOnlyList<object> { Count: <= Depth } steps)
                    throw new CoreEvaluationRefusal("invalid history entry");
                route = batch.BeginRoute(machine.Owner.Name, config.Engines == "both");
                if (start.Variant != "$create" && !route.Enter(start.Variant, trial)) return trial;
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
                    if (!CheckClaims(move, args, state, trial)) break;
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
            if (recorded is { Count: > 0 } && Failure(trial) is { } failure)
                trial.FailureHistory = [.. recorded.Select((step, index) =>
                    new DocExplorationStep(ReplayValue.Text(step.Call), HistoryObservations.Document(
                        HistoryObservations.Capture(machine.Owner, machine.Block, step.Before, step.After,
                            step.Error is null ? null : HistoryObservations.Show(step.Error), step.Events,
                            index + 1 == recorded.Count ? failure : null)), step.Rejected) { Site = step.Site })];
            return trial;
        }
    }
}
