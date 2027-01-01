using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Runtime;
using ReplayKind = Trulic.Verification.ProofPolicy.ReplayKind;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    /// <summary>A <c>forall</c> claim run on the Core-IR evaluator (ADR-0049): each binding of its binders runs its
    /// <c>where</c> and its rows over the lowered program, and the failed checks the run reports decide the case.</summary>
    private sealed class EvaluatedForall
    {
        private readonly SampleRun _run;
        private readonly CoreForallScope _scope;
        private readonly BoundFunctionDecl _function;
        private readonly SampleRun.Observations? _observations;
        private readonly Func<int, object?[], object?>? _subject;
        private readonly object?[] _binderBuffer;
        private bool _sessionActive;
        private Trulic.Runtime.Internal.Verification.IVerificationRunContext? _savedContext;

        public int Executions => _run.Executions;
        public int Reused => _run.Reused;
        public int[] Accepted { get; }
        public DecisionEvidence.Samples? Samples { get; set; }

        private EvaluatedForall(SampleRun run, CoreForallScope scope, BoundFunctionDecl function, bool reuse)
        {
            _run = run;
            _scope = scope;
            _function = function;
            if (reuse && scope.Block.Rows.Length > 1 && SampleRun.Observations.For(scope.Function) is { } observations)
            {
                _observations = observations;
                _subject = (row, args) => observations.Invoke(_run, row, args);
            }
            Accepted = new int[scope.Block.Rows.Length];
            _binderBuffer = new object?[scope.Block.Binders.Length];
        }

        internal void BeginSession()
        {
            if (_sessionActive) return;
            _savedContext = Trulic.Runtime.Internal.Verification.VerificationContext.Current;
            Trulic.Runtime.Internal.Verification.VerificationContext.SetCurrent(_run);
            _run.Evaluator.Observer = _run;
            _sessionActive = true;
        }

        internal void EndSession()
        {
            if (!_sessionActive) return;
            _sessionActive = false;
            _run.Evaluator.Observer = null;
            Trulic.Runtime.Internal.Verification.VerificationContext.SetCurrent(_savedContext);
            _savedContext = null;
        }

        public static EvaluatedForall Of(BoundForall conjecture, BoundFunctionDecl function, BoundModule hir, bool reuse = false, CancellationToken cancellationToken = default)
        {
            var run = new SampleRun(SampleProgram.For(hir, function), $"{hir.Name}.{function.Name}", cancellationToken) { EvaluatesForall = true };
            var scope = run.Evaluator.Forall(hir.Name, function.Name, conjecture.Location)
                ?? throw new InvalidOperationException($"the claim `{conjecture.Name}` has no core IR to run");
            return new EvaluatedForall(run, scope, function, reuse);
        }

        private CoreProgramModule Module => _scope.Function.Module;

        private readonly Dictionary<(string Module, string Type), List<object?>> _admitted = [];

        /// <summary>Whether <paramref name="value"/>, drawn by <paramref name="gen"/>, passes every check of the type
        /// <paramref name="gen"/> draws, at every level.</summary>
        public bool Admits(ValueGen gen, object value) =>
            gen.Type is { } type && _run.Run(() => Converts(_run, value, type, Module, _scope.Block));

        public IEnumerable<Dictionary<string, object>> ExampleInputs(Dictionary<string, string> slots, int limit)
        {
            foreach (var row in _scope.Function.Core.Verify.SelectMany(block => block.Rows).Take(limit))
            {
                var values = new Dictionary<string, object>(StringComparer.Ordinal);
                try
                {
                    foreach (var (slot, raw) in _run.Run(() => _run.Evaluator.RowInputs(Module.Name, row)))
                    {
                        // A candidate supplies parameters only. The assertion evaluates its own capabilities.
                        if (slot.Kind == BoundRowSlotKind.Parameter && slots.TryGetValue(slot.Name, out var name)
                            && SampleValues.FromEvaluator(raw, _run.Program.Program) is { } value)
                            values.TryAdd(name, value);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (OperationalReason(ex) is null)
                {
                    // A row whose inputs cannot be built supplies no assignment.
                    continue;
                }
                if (values.Count == _scope.Block.Binders.Length) yield return values;
            }
        }

        public CaseVerdict Judge(Dictionary<string, object> assignment, int? assertion = null, ReachedCall? reached = null)
        {
            if (_sessionActive)
            {
                _run.Evaluator.BeginRun(_run.CancellationToken);
                try { return JudgeCase(assignment, tuple: null, assertion, reached: reached); }
                finally { _run.ClearCalls(); }
            }
            var previous = _run.BeginDirectRun();
            try { return JudgeCase(assignment, tuple: null, assertion, reached: reached); }
            finally { _run.EndDirectRun(previous); }
        }

        public CaseVerdict JudgeTuple(object[] tuple, int? assertion = null)
        {
            if (_sessionActive)
            {
                _run.Evaluator.BeginRun(_run.CancellationToken);
                try { return JudgeCase(assignment: null, tuple, assertion); }
                finally { _run.ClearCalls(); }
            }
            var previous = _run.BeginDirectRun();
            try { return JudgeCase(assignment: null, tuple, assertion); }
            finally { _run.EndDirectRun(previous); }
        }

        public IReadOnlyList<Coverage.OutcomeKey>? Taken() => _run.Taken(_function);

        private bool TryBinders(Dictionary<string, object>? assignment, object[]? tuple, ReachedCall? reached, out object?[] values)
        {
            var binders = _scope.Block.Binders;
            values = _binderBuffer;
            for (var i = 0; i < binders.Length; i++)
            {
                var binder = binders[i];
                if (reached is not null && binder.SourceName == reached.Binder)
                {
                    values[i] = reached.State;
                    continue;
                }
                object raw;
                if (tuple is not null)
                {
                    raw = tuple[i];
                }
                else if (assignment is not null && assignment.TryGetValue(binder.SourceName, out var found))
                {
                    raw = found;
                }
                else
                {
                    throw new InvalidOperationException($"binding `{binder.SourceName}` has no value");
                }
                var type = binder.Type ?? throw new InvalidOperationException($"binding `{binder.SourceName}` has no type");
                if (!SampleValues.TryToEvaluator(_run.Evaluator, raw, type, Module, _scope.Block, out var converted))
                    return false;
                values[i] = converted;
            }
            return true;
        }

        private const int Completions = 512;
        private const int OpenValues = 4;
        private Random? _open;
        private bool _chose;
        private object?[]? _completed;

        /// <summary>Runs the claim on inputs that hold each value the model names. The model names no value for a part
        /// that the solver knows only as a symbol, so each input gives such a part one of the values it can take. A
        /// completion counts only if the evaluator admits every binding and the assertion runs.</summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness",
            Justification = "The seed is fixed, so a build repeats its answer; it is not a security context.")]
        public ReplayResult CompleteInput(WitnessModel? witness, int? assertion, bool falsify)
        {
            var best = new ReplayResult(ReplayKind.Unknown, "no input was built");
            var random = new Random(0);
            (_open, _chose) = (null, false);
            try
            {
                for (var tried = 0; tried < Completions; tried++)
                {
                    _completed = null;
                    var run = _run.Run(() => ReplayOf(JudgeCase(null, null, assertion, witness), ShownCompletion()));
                    if (run.Kind == ReplayKind.Falsified || run.Kind == ReplayKind.Held && !falsify || run.Reason is not null)
                        return run;
                    if (tried == 0 || run.Kind == ReplayKind.Held) best = run;
                    if (!_chose) break;
                    _open = random;
                }
                return best;
            }
            finally { _open = null; }
        }

        internal object?[] Arguments => _completed ?? _binderBuffer;

        private string ShownCompletion() => _completed is not { } values ? "the input is outside its type"
            : string.Join(", ", _scope.Block.Binders.Select((binder, i) =>
                $"{binder.SourceName} = {ShowInput(values[i], binder.Type!)}"));

        private string ShowInput(object? value, BoundType type)
        {
            var analysis = Module.Analysis;
            var basis = analysis.ResolveBaseType(type)?.Base ?? type;
            return value switch
            {
                EvaluatedAlias alias => ShowInput(alias.Value, basis),
                TrulicSet<object> set when set.Length == 0 => basis.Name.Format() + " { }",
                EvaluatedTypeUnion { CaseType: null } union => ShowInput(union.Value, basis),
                EvaluatedTypeUnion { CaseType: { } held } union =>
                    held.Identity is BoundTypeIdentity.BuiltIn { Name: "Set" }
                        ? ShowInput(union.Value, held)
                        : $"{union.CaseTag}({ShowInput(union.Value, held)})",
                EvaluatedCase { Values.Length: > 0 } variant
                    when analysis.DeclarationOf(basis) is { Kind: TypeDeclarationKind.Union } declaration
                    && CheckCarriers.CasesOf(basis, declaration, analysis)
                        .FirstOrDefault(c => !c.TypeCase && c.Name == variant.CaseName) is { } item
                    && item.Payload.Count == variant.Values.Length =>
                    VariantValue.Format(variant.CaseName, variant.FieldNames,
                        [.. item.Payload.Select((field, i) => ShowInput(variant.Values[i], field.Type))]),
                EvaluatedRecord record => record.HostTypeName + " { " +
                    string.Join(", ", record.FieldNames.Select((name, i) => name + ": " +
                        (analysis.MemberTypeOf(basis, name) is { } field
                            ? ShowInput(record.Values[i], field)
                            : Show(SampleValues.FromEvaluator(record.Values[i]))))) + " }",
                TrulicList<object?> list when basis.TypeArguments is [var item] =>
                    "[" + string.Join(", ", list.Select(entry => ShowInput(entry, item))) + "]",
                Trulic.Runtime.Option<object?> { IsSome: true } option when basis.TypeArguments is [var item] =>
                    $"Some({ShowInput(option.Value, item)})",
                _ => Show(SampleValues.FromEvaluator(value)),
            };
        }

        // The first completion takes the plainest value of each open part, and the later ones draw.
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness",
            Justification = "The seed is fixed, so a build repeats its answer; it is not a security context.")]
        private int Choose(int count)
        {
            _chose |= count > 1;
            return _open?.Next(count) ?? 0;
        }

        /// <summary>Plain values of a built-in type, for a type whose value the model leaves out.</summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness",
            Justification = "The seed is fixed, so a build repeats its answer; it is not a security context.")]
        private static IEnumerable<object> PlainValues(string builtin)
        {
            if (builtin == "Boolean")
            {
                yield return false;
                yield return true;
                yield break;
            }
            if (Mutation.EquivalenceWitness.Zero(builtin) is { } zero) yield return zero;
            if (builtin == "String")
                for (var length = 1; length <= 64; length++) yield return new string('A', length);
            if (!Generators.TryGetValue(builtin, out var generator)) yield break;
            var random = new Random(0);
            for (var i = 0; i < 64; i++) yield return generator.Random(random);
        }

        private static object? Empty(string container) => container switch
        {
            "Option" => Trulic.Runtime.Option.None<object?>(),
            "List" => Array.Empty<object>(),
            "Map" => new MapValue([]),
            "Set" => TrulicSet.Empty<object>(),
            _ => null,
        };

        private object Complete(BoundType type, CoreProgramModule module, WitnessModel? witness, int depth)
        {
            if (depth > MaxRecordDepth) throw new InvalidOperationException("the input nests too deeply");
            var evaluator = _run.Evaluator;
            var at = _scope.Block;
            var analysis = module.Analysis;
            var resolved = analysis.ResolveBaseType(type) ?? throw new InvalidOperationException("unresolved input type");
            if (resolved.AliasHops > 0)
            {
                if (witness is null && resolved.Base.Identity is BoundTypeIdentity.BuiltIn checkedBase)
                {
                    var key = (module.Name, type.Name.Format());
                    if (!_admitted.TryGetValue(key, out var admitted))
                    {
                        // The checks of the type name the values that it admits, such as a limit of a date.
                        var plain = PlainValues(checkedBase.Name).ToList();
                        var named = Domain(type, module.Core.Source, 0, EquivalenceSeeds.None, "", null)?.Values ?? [];
                        _admitted[key] = admitted = [.. plain.Take(1).Concat(named.OrderBy(value => Show(value).Length)).Concat(plain.Skip(1))
                            .Select(value => SampleValues.TryToEvaluator(evaluator, value, type, module, at, out var landed) ? landed : null)
                            .Where(value => value is not null).Take(OpenValues)];
                    }
                    if (admitted.Count > 0) return admitted[Choose(admitted.Count)]!;
                }
                return evaluator.Land(type, Complete(resolved.Base, module, witness, depth + 1), module, at)!;
            }
            if (type.Identity is BoundTypeIdentity.BuiltIn builtin)
            {
                if (ModelText.LengthOf(witness) is { } length && builtin.Name == "String")
                    return new string('A', length);
                if (builtin.Name == "List" && type.TypeArguments is [var element])
                {
                    var items = ModelText.LengthOf(witness) ?? Choose(OpenValues);
                    if (items > OpenValues)
                        return TrulicList.Of([.. Enumerable.Repeat((object?)Complete(element, module, null, depth + 1), items)]);
                    return TrulicList.Of([.. Enumerable.Range(0, items).Select(_ => (object?)Complete(element, module, null, depth + 1))]);
                }
                if (builtin.Name == "Option" && type.TypeArguments is [var held] && Choose(2) == 1)
                    return Trulic.Runtime.Option.Some<object?>(Complete(held, module, null, depth + 1));
                if (witness is null && PlainValues(builtin.Name).Take(OpenValues).ToList() is { Count: > 0 } plain)
                    return SampleValues.ToEvaluator(evaluator, plain[Choose(plain.Count)], type, module, at)!;
                var value = Mutation.EquivalenceWitness.Read(witness?.PrimitiveValue, builtin.Name)
                    ?? Mutation.EquivalenceWitness.Zero(builtin.Name)
                    ?? Empty(builtin.Name)
                    ?? throw new InvalidOperationException($"a `{builtin.Name}` has no plain value");
                return SampleValues.ToEvaluator(evaluator, value, type, module, at)!;
            }
            if (analysis.EffectiveVariantsOf(type.Name.Head) is { Count: > 0 } variants)
            {
                var variant = variants.FirstOrDefault(v => v.Name == (witness?.VariantName ?? witness?.PrimitiveValue))
                    ?? variants.OrderBy(v => !v.IsPayloadFree).ElementAt(Choose(variants.Count));
                if (variant.Holds is { } holds)
                {
                    var value = Complete(analysis.BindType(holds)!, module,
                        witness?.Fields?.GetValueOrDefault("value") ?? witness, depth + 1);
                    return evaluator.TypeCase(value, type, variant.Name, module, at);
                }
                return variant.IsPayloadFree
                    ? evaluator.Member(type, variant.Name, module, at)!
                    : evaluator.PayloadCase(type, variant.Name, variant.PayloadFields.Count, (index, fieldType, owner) =>
                        Complete(fieldType, owner, witness?.Fields?.GetValueOrDefault(variant.PayloadFields[index]), depth + 1), module, at);
            }
            return evaluator.Record(type, module, (name, fieldType, owner) =>
                Complete(fieldType!, owner, witness?.Fields?.GetValueOrDefault(name), depth + 1), at);
        }

        private CaseVerdict JudgeCase(Dictionary<string, object>? assignment, object[]? tuple, int? assertion, WitnessModel? witness = null, ReachedCall? reached = null)
        {
            var counted = false;
            try
            {
                CoreForallCase bound;
                object?[] values;
                try
                {
                    _run.BeginRow();
                    if (assignment is not null || tuple is not null)
                    {
                        if (!TryBinders(assignment, tuple, reached, out values))
                            return new(CaseKind.Excluded, Counted: false);
                    }
                    else
                    {
                        values = _scope.Block.Binders.Select(binder =>
                            Complete(binder.Type!, Module, witness?.Fields?.GetValueOrDefault(binder.SourceName), 0)).ToArray();
                        _completed = values;
                    }
                    bound = _run.Evaluator.Bind(_scope, values);
                }
                catch (Exception bindingEscape) when (DefectOf(bindingEscape) is not null)
                {
                    return new(CaseKind.BindingUnevaluated, Counted: false);
                }

                CaseVerdict? filterFailure = null;
                try
                {
                    if (!bound.Where())
                        return new(CaseKind.Excluded, Counted: false);
                }
                catch (Exception rejected) when (rejected is SampleCheckRejectedException or SampleLandingRejectedException
                    or CoreForallRejectionException || _run.LandingOf(rejected) is not null)
                {
                    filterFailure = new(CaseKind.FilterRejected, Counted: false);
                }
                catch (Exception escaped) when (DefectOf(escaped) is not null)
                {
                    filterFailure = new(CaseKind.FilterDefect, Counted: false, escaped);
                }

                // A filter fault belongs to this history only if the row describes the reached call.
                if (reached is not null && assertion is { } index && reached.CheckInputs(bound, index) is { } mismatch)
                    return mismatch;
                if (filterFailure is { } failure) return failure;

                counted = true;
                _observations?.Clear();
                var anyRowEvaluated = false;
                for (var row = assertion ?? 0; row < (assertion + 1 ?? _scope.Block.Rows.Length); row++)
                {
                    _run.BeginRow();
                    CoreForallRowOutcome outcome;
                    try
                    {
                        Samples?.Begin();
                        outcome = bound.Row(row, _subject, Samples is { } samples ? samples.Observe : null);
                    }
                    catch (SampleCheckRejectedException rejected) when (TransitionClaimFunctions.IsClaimFunction(rejected.Function.Declared))
                    {
                        var expected = _scope.Declared.Rows[row].Expectation;
                        if (!expected.ObservesRejection) continue;
                        var actual = TransitionClaimFunctions.RejectionKindOf(rejected.Check.Rejects);
                        Samples?.Observe([], actual);
                        outcome = expected.Rejects is { } error && actual is not null
                            && actual == TransitionClaimFunctions.RejectionKindOf(error)
                            ? CoreForallRowOutcome.Held : CoreForallRowOutcome.Failed;
                    }
                    catch (Exception rejected) when (rejected is SampleCheckRejectedException or SampleLandingRejectedException or CoreForallRejectionException
                        || _run.LandingOf(rejected) is { OutsideBodies: true })
                    {
                        continue;
                    }
                    if (outcome == CoreForallRowOutcome.Rejected)
                        continue;
                    _run.CommitRow();
                    Accepted[row]++;
                    Samples?.Accept(row, values, outcome);
                    anyRowEvaluated = true;
                    if (outcome == CoreForallRowOutcome.Failed)
                        return new(CaseKind.Fails, Counted: true, Rejection: SampleValues.IdentityOf(bound.Rejection));
                }
                return anyRowEvaluated ? new(CaseKind.Held, Counted: true) : new(CaseKind.Unreached, Counted: false);
            }
            catch (Exception rejected) when (rejected is SampleCheckRejectedException or SampleLandingRejectedException or CoreForallRejectionException)
            {
                return new(CaseKind.Excluded, Counted: false);
            }
            catch (Exception threw) when (_run.LandingOf(threw) is { } landing)
            {
                return landing.OutsideBodies
                    ? new(CaseKind.Excluded, Counted: false)
                    : new(CaseKind.LandingThrew, counted, LandingThrewException.Of(landing));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception escaped)
            {
                return new(CaseKind.Escaped, counted, escaped);
            }
        }
    }

    /// <summary>Whether <paramref name="value"/> converts to an evaluator value of <paramref name="type"/>: every check
    /// on the way holds, and none of them faults.</summary>
    private static bool Converts(SampleRun run, object? value, BoundType type, CoreProgramModule module, CoreNode at)
    {
        try
        {
            return SampleValues.TryToEvaluator(run.Evaluator, value, type, module, at, out _);
        }
        catch (Exception refused) when (OutsideDomain(run, refused))
        {
            return false;
        }
    }

    /// <summary>Whether <paramref name="refused"/> says the value is outside its type's domain: a failed check of a
    /// function, an alias or a record, or a defect while one ran.</summary>
    private static bool OutsideDomain(SampleRun run, Exception refused) =>
        refused is SampleCheckRejectedException or SampleLandingRejectedException or CoreForallRejectionException
            or AliasValidationException or RecordValidationException
        || run.LandingOf(refused) is not null
        || DefectOf(refused) is not null;
}
