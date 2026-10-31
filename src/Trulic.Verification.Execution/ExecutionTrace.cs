using System.Collections.Generic;

namespace Trulic.Verification;

/// <summary>
/// A `let`/parameter binding captured during a value-level execution trace
/// (#344). <see cref="RenderedValue"/> is the value formatted at capture time.
/// <para>
/// <see cref="Pii"/> marks a binding whose source carries an <c>@PII</c> tag.
/// In a verify trace the value is still shown in clear — verify inputs are
/// authored, synthetic data, so the tag is purely an awareness annotation, not
/// a redaction trigger. (Redaction-at-emission for production replay tokens is
/// the deferred #202 path.)
/// </para>
/// </summary>
public sealed record BindingValue(int BindingId, string Name, string RenderedValue, bool Pii);

/// <summary>
/// One branch decision taken during execution: the branch site id (assigned in
/// AST order, mirroring <c>BranchSites.Enumerate</c>) and the outcome id (which
/// arm/path was taken). #344.
/// </summary>
public sealed record BranchStep(int BranchId, int OutcomeId);

/// <summary>
/// The body-entry record of one call of an instrumented function during a
/// verify entry's run (#1281): what the call was given, how far it got, and
/// how it left. A row's records say which functions it ran, in call order, so
/// that the body ran is observed, not inferred from a recorded branch.
/// <para>The record keeps the values the call was given and left with
/// (<see cref="ArgumentValues"/>, <see cref="ResultValue"/>) and renders them
/// only when a reader asks (<see cref="Arguments"/>, <see cref="Result"/>),
/// once: Trulic values are immutable, so the text does not depend on when it
/// is made, and a run whose records nobody reads, as a mutation variant's,
/// renders nothing.</para>
/// </summary>
public sealed class CallRecord
{
    private readonly IReadOnlyList<string> _capabilityNames;
    private IReadOnlyList<string>? _arguments;
    private IReadOnlyList<CallCapability>? _capabilities;
    private string? _result;

    /// <param name="function">The function called, <c>Module.Function</c>.</param>
    /// <param name="argumentValues">Each argument, in parameter order.</param>
    /// <param name="checksReached">How many of the function's <c>check</c>
    /// clauses the call evaluated: all of them once the body began; the clause
    /// that rejected or threw, and those before it, otherwise; 0 for a call
    /// with no exit.</param>
    /// <param name="bodyEntered">True when every <c>check</c> clause held and
    /// the body began; false for a call with no exit.</param>
    /// <param name="lastLine">The source line of the last body statement the
    /// call began, the one it left from; 0 when the body did not begin, or the
    /// call has no exit.</param>
    /// <param name="exit">How the call left, or null when no exit names it:
    /// the run ended with the call still open, so nothing is known of how far
    /// it got.</param>
    /// <param name="resultValue">The value returned, the rejection, or the
    /// exception; null when <paramref name="exit"/> is.</param>
    /// <param name="pathFrom">The index in the row's
    /// <see cref="VerificationResult.BranchPath"/> of the first branch step
    /// this call recorded, callees' steps included: the path's length when the
    /// call began.</param>
    /// <param name="pathTo">The index just past the last step this call
    /// recorded: the path's length when the call left, or its whole length for
    /// a call no exit names.</param>
    /// <param name="capabilityNames">A contextual function's capabilities, in
    /// declaration order; empty for any other function.</param>
    /// <param name="capabilityValues">The value of each capability the call
    /// ran with: <paramref name="capabilityValues"/>[i] is
    /// <paramref name="capabilityNames"/>[i]'s.</param>
    public CallRecord(
        string function,
        IReadOnlyList<object?> argumentValues,
        int checksReached,
        bool bodyEntered,
        int lastLine,
        Trulic.Runtime.Verification.CallExit? exit,
        object? resultValue,
        int pathFrom,
        int pathTo,
        IReadOnlyList<string>? capabilityNames = null,
        IReadOnlyList<object?>? capabilityValues = null)
    {
        _capabilityNames = capabilityNames ?? System.Array.Empty<string>();
        CapabilityValues = capabilityValues ?? System.Array.Empty<object?>();
        if (_capabilityNames.Count != CapabilityValues.Count)
            throw new System.ArgumentException("Each capability needs one value.", nameof(capabilityValues));
        Function = function;
        ArgumentValues = argumentValues;
        ChecksReached = checksReached;
        BodyEntered = bodyEntered;
        LastLine = lastLine;
        Exit = exit;
        ResultValue = resultValue;
        PathFrom = pathFrom;
        PathTo = pathTo;
    }

    /// <summary>The function called, <c>Module.Function</c>.</summary>
    public string Function { get; }

    /// <summary>Each argument, in parameter order, as the call was given
    /// it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<object?> ArgumentValues { get; }

    /// <summary>Each argument, rendered, in parameter order.</summary>
    public IReadOnlyList<string> Arguments => _arguments ??= RenderArguments();

    /// <summary>The value of each capability the call ran with, in the
    /// order of <see cref="Capabilities"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<object?> CapabilityValues { get; }

    /// <summary>A contextual function's capabilities, in declaration order,
    /// each with the value the call ran with, rendered; empty for any other
    /// function. With <see cref="Arguments"/> they are all the call's
    /// inputs, so a call can be replayed from its record.</summary>
    public IReadOnlyList<CallCapability> Capabilities => _capabilities ??= RenderCapabilities();

    /// <summary>How many of the function's <c>check</c> clauses the call
    /// evaluated: all of them once the body began; the clause that rejected or
    /// threw, and those before it, otherwise; 0 for a call with no
    /// exit.</summary>
    public int ChecksReached { get; }

    /// <summary>True when every <c>check</c> clause held and the body began;
    /// false for a call with no exit.</summary>
    public bool BodyEntered { get; }

    /// <summary>The source line of the last body statement the call began,
    /// the one it left from; 0 when the body did not begin, or the call has no
    /// exit.</summary>
    public int LastLine { get; }

    /// <summary>How the call left, or null when no exit names it: the run
    /// ended with the call still open, so nothing is known of how far it
    /// got.</summary>
    public Trulic.Runtime.Verification.CallExit? Exit { get; }

    /// <summary>The value returned, the rejection, or the exception; null when
    /// <see cref="Exit"/> is.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public object? ResultValue { get; }

    /// <summary>The value returned, the rejection, or the exception's message,
    /// rendered (<see cref="Trulic.Runtime.TrulicRender.Absent"/> for an absent
    /// value); null when <see cref="Exit"/> is.</summary>
    public string? Result => Exit is null ? null : (_result ??= RenderResult());

    /// <summary>The index in the row's
    /// <see cref="VerificationResult.BranchPath"/> of the first branch step
    /// this call recorded, callees' steps included: the path's length when the
    /// call began.</summary>
    public int PathFrom { get; }

    /// <summary>The index just past the last step this call recorded: the
    /// path's length when the call left, or its whole length for a call no
    /// exit names. The call's own outcomes are the steps in
    /// [<see cref="PathFrom"/>, <see cref="PathTo"/>), so a row that calls a
    /// function twice tells each call's path from the other's.</summary>
    public int PathTo { get; }

    private string[] RenderArguments()
    {
        var rendered = new string[ArgumentValues.Count];
        for (var i = 0; i < rendered.Length; i++)
            rendered[i] = Render(ArgumentValues[i]);
        return rendered;
    }

    private CallCapability[] RenderCapabilities()
    {
        var rendered = new CallCapability[_capabilityNames.Count];
        for (var i = 0; i < rendered.Length; i++)
            rendered[i] = new CallCapability(_capabilityNames[i], Render(CapabilityValues[i]));
        return rendered;
    }

    private string RenderResult() =>
        Exit == Trulic.Runtime.Verification.CallExit.Threw && ResultValue is System.Exception thrown
            ? thrown.Message
            : Render(ResultValue);

    private static string Render(object? value) =>
        Trulic.Runtime.TrulicRender.Describe(value) ?? Trulic.Runtime.TrulicRender.Absent;
}

/// <summary>
/// One capability a contextual call ran with (#1281): its name, as the
/// function's <c>using</c> list spells it (<c>Moment</c>, <c>CauseId</c>,
/// <c>Collation</c>), and its value, rendered.
/// </summary>
public sealed record CallCapability(string Name, string Value);

/// <summary>
/// The value-level execution trace captured when a verify entry is re-run on
/// failure (#344): the ordered binding values (the headline "why did this
/// produce that") and the ordered branch path taken. Bindings are
/// self-describing (each carries its source name and rendered value); the
/// branch path carries ids only.
/// </summary>
public sealed record ExecutionTrace(
    IReadOnlyList<BindingValue> Bindings,
    IReadOnlyList<BranchStep> Branches)
{
    /// <summary>An empty trace (no bindings, no branches recorded). Backed by
    /// immutable empty arrays so the shared singleton cannot be mutated via a
    /// cast back to a growable list.</summary>
    public static readonly ExecutionTrace Empty =
        new(System.Array.Empty<BindingValue>(), System.Array.Empty<BranchStep>());

    /// <summary>True when nothing was captured — used to avoid attaching a no-op trace.</summary>
    public bool IsEmpty => Bindings.Count == 0 && Branches.Count == 0;
}
