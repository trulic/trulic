using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Lowering;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Internal;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

internal sealed partial class EngineBatch
{
    private Dictionary<(int, int), MissedOutcome>? _historyGaps;

    internal void TrackOutcomes(IReadOnlySet<MissedOutcome> missed)
    {
        if (missed.Count > 0) _historyGaps = IndexGaps(missed);
    }

    private CoreEvaluator EnsureHistoryEvaluator()
    {
        // Gap indices belong to the evaluator that produced them.
        if (_evaluator is not null) return _evaluator;
        // An unrelated module can change which unions the evaluator treats as events.
        if (_sharedProgram is not null && _sharedProgram.Syntax.SequenceEqual(_modules, ReferenceEqualityComparer.Instance))
            return EnsureEvaluator();
        return _evaluator = CoreEvaluator.Build(_modules, _paths, _config, _budget);
    }

    internal sealed record Move(string Name, string Target, int Index, bool Fact, bool Creation, BoundType[] Types);

    internal sealed class Route(EngineBatch batch, CoreEvaluator evaluator, CoreInterpreter.MachineInfo machine, ExecutionStage? emitted)
    {
        private object? _left;
        private object? _right;
        private readonly string _owner = machine.Core.Owner;
        private readonly string _ns = machine.Module.Namespace + ".";
        // Each run of one history sees the same values.
        private readonly Dictionary<string, object?> _capabilities = machine.Block.CapabilitiesInForce
            .Select(name => Capabilities.Resolve(name) ?? name).Distinct(StringComparer.Ordinal)
            .ToDictionary(name => name, name => DefaultOf(new(name, null, Capability: true)), StringComparer.Ordinal);
        private string Surface => _ns + EmittedTypeNames.ForTransitions(_owner);

        internal object? State => SampleValues.FromEvaluator(_left, evaluator.Program);
        internal object? PriorState => _left;
        internal bool Rejected { get; private set; }

        /// <summary>Enters at the example of that name, at the seed for an empty name, or at the record
        /// <paramref name="start"/>.</summary>
        internal bool Enter(string example, RecordValue? start, Trial trial)
        {
            var left = batch.Capture(machine.Host, true, () => start is null ? evaluator.History.Start(machine, example)
                : SampleValues.ToEvaluator(evaluator, start, machine.OwnerType, machine.Module, machine.Core));
            Observation? right = emitted is null ? null : batch.Capture(machine.Host, false, () =>
            {
                if (start is not null)
                    return EngineValues.Argument(emitted.EmittedType(_ns + _owner) ?? throw Unsupported(), start);
                if (example.Length > 0)
                    return Method(_ns + EmittedTypeNames.ManifestSubNamespace + "." + EmittedTypeNames.ManifestClass,
                        EmittedTypeNames.ExampleMethod(_owner, example)).Invoke(null, [VerificationContext.RequireToken()]);
                if (machine.Block.InitRecord is not null) return Method(Surface, "get_Initial").Invoke(null, null);
                return EngineValues.Argument(emitted.EmittedType(_ns + _owner) ?? throw Unsupported(),
                    new VariantValue(_owner, machine.Block.InitState!));
            });
            if (!Agree(trial, machine.Host, left, right, entry: true)) return false;
            _left = left.Value;
            _right = right?.Value;
            if (machine.Block is { TargetField: { } field, InitState: { } initial }
                && (State is not RecordValue record || record.Fields[field] is not VariantValue status || status.Variant != initial))
                throw new CoreEvaluationRefusal("example outside the initial state");
            return true;
        }

        internal RouteSite? Site { get; private set; }
        internal object? Refusal { get; private set; }
        internal IEnumerable<IDomainEvent> Events { get; private set; } = [];

        private RouteSite? Selected(Move move, CapturingRunContext evidence)
        {
            var from = move.Creation ? DocTransitionGraph.Entry : HistoryObservations.State(machine.Block, _left);
            if (from is null || !evaluator.BranchTables.TryGetValue(move.Target, out var sites)) return null;
            foreach (var branch in evidence.Branches)
            foreach (var site in sites)
                if (branch.BranchId == site.BranchId && site.Kind == BranchSiteKind.Arrow)
                    return new(move.Target, site.Location.Line, site.Location.Column, from);
            return null;
        }

        internal bool Advance(Move move, IReadOnlyList<object> values, Trial trial)
        {
            if (values.Count != move.Types.Length || move.Creation != (_left is null)) throw Unsupported();
            var arguments = move.Types.Select((type, i) =>
                SampleValues.ToEvaluator(evaluator, values[i], type, machine.Module, machine.Core)).ToArray();
            batch.Evaluations++;
            evaluator.BeginRun(batch._token);
            var left = batch.Capture(move.Target, true, () =>
                evaluator.History.Step(machine, move.Index, _left, arguments, move.Fact, _capabilities));
            batch.Work += evaluator.Budget.Steps;
            Observation? right = null;
            if (emitted is not null)
            {
                var method = move.Fact ? FactMethod(move.Types[0]) : Method(Surface, move.Name);
                var parameters = method.GetParameters();
                var offset = move.Creation ? 0 : 1;
                var capabilities = move.Fact ? [] : _capabilities.Values.ToArray();
                if (parameters.Length != offset + values.Count + capabilities.Length) throw Unsupported();
                var args = new object?[parameters.Length];
                if (!move.Creation) args[0] = _right;
                capabilities.CopyTo(args, offset + values.Count);
                right = batch.Capture(move.Target, false, () =>
                {
                    batch.EmittedCalls++;
                    return method.Invoke(null, args);
                }, () =>
                {
                    for (var i = 0; i < values.Count; i++)
                        args[i + offset] = EngineValues.Argument(parameters[i + offset].ParameterType, values[i]);
                });
            }
            if (trial.Routes is not null) Site = Selected(move, left.Evidence);
            if (!Agree(trial, move.Target, left, right, entry: false)) return false;
            Rejected = left.Value is Result<object?, object?> { IsOk: false };
            if (trial.Routes is { } routes)
            {
                if (Site is { } site) routes.Add((site, Rejected));
                Refusal = Rejected ? ((Result<object?, object?>)left.Value!).Error : null;
                Events = left.Value switch
                {
                    Result<object?, object?> { IsOk: true, Value: DomainOutcome<object?> outcome } => outcome.Events,
                    DomainOutcome<object?> outcome => outcome.Events,
                    _ => [],
                };
            }
            if (!Rejected)
            {
                _left = Next(left.Value);
                _right = Next(right?.Value);
            }
            return true;
        }

        internal static object? Next(object? value)
        {
            var state = value switch
            {
                Result<object?, object?> result => result.Value,
                not null when value.GetType().IsGenericType && value.GetType().GetGenericTypeDefinition() == typeof(Result<,>)
                    => EngineValues.Read(value, "Value"),
                _ => value,
            };
            return state is not null && state.GetType().IsGenericType && state.GetType().GetGenericTypeDefinition() == typeof(DomainOutcome<>)
                ? EngineValues.Read(state, "Result") : state;
        }

        private bool Agree(Trial trial, string target, Observation left, Observation? right, bool entry)
        {
            if (!entry && batch._historyGaps is { } gaps)
                trial.Hits = [.. trial.Hits.Concat(left.Evidence.Branches.Select(step =>
                    gaps.GetValueOrDefault((step.BranchId, step.OutcomeId))).OfType<MissedOutcome>()).Distinct()];
            if (left.Value is Exception) trial.Result = Outcome(left);
            if (right is { } rightObs)
            {
                var differences = new List<string>();
                if (!EngineValues.Equal(left.Value, rightObs.Value)) differences.Add("Result");
                if (!entry && !left.Evidence.SameCalls(rightObs.Evidence, EngineValues.Equal, _ => true)) differences.Add("Calls");
                if (CoreEvaluatorParity.Decisions(left.Evidence.Branches, evaluator.BranchTables)
                    != CoreEvaluatorParity.Decisions(rightObs.Evidence.Branches, batch._loaded!.BranchTables)) differences.Add("BranchPath");
                trial.Engines = new(ExplorationPolicyFunctions.CompareCalls(false, false, differences.Count > 0, left.Failure is not null),
                    differences, left.Failure, rightObs.Failure);
                if (differences.Count == 0 && left.Failure is null) return true;
            }
            else if (left.Failure is null) return true;
            trial.Origin = target + " " + CoreEvaluatorParity.Decisions(left.Evidence.Branches, evaluator.BranchTables);
            return false;
        }

        private MethodInfo FactMethod(BoundType fact) =>
            emitted!.EmittedType(Surface)?.GetMethods().FirstOrDefault(m => m.Name == "Apply" && m.IsStatic
                && m.GetParameters() is [_, var parameter]
                && EngineValues.Matches(fact, parameter.ParameterType, machine.Module.Analysis, batch._config)) ?? throw Unsupported();

        private MethodInfo Method(string type, string name) => emitted!.Function(type, name) ?? throw Unsupported();
        private static CoreEvaluationRefusal Unsupported() => new("unsupported transition signature");
    }

    internal (CoreEvaluator Evaluator, CoreInterpreter.MachineInfo Machine) HistoryOf(string owner)
    {
        if (_modules.Any(m => m.IsExtern)) throw new CoreEvaluationRefusal("scope contains host code");
        var evaluator = EnsureHistoryEvaluator();
        evaluator.BeginRun(_token);
        return (evaluator, evaluator.History.MachineOf(evaluator.Program.Module(_hir.Name)!, owner, null));
    }

    /// <summary>One step of a state search. The branches are valid until the next step.</summary>
    internal (object? Value, IReadOnlyList<BranchStep> Branches) SearchStep(CoreEvaluator evaluator, CoreInterpreter.MachineInfo machine,
        Move move, object? state, object?[] arguments, IReadOnlyDictionary<string, object?> capabilities)
    {
        Evaluations++;
        evaluator.BeginRun(_token);
        // The evaluator converts the arguments in place.
        var given = (object?[])arguments.Clone();
        try
        {
            var step = Capture(move.Target, true, () =>
                evaluator.History.Step(machine, move.Index, state, given, move.Fact, capabilities), reusable: true);
            return (step.Value, step.Evidence.Branches);
        }
        finally { Work += evaluator.Budget.Steps; }
    }

    /// <summary>The seed of the machine, or the exception that its evaluation ends with.</summary>
    internal object? SearchStart(CoreEvaluator evaluator, CoreInterpreter.MachineInfo machine)
    {
        evaluator.BeginRun(_token);
        return Capture(machine.Host, true, () => evaluator.History.Start(machine, ""), reusable: true).Value;
    }

    /// <summary>How much the evaluator did for the histories of this batch.</summary>
    internal long Work { get; private set; }

    internal Route BeginRoute(string owner, bool compare)
    {
        var (evaluator, machine) = HistoryOf(owner);
        ExecutionStage? stage = null;
        if (compare)
        {
            var loaded = _loaded ??= _compile?.Invoke()
                ?? ExecutionStage.Load(_modules, _paths, _config, VerificationPipeline.BuildReferences(), _token);
            stage = loaded.Stage ?? throw new CoreEvaluationRefusal("emission failed");
        }
        return new(this, evaluator, machine, stage);
    }
}
