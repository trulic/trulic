using System.Globalization;
using System.Runtime.InteropServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Runtime;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

/// <summary>
/// Visits the states of one machine from each legal entry, the shortest histories first. Two states are the same state only
/// when each of their fields is. A rule that reads no opaque input gives one answer for all its values, so a search that ends
/// has visited every state (ADR-0132).
/// </summary>
internal sealed class StateSearch
{
    /// <summary>The most steps that one machine gets. It covers about ten independent yes-or-no fields. A machine at the
    /// limit adds about 25 ms to each build.</summary>
    internal const int StepLimit = 20_000;

    // The work of the evaluator and the size of the inputs and the states. It ends a search whose steps are long or whose
    // states grow, such as a list that takes one more item each time.
    internal const long WorkLimit = 2_000_000;

    // A machine with more combinations for one command has no room for a second step.
    private const int InputLimit = 10_000;

    // After a gap the search cannot cover the machine. The remaining steps only look for states to show.
    private const int StepsAfterGap = 500;

    private const string ResourceLimit = "one step reaches the resource limit of a check";

    private readonly record struct Visit(object? State, object? Entry, int From, EngineBatch.Move? Move, object[]? Arguments, int Depth, RulePath Path = default);

    // The branches that one step takes, once each, and its fault. A loop over a longer list takes no new path.
    private readonly record struct RulePath(int Move, string? State, int Branches, string? Fault);

    private readonly record struct Call(EngineBatch.Move Move, object[] Inputs, object?[] Arguments);

    private readonly EngineBatch _batch;
    private readonly BoundModule _module;
    private readonly BoundDecl _owner;
    private readonly BoundTransitions _block;
    private readonly EngineBatch.Move[] _moves;
    private readonly CancellationToken _token;
    private readonly CoreEvaluator _evaluator;
    private readonly CoreInterpreter.MachineInfo _machine;
    private readonly MachineInputs _inputs;
    private readonly Dictionary<string, object?> _capabilities;
    private readonly List<Visit> _visits = [];
    private readonly HashSet<object> _seen = new(StateComparer.Instance);
    private readonly Dictionary<string, int> _reached = new(StringComparer.Ordinal);
    private readonly List<(int From, EngineBatch.Move Move, object[] Inputs, RulePath Path, bool Failed)> _taken = [];
    private readonly HashSet<RulePath> _paths = [];
    private readonly HashSet<(int, int)> _branches = [];
    private readonly string? _omitted;
    private int _limit = StepLimit;
    // A search that starts again keeps its counts, so one machine never gets more than the limits.
    private int _spent;
    private long _size;
    private List<Call>[] _calls = [];

    private StateSearch(EngineBatch batch, BoundModule module, BoundDecl owner, BoundTransitions block, EngineBatch.Move[] moves,
        string? omitted, CancellationToken token)
    {
        (_batch, _module, _owner, _block, _moves, _omitted, _token) = (batch, module, owner, block, moves, omitted, token);
        (_evaluator, _machine) = batch.HistoryOf(owner.Name);
        _inputs = new(module, _evaluator, _machine.Module, _machine.Core, InputLimit);
        _capabilities = block.CapabilitiesInForce.Select(name => Capabilities.Resolve(name) ?? name).Distinct(StringComparer.Ordinal)
            .ToDictionary(name => name, name => (object?)_inputs.Capability(name), StringComparer.Ordinal);
    }

    /// <summary>Every state that a legal entry leads to is among the visited ones.</summary>
    internal bool Complete { get; private set; }

    /// <summary>Every history of at most this many steps was taken.</summary>
    internal int CompleteSteps { get; private set; }

    /// <summary>An input that a rule reads and that has too many values to list.</summary>
    internal string? OpenInput { get; private set; }

    /// <summary>A part of the machine that the search could not take.</summary>
    internal string? Problem { get; private set; }

    /// <summary>The limit that ended the search, or null.</summary>
    internal string? Limit { get; private set; }

    internal int Steps { get; private set; }

    internal int States => _seen.Count;

    /// <summary>The inputs that no rule read. The search counts all values of each as one.</summary>
    internal IReadOnlyList<string> StoredInputs => [.. _visits.TakeWhile(visit => visit.Move is null)
        .SelectMany(visit => Places(SampleValues.FromEvaluator(visit.State, _evaluator.Program)))
        .Concat(_calls.SelectMany(calls => calls).SelectMany(call => call.Inputs).SelectMany(Places))
        .Concat(_capabilities.Values.SelectMany(Places)).Select(place => place.Name).Distinct(StringComparer.Ordinal)];

    /// <summary>The names of the states that the search reached.</summary>
    internal IEnumerable<string> Reached => _reached.Keys;

    /// <summary>The starts of the machine, with a value in each opaque place.</summary>
    internal IEnumerable<object> Starts => _visits.TakeWhile(visit => visit.Move is null).Select(visit => MachineInputs.Concrete(visit.Entry!));

    /// <param name="omitted">A part of the machine that <paramref name="moves"/> leaves out, or null.</param>
    internal static StateSearch Run(EngineBatch batch, BoundModule module, BoundDecl owner, BoundTransitions block,
        EngineBatch.Move[] moves, string? omitted, CancellationToken token)
    {
        var search = new StateSearch(batch, module, owner, block, moves, omitted, token);
        search._evaluator.History.TakesOpaque = true;
        try
        {
            while (!search.Visited()) search.Reset();
        }
        finally { search._evaluator.History.TakesOpaque = false; }
        return search;
    }

    /// <summary>A shortest history that enters the state <paramref name="name"/>, with a value in each opaque place.</summary>
    internal (object Entry, object[] Steps) PathTo(string name) => PathOf(_reached[name]);

    /// <summary>Histories that together take each path through the rules that the search took, the failures first and then the
    /// longest.</summary>
    internal IEnumerable<(object Entry, object[] Steps)> Histories()
    {
        var covered = new HashSet<RulePath>();
        foreach (var (from, move, inputs, path, _) in _taken.AsEnumerable().Reverse().OrderByDescending(step => step.Failed))
        {
            if (!covered.Add(path)) continue;
            for (var at = from; _visits[at].Move is not null; at = _visits[at].From) covered.Add(_visits[at].Path);
            var (entry, steps) = PathOf(from);
            yield return (entry, [.. steps, Named(move, inputs)]);
        }
    }

    private (object Entry, object[] Steps) PathOf(int index)
    {
        var steps = new object[_visits[index].Depth];
        for (; _visits[index] is { Move: { } move } visit; index = visit.From) steps[visit.Depth - 1] = Named(move, visit.Arguments!);
        return (MachineInputs.Concrete(_visits[index].Entry!), steps);
    }

    private static VariantValue Named(EngineBatch.Move move, object[] inputs) =>
        new(move.Fact ? "fact" : "command", move.Name, [.. inputs.Select(input => MachineInputs.Concrete(input))]);

    private void Reset()
    {
        _visits.Clear();
        _seen.Clear();
        _reached.Clear();
        _taken.Clear();
        _paths.Clear();
        (OpenInput, Problem, Limit, CompleteSteps, Steps, _limit) = (null, null, null, 0, 0, StepLimit);
    }

    // False when the search must start again, with the values of one more input listed.
    private bool Visited()
    {
        if (_omitted is not null) Gap(_omitted);
        if (!Enter()) return false;
        _calls = new List<Call>[_moves.Length];
        for (var i = 0; i < _moves.Length; i++)
        {
            if (Calls(i) is not { } found) return false;
            _calls[i] = found;
        }
        if (_inputs.Problem is { } problem) Gap(problem);
        for (var at = 0; at < _visits.Count; at++)
        {
            var visit = _visits[at];
            if (!Gapped) CompleteSteps = visit.Depth;
            for (var i = 0; i < _moves.Length; i++)
            {
                if (_moves[i].Creation != (visit.State is null)) continue;
                foreach (var call in _calls[i])
                {
                    var large = _batch.Work + _size >= WorkLimit;
                    if (_spent >= _limit || large)
                    {
                        Limit = large ? "the search reached its limit, because the steps, the inputs or the states of this machine are large"
                            : $"the search reached its limit of {StepLimit.ToString("N0", CultureInfo.InvariantCulture)} steps";
                        return true;
                    }
                    Steps++;
                    _spent++;
                    if (!Take(at, visit, call)) return false;
                }
            }
        }
        Complete = !Gapped;
        return true;
    }

    private bool Gapped => Problem is not null || OpenInput is not null;

    private void Gap(string? problem, string? openInput = null)
    {
        if (Gapped) return;
        (Problem, OpenInput) = (problem, openInput);
        _limit = Math.Min(_limit, _spent + StepsAfterGap);
    }

    // False when the search must start again, because it now lists the values of the place.
    private bool Read(InputPlace place)
    {
        if (_inputs.TryList(place)) return false;
        Gap(null, place.Name);
        return true;
    }

    private bool Take(int at, Visit visit, Call call)
    {
        object? value;
        IReadOnlyList<BranchStep> branches;
        try
        {
            (value, branches) = _batch.SearchStep(_evaluator, _machine, call.Move, visit.State, call.Arguments, _capabilities);
        }
        catch (CoreEvaluationRefusal refusal)
        {
            return Known(visit.State, call, refusal);
        }
        if (value is Exception && Opaque(visit.State, call) && !Known(visit.State, call, null)) return false;
        _branches.Clear();
        var taken = 0;
        foreach (var branch in branches)
            if (_branches.Add((branch.BranchId, branch.OutcomeId))) taken ^= HashCode.Combine(branch.BranchId, branch.OutcomeId);
        var path = new RulePath(call.Move.Index * 2 + (call.Move.Fact ? 1 : 0), HistoryObservations.State(_block, visit.State), taken,
            value is Exception fault ? fault.GetType().Name + CoreInterpreter.FaultSite(fault) : null);
        if (_paths.Add(path)) _taken.Add((at, call.Move, call.Inputs, path, value is Exception));
        if (value is Exception or Result<object?, object?> { IsOk: false }) return true;
        var next = EngineBatch.Route.Next(value);
        return next is null || ReferenceEquals(next, visit.State) || Add(new(next, null, at, call.Move, call.Inputs, visit.Depth + 1, path));
    }

    // False when the search must start again.
    private bool Add(Visit visit)
    {
        if (visit.State is not { } state)
        {
            _visits.Add(visit);
            return true;
        }
        _size += Size(state);
        if (!_seen.Add(state)) return true;
        _visits.Add(visit);
        if (HistoryObservations.State(_block, state) is { } name)
        {
            _reached.TryAdd(name, _visits.Count - 1);
            return true;
        }
        // The page shows a state by its name, so an opaque one is a value that the search reads.
        foreach (var place in Places(SampleValues.FromEvaluator(HistoryObservations.Status(_block, state), _evaluator.Program))) return Read(place);
        Gap("a state has no name");
        return true;
    }

    private bool Enter()
    {
        if (_block.InitRecord is not null || _owner is BoundUnionDecl && _block.InitState is not null)
        {
            // The sampled histories report the exception as a defect.
            var seed = _batch.SearchStart(_evaluator, _machine);
            if (seed is Exception) Gap("the start state could not be built");
            else if (!Add(new(seed, new VariantValue(_owner.Name, ""), -1, null, null, 0))) return false;
        }
        else if (_owner is BoundRecordDecl record && _block is { TargetField: { } field, InitState: { } initial })
        {
            var examples = record.Examples.Select(example => (example.Name, Value: Example(example.Name))).Where(e => e.Value is not null).ToArray();
            foreach (var start in _inputs.Records(_machine.OwnerType, record, field, initial))
            {
                _token.ThrowIfCancellationRequested();
                try
                {
                    _evaluator.BeginRun(_token);
                    if (SampleValues.TryToEvaluator(_evaluator, start, _machine.OwnerType, _machine.Module, _machine.Core, out var state)
                        && !Add(new(state, Array.Find(examples, e => StateComparer.Covers.Equals(state, e.Value)) is { Name: { } name }
                            ? new VariantValue(_owner.Name, name) : start, -1, null, null, 0))) return false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    object? example = null;
                    if (!Known(Places(start), ex, known => Outcome(() => SampleValues.TryToEvaluator(_evaluator,
                        MachineInputs.Concrete(start, known), _machine.OwnerType, _machine.Module, _machine.Core, out example) ? null : "excluded")))
                        return false;
                    // The check of the record reads an open input. One start with a value there can still show states.
                    if (Gapped && example is not null && !OpaqueValue.Within(example) && !Add(new(example, MachineInputs.Concrete(start), -1, null, null, 0)))
                        return false;
                }
            }
        }
        return !_moves.Any(move => move.Creation) || Add(new(null, new VariantValue(_owner.Name, "$create"), -1, null, null, 0));
    }

    private object? Example(string name)
    {
        try
        {
            _evaluator.BeginRun(_token);
            return _evaluator.History.Start(_machine, name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    // Null when the search must start again.
    private List<Call>? Calls(int at)
    {
        var move = _moves[at];
        var name = move.Fact ? _block.Handles[move.Index].Union.Head : move.Name;
        var axes = move.Types.Select((type, i) => _inputs.Of(type, at,
            move.Fact ? name : MachineInputs.Join(name, _block.Entries[move.Index].Parameters[i].Name))).ToArray();
        var calls = new List<Call>();
        foreach (var inputs in _inputs.Product(axes, name))
        {
            _evaluator.BeginRun(_token);
            var arguments = new object?[inputs.Length];
            var admitted = true;
            try
            {
                for (var i = 0; i < inputs.Length && admitted; i++)
                    admitted = SampleValues.TryToEvaluator(_evaluator, inputs[i], move.Types[i], _machine.Module, _machine.Core, out arguments[i]);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (!Known(inputs.SelectMany(Places), ex, known => Outcome(() =>
                    {
                        for (var i = 0; i < inputs.Length; i++)
                            if (!SampleValues.TryToEvaluator(_evaluator, MachineInputs.Concrete(inputs[i], known), move.Types[i], _machine.Module, _machine.Core, out _))
                                return "excluded";
                        return null;
                    }))) return null;
                continue;
            }
            // A search that starts again builds each call again, so a call counts each time.
            _size += arguments.Sum(Size);
            if (admitted) calls.Add(new(move, inputs, arguments));
        }
        return calls;
    }

    private bool Opaque(object? state, Call call) =>
        OpaqueValue.Within(state) || Array.Exists(call.Arguments, OpaqueValue.Within) || _capabilities.Count > 0;

    /// <summary>Finds which input a step reads. False when the search must start again, because it now lists the values of that
    /// input.</summary>
    private bool Known(object? state, Call call, CoreEvaluationRefusal? refusal)
    {
        var sample = SampleValues.FromEvaluator(state, _evaluator.Program);
        return Known([.. Places(sample), .. call.Inputs.SelectMany(Places), .. _capabilities.Values.SelectMany(Places)], refusal, known => Outcome(() =>
        {
            object? Converted(object? value, BoundType type) => value is null ? null
                : SampleValues.ToEvaluator(_evaluator, MachineInputs.Concrete(value, known), type, _machine.Module, _machine.Core);
            return _batch.SearchStep(_evaluator, _machine, call.Move, Converted(sample, _machine.OwnerType),
                [.. call.Inputs.Select((input, i) => Converted(input, call.Move.Types[i]))],
                _capabilities.ToDictionary(c => c.Key, c => (object?)MachineInputs.Concrete(c.Value!, known))).Value as Exception is { } error
                    ? error.GetType().Name + error.Message : null;
        }));
    }

    /// <param name="lost">Why the search has no answer for these inputs, or null when it has one. Without an answer, the search
    /// starts again or has a gap.</param>
    private bool Known(IEnumerable<InputPlace> places, Exception? lost, Func<Func<InputPlace, bool>, (string? Outcome, string? Refusal)> run)
    {
        if (Gapped) return true;
        if (lost is CoreEvaluationRefusal { ResourceLimit: true })
        {
            Gap(ResourceLimit);
            return true;
        }
        // Give one more place a value each time. The place that changes the outcome is one that the rule reads.
        var known = new HashSet<InputPlace>();
        var (first, reason) = run(known.Contains);
        foreach (var place in places.Distinct())
        {
            known.Add(place);
            (var outcome, reason) = run(known.Contains);
            if (outcome != first) return Read(place);
        }
        if (reason is not null || lost is not null) Gap(reason ?? "it cannot run a step again with the same result");
        return true;
    }

    private (string? Outcome, string? Refusal) Outcome(Func<string?> run)
    {
        try
        {
            _evaluator.BeginRun(_token);
            return (run(), null);
        }
        catch (CoreEvaluationRefusal refusal)
        {
            return ("refused", refusal.ResourceLimit ? ResourceLimit : $"it cannot run a step ({refusal.Reason})");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (ex.GetType().Name + ex.Message, null);
        }
    }

    private static IEnumerable<InputPlace> Places(object? value) => value switch
    {
        OpaqueValue { Source: InputPlace place } => [place],
        VariantValue { Payload: { } payload } => payload.SelectMany(Places),
        RecordValue record => record.Fields.Values.SelectMany(Places),
        Option<object?> { IsSome: true } option => Places(option.Value),
        MapValue map => map.Entries.SelectMany(entry => Places(entry.Key).Concat(Places(entry.Value))),
        IReadOnlyList<object> list => list.SelectMany(Places),
        _ => [],
    };

    /// <summary>How many values the state holds. A text counts as one for each eight characters.</summary>
    private static long Size(object? value) => value switch
    {
        string text => 1 + text.Length / 8,
        EvaluatedAlias alias => Size(alias.Value),
        EvaluatedRecord record => 1 + record.Values.Sum(Size),
        EvaluatedCase @case => 1 + @case.Values.Sum(Size),
        EvaluatedTypeUnion union => Size(union.Value),
        Option<object?> { IsSome: true } option => Size(option.Value),
        TrulicList<object?> list => 1 + list.Sum(Size),
        TrulicSet<object> set => 1 + set.Sum(Size),
        TrulicMap<object, object?> map => 1 + map.Sum(entry => Size(entry.Key) + Size(entry.Value)),
        _ => 1,
    };

    /// <summary>Compares two states field by field, where the equality of an entity takes only its identity. An opaque value
    /// equals another: no rule told them apart.</summary>
    private sealed class StateComparer(bool covers) : IEqualityComparer<object>
    {
        internal static readonly StateComparer Instance = new(covers: false);

        /// <summary>An opaque value on the left equals every value.</summary>
        internal static readonly StateComparer Covers = new(covers: true);

        public new bool Equals(object? x, object? y) => (x, y) switch
        {
            (OpaqueValue, OpaqueValue) => true,
            (OpaqueValue, _) when covers => true,
            (OpaqueValue, _) or (_, OpaqueValue) => false,
            (EvaluatedAlias a, EvaluatedAlias b) => a.Declaration == b.Declaration && Equals(a.Value, b.Value),
            (EvaluatedRecord a, EvaluatedRecord b) => a.Declaration == b.Declaration && All(a.Values, b.Values),
            (EvaluatedCase a, EvaluatedCase b) => a.Rank == b.Rank && a.Owner == b.Owner && All(a.Values, b.Values),
            (EvaluatedTypeUnion a, EvaluatedTypeUnion b) => a.CaseIndex == b.CaseIndex && a.Declaration == b.Declaration && Equals(a.Value, b.Value),
            (Option<object?> a, Option<object?> b) => a.IsSome == b.IsSome && (a.IsNone || Equals(a.Value, b.Value)),
            (TrulicList<object?> a, TrulicList<object?> b) => a.Length == b.Length && a.Zip(b).All(pair => Equals(pair.First, pair.Second)),
            (TrulicSet<object> a, TrulicSet<object> b) => a.Length == b.Length && a.Zip(b).All(pair => Equals(pair.First, pair.Second)),
            (TrulicMap<object, object?> a, TrulicMap<object, object?> b) => a.Length == b.Length
                && a.Zip(b).All(pair => Equals(pair.First.Key, pair.Second.Key) && Equals(pair.First.Value, pair.Second.Value)),
            // Two equal numbers or instants can render as different text.
            (decimal a, decimal b) => MemoryMarshal.AsBytes([a]).SequenceEqual(MemoryMarshal.AsBytes([b])),
            (DateTimeOffset a, DateTimeOffset b) => a.EqualsExact(b),
            _ => object.Equals(x, y),
        };

        private bool All(object?[] x, object?[] y)
        {
            if (x.Length != y.Length) return false;
            for (var i = 0; i < x.Length; i++)
                if (!Equals(x[i], y[i])) return false;
            return true;
        }

        public int GetHashCode(object value)
        {
            var hash = new HashCode();
            Add(ref hash, value);
            return hash.ToHashCode();
        }

        private static void Add(ref HashCode hash, object? value)
        {
            switch (value)
            {
                case OpaqueValue:
                    hash.Add(typeof(OpaqueValue));
                    break;
                case EvaluatedAlias alias:
                    Add(ref hash, alias.Value);
                    break;
                case EvaluatedRecord record:
                    foreach (var field in record.Values) Add(ref hash, field);
                    break;
                case EvaluatedCase @case:
                    hash.Add(@case.Rank);
                    foreach (var field in @case.Values) Add(ref hash, field);
                    break;
                case EvaluatedTypeUnion union:
                    hash.Add(union.CaseIndex);
                    Add(ref hash, union.Value);
                    break;
                case Option<object?> option:
                    hash.Add(option.IsSome);
                    if (option.IsSome) Add(ref hash, option.Value);
                    break;
                case TrulicList<object?> list:
                    foreach (var item in list) Add(ref hash, item);
                    break;
                case TrulicSet<object> set:
                    foreach (var item in set) Add(ref hash, item);
                    break;
                case TrulicMap<object, object?> map:
                    foreach (var entry in map)
                    {
                        Add(ref hash, entry.Key);
                        Add(ref hash, entry.Value);
                    }
                    break;
                default:
                    hash.Add(value);
                    break;
            }
        }
    }
}
