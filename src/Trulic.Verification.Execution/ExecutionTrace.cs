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
/// The record of one function call or independent checked-type clause during a
/// verify entry's run (#1281): what the call was given, how far it got, and
/// how it left. A row's records say which functions it ran, in call order, so
/// that the body ran is observed, not inferred from a recorded branch.
/// <para>The record holds text only, never a value of the run: a value can be
/// of a type the run's collectible assembly declares, and a result a caller
/// keeps (the LSP keeps each entry's latest) would keep that assembly loaded
/// (review B3). The run's context renders each value once, when it builds the
/// row's result.</para>
/// </summary>
/// <param name="Function">The outcome owner; see Outcome owners and entry domains in the language reference.</param>
/// <param name="Arguments">Each function argument, rendered, in parameter order; empty for an independent check clause.</param>
/// <param name="Capabilities">A contextual function's capabilities, in
/// declaration order, each with the value the call ran with, rendered; empty
/// for any other function. With <paramref name="Arguments"/> they are all the
/// function call's inputs, so a function call can be replayed from its record.</param>
/// <param name="ChecksReached">How many of the function's <c>check</c>
/// clauses the call evaluated (one for an independent <see cref="CallRecord.CheckClause"/> on exit): all of them once the body began; the clause
/// that rejected or threw, and those before it, otherwise; 0 for a call with
/// no exit.</param>
/// <param name="BodyEntered">True when every <c>check</c> clause held and the
/// body began; false for an independent check or a call with no exit.</param>
/// <param name="LastLine">The source line of the last body statement the call
/// began, the one it left from; 0 when the body did not begin, or the call has
/// no exit.</param>
/// <param name="Exit">How the call left, or null when no exit names it: the
/// run ended with the call still open, so nothing is known of how far it
/// got.</param>
/// <param name="Result">The value returned, the rejection, or the exception's
/// message, rendered (<see cref="Trulic.Runtime.TrulicRender.Absent"/> for an
/// absent value); null when <paramref name="Exit"/> is.</param>
/// <param name="PathFrom">The index in the row's
/// <see cref="VerificationResult.BranchPath"/> of the first branch step this
/// call recorded, callees' steps included: the path's length when the call
/// began.</param>
/// <param name="PathTo">The index just past the last step this call
/// recorded: the path's length when the call left, or its whole length for a
/// call no exit names. The call's own outcomes are the steps in
/// [<paramref name="PathFrom"/>, <paramref name="PathTo"/>), so a row that
/// calls a function twice tells each call's path from the other's.</param>
/// <param name="Parent">The index in the row's
/// <see cref="VerificationResult.Calls"/> of the call that was open when this
/// one began, the call that made it; -1 for a call the row made itself
/// (review B6, B7).</param>
public sealed record CallRecord(
    string Function,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<CallCapability> Capabilities,
    int ChecksReached,
    bool BodyEntered,
    int LastLine,
    Trulic.Runtime.Verification.CallExit? Exit,
    string? Result,
    int PathFrom,
    int PathTo,
    int Parent = -1)
{
    /// <summary>The zero-based independently invoked check clause; null for a sequential function call.</summary>
    public int? CheckClause { get; init; }

    /// <summary>The full CLR type name of the rejected kind, with a rejection union unwrapped; null for other exits.</summary>
    public string? RejectionType { get; init; }
}

/// <summary>
/// The calls a verify row's subject made (review B6): the indices
/// [<paramref name="From"/>, <paramref name="To"/>) of the row's
/// <see cref="VerificationResult.Calls"/>. A function row's span begins with
/// its call of the function and holds the calls that call made; a transition
/// row's holds the calls the transition's guards and updates made, and is
/// empty when they made none. The calls the row's input and expected sides
/// make lie outside it. The row's run records the span; nothing infers it.
/// </summary>
public sealed record CallSpan(int From, int To);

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
