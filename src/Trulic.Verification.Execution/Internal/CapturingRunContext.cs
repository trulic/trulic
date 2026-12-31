using System;
using System.Collections.Generic;
using System.IO.Hashing;
using System.Threading;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Verification.Internal;

internal sealed class CapturingRunContext
    : IVerificationRunContext, IVerificationSubjectRecorder, IVerificationAliasRecorder, IVerificationCheckRecorder, IVerificationExceptionRecorder, IVerificationFlowRecorder, IVerificationEventRecorder
{
    internal bool Evaluator { get; init; }

    internal const string NoOutcomeMessage = "Run delegate did not report an outcome.";

    private readonly XxHash64? _traceHash;
    private VerificationState? _state;
    private string? _message;
    private string? _actual;
    private string? _expected;
    private bool _branchRecorded;
    private ThrownValidation? _thrownValidation;

    private readonly bool _captureBindings;
    private readonly List<BranchStep> _branchPath = new();
    private readonly List<BindingValue>? _bindings;

    private readonly bool _recordCalls;
    private readonly List<OpenCall> _calls = new();

    private readonly List<int> _open = new();

    private bool _subjectOpen;
    private string? _subjectFunction;
    private bool _subjectPinned;
    private int _subjectFrom = -1;
    private int _subjectTo = -1;

    public CapturingRunContext(
        DateTimeOffset now,
        Guid causeId,
        ulong seed,
        CancellationToken cancellationToken,
        bool captureBindings = false,
        Trulic.Runtime.Collation? collation = null,
        bool recordCalls = true,
        bool computeTraceHash = true)
    {
        Now = now;
        CauseId = causeId;
        Collation = collation ?? Trulic.Runtime.Collation.Ordinal;
        Seed = seed;
        CancellationToken = cancellationToken;
        _captureBindings = captureBindings;
        _recordCalls = recordCalls;
        if (computeTraceHash)
            _traceHash = new XxHash64();
        if (captureBindings)
            _bindings = new List<BindingValue>();
    }

    internal object? AliasArgument { get; private set; }
    internal (object? Value, string? Rejection)? AliasResult { get; private set; }
    public void AliasInput(object? value) => AliasArgument = value;
    public void AliasOutcome(object? value, string? rejection) => AliasResult = (value, rejection);

    internal void ResetForReuse()
    {
        _traceHash?.Reset();
        AliasArgument = null;
        AliasResult = null;
        _state = null;
        _message = null;
        _actual = null;
        _expected = null;
        _branchRecorded = false;
        _thrownValidation = null;
        if (_branchPath.Count > 0) _branchPath.Clear();
        _bindings?.Clear();
        if (_calls.Count > 0) _calls.Clear();
        if (_open.Count > 0) _open.Clear();
        _subjectOpen = false;
        _subjectFunction = null;
        _subjectPinned = false;
        _subjectFrom = -1;
        _subjectTo = -1;
        _deliveries?.Clear();
        _flowTrace = null;
    }

    internal static string Unrenderable(Type failure) => $"<{failure.Name} rendering the value>";

    public DateTimeOffset Now { get; }
    public Guid CauseId { get; }
    public Trulic.Runtime.Collation Collation { get; }
    public ulong Seed { get; }
    public CancellationToken CancellationToken { get; }
    public bool CapturesBindings => _captureBindings;

    private List<Delivery>? _deliveries;
    public void RecordDelivery(string sender, string message, string recipient, string key) =>
        (_deliveries ??= []).Add(new Delivery(sender, message, recipient, key));

    private string? _flowTrace;
    public void RecordFlow(string trace)
    {
        _flowTrace = trace;
        // The entire delivery queue belongs to the command. Expectations run after this point.
        if (_subjectFrom >= 0) _subjectTo = _calls.Count;
    }

    public void Pass() => SetOutcome(VerificationState.Verified, null, null, null);

    public void Fail(string actual, string expected, string? message = null) =>
        SetOutcome(VerificationState.Failed, message, actual, expected);

    public void Unverified(string reason) =>
        SetOutcome(VerificationState.Unverified, reason, null, null);

    public void Refused(string reason) =>
        SetOutcome(VerificationState.Refused, reason, null, null);

    public void RecordException(Exception exception) =>
        _thrownValidation ??= ExtractThrownValidation(exception);

    internal static ThrownValidation? ExtractThrownValidation(Exception? exception)
    {
        if (exception is Trulic.Runtime.Internal.Verification.ComputedRefusalException computed)
            exception = computed.InnerException;
        if (exception is Trulic.Runtime.LandingRejectionException landing)
            exception = landing.InnerException;
        switch (exception)
        {
            case Trulic.Runtime.AliasValidationException aliasEx:
            {
                var owner = aliasEx.EvaluatedOwner ?? aliasEx.TargetSite?.DeclaringType?.Name;
                if (!string.IsNullOrEmpty(owner))
                {
                    var tick = owner.IndexOf('`');
                    if (tick > 0) owner = owner[..tick];
                }
                else
                {
                    owner = aliasEx.Error.Path;
                }
                return new ThrownValidation(owner, aliasEx.RejectionKind, aliasEx.CheckLabel, aliasEx.Error.Message);
            }
            case Trulic.Runtime.RecordValidationException recordEx:
                return new ThrownValidation(recordEx.Error.Path, recordEx.RejectionKind, recordEx.CheckLabel, recordEx.Error.Message);
            default:
                return null;
        }
    }

    public void RecordBranch(int branchId, int outcomeId)
    {
        if (_traceHash is not null)
        {
            Span<byte> buffer = stackalloc byte[8];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(buffer[..4], branchId);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(buffer[4..], outcomeId);
            _traceHash.Append(buffer);
        }
        _branchRecorded = true;
        _branchPath.Add(new BranchStep(branchId, outcomeId));
    }

    public void RecordBinding(int bindingId, string name, string renderedValue, string[] tags) =>
        _bindings?.Add(new BindingValue(bindingId, name, renderedValue, tags));

    public int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities)
    {
        VerificationWork.Active?.Call(function, arguments, capabilityNames.Length, Evaluator);
        if (!_recordCalls) return -1;
        var parent = _open.Count > 0 ? _open[_open.Count - 1] : -1;
        var call = _calls.Count;
        _calls.Add(new OpenCall(function, checks, arguments, capabilityNames, capabilities, pathFrom: _branchPath.Count, parent));
        _open.Add(call);
        if (_subjectOpen && parent < 0 && _subjectFunction is not null
            && string.Equals(function, _subjectFunction, StringComparison.Ordinal))
        {
            _subjectFrom = call;
            _subjectTo = -1;
        }
        return call;
    }

    public int EnterCheckCall(string owner, int clause)
    {
        var call = EnterCall(owner, 0, [], [], []);
        if (call >= 0)
        {
            ref var open = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_calls)[call];
            open.CheckClause = clause;
        }
        return call;
    }

    public void ExitCall(int call, int stage, int line, CallExit exit, object? value)
    {
        if (call < 0 || call >= _calls.Count) return;
        ref var open = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_calls)[call];
        if (open.Exit is not null) return;
        var at = _open.LastIndexOf(call);
        if (at >= 0) _open.RemoveRange(at, _open.Count - at);
        if (_subjectOpen && call == _subjectFrom && _subjectFunction is not null)
            _subjectTo = _calls.Count;
        open.Stage = stage;
        open.Line = line;
        open.Exit = exit;
        open.PathTo = _branchPath.Count;
        open.Result = value;
    }

    public void BeginSubject(string? function)
    {
        if (!_recordCalls) return;
        _subjectOpen = true;
        _subjectFunction = function;
        _subjectPinned = false;
        _subjectFrom = -1;
        _subjectTo = -1;
    }

    public void EndSubject()
    {
        if (!_subjectOpen) return;
        _subjectOpen = false;
        // A transition's span ends when the row's call of it returns.
        if (_subjectFrom >= 0 && _subjectTo < 0)
            _subjectTo = _calls.Count;
    }

    public void TransitionBegins(bool pins)
    {
        if (!_subjectOpen || _subjectFunction is not null || _subjectPinned || _open.Count > 0) return;
        _subjectFrom = _calls.Count;
        _subjectTo = -1;
        _subjectPinned = pins;
    }

    private CallSpan? Subject()
    {
        if (_subjectFrom < 0) return null;
        var to = _subjectTo >= 0 ? _subjectTo : _calls.Count;
        return new CallSpan(_subjectFrom, to);
    }

    internal int CallCount => _calls.Count;

    internal string? SingleCallFunction => _calls.Count == 1 ? _calls[0].Function : null;

    internal IReadOnlyList<BranchStep> Branches => _branchPath;

    internal IEnumerable<BranchStep> SubjectBranches()
    {
        if (Subject() is not { } span || span.From >= span.To) yield break;
        var call = _calls[span.From];
        var end = call.PathTo ?? _branchPath.Count;
        for (var i = call.PathFrom; i < end; i++) yield return _branchPath[i];
    }

    internal static IDisposable OpenSession(IVerificationRunContext proxy)
    {
        var previous = VerificationContext.Current;
        VerificationContext.BeginVerifiedRun();
        VerificationContext.SetCurrent(proxy);
        return new SessionScope(previous);
    }

    private sealed class SessionScope(IVerificationRunContext? previous) : IDisposable
    {
        public void Dispose()
        {
            VerificationContext.SetCurrent(previous);
            VerificationContext.EndVerifiedRun();
        }
    }

    internal object? Observe(string target, Func<object?> invoke, Action? prepare)
    {
        VerificationContext.BeginVerifiedRun();
        try
        {
            // An assumed state needs the verification token. Its construction precedes the subject's evidence.
            prepare?.Invoke();
            VerificationContext.SetCurrent(this);
            return VerificationContext.EndSubject(VerificationContext.BeginSubject(target), invoke());
        }
        finally
        {
            VerificationContext.SetCurrent(null);
            VerificationContext.EndVerifiedRun();
        }
    }

    private Dictionary<int, IEnumerable<Runtime.IDomainEvent>>? _events;
    public void Events(int call, IEnumerable<Runtime.IDomainEvent> events) => (_events ??= [])[call] = events;
    internal IEnumerable<Runtime.IDomainEvent> EventsAt(int call) => _events?.GetValueOrDefault(call) ?? [];

    internal object? ResultAt(int index) => _calls[index].Result;

    internal IReadOnlyList<object?> ArgumentsAt(int index) => _calls[index].Arguments;

    /// <summary>The value the call held for the capability <paramref name="name"/>, or null when it held none.</summary>
    internal object? CapabilityAt(int index, string name) =>
        Array.IndexOf(_calls[index].CapabilityNames, name) is >= 0 and var at ? _calls[index].Capabilities[at] : null;

    /// <summary>Compare calls before rendering. An entity's equality can ignore part of an argument.</summary>
    internal bool SameCalls(CapturingRunContext other, Func<object?, object?, bool> equal, Func<string, bool> sameSignature)
    {
        if (Subject() != other.Subject() || _calls.Count != other._calls.Count) return false;
        var leftSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_calls);
        var rightSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(other._calls);
        for (var i = 0; i < leftSpan.Length; i++)
        {
            ref readonly var a = ref leftSpan[i];
            ref readonly var b = ref rightSpan[i];
            if (a.Function != b.Function || a.CheckClause != b.CheckClause || a.Checks != b.Checks ||
                a.Stage != b.Stage || a.Line != b.Line || a.Exit != b.Exit || a.Parent != b.Parent ||
                a.PathFrom != b.PathFrom || a.PathTo != b.PathTo || a.Arguments.Length != b.Arguments.Length ||
                !a.CapabilityNames.AsSpan().SequenceEqual(b.CapabilityNames) ||
                (a.CheckClause is null && !sameSignature(a.Function)) || !equal(a.Result, b.Result)) return false;
            for (var j = 0; j < a.Arguments.Length; j++)
                if (!equal(a.Arguments[j], b.Arguments[j])) return false;
            for (var j = 0; j < a.Capabilities.Length; j++)
                if (!equal(a.Capabilities[j], b.Capabilities[j])) return false;
        }
        return true;
    }

    private struct OpenCall(
        string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities, int pathFrom,
        int parent)
    {
        public string Function { get; } = function;
        public int? CheckClause { get; set; } = null;
        public int Checks { get; } = checks;
        public object?[] Arguments { get; } = arguments;
        public string[] CapabilityNames { get; } = capabilityNames;
        public object?[] Capabilities { get; } = capabilities;
        public int PathFrom { get; } = pathFrom;
        public int Parent { get; } = parent;
        public int? PathTo { get; set; } = null;
        public int Stage { get; set; } = 0;
        public int Line { get; set; } = 0;
        public CallExit? Exit { get; set; } = null;
        public object? Result { get; set; } = null;

        public CallRecord ToRecord(int pathEnd)
        {
            var arguments = new string[Arguments.Length];
            for (var i = 0; i < arguments.Length; i++)
                arguments[i] = Render(Arguments[i]);
            var capabilities = CapabilityNames.Length == 0
                ? Array.Empty<CallCapability>()
                : new CallCapability[CapabilityNames.Length];
            for (var i = 0; i < capabilities.Length; i++)
                capabilities[i] = new CallCapability(CapabilityNames[i], Render(Capabilities[i]));

            var (receiverCase, receiverFieldCases) = Arguments.Length > 0 ? InspectReceiverState(Arguments[0]) : (null, null);

            if (Exit is not { } exit)
            {
                return new CallRecord(
                    Function, arguments, capabilities,
                    ChecksReached: 0, BodyEntered: false, LastLine: 0,
                    Exit: null, Result: null,
                    PathFrom: PathFrom, PathTo: pathEnd, Parent: Parent)
                {
                    CheckClause = CheckClause,
                    ReceiverCase = receiverCase,
                    ReceiverFieldCases = receiverFieldCases,
                };
            }
            var bodyEntered = CheckClause is null && Stage >= Checks;
            return new CallRecord(
                Function, arguments, capabilities,
                ChecksReached: CheckClause is not null ? 1 : bodyEntered ? Checks : Stage + 1,
                BodyEntered: bodyEntered,
                LastLine: bodyEntered ? Line : 0,
                Exit: exit,
                Result: exit == CallExit.Threw && Result is Exception thrown ? MessageOf(thrown) : Render(Result),
                PathFrom: PathFrom,
                PathTo: PathTo ?? pathEnd,
                Parent: Parent)
            {
                CheckClause = CheckClause,
                AbsentReceiver = Arguments is [null, ..],
                RejectionType = exit == CallExit.Rejected ? RejectedType(Result) : null,
                ReceiverCase = receiverCase,
                ReceiverFieldCases = receiverFieldCases,
            };
        }

        private static (string? CaseName, IReadOnlyDictionary<string, string>? FieldCases) InspectReceiverState(object? receiver)
        {
            if (receiver is null)
                return (null, null);
            try
            {
                if (CaseNameOf(receiver) is { } direct)
                    return (direct, null);
                var type = receiver.GetType();
                if (!System.Attribute.IsDefined(type, typeof(Trulic.Runtime.Internal.TrulicGeneratedAttribute), inherit: false))
                    return (null, null);
                Dictionary<string, string>? fields = null;
                foreach (var prop in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    if (prop.GetIndexParameters().Length != 0)
                        continue;
                    var val = prop.GetValue(receiver);
                    if (CaseNameOf(val) is { } fieldCase)
                    {
                        fields ??= new Dictionary<string, string>(StringComparer.Ordinal);
                        fields[prop.Name] = fieldCase;
                    }
                }
                return (null, fields);
            }
            catch (Exception)
            {
                return (null, null);
            }
        }

        private static string? CaseNameOf(object? value)
        {
            if (value is null)
                return null;
            if (value is Trulic.Runtime.Internal.IDeclaredVariant)
                return value.GetType().Name;
            var type = value.GetType();
            if (type.IsEnum)
                return value.ToString();
            if (type.IsValueType
                && System.Attribute.IsDefined(type, typeof(Trulic.Runtime.Internal.TrulicGeneratedAttribute), inherit: false)
                && type.GetProperty("Case", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance) is { PropertyType: var pt } caseProp
                && pt == typeof(string))
            {
                return caseProp.GetValue(value) as string;
            }
            return null;
        }

        private static string? RejectedType(object? value)
        {
            try
            {
                return Trulic.Runtime.Internal.HostTypeNames.FullNameOf(
                    value is Trulic.Runtime.Internal.IRejectionUnion union ? union.Kind : value);
            }
            catch (Exception) { return null; }
        }

        private static string Render(object? value)
        {
            try { return Trulic.Runtime.Internal.TrulicRender.Describe(value) ?? Trulic.Runtime.Internal.TrulicRender.Absent; }
            catch (Exception failure) { return Unrenderable(failure.GetType()); }
        }

        private static string MessageOf(Exception thrown)
        {
            try { return thrown.Message; }
            catch (Exception failure) { return Unrenderable(failure.GetType()); }
        }
    }

    private void SetOutcome(
        VerificationState state, string? message, string? actual, string? expected)
    {
        if (_state.HasValue) return;
        _state = state;
        _message = message;
        _actual = actual;
        _expected = expected;
    }

    public VerificationResult ToResult(VerifyEntry entry, string? exceptionMessage,
        VerificationFailureReason? exceptionReason = null,
        ThrownValidation? thrownValidation = null)
    {
        var state = _state ?? VerificationState.Unverified;
        var message = _message;
        if (exceptionMessage is not null)
        {
            state = VerificationState.Unverified;
            message = exceptionMessage;
        }
        else if (!_state.HasValue)
        {
            message = NoOutcomeMessage;
        }

        IReadOnlyList<ulong>? hashes = _branchRecorded && _traceHash is not null
            ? new[] { _traceHash.GetCurrentHashAsUInt64() }
            : null;

        ExecutionTrace? trace = null;
        if (_captureBindings && (_bindings!.Count > 0 || _branchPath.Count > 0))
            trace = new ExecutionTrace(_bindings!, _branchPath);

        return new VerificationResult(
            EntryName: entry.Name,
            SourceFile: entry.SourceFile,
            Line: entry.Line,
            Column: entry.Column,
            State: state,
            Message: message,
            Actual: _actual,
            Expected: _expected,
            TraceHashes: hashes,
            TargetFunction: entry.TargetFunction,
            BranchPath: _branchPath.Count > 0 ? _branchPath : null,
            Trace: trace,
            Calls: _calls.Count > 0 ? _calls.ConvertAll(c => c.ToRecord(_branchPath.Count)) : null,
            Subject: Subject(),
            Reason: exceptionReason,
            ClaimKind: ClaimKind.Verify,
            ThrownValidation: thrownValidation ?? _thrownValidation) { FlowTrace = _flowTrace, Deliveries = _deliveries is null ? [] : _deliveries.AsReadOnly() };
    }
}
