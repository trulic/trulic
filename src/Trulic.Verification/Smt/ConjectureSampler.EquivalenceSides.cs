using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    /// <summary>The two functions an equivalence compares, run on the Core-IR evaluator (ADR-0049), and the domain of
    /// their inputs.</summary>
    private sealed class EvaluatedSides
    {
        private readonly EquivalenceSide _original;
        private readonly Lazy<EquivalenceSide> _candidate;

        public EvaluatedSides(
            BoundFunctionDecl original, BoundFunctionDecl candidate, BoundModule originalHir, BoundModule candidateHir,
            string? aliasOwner, CancellationToken cancellationToken, bool reuse = false,
            CoreProgram? originalProgram = null, CoreProgram? candidateProgram = null, bool needBranchSites = false)
        {
            _original = new EquivalenceSide(original, originalHir, aliasOwner, cancellationToken, reuse, originalProgram, needBranchSites);
            _candidate = new Lazy<EquivalenceSide>(() => new EquivalenceSide(candidate, candidateHir, aliasOwner, cancellationToken, reuse, candidateProgram, needBranchSites));
        }

        /// <summary>Whether <paramref name="value"/>, drawn by <paramref name="gen"/>, passes every check of the type
        /// <paramref name="gen"/> draws, at every level.</summary>
        public bool Admits(ValueGen gen, object value) => _original.Admits(gen, value);

        public SubjectOutcome Original(IReadOnlyDictionary<string, object> arguments, int draw = 0) => _original.Observe(arguments, draw);

        public SubjectOutcome Original(object[] tuple, int draw = 0) => _original.Observe(tuple, draw);

        public SubjectOutcome Candidate(IReadOnlyDictionary<string, object> arguments, int draw = 0) => _candidate.Value.Observe(arguments, draw);

        public SubjectOutcome Candidate(object[] tuple, int draw = 0) => _candidate.Value.Observe(tuple, draw);

        public SubjectOutcome OriginalCondition(int clause, IReadOnlyDictionary<string, object> arguments) =>
            _original.Condition(clause, arguments);

        public SubjectOutcome CandidateCondition(int clause, IReadOnlyDictionary<string, object> arguments) =>
            _candidate.Value.Condition(clause, arguments);
    }

    /// <summary>One function of an equivalence, run on the evaluator: what it returns or rejects with for an input,
    /// and the value one of its checks gives.</summary>
    private sealed partial class EquivalenceSide
    {
        private enum ScalarKind : byte { General, Integer, Boolean, Decimal, String, Rational }

        private readonly BoundFunctionDecl _function;
        private readonly BoundModule _hir;
        private readonly string? _aliasOwner;
        private readonly CancellationToken _cancellationToken;
        private readonly SampleProgram _program;
        private readonly CoreProgramFunction _core;
        private readonly SampleRun.Observations? _observations;
        private readonly SampleRun _run;
        private readonly Dictionary<string, object?>? _capabilities;
        private readonly InputSlot[] _inputs;
        private readonly BoundType? _expectedReturnType;
        private readonly BoundType[] _paramTypes;
        private readonly ScalarKind[] _paramKinds;
        private readonly bool _allParamsScalar;
        private readonly ScalarKind _returnKind;
        private readonly object?[] _argBuffer;

        private static ScalarKind ClassifyScalar(BoundType? type, ModuleAnalysis analysis)
        {
            if (type is null) return ScalarKind.General;
            if (analysis.ResolveBaseType(type) is not { AliasHops: 0, Base: { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 } })
                return ScalarKind.General;
            return name switch
            {
                "Integer" => ScalarKind.Integer,
                "Boolean" => ScalarKind.Boolean,
                "Decimal" => ScalarKind.Decimal,
                "String" => ScalarKind.String,
                "Rational" => ScalarKind.Rational,
                _ => ScalarKind.General,
            };
        }

        public EquivalenceSide(
            BoundFunctionDecl function, BoundModule hir, string? aliasOwner, CancellationToken cancellationToken,
            bool reuse = false, CoreProgram? prebuiltProgram = null, bool needBranchSites = true)
        {
            _function = function;
            _hir = hir;
            _aliasOwner = aliasOwner;
            _cancellationToken = cancellationToken;
            _program = prebuiltProgram is not null
                ? SampleProgram.FromCoreProgram(prebuiltProgram, needBranchSites ? null : CoreBranchSites.None())
                : SampleProgram.For(hir, function);
            _core = _program.Program.Function(hir.Name, function.Name)
                ?? throw new InvalidOperationException($"`{function.Name}` has no core IR to run");
            if (reuse) _observations = SampleRun.Observations.For(_core);
            _run = new SampleRun(_program, _core.Target, _cancellationToken);
            _inputs = InputsOf(function);
            _capabilities = _inputs.Any(input => input.Name == "Collation" && input.Capability)
                ? new Dictionary<string, object?>(StringComparer.Ordinal) { ["Collation"] = CanonicalCapabilityDefaults.Collation }
                : null;
            _expectedReturnType = _function.Synthesized ? _function.ReturnType.Type : _hir.SuccessTypeOf(_function);
            var analysis = _core.Module.Analysis;
            var parameters = _core.Core.Parameters;
            _paramTypes = new BoundType[parameters.Length];
            _paramKinds = new ScalarKind[parameters.Length];
            var allScalar = true;
            for (var i = 0; i < parameters.Length; i++)
            {
                var pt = parameters[i].Type
                    ?? throw new InvalidOperationException($"`{parameters[i].SourceName}` has no type");
                _paramTypes[i] = pt;
                var kind = ClassifyScalar(pt, analysis);
                _paramKinds[i] = kind;
                if (kind == ScalarKind.General) allScalar = false;
            }
            _allParamsScalar = allScalar;
            _returnKind = !_core.Rejects && !_core.Emits ? ClassifyScalar(_expectedReturnType, analysis) : ScalarKind.General;
            _argBuffer = new object?[parameters.Length];
        }

        internal SampleRun.TakenSiteIndex BuildTakenIndex() =>
            SampleRun.TakenSiteIndex.For(_function, _program.Sites.Tables, _core.Target);

        public bool Admits(ValueGen gen, object value)
        {
            if (gen.Type is not { } type)
                return false;
            if (gen is FiniteGen { Checks.Count: 0 } && value is VariantValue { Payload: null or { Count: 0 } })
                return true;
            if (gen is ScalarGen
                && type.Identity is BoundTypeIdentity.BuiltIn { Name: var builtIn })
            {
                if (builtIn == "Integer")
                    return value is System.Numerics.BigInteger bi && bi >= long.MinValue && bi <= long.MaxValue;
                if (builtIn is "Boolean" or "String" or "Decimal" or "Rational")
                    return true;
            }
            _run.ResetForNextObservation();
            var previous = _run.BeginDirectRun();
            try { return Converts(_run, value, type, _core.Module, _core.Core); }
            finally { _run.EndDirectRun(previous); }
        }

        private object?[] Arguments(SampleRun run, IReadOnlyDictionary<string, object> arguments)
        {
            var parameters = _core.Core.Parameters;
            var values = _argBuffer;
            for (var i = 0; i < values.Length; i++)
            {
                var parameter = parameters[i];
                values[i] = SampleValues.ToEvaluator(run.Evaluator,
                    arguments.TryGetValue(parameter.SourceName, out var value)
                        ? value
                        : throw new InvalidOperationException($"no input for {parameter.SourceName}"),
                    _paramTypes[i],
                    _core.Module, _core.Core);
            }
            return values;
        }

        private object?[] Arguments(SampleRun run, object[] tuple)
        {
            var values = _argBuffer;
            for (var i = 0; i < values.Length; i++)
            {
                var raw = tuple[i];
                values[i] = _paramKinds[i] switch
                {
                    ScalarKind.Integer when raw is System.Numerics.BigInteger bi => (long)bi,
                    ScalarKind.Boolean or ScalarKind.String => raw,
                    ScalarKind.Decimal when raw is decimal => raw,
                    ScalarKind.Rational when raw is Rational => raw,
                    _ => SampleValues.ToEvaluator(run.Evaluator, raw, _paramTypes[i], _core.Module, _core.Core),
                };
            }
            return values;
        }

        public SubjectOutcome Observe(IReadOnlyDictionary<string, object> arguments, int draw = 0, Action<SampleRun>? completed = null)
        {
            _run.ResetForNextObservation();
            return ObserveCore(_run, arguments, tuple: null, draw, completed);
        }

        public SubjectOutcome Observe(object[] tuple, int draw = 0, Action<SampleRun>? completed = null)
        {
            _run.ResetForNextObservation();
            return ObserveCore(_run, arguments: null, tuple, draw, completed);
        }

        private static readonly object[] SmallBoxedBigIntegers = CreateSmallBigIntegers();
        private const int SmallMin = -16;
        private const int SmallMax = 64;

        private static object[] CreateSmallBigIntegers()
        {
            var arr = new object[SmallMax - SmallMin + 1];
            for (var i = SmallMin; i <= SmallMax; i++)
                arr[i - SmallMin] = new System.Numerics.BigInteger(i);
            return arr;
        }

        private static object BoxBigInteger(long value) =>
            value >= SmallMin && value <= SmallMax
                ? SmallBoxedBigIntegers[(int)(value - SmallMin)]
                : new System.Numerics.BigInteger(value);

        private bool _sessionActive;
        private IVerificationRunContext? _savedContext;

        /// <summary>Pins <see cref="VerificationContext"/> once for a synchronous batch of trials so each trial avoids
        /// AsyncLocal copy-on-write and atomic thread-count churn.</summary>
        internal void BeginSession()
        {
            if (_sessionActive) return;
            _savedContext = VerificationContext.Current;
            VerificationContext.SetCurrent(_run);
            _run.Evaluator.Observer = _run;
            _sessionActive = true;
        }

        internal void EndSession()
        {
            if (!_sessionActive) return;
            _sessionActive = false;
            _run.Evaluator.Observer = null;
            VerificationContext.SetCurrent(_savedContext);
            _savedContext = null;
        }

        public SubjectOutcome ObserveWithTaken(object[] tuple, SampleRun.TakenSiteIndex takenIndex, out IReadOnlyList<Coverage.OutcomeKey> taken)
        {
            _run.ResetForNextObservation();
            var outcome = ObserveCore(_run, arguments: null, tuple, draw: 0, completed: null);
            taken = _run.TakeRunning(takenIndex) ?? [];
            return outcome;
        }

        private SubjectOutcome ObserveCore(
            SampleRun run, IReadOnlyDictionary<string, object>? arguments, object[]? tuple, int draw, Action<SampleRun>? completed)
        {
            SubjectOutcome observation;
            IVerificationRunContext? previous = null;
            if (_sessionActive)
                run.Evaluator.BeginRun(_cancellationToken);
            else
                previous = run.BeginDirectRun();
            try
            {
                var values = tuple is not null ? Arguments(run, tuple) : Arguments(run, arguments!);
                var result = _observations is null
                    ? run.Evaluator.CallBody(_core, values, CapabilitiesOf(_inputs, tuple) ?? _capabilities)
                    : _observations.Invoke(run, draw, values);
                if (_core.Rejects)
                {
                    var outcome = result is Result<object?, object?> returned
                        ? returned
                        : throw new InvalidOperationException("a rejecting function returned no result");
                    if (outcome.IsError)
                    {
                        observation = Rejected(outcome.Error);
                        goto done;
                    }
                    result = outcome.Value;
                }
                if (_core.Emits && result is DomainOutcome<object?> emitted)
                {
                    // The compared outcome holds no events, so a run that emits cannot be compared.
                    if (emitted.Intents.Count > 0)
                    {
                        observation = new(SubjectOutcomeKind.Unknown, "an emitted event");
                        goto done;
                    }
                    result = emitted.Result;
                }
                if (_returnKind != ScalarKind.General)
                {
                    observation = new(SubjectOutcomeKind.Returned, _returnKind == ScalarKind.Integer
                        ? BoxBigInteger((long)result!)
                        : result!);
                }
                else
                {
                    result = run.Evaluator.Settle(result, _expectedReturnType, _core.Module);
                    observation = new(SubjectOutcomeKind.Returned, SampleValues.FromEvaluator(result, _program.Program)!);
                }
            }
            catch (SampleCheckRejectedException rejected)
            {
                var owner = string.Equals(rejected.Function.Target, _core.Target, StringComparison.Ordinal)
                    ? _function
                    : rejected.Function.Declared;
                observation = Rejection(owner, rejected.Function.Module.Core.Source, rejected.Check, rejected.Rejection);
            }
            catch (SampleLandingRejectedException landing)
            {
                var (owner, declaring) = landing.Failure.Function is { } carrier
                    ? (string.Equals(carrier.Target, _core.Target, StringComparison.Ordinal) ? _function : carrier.Declared, carrier.Module.Core.Source)
                    : (_function, _hir);
                observation = Rejection(owner, declaring, landing.Failure.Check, () => RejectionOf(landing.Failure.Thrown));
            }
            catch (Exception threw) when (run.LandingOf(threw) is { } landing)
            {
                observation = landing.OutsideBodies
                    ? Rejection(_function, _hir, landing.Failure.Check, () => RejectionOf(landing.Failure.Thrown))
                    : FailedObservation(LandingThrewException.Of(landing));
            }
            catch (Exception exception)
            {
                observation = FailedObservation(exception);
            }
            finally
            {
                if (_sessionActive)
                    run.ClearCalls();
                else
                    run.EndDirectRun(previous);
            }
        done:
            completed?.Invoke(run);
            return observation;
        }

        public SubjectOutcome Condition(int clause, IReadOnlyDictionary<string, object> arguments)
        {
            _run.ResetForNextObservation();
            return _run.Run(() =>
            {
                try
                {
                    return new SubjectOutcome(SubjectOutcomeKind.Returned,
                        SampleValues.FromEvaluator(_run.Evaluator.CheckCondition(_core, clause, Arguments(_run, arguments)), _program.Program)!);
                }
                catch (Exception exception)
                {
                    return FailedObservation(exception);
                }
            });
        }

        /// <summary>The rejection a <c>reject</c> statement gave: its kind as this side's channels name it, with its
        /// payload.</summary>
        private SubjectOutcome Rejected(object? error)
        {
            if (SampleValues.IdentityOf(error) is not { } identity
                || RejectionKindOf(_function, _hir, _aliasOwner, identity) is not { } kind
                || SampleValues.FromEvaluator(error, _program.Program) is not VariantValue carried)
                return new(SubjectOutcomeKind.Unknown, "a rejection this side's channels do not name");
            return new(SubjectOutcomeKind.Rejected, new VariantValue(kind.Identity, carried.Variant, carried.Payload ?? []));
        }

        private static object? RejectionOf(Exception thrown) => thrown switch
        {
            AliasValidationException alias => alias.Rejection,
            RecordValidationException record => record.Rejection,
            _ => null,
        };

        /// <summary>The rejection of <paramref name="owner"/>'s failed <paramref name="check"/>: its kind as the typed
        /// IR resolves it, with the payload <paramref name="rejection"/> evaluates.</summary>
        private SubjectOutcome Rejection(BoundFunctionDecl owner, BoundModule declaringHir, BoundCheck check, Func<object?> rejection)
        {
            try
            {
                var analysis = _hir.Analysis;
                if (check.RejectionForm is not { } form)
                    return new(SubjectOutcomeKind.Unknown, "unresolved rejection");
                var scope = RejectionScope.For(declaringHir.Syntax, analysis.VisibleModules.ToList());
                RejectionKind? kind;
                if (_aliasOwner is not null && ReferenceEquals(owner, _function)
                    && declaringHir.Declaration<BoundTypeAliasDecl>(_aliasOwner) is { } alias)
                    kind = AliasRejectionKinds.KindOf(check, declaringHir.Name, alias, scope);
                else
                    kind = RejectionHeads.Judge(form, owner.ChannelsIn(scope.Domains), scope)
                        is { Verdict: HeadVerdict.Resolved, Kind: { } resolved } ? resolved : null;
                if (kind is null)
                    return new(SubjectOutcomeKind.Unknown, "ambiguous rejection identity");
                var payload = RejectionForms.PayloadOf(form, kind);
                if (payload is null)
                    return new(SubjectOutcomeKind.Unknown, "unreadable rejection payload");
                object[] values = [];
                if (payload.Count > 0)
                {
                    var carried = SampleValues.FromEvaluator(rejection(), _program.Program) as VariantValue;
                    if (carried?.Payload is not { } read || read.Count != payload.Count)
                        return new(SubjectOutcomeKind.Unknown, "unreadable rejection payload");
                    values = [.. read];
                }
                return new(SubjectOutcomeKind.Rejected, new VariantValue(kind.Identity, form.Variant, values));
            }
            catch (Exception exception)
            {
                return FailedObservation(exception);
            }
        }
    }

    /// <summary>Whether a candidate row holds when the evaluator runs it as <c>trulic test</c> runs it: true when it
    /// passes, false when it fails or throws, null when it cannot say.</summary>
    private static bool? EvaluatedRowHolds(AnalyzedEquivalenceRow analyzed)
    {
        try
        {
            var program = SampleProgram.For(analyzed.Hir, analyzed.Function);
            // A type and a function can share a name, so the owner is found by its kind.
            var declarations = program.Program.Module(analyzed.Hir.Name)?.Core.Declarations ?? [];
            var blocks = analyzed.OwnedByAlias
                ? declarations.OfType<CoreTypeAlias>().FirstOrDefault(alias => alias.Name == analyzed.Owner)?.Verify
                : declarations.OfType<CoreFunction>().FirstOrDefault(function => function.Name == analyzed.Owner)?.Verify;
            if (blocks?.FirstOrDefault(block => block.Name == analyzed.Block) is not { Rows: [var row] })
                return null;
            var evaluator = program.Evaluator();
            if (evaluator.Rows.FirstOrDefault(entry => ReferenceEquals(entry.Row, row)) is not { } entry || entry.Refusal is not null)
                return null;
            var verdict = new RowVerdict();
            entry.Entry.Run(verdict);
            return verdict.Held;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The verdict a row run gives: held when it passed and nothing failed.</summary>
    private sealed class RowVerdict : IVerificationRunContext
    {
        private bool _passed;
        private bool _failed;
        private bool _threw;
        private bool _refused;

        /// <summary>A row that threw is unverified, as the emitted entry reports it; it does not hold, as the row
        /// fails where the program runs it.</summary>
        public bool? Held => _refused ? null : _failed || _threw ? false : _passed ? true : null;

        public DateTimeOffset Now => CanonicalCapabilityDefaults.Moment;

        public Guid CauseId => CanonicalCapabilityDefaults.CauseId;

        public Collation Collation => CanonicalCapabilityDefaults.Collation;

        public ulong Seed => CanonicalCapabilityDefaults.Seed;

        public CancellationToken CancellationToken => default;

        public bool CapturesBindings => false;

        public void Pass() => _passed = true;

        public void Fail(string actual, string expected, string? message = null) => _failed = true;

        public void Unverified(string reason) => _threw = true;

        public void Refused(string reason) => _refused = true;

        public void RecordBranch(int branchId, int outcomeId)
        {
        }

        public void RecordBinding(int bindingId, string name, string renderedValue, bool pii)
        {
        }

        public int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities)
        {
            VerificationWork.Current.Value?.Call(function, arguments, capabilityNames.Length, evaluator: true);
            return -1;
        }

        public void ExitCall(int call, int stage, int line, CallExit exit, object? value)
        {
        }
    }
}
