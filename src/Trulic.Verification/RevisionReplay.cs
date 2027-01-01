using System.Collections.Immutable;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal;
using Trulic.Runtime;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Smt;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification;

internal sealed record ReplayOrigin(string Revision, string Source, string? Block = null, int? Row = null,
    string? Expectation = null, string[]? Approvals = null);

internal sealed record ReplayAnswer(string Kind, string Value);
internal sealed record RuleAnswer(ReplayAnswer Answer, string Identity, object? Value);
internal sealed record Observation(RevisionCase Replay, object?[] Inputs, RuleAnswer Before, RuleAnswer After);
internal sealed record SearchCoverage(string Source, long? Population, int Tried, int Excluded, bool Exhaustive, int Budget, int Seed);
internal sealed record RevisionCase(string Input, IReadOnlyList<ReplayOrigin> Origins, ReplayAnswer Baseline, ReplayAnswer Candidate, bool Changed);
internal sealed record SkippedCase(string? Input, IReadOnlyList<ReplayOrigin> Origins, string Reason);
internal sealed record RevisionReplay(List<RevisionCase> Cases, List<SkippedCase> Skipped, List<string> Limits)
{
    internal const string Incompatible = "The complete input does not fit both revisions.";
    internal const int BoundaryBudget = 128;
    public int Completed => Cases.Count;
    public int Changed => Cases.Count(c => c.Changed);
    public bool Complete => Completed > 0 && Skipped.Count == 0;
    internal RuleComparison Status => ExplorationPolicyFunctions.CompareRules(Changed > 0, Complete, Completed > 0);

    internal List<SearchCoverage> Coverage { get; } = [];

    private sealed record Input(object?[] Values, List<ReplayOrigin> Origins);

    internal static RevisionReplay Compare(RevisionRule baseline, RevisionRule candidate, CancellationToken token,
        IReadOnlyList<RevisionRule>? conditions = null, Action<Observation>? observe = null)
    {
        baseline.CheckSignature(candidate);
        var report = new RevisionReplay([], [], ["Evaluator budget: 20,000 steps per call."]);
        var inputs = new Dictionary<string, Input>(StringComparer.Ordinal);
        void Add(RevisionRule rule, object?[] values, ReplayOrigin origin)
        {
            var ordered = rule.Order(values);
            var key = string.Join("/", ordered.Select(DecisionEvidence.ReplayInputIdentity));
            if (!inputs.TryGetValue(key, out var input)) inputs.Add(key, input = new(ordered, []));
            if (!input.Origins.Contains(origin)) input.Origins.Add(origin);
        }
        RevisionRule[] sides = [baseline, candidate, .. conditions ?? []];
        foreach (var side in sides)
            side.CollectExamples((values, origin) => Add(side, values, origin), report, token);

        var examples = inputs.Values.Select(i => i.Values).ToArray();
        foreach (var side in sides)
            side.Search(examples, (values, origin) => Add(side, values, origin), report, conditions is not null, token);

        foreach (var (values, origins) in inputs.Values)
        {
            if (report.RunPair(baseline, candidate, values, origins, token) is { } pair)
                observe?.Invoke(pair);
        }
        return report;
    }

    internal Observation? RunPair(RevisionRule baseline, RevisionRule candidate, object?[] values,
        IReadOnlyList<ReplayOrigin> origins, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? input = null;
        try
        {
            input = baseline.Display(values);
            if (baseline.Hidden(input) || candidate.Hidden(input)) throw new InvalidDataException(RevisionRule.Withheld);
            var a = baseline.Admit(values, token);
            var b = candidate.Admit(values, token);
            if (a is null || b is null || !baseline.SameFields(candidate, values))
            {
                Skipped.Add(new(input, origins, Incompatible));
                return null;
            }
            var left = baseline.Run(a, token);
            var right = candidate.Run(b, token);
            if (baseline.Hidden(input, left.Answer) || candidate.Hidden(input, right.Answer))
                throw new InvalidDataException(RevisionRule.Withheld);
            var item = new RevisionCase(input, origins, left.Answer, right.Answer, left.Identity != right.Identity);
            Cases.Add(item);
            return new(item, values, left, right);
        }
        catch (Exception ex) when (RevisionRule.Unavailable(ex))
        {
            Skipped.Add(new(input, origins, "The evaluator could not replay this input on both revisions."));
            return null;
        }
    }
}

internal sealed class RevisionRule
{
    internal const string Withheld = "The comparison would disclose protected evidence.";
    private readonly string _side;
    private readonly VerifyRun _run;
    private readonly BoundModule _module;
    private readonly BoundDecl _owner;
    private readonly BoundFunctionDecl? _function;
    private readonly CoreEvaluator _evaluator;
    private readonly CoreProgramModule _core;
    private readonly CoreInterpreter.MachineInfo? _machine;
    private readonly int _index;
    private readonly ImmutableArray<BoundParameter> _parameters;
    private readonly ImmutableArray<BoundVerify> _blocks;
    private readonly DecisionExamples _disclosure;
    private readonly IReadOnlyDictionary<DocDecisionLocation, string[]> _approvals;
    private readonly int[] _order;
    private readonly int _offset;

    internal RevisionRule(string side, VerifyRun run, string module, string? owner, string key,
        IReadOnlyDictionary<DocDecisionLocation, string[]> approvals)
    {
        _side = side;
        _run = run;
        _approvals = approvals;
        var hir = run.Analysis!.Hir;
        _module = hir.Single(m => m.Name == module);
        _disclosure = new(run.Analysis);
        _evaluator = CoreEvaluator.BuildLazy(hir, run.ModulePaths, run.Config,
            new CoreEvaluationBudget(20_000) { ChargeExpansion = true });
        _core = _evaluator.Program.Module(module)!;
        if (owner is null)
        {
            _function = _module.Declaration<BoundFunctionDecl>(key) ?? throw new InvalidDataException("Choose a pure function.");
            _owner = _function;
            var rule = new ComparedRule(_module, _function);
            if (rule.Protected) throw new InvalidDataException(Withheld);
            if (!rule.Comparable) throw new InvalidDataException("Choose a pure function the evaluator can run without events.");
            _parameters = _function.Parameters;
            _blocks = _function.Verify;
        }
        else
        {
            _owner = _module.Declarations.Single(d => d.Name == owner && d is BoundRecordDecl or BoundUnionDecl);
            var redaction = DocRedaction.ForBoundModules(hir);
            if (redaction.Restricts(_module, _owner) || redaction.ProtectsGeneratedInputs(_module, _owner))
                throw new InvalidDataException(Withheld);
            const string unsupported = "Choose a non-generic transition without creation, delegation, capabilities or events.";
            try { _machine = _evaluator.History.MachineOf(_core, owner, null); }
            catch (CoreEvaluationRefusal) { throw new InvalidDataException(unsupported); }
            var block = _machine.Block;
            var entry = block.Entries.SingleOrDefault(e => block.CommandKey(e) == key);
            if (entry is null || entry.IsCreation || entry.Emits || block.Decorating || !block.CapabilitiesInForce.IsEmpty)
                throw new InvalidDataException(unsupported);
            _index = block.Entries.IndexOf(entry);
            _parameters = entry.Parameters;
            _blocks = block.Verify;
            _offset = 1;
        }
        _order = [.. Enumerable.Range(0, _parameters.Length).OrderBy(i => _parameters[i].Name, StringComparer.Ordinal)];
    }

    internal static bool Unavailable(Exception ex) =>
        ex is not (OperationCanceledException or OutOfMemoryException or InvalidDataException);

    internal VerifyRun Project => _run;
    internal BoundModule Module => _module;
    internal BoundFunctionDecl Function => _function ?? throw new InvalidDataException("Choose a pure function.");
    internal string Name => _module.Name + "." + Function.Name;

    internal void CheckSignature(RevisionRule other, bool predicate = false)
    {
        // An older example or evidence title can disclose a value that the other project now protects.
        if (_disclosure.Protection != other._disclosure.Protection)
            throw new InvalidDataException("The projects protect different places. Replay cannot safely combine their evidence.");
        if (_offset != other._offset || _order.Length != other._order.Length ||
            _order.Zip(other._order).Any(pair =>
            {
                var a = _parameters[pair.First];
                var b = other._parameters[pair.Second];
                return a.Name != b.Name || !ModuleAnalysis.SameType(a.Type.Type!, b.Type.Type!);
            })) throw new InvalidDataException("Incompatible inputs. Match parameter names and declared types.");
        if (predicate)
        {
            if (other.Function.ReturnType.Type?.Identity is not BoundTypeIdentity.BuiltIn { Name: "Boolean" })
                throw new InvalidDataException($"{other.Name} must return Boolean.");
            return;
        }
        if (_function is not null && other._function is not null &&
            !ModuleAnalysis.SameType(_module.SuccessTypeOf(_function)!, other._module.SuccessTypeOf(other._function)!))
            throw new InvalidDataException("Incompatible return types.");
    }

    internal object?[] Order(object?[] values) => [.. values.Take(_offset), .. _order.Select(i => values[i + _offset])];

    internal string Display(object?[] ordered)
    {
        var parts = _order.Select((index, i) => _parameters[index].Name + " = " + ShowValue(ordered[i + _offset], Slot(i + _offset)));
        if (_machine is not null) parts = parts.Prepend("initial state = " + ShowValue(ordered[0]));
        return ordered.Length == 0 ? "()" : string.Join(", ", parts);
    }

    internal bool Hidden(string input, ReplayAnswer? answer = null) =>
        _disclosure.Hides(_module.Name, _owner.Location, input, answer?.Value, answer?.Kind == "rejects", generated: true);

    // A sampler can carry a scalar through a record without a conversion. Its field type must still match.
    internal bool SameFields(RevisionRule other, object?[] values)
    {
        for (var i = 0; i < values.Length; i++)
            if (!Fits(Slot(i), other.Slot(i), values[i])) return false;
        return true;

        bool Fits(BoundType? left, BoundType? right, object? value)
        {
            if (left is null || right is null || !ModuleAnalysis.SameType(left, right)) return false;
            if (value is EvaluatedAlias alias)
                return Fits(_module.Analysis.ResolveBaseType(left)?.Base, other._module.Analysis.ResolveBaseType(right)?.Base,
                    PolicyQuestions.Scalar(alias));
            if (value is EvaluatedTypeUnion union)
                return union.CaseType is null
                    ? Fits(left, right, union.Value)
                    : Fits(SampleValues.TypeCaseOf(left, union.CaseTag, _core),
                        SampleValues.TypeCaseOf(right, union.CaseTag, other._core), union.Value);
            if (value is EvaluatedRecord record)
                return record.FieldNames.Select((name, index) => Fits(_module.Analysis.MemberTypeOf(left, name),
                    other._module.Analysis.MemberTypeOf(right, name), record.Values[index])).All(same => same);
            if (value is EvaluatedCase variant && variant.Values.Length > 0)
            {
                var a = Payload(_module, left, variant.CaseName);
                var b = Payload(other._module, right, variant.CaseName);
                return a.Count == variant.Values.Length && b.Count == a.Count &&
                    variant.FieldNames.Select((name, i) => Fits(a.GetValueOrDefault(name), b.GetValueOrDefault(name),
                        variant.Values[i])).All(same => same);
            }
            return value switch
            {
                TrulicList<object?> items => items.All(item => Fits(left.TypeArguments[0], right.TypeArguments[0], item)),
                TrulicSet<object> items => items.All(item => Fits(left.TypeArguments[0], right.TypeArguments[0], item)),
                Option<object?> { IsSome: true } option => Fits(left.TypeArguments[0], right.TypeArguments[0], option.Value),
                TrulicMap<object, object?> map => map.All(pair => Fits(left.TypeArguments[0], right.TypeArguments[0], pair.Key) &&
                    Fits(left.TypeArguments[1], right.TypeArguments[1], pair.Value)),
                _ => true,
            };
        }

        static Dictionary<string, BoundType> Payload(BoundModule module, BoundType type, string name) =>
            module.Analysis.DeclarationOf(type) is { } declaration
                ? CheckCarriers.CasesOf(type, declaration, module.Analysis).Single(c => c.Name == name && !c.TypeCase)
                    .Payload.ToDictionary(f => f.Member!, f => f.Type, StringComparer.Ordinal)
                : [];
    }

    private BoundType Slot(int index) => index < _offset ? _machine!.OwnerType : _parameters[_order[index - _offset]].Type.Type!;

    private string ShowValue(object? value, BoundType? type = null)
    {
        BoundType? Argument(int index) => type?.TypeArguments.ElementAtOrDefault(index);
        string Fields(string[] names, object?[] fields) =>
            " { " + string.Join(", ", names.Zip(fields, (name, field) => name + ": " + ShowValue(field))) + " }";
        return value switch
        {
            EvaluatedAlias alias => ShowValue(alias.Value, type is null ? null : _module.Analysis.ResolveBaseType(type)?.Base),
            EvaluatedRecord record => record.Declaration + Fields([.. record.FieldNames], record.Values),
            EvaluatedCase variant => variant.Owner + "." + variant.CaseName +
                (variant.Values.Length == 0 ? "" : Fields([.. variant.FieldNames], variant.Values)),
            EvaluatedTypeUnion { CaseType: null } tagged => ShowValue(tagged.Value),
            EvaluatedTypeUnion tagged => tagged.Declaration + "." + tagged.CaseTag + "(" + ShowValue(tagged.Value) + ")",
            TrulicList<object?> list => "[" + string.Join(", ", list.Select(item => ShowValue(item, Argument(0)))) + "]",
            TrulicSet<object> set => (type?.Name.Format() ?? "Set") + " { " +
                string.Join(", ", set.Select(item => ShowValue(item, Argument(0)))) + " }",
            Option<object?> option => option.IsSome ? $"Some({ShowValue(option.Value, Argument(0))})" : "None",
            TrulicMap<object, object?> map => "Map { " + string.Join(", ", map.Select(p =>
                $"{ShowValue(p.Key, Argument(0))}: {ShowValue(p.Value, Argument(1))}")) + " }",
            EvaluatedEnum member => member.Declaration + "." + member.Member,
            EvaluatedInlineRejection error => error.Owner + "." + error.Variant +
                (error.Message is null ? "" : " " + ReplayValue.Text(error.Message)),
            EvaluatedRejectionUnion union => ShowValue(union.Kind),
            EvaluatedTransitionRejection { IsNotAllowed: true } rejection =>
                $"NotAllowed({ShowValue(rejection.State)}, {rejection.Command})",
            EvaluatedTransitionRejection rejection => ShowValue(rejection.RejectedError),
            Rational number => PolicyQuestions.Show(number, "Rational"),
            _ => ReplayValue.Text(SampleValues.FromEvaluator(value) ?? throw new InvalidOperationException()),
        };
    }

    private object? Land(object raw, BoundType type)
    {
        CoreNode at = _machine is null ? _evaluator.Program.Function(_module.Name, _owner.Name)!.Core : _machine.Core;
        return SampleValues.TryToEvaluator(_evaluator, raw, type, _core, at, out var result) ? result : null;
    }

    private IEnumerable<object?> PayloadInOrder(EvaluatedCase value)
    {
        var dot = value.Owner.LastIndexOf('.');
        var analysis = _evaluator.Program.Module(value.Owner[..dot])!.Analysis;
        var type = analysis.BindTypeNamed(value.Owner[(dot + 1)..])!;
        var names = analysis.DeclarationOf(type)?.CaseFieldNames(value.CaseName);
        return (names ?? throw new InvalidOperationException()).Select(value.Field);
    }

    internal object?[]? Admit(object?[] ordered, CancellationToken token)
    {
        _evaluator.BeginRun(token);
        var local = new object?[ordered.Length];
        for (var i = 0; i < ordered.Length; i++)
        {
            var index = i < _offset ? -1 : _order[i - _offset];
            var type = Slot(i);
            if (SampleValues.FromEvaluator(ordered[i], payload: PayloadInOrder) is not { } raw || Land(raw, type) is not { } landed ||
                DecisionEvidence.ReplayInputIdentity(landed) != DecisionEvidence.ReplayInputIdentity(ordered[i])) return null;
            local[index + _offset] = landed;
        }
        return local;
    }

    internal RuleAnswer Run(object?[] args, CancellationToken token)
    {
        _evaluator.BeginRun(token);
        var value = _machine is null ? _evaluator.Call(_module.Name, _owner.Name, args, token)
            : _evaluator.History.Step(_machine, _index, args[0], args[1..], false, ImmutableDictionary<string, object?>.Empty);
        var kind = "returns";
        if (value is Result<object?, object?> result)
        {
            if (result.IsError) kind = "rejects";
            value = result.IsOk ? result.Value : result.Error;
        }
        return new(new(kind, ShowValue(value, kind == "returns" ? _function?.ReturnType.Type : null)), kind + DecisionEvidence.ReplayIdentity(value), value);
    }

    internal void CollectExamples(Action<object?[], ReplayOrigin> add, RevisionReplay report, CancellationToken token)
    {
        var host = _module.Name + "." + _owner.Name;
        var entries = _evaluator.RowsFor((target, _) => target == host, new HashSet<string> { host },
            new HashSet<string> { _module.Name }).Where(e => e.Row is not null).ToDictionary(e => e.Row!.Origin.Location);
        foreach (var block in _blocks)
        for (var i = 0; i < block.Rows.Length; i++)
        {
            var row = block.Rows[i];
            if (row.IsLaw || _machine is not null && (row.Query is not null || row.IsFactSequence ||
                _machine.Block.IndexCalledBy(row, fallback: false) != _index)) continue;
            var text = Formatter.FormatVerifyRowNode(row.Syntax, _machine is null ? VerifyRowOwner.Function : VerifyRowOwner.Transitions);
            if (_disclosure.Hides(_module.Name, row.Location, text)) throw new InvalidDataException(Withheld);
            string[] Approved(BoundNode node) => _approvals.GetValueOrDefault(new(_module.Name,
                node.Syntax.Location.Line, node.Syntax.Location.Column)) ?? [];
            var origin = new ReplayOrigin(_side, "example", block.Name, i + 1, text, [.. Approved(block), .. Approved(row)]);
            object?[]? args = null;
            if (entries.TryGetValue(row.Location, out var entry))
            {
                VerificationExecutor.Run([entry.Entry], true, false, token, (result, context) =>
                {
                    if (result.Subject is { } span && DocClaimStatusMap.SubjectCall(result, _run.Analysis!.Hir) is not null)
                        args = [.. context.ArgumentsAt(span.From)];
                });
            }
            if (args is null || args.Length != _parameters.Length + _offset)
            {
                report.Skipped.Add(new(null, [origin], "The example did not supply a complete call."));
                continue;
            }
            add(args, origin);
        }
    }

    internal void Search(object?[][] examples, Action<object?[], ReplayOrigin> add, RevisionReplay report, bool allTrials, CancellationToken token)
    {
        if (_function is not null) FunctionInputs(add, report, allTrials, token);
        else TransitionInputs(_machine!.Block.Entries[_index], examples, add, report, token);
    }

    private void FunctionInputs(Action<object?[], ReplayOrigin> add, RevisionReplay report, bool allTrials, CancellationToken token)
    {
        var config = _run.Config?.Verify?.Explore ?? new Compiler.Config.ExplorationConfig();
        var budget = Math.Min(config.Budget, RevisionReplay.BoundaryBudget);
        var search = Explore(_function!, _module, new SearchOptions(budget, (ulong)config.Seed), token);
        if (search.Withheld) throw new InvalidDataException(Withheld);
        if (allTrials)
            report.Coverage.Add(new(_side, search.Population, search.Trials.Count, search.Excluded,
                search.Stop == SearchStop.Exhausted, budget, config.Seed));
        report.Limits.Add($"{_side}: up to {budget} search trials, seed {config.Seed}. Replay uses boundaries and enumerated inputs.");
        if (search.Stop is not (SearchStop.Budget or SearchStop.Exhausted))
            report.Skipped.Add(new(null, [new(_side, "search")], "Input search did not complete."));
        foreach (var trial in search.Trials)
        {
            if (trial.Excluded || !allTrials && (trial.Input.Source & (InputSource.Boundary | InputSource.Enumeration)) == 0) continue;
            var origin = new ReplayOrigin(_side, trial.Input.Source.HasFlag(InputSource.Boundary) ? "boundary" :
                trial.Input.Source.HasFlag(InputSource.Enumeration) ? "enumeration" : "sample");
            try
            {
                _evaluator.BeginRun(token);
                var args = _parameters.Select(p => Land(trial.Input.Values[p.Name], p.Type.Type!)).ToArray();
                if (args.All(a => a is not null))
                {
                    add(args, origin);
                    continue;
                }
            }
            catch (Exception ex) when (Unavailable(ex)) { }
            report.Skipped.Add(new(null, [origin], "Could not reconstruct a generated input."));
        }
    }

    private void TransitionInputs(BoundTransitionEntry entry, object?[][] examples, Action<object?[], ReplayOrigin> add,
        RevisionReplay report, CancellationToken token)
    {
        report.Limits.Add($"{_side}: in this transition, try reached comparisons of a parameter with a literal, constant, field or parameter. Try the threshold and one step either side (1 or 0.01).");
        var sites = HirWalk.DescendantsAndSelf(entry).OfType<BoundBinary>()
            .Where(b => b.Operator is "==" or "!=" or ">" or ">=" or "<" or "<=")
            .SelectMany(b => PolicyQuestions.Sites(b, _parameters)).ToLookup(s => CoreOrigin.Of(s.Comparison));
        foreach (var example in examples)
        {
            object?[]? seed;
            try { seed = Admit(example, token); }
            catch (Exception ex) when (Unavailable(ex)) { continue; }
            if (seed is null) continue;
            var reached = new Dictionary<CoreOrigin, (object? Left, object? Right)>();
            _evaluator.History.Compared = (module, node, left, right) =>
            {
                if (module == _core && sites.Contains(node.Origin)) reached.TryAdd(node.Origin, (left, right));
            };
            try { Run(seed, token); }
            catch (Exception ex) when (Unavailable(ex)) { continue; }
            finally { _evaluator.History.Compared = null; }
            foreach (var (location, operands) in reached)
            foreach (var site in sites[location])
            {
                var opposite = PolicyQuestions.Scalar(site.Left ? operands.Right : operands.Left);
                if (opposite is not (long or decimal or Rational)) continue;
                var type = _parameters[site.Index].Type.Type!;
                var kind = _evaluator.History.BuiltInNameOf(type, _core.Analysis);
                if (kind is not ("Integer" or "Decimal" or "Rational")) continue;
                var unit = kind == "Integer" ? new Rational(1) : new Rational(1, 100);
                var threshold = CoreInterpreter.ToRational(opposite, null);
                foreach (var number in new[] { threshold, threshold - unit, threshold + unit })
                {
                    _evaluator.BeginRun(token);
                    object raw;
                    try
                    {
                        raw = kind switch
                        {
                            "Integer" => (object)number.ToIntegerExact(),
                            "Decimal" => (object)number.ToDecimalExact(),
                            _ => number,
                        };
                    }
                    catch (Exception ex) when (ex is OverflowException or InvalidOperationException) { continue; }
                    object? argument;
                    try
                    {
                        if (!_evaluator.TryLand(type, raw, _core, _machine!.Core, out argument)) continue;
                    }
                    catch (Exception ex) when (Unavailable(ex))
                    {
                        // The common admission pass records the fault once, with every origin of this input.
                        argument = raw;
                    }
                    var values = (object?[])seed.Clone();
                    values[site.Index + 1] = argument;
                    add(values, new(_side, "boundary"));
                }
            }
        }
    }
}
