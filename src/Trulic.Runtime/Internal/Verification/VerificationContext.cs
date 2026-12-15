using System;
using System.Threading;
using System.ComponentModel;

namespace Trulic.Runtime.Internal.Verification;

/// <summary>
/// Wraps a check refusal thrown while computing an input to an expected value
/// (such as a helper call) so the expectation's refusal frame does not catch it
/// while verification still preserves the underlying validation failure.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ComputedRefusalException : Exception
{
    public ComputedRefusalException(Exception inner)
        : base((inner ?? throw new ArgumentNullException(nameof(inner))).Message, inner) { }
}

/// <summary>
/// AsyncLocal-backed ambient context used by branch instrumentation in
/// emitted Trulic function bodies (#42). Emitted code reads
/// <see cref="Current"/> at every branch site and calls
/// <see cref="RecordBranch"/> when set, no-op when null. Every recorder
/// reads the process-wide <see cref="IsActive"/> first and the AsyncLocal
/// only while some flow has a context, so production callers (no
/// verification in flight anywhere) pay one static read.
/// <para>
/// The manifest's <c>Run</c> delegate sets the current context at the
/// start of a verification execution and clears it in a <c>finally</c>;
/// the executor passes its capturing context through this slot.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VerificationContext
{
    private static readonly AsyncLocal<IVerificationRunContext?> _current = new(OnCurrentChanged);
    private static readonly AsyncLocal<VerificationToken?> _verifiedToken = new();
    private static readonly object CheckRejectionKey = new();
    // Both the row subject and the generated function run synchronously, including in mutation runs.
    [ThreadStatic] private static ThrowingCheckSubject? _throwingCheckSubject;

    private sealed class ThrowingCheckSubject(string function)
    {
        public string Function { get; } = function;
    }

    // How many threads are running with a context (#1281, review N8). The
    // runtime reports each change of the slot's value on a thread, a set or
    // a switch to another flow's execution context, so the count follows
    // where code runs, not which flow set what: a flow that inherited a
    // context and clears it un-counts only its own thread, never its
    // parent's. A thread that ends with a context set leaves the count
    // high, which costs time, never a record.
    private static int _activeThreads;

    private static void OnCurrentChanged(AsyncLocalValueChangedArgs<IVerificationRunContext?> change)
    {
        if (change.PreviousValue is null && change.CurrentValue is not null)
            Interlocked.Increment(ref _activeThreads);
        else if (change.PreviousValue is not null && change.CurrentValue is null)
            Interlocked.Decrement(ref _activeThreads);
    }

    /// <summary>
    /// The active <see cref="IVerificationRunContext"/>, or <c>null</c>
    /// when no verification is in flight on this async flow.
    /// </summary>
    public static IVerificationRunContext? Current => _current.Value;

    /// <summary>Whether execution stopped for an operational limit rather than a domain outcome.</summary>
    public static bool IsOperationalFailure(Exception exception) =>
        exception is OutOfMemoryException or OperationCanceledException or TimeoutException;

    /// <summary>Records the typed exception caught by a generated verify row.</summary>
    public static void RecordException(Exception exception)
    {
        if (exception is not null)
            (Active as IVerificationExceptionRecorder)?.RecordException(exception);
    }

    /// <summary>
    /// Sets the active context for the current async flow. The manifest's
    /// <c>Run</c> delegate calls this with the executor-supplied context
    /// before invoking the function under test, and clears it with
    /// <c>null</c> in a <c>finally</c> block afterwards.
    /// </summary>
    public static void SetCurrent(IVerificationRunContext? context) => _current.Value = context;

    internal static VerificationToken BeginVerifiedRun()
    {
        var token = new VerificationToken();
        _verifiedToken.Value = token;
        return token;
    }

    internal static void EndVerifiedRun() => _verifiedToken.Value = null;

    /// <summary>
    /// Returns the active runtime-minted <see cref="VerificationToken"/> for generated verification code,
    /// throwing if invoked outside an authentic Trulic verification run.
    /// </summary>
    public static VerificationToken RequireToken() =>
        _verifiedToken.Value
        ?? throw new InvalidOperationException("Verification-only member requires an active Trulic verification run.");

    /// <summary>
    /// Whether any thread in the process is running with a context set: true
    /// whenever code of a flow that has a context runs. Emitted code reads it
    /// before it builds a call's record (#1281), and so does every recorder
    /// here before it reads <see cref="Current"/>: while it is false, a call
    /// of an instrumented function costs what it cost before the record
    /// existed. True says only that some flow may be verifying; the context of
    /// this flow is <see cref="Current"/>.
    /// </summary>
    public static bool IsActive => Volatile.Read(ref _activeThreads) != 0;

    /// <summary>This flow's context, read only while some flow has one.</summary>
    private static IVerificationRunContext? Active => IsActive ? _current.Value : null;

    /// <summary>
    /// Records a branch visit when a verification is in flight; no-op
    /// otherwise. Called by emitted function code at every branch site
    /// enumerated by <c>BranchSites</c>.
    /// </summary>
    public static void RecordBranch(int branchId, int outcomeId) =>
        Active?.RecordBranch(branchId, outcomeId);

    /// <summary>
    /// Records a branch visit and returns <paramref name="value"/>
    /// unchanged. Lets emitted code inject recording inside expression
    /// positions (switch-expression arms, table rows) where a void
    /// <see cref="RecordBranch(int, int)"/> call won't compile:
    /// <code>
    /// subject switch { Draft =&gt; WithBranch(id, 0, 0), … }
    /// </code>
    /// </summary>
    public static T WithBranch<T>(int branchId, int outcomeId, T value)
    {
        Active?.RecordBranch(branchId, outcomeId);
        return value;
    }

    /// <summary>
    /// Passes <paramref name="resource"/> to <paramref name="use"/> and
    /// disposes it when <paramref name="use"/> returns or throws. A verify row
    /// owns a <c>Collation</c> it writes, and an application inside an
    /// expression (a nested <c>it(…)</c>, in a lambda too) has no statement
    /// to hold a <c>using</c>.
    /// </summary>
    public static T Disposing<TResource, T>(TResource resource, Func<TResource, T> use)
        where TResource : IDisposable
    {
        if (use is null) throw new ArgumentNullException(nameof(use));
        using (resource)
            return use(resource);
    }

    /// <summary>
    /// Computes a value a verify row's expected value reads, such as a call,
    /// rather than builds. A check that refuses inside it fails the run instead
    /// of refusing the expected value, so the row reports it as unverified.
    /// </summary>
    public static T Computed<T>(Func<T> value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        try
        {
            return value();
        }
        catch (Exception refusal) when (refusal is AliasValidationException or RecordValidationException or LandingRejectionException)
        {
            throw new ComputedRefusalException(refusal);
        }
    }

    /// <summary>
    /// Records a branch visit (when a verification is in flight) and returns
    /// <c>true</c>. Used by emitted code for expression positions whose value
    /// is the target-typed <c>default</c> literal (a Trulic <c>None</c> arm
    /// body or branch): <see cref="WithBranch{T}(int, int, T)"/> cannot infer
    /// <c>T</c> from <c>default</c>, so those positions lower to
    /// <c>RecordBranchTaken(id, o) ? default : default</c>, which stays
    /// target-typed by the surrounding switch arm or conditional.
    /// </summary>
    public static bool RecordBranchTaken(int branchId, int outcomeId)
    {
        Active?.RecordBranch(branchId, outcomeId);
        return true;
    }

    /// <summary>
    /// Records a match-arm guard's short-circuit outcome and returns
    /// <paramref name="value"/> unchanged, so instrumentation composes into a
    /// C# <c>when</c> clause without changing what it evaluates to (#403).
    /// One call per leaf of the guard's <c>&amp;&amp;</c>/<c>||</c> spine: the
    /// leaf reports <paramref name="falseOutcomeId"/> when it evaluates false
    /// and <paramref name="trueOutcomeId"/> when true, so the recorded
    /// sequence identifies which conjunct decided the guard. Short-circuiting
    /// is preserved — an unevaluated leaf records nothing, which is what makes
    /// the paths distinguishable.
    /// </summary>
    public static bool RecordGuard(int branchId, int falseOutcomeId, int trueOutcomeId, bool value)
    {
        Active?.RecordBranch(branchId, value ? trueOutcomeId : falseOutcomeId);
        return value;
    }

    /// <summary>
    /// Records a binding's value for the value-level execution trace (#344),
    /// when a capture is in flight. Generic so the value is only formatted
    /// (<c>ToString</c>) when <see cref="IVerificationRunContext.CapturesBindings"/>
    /// is true — normal verify runs pay nothing beyond a null/flag check.
    /// </summary>
    public static void RecordBinding<T>(int bindingId, string name, T value)
    {
        var ctx = Active;
        if (ctx is null || !ctx.CapturesBindings) return;
        ctx.RecordBinding(bindingId, name, FormatValue(value), pii: false);
    }

    /// <summary>
    /// Records a binding visit (formatting its value only under capture) and
    /// returns <paramref name="value"/> unchanged, for expression-position
    /// injection where a void call won't compile.
    /// </summary>
    public static T WithBinding<T>(int bindingId, string name, T value)
    {
        var ctx = Active;
        if (ctx is not null && ctx.CapturesBindings)
            ctx.RecordBinding(bindingId, name, FormatValue(value), pii: false);
        return value;
    }

    /// <summary>
    /// Records an <c>@PII</c>-tagged binding (#344). The value is still rendered
    /// in clear — verify inputs are synthetic — but flagged so the trace can
    /// annotate it as governed data.
    /// </summary>
    public static void RecordBindingPii<T>(int bindingId, string name, T value)
    {
        var ctx = Active;
        if (ctx is null || !ctx.CapturesBindings) return;
        ctx.RecordBinding(bindingId, name, FormatValue(value), pii: true);
    }

    /// <summary>
    /// Records that a call of an instrumented function began (#1281) and
    /// returns its handle, or -1 when no verification is in flight. Emitted
    /// code calls it only when <see cref="IsActive"/> is true, so the argument
    /// array is built only then. The handle and the positions are
    /// <c>long</c> in the emitted frame, which spells no narrower integer
    /// than Trulic's own.
    /// </summary>
    public static long EnterCall(string function, int checks, object?[] arguments) =>
        Active?.EnterCall(function, checks, arguments, NoCapabilityNames, NoCapabilities) ?? -1;

    /// <summary>Records one independent check without implying that earlier clauses ran.</summary>
    public static long EnterCheckCall(string owner, int clause) => Active is { } context
        ? context is IVerificationCheckRecorder checks ? checks.EnterCheckCall(owner, clause)
            : context.EnterCall(owner, 0, Array.Empty<object?>(), NoCapabilityNames, NoCapabilities)
        : -1;

    /// <summary>
    /// Records that a call of a contextual function began (#1281), with the
    /// capabilities it runs with: <paramref name="capabilityNames"/>[i]
    /// names <paramref name="capabilities"/>[i], in declaration order, so a
    /// call can be replayed from its record. Otherwise as
    /// <see cref="EnterCall(string, int, object?[])"/>.
    /// </summary>
    public static long EnterCall(
        string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities) =>
        Active?.EnterCall(function, checks, arguments, capabilityNames, capabilities) ?? -1;

    /// <summary>
    /// Marks that a verify row's subject is about to run (review B6), and
    /// returns true. A row's call spells
    /// <c>EndSubject&lt;T&gt;(BeginSubject(f), call)</c>: C# evaluates the arguments
    /// in order, so the mark comes before the call's inputs and the end after
    /// the call returns. <paramref name="function"/> is the function a
    /// function row calls, or null for a transition row
    /// (<see cref="IVerificationSubjectRecorder.BeginSubject"/>).
    /// </summary>
    public static bool BeginSubject(string? function)
    {
        (Active as IVerificationSubjectRecorder)?.BeginSubject(function);
        return true;
    }

    /// <summary>
    /// Marks that a verify row's subject returned <paramref name="value"/>,
    /// and returns it unchanged (<see cref="BeginSubject"/>).
    /// </summary>
    public static T EndSubject<T>(bool begun, T value)
    {
        if (begun)
            (Active as IVerificationSubjectRecorder)?.EndSubject();
        return value;
    }

    /// <summary>Claims the waiting verify subject once, before the function evaluates its checks.</summary>
    public static object? EnterThrowingCheck(string function)
    {
        if (_throwingCheckSubject is not { } subject || subject.Function != function)
            return null;
        _throwingCheckSubject = null;
        return subject;
    }

    /// <summary>Creates the exception for a clause-free check and preserves its typed error for the row.</summary>
    public static InvalidOperationException ThrowingCheck(object? subject, object rejection) =>
        ThrowingCheck(subject, rejection, rejection);

    /// <summary>Preserves the alias's exception text and lets the row inspect its underlying error.</summary>
    public static InvalidOperationException ThrowingCheck<T>(object? subject, T rejection, Func<T, object> unwrap)
        where T : notnull =>
        ThrowingCheck(subject, rejection, subject is null ? null : unwrap(rejection));

    private static InvalidOperationException ThrowingCheck(object? subject, object rejection, object? kind)
    {
        var exception = new InvalidOperationException("Unexpected rejection: " + rejection);
        if (subject is not null)
            exception.Data[CheckRejectionKey] = (subject, kind);
        return exception;
    }

    /// <summary>Runs a row subject and retrieves only a rejection that this invocation throws from a check.</summary>
    public static object? CaptureThrowingCheck<T>(string function, Func<T> subject)
    {
        var recorder = Active as IVerificationSubjectRecorder;
        recorder?.BeginSubject(function);
        var previous = _throwingCheckSubject;
        var invocation = new ThrowingCheckSubject(function);
        _throwingCheckSubject = invocation;
        try
        {
            subject();
            return null;
        }
        catch (InvalidOperationException exception) when (
            exception.Data[CheckRejectionKey] is ValueTuple<object, object?> check && ReferenceEquals(check.Item1, invocation))
        {
            return check.Item2;
        }
        finally
        {
            _throwingCheckSubject = previous;
            recorder?.EndSubject();
        }
    }

    /// <summary>
    /// Marks that a transition's body begins (review B6): a transition row's
    /// subject is the transition, whose guards and updates the calls after
    /// this make. A transition records no call of its own.
    /// </summary>
    public static void TransitionBegins() =>
        (Active as IVerificationSubjectRecorder)?.TransitionBegins(pins: false);

    /// <summary>
    /// Marks that a <c>Replay</c> begins (review B6): the subject of a row of
    /// commands or facts, and every transition it runs is part of it.
    /// </summary>
    public static void ReplayBegins() =>
        (Active as IVerificationSubjectRecorder)?.TransitionBegins(pins: true);

    private static readonly string[] NoCapabilityNames = Array.Empty<string>();
    private static readonly object?[] NoCapabilities = Array.Empty<object?>();

    /// <summary>
    /// Records that call <paramref name="call"/> returned
    /// <paramref name="value"/> at <paramref name="stage"/>, from the
    /// statement on <paramref name="line"/>, and returns the value unchanged:
    /// each <c>return</c> of a function that records its calls passes its
    /// value through here, in the function's own method, so its stack frame
    /// stays the only one. Emitted code spells the type argument (#1241). The
    /// value is boxed only for a call the frame opened.
    /// </summary>
    public static T Exited<T>(long call, long stage, long line, T value)
    {
        if (call >= 0)
            Active?.ExitCall((int)call, (int)stage, (int)line, CallExit.Returned, value);
        return value;
    }

    /// <summary>
    /// Records how call <paramref name="call"/> of a rejecting function left,
    /// and returns <paramref name="value"/> unchanged: rejected with its
    /// error, or returned its success value. Otherwise as
    /// <see cref="Exited{T}(long, long, long, T)"/>; a <c>check</c> clause's
    /// rejection when <paramref name="stage"/> is below the clause count, else
    /// the body's.
    /// </summary>
    public static Result<T, E> Exited<T, E>(long call, long stage, long line, Result<T, E> value)
    {
        if (call >= 0)
        {
            if (value.IsError)
                Active?.ExitCall((int)call, (int)stage, (int)line, CallExit.Rejected, value.Error);
            else
                Active?.ExitCall((int)call, (int)stage, (int)line, CallExit.Returned, value.Value);
        }
        return value;
    }

    /// <summary>
    /// Records that <paramref name="exception"/> left call
    /// <paramref name="call"/> at <paramref name="stage"/>, in the statement on
    /// <paramref name="line"/>. Returns false, so an exception filter that
    /// calls it lets the exception pass unchanged.
    /// </summary>
    public static bool Threw(long call, long stage, long line, Exception exception)
    {
        if (call >= 0)
            Active?.ExitCall((int)call, (int)stage, (int)line, CallExit.Threw, exception);
        return false;
    }

    private static string FormatValue<T>(T value) => value switch
    {
        null => TrulicRender.Absent,
        // The rendering the row's actual uses, so one value reads the same
        // everywhere in a trace and on every machine (#471, §3.1.2).
        _ => InvariantFormat.FormatValue(value, null, System.Globalization.CultureInfo.InvariantCulture),
    };
}
