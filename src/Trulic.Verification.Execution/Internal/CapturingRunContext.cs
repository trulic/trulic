using System;
using System.Collections.Generic;
using System.IO.Hashing;
using System.Threading;
using Trulic.Runtime.Verification;

namespace Trulic.Verification.Internal;

/// <summary>
/// The runtime's implementation of <see cref="IVerificationRunContext"/>.
/// Captures Pass/Fail/Unverified/Refused calls and RecordBranch
/// invocations during a single Run delegate execution, then surfaces the
/// outcome as a <see cref="VerificationResult"/>. Single-use; the
/// executor creates one per entry.
/// </summary>
internal sealed class CapturingRunContext : IVerificationRunContext, IVerificationSubjectRecorder, IVerificationCheckRecorder
{
    /// <summary>
    /// Message stamped on an Unverified result whose Run delegate neither
    /// reported an outcome nor threw — a harness/generator gap, not a runtime
    /// defect. Named so consumers that split "defect surfaced" from
    /// "infrastructure loss" (the mutation runner's row categoriser) key on
    /// the same sentinel this class writes.
    /// </summary>
    internal const string NoOutcomeMessage = "Run delegate did not report an outcome.";

    private readonly XxHash64 _traceHash = new();
    private VerificationState? _state;
    private string? _message;
    private string? _actual;
    private string? _expected;
    private bool _branchRecorded;

    // The ordered branch path is always retained: source-level coverage
    // reporting needs the raw (branchId, outcomeId) sequence per entry, not
    // just the #42 xxHash64 fingerprint. Binding values (#344) stay
    // capture-only — they cost a ToString per binding.
    private readonly bool _captureBindings;
    private readonly List<BranchStep> _branchPath = new();
    private readonly List<BindingValue>? _bindings;

    // The body-entry record of each call (#1281), in call order; none when
    // the run's records have no reader (_recordCalls false).
    private readonly bool _recordCalls;
    private readonly List<OpenCall> _calls = new();

    // The calls open now, innermost last: a call's parent is the one open
    // when it begins (review B6, B7).
    private readonly List<int> _open = new();

    // The row's subject (review B6), as the row marks it: between
    // BeginSubject and EndSubject, the last call of the subject's function
    // the row makes itself, or the last transition that begins outside any
    // call, is the subject; the row's inputs are built before it begins.
    // Its span runs from that call, or from the transition's first call, to
    // the calls begun when it returned. A Replay pins the span it opens.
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
        bool recordCalls = true)
    {
        Now = now;
        CauseId = causeId;
        Collation = collation ?? Trulic.Runtime.Collation.Ordinal;
        Seed = seed;
        CancellationToken = cancellationToken;
        _captureBindings = captureBindings;
        _recordCalls = recordCalls;
        if (captureBindings)
            _bindings = new List<BindingValue>();
    }

    /// <summary>
    /// The text a call record holds for a value whose rendering threw: the
    /// type of what it threw. The record is rendered after the run, outside the
    /// run's own failure handling, and it is diagnostic only, so a failure to
    /// render names itself and changes neither the row nor the rows after it.
    /// </summary>
    internal static string Unrenderable(Type failure) => $"<{failure.Name} rendering the value>";

    public DateTimeOffset Now { get; }
    public Guid CauseId { get; }
    public Trulic.Runtime.Collation Collation { get; }
    public ulong Seed { get; }
    public CancellationToken CancellationToken { get; }
    public bool CapturesBindings => _captureBindings;

    public void Pass() => SetOutcome(VerificationState.Verified, null, null, null);

    public void Fail(string actual, string expected, string? message = null) =>
        SetOutcome(VerificationState.Failed, message, actual, expected);

    public void Unverified(string reason) =>
        SetOutcome(VerificationState.Unverified, reason, null, null);

    public void Refused(string reason) =>
        SetOutcome(VerificationState.Refused, reason, null, null);

    public void RecordBranch(int branchId, int outcomeId)
    {
        // Feed the (branchId, outcomeId) tuple into the running xxHash64.
        // Two 32-bit ints packed into a single 8-byte buffer keeps the
        // hash stable across runs and platforms regardless of endianness
        // handling inside xxHash itself (System.IO.Hashing is canonical).
        Span<byte> buffer = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(buffer[..4], branchId);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(buffer[4..], outcomeId);
        _traceHash.Append(buffer);
        _branchRecorded = true;
        // Retain the ordered path: coverage aggregates it into per-branch
        // taken-outcome sets, and the #344 failure trace renders it.
        _branchPath.Add(new BranchStep(branchId, outcomeId));
    }

    public void RecordBinding(int bindingId, string name, string renderedValue, bool pii) =>
        _bindings?.Add(new BindingValue(bindingId, name, renderedValue, pii));

    public int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities)
    {
        // A run whose records nobody reads (a mutation variant's) keeps
        // none: -1 names no call, and ExitCall ignores it.
        if (!_recordCalls) return -1;
        // The values are kept for the run only, and rendered once when the
        // result is built (ToResult): the record holds no value of the run.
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
        if (call >= 0) _calls[call].CheckClause = clause;
        return call;
    }

    public void ExitCall(int call, int stage, int line, CallExit exit, object? value)
    {
        if (call < 0 || call >= _calls.Count || _calls[call].Exit is not null) return;
        // A call leaves after every call it made: one still open above it
        // left without an exit.
        var at = _open.LastIndexOf(call);
        if (at >= 0) _open.RemoveRange(at, _open.Count - at);
        if (_subjectOpen && call == _subjectFrom && _subjectFunction is not null)
            _subjectTo = _calls.Count;
        var open = _calls[call];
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
        // Only a transition the row calls itself, outside any call: one a
        // guard's function runs is part of that call. The last such is the
        // subject (an earlier one built an input), unless a Replay pinned
        // the span, whose transitions are its own.
        if (!_subjectOpen || _subjectFunction is not null || _subjectPinned || _open.Count > 0) return;
        _subjectFrom = _calls.Count;
        _subjectTo = -1;
        _subjectPinned = pins;
    }

    /// <summary>The span the row marked, or null when none began
    /// (<see cref="VerificationResult.Subject"/>).</summary>
    private CallSpan? Subject()
    {
        if (_subjectFrom < 0) return null;
        var to = _subjectTo >= 0 ? _subjectTo : _calls.Count;
        return new CallSpan(_subjectFrom, to);
    }

    /// <summary>A call <see cref="EnterCall"/> opened; its exit fields stay
    /// null until <see cref="ExitCall"/> names it.</summary>
    private sealed class OpenCall(
        string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities, int pathFrom,
        int parent)
    {
        public string Function { get; } = function;
        public int? CheckClause { get; set; }
        public int Checks { get; } = checks;
        public object?[] Arguments { get; } = arguments;
        public string[] CapabilityNames { get; } = capabilityNames;
        public object?[] Capabilities { get; } = capabilities;
        public int PathFrom { get; } = pathFrom;
        public int Parent { get; } = parent;
        public int? PathTo { get; set; }
        public int Stage { get; set; }
        public int Line { get; set; }
        public CallExit? Exit { get; set; }
        public object? Result { get; set; }

        /// <summary>The call's record, its values rendered.</summary>
        /// <param name="pathEnd">The row's whole path length, the end of a
        /// call no exit names.</param>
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

            // A call no exit names was seen to begin and nothing more: it
            // reached no clause and no line, and it has no exit or result.
            if (Exit is not { } exit)
            {
                return new CallRecord(
                    Function, arguments, capabilities,
                    ChecksReached: 0, BodyEntered: false, LastLine: 0,
                    Exit: null, Result: null,
                    PathFrom: PathFrom, PathTo: pathEnd, Parent: Parent) { CheckClause = CheckClause };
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
                RejectionType = exit == CallExit.Rejected ? RejectedType(Result) : null,
            };
        }

        private static string? RejectedType(object? value)
        {
            try
            {
                return (value is Trulic.Runtime.IRejectionUnion union ? union.Kind : value)?.GetType().FullName;
            }
            catch (Exception) { return null; }
        }

        // A host value's formatting, or an exception's message, may throw;
        // the record names that failure instead (Unrenderable).
        private static string Render(object? value)
        {
            try { return Trulic.Runtime.TrulicRender.Describe(value) ?? Trulic.Runtime.TrulicRender.Absent; }
            catch (Exception failure) { return Unrenderable(failure.GetType()); }
        }

        private static string MessageOf(Exception thrown)
        {
            try { return thrown.Message; }
            catch (Exception failure) { return Unrenderable(failure.GetType()); }
        }
    }

    /// <summary>
    /// Once-only outcome set. If a Run delegate reports multiple
    /// outcomes (which generated code should never do), the first one
    /// wins; subsequent calls are no-ops.
    /// </summary>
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
        VerificationFailureReason? exceptionReason = null)
    {
        // No outcome reported + no exception → treat as Unverified.
        // Exception bubbled out of the Run delegate → Unverified with the
        // exception message; this catch is the executor's last-line-of-defense
        // when generated code didn't wrap with its own try/catch.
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

        IReadOnlyList<ulong>? hashes = _branchRecorded
            ? new[] { _traceHash.GetCurrentHashAsUInt64() }
            : null;

        // #344: attach the captured value-level trace, when capturing and
        // something was actually recorded.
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
            Reason: exceptionReason);
    }
}
