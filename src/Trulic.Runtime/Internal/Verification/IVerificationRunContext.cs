using System;
using System.Threading;
using System.ComponentModel;

namespace Trulic.Runtime.Internal.Verification;

/// <summary>
/// The contract the unified verification runtime supplies to each
/// manifest <c>Run</c> delegate. Lives in <c>Trulic.Runtime</c>
/// (netstandard2.0) so emitted manifest code in adopter assemblies can
/// reference it without a transitive dependency on <c>Trulic.Verification</c>
/// or Z3.
/// <para>
/// The runtime implements this interface privately, captures the calls
/// into a <c>VerificationResult</c>, and reports diagnostics. Manifest
/// delegates are written against this surface only.
/// </para>
/// <para>
/// See ADR-0002 (unified verification runtime) for the architecture and
/// the four-state result model.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVerificationRunContext
{
    /// <summary>
    /// Capability default for the <c>Moment</c> input. Returns
    /// <see cref="DateTimeOffset"/> to align with how Trulic's
    /// <c>Instant</c> type is emitted as C# (see the type-coercion
    /// rules in <c>CommonEmitter</c>).
    /// </summary>
    DateTimeOffset Now { get; }

    /// <summary>Capability default for the <c>CauseId</c> input.</summary>
    Guid CauseId { get; }

    /// <summary>Capability default for the <c>Collation</c> input.</summary>
    Collation Collation { get; }

    /// <summary>
    /// Deterministic seed for any stochastic operation (e.g.
    /// forall-claim sampling in #200). Derived from the claim's
    /// cache key per ADR-0002.
    /// </summary>
    ulong Seed { get; }

    /// <summary>
    /// Cancellation propagated by the runtime (SMT timeout in #200, LSP
    /// stale-keystroke cancellation in #276).
    /// </summary>
    CancellationToken CancellationToken { get; }

    /// <summary>Reports the assertion held (state: <c>verified</c>).</summary>
    void Pass();

    /// <summary>
    /// Reports the assertion did not hold (state: <c>failed</c>). The
    /// runtime formats <paramref name="actual"/> and <paramref name="expected"/>
    /// for diagnostics; <paramref name="message"/> is an optional caller
    /// label, typically the verify block's title.
    /// </summary>
    void Fail(string actual, string expected, string? message = null);

    /// <summary>
    /// Reports an unverified outcome (state: <c>unverified</c>) — runtime
    /// timeout, encoder defect, or an undischargeable forall claim.
    /// </summary>
    void Unverified(string reason);

    /// <summary>
    /// Reports a refused outcome (state: <c>refused</c>) — the runtime or
    /// encoder deliberately declined (e.g. Decimal rounding refusal in
    /// #268, raw-<c>String</c> sampling refusal in #200).
    /// </summary>
    void Refused(string reason);

    /// <summary>
    /// Records a branch-site visit for execution-trace fingerprinting
    /// (#42). The runtime collects the sequence of
    /// (<paramref name="branchId"/>, <paramref name="outcomeId"/>) pairs
    /// per verify execution and hashes them into a 64-bit trace identifier
    /// on its result; source coverage and the outcome obligation (TRULIC3005)
    /// read the pairs themselves (<c>BranchPath</c>).
    /// <para>
    /// Branch IDs are assigned by AST traversal order in the source
    /// generator, are stable across rebuilds for the same source, and
    /// are zero-based per function. Outcome IDs encode which path was
    /// taken at the branch site (e.g. 0/1 for <c>if</c> taken/not-taken,
    /// arm index for <c>match</c>, 0/1 for <c>&amp;&amp;</c>/<c>||</c>
    /// short-circuit outcome).
    /// </para>
    /// </summary>
    void RecordBranch(int branchId, int outcomeId);

    /// <summary>
    /// Whether this run is capturing a value-level execution trace (#344).
    /// <para>
    /// False on normal verify runs: emitted <c>RecordBinding</c> instrumentation
    /// reads this through <c>VerificationContext</c> and skips formatting the
    /// binding value entirely, so the hot path pays nothing. True only during an
    /// on-failure re-run of a single entry, where the runtime wants the branch
    /// path and binding values to explain the failure.
    /// </para>
    /// </summary>
    bool CapturesBindings { get; }

    /// <summary>
    /// Records a <c>let</c>/parameter binding's rendered value for the
    /// value-level execution trace (#344). Only invoked when
    /// <see cref="CapturesBindings"/> is true.
    /// <para>
    /// <paramref name="bindingId"/> is assigned in AST order; <paramref name="name"/>
    /// is the source binding name; <paramref name="renderedValue"/> is the value
    /// formatted at capture time. <paramref name="pii"/> is true when the binding
    /// carries an <c>@PII</c> tag — an awareness annotation only; verify inputs
    /// are synthetic, so the value is still rendered in clear.
    /// </para>
    /// </summary>
    void RecordBinding(int bindingId, string name, string renderedValue, bool pii);

    /// <summary>
    /// Records that a call of an instrumented function began (#1281): the
    /// function (<c>Module.Function</c>), how many <c>check</c> clauses it
    /// has, its arguments in parameter order, and, for a contextual function,
    /// the capabilities it runs with in declaration order:
    /// <paramref name="capabilityNames"/>[i] (<c>Moment</c>, <c>CauseId</c>,
    /// <c>Collation</c>) names <paramref name="capabilities"/>[i]. Both are
    /// empty for any other function. Returns the handle
    /// <see cref="ExitCall"/> names the call by.
    /// </summary>
    int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities);

    /// <summary>
    /// Records how call <paramref name="call"/> left (#1281).
    /// <paramref name="stage"/> is the index of the <c>check</c> clause the
    /// call was at, or the clause count once the body began;
    /// <paramref name="line"/> is the source line of the last body statement
    /// the call began, or 0. <paramref name="value"/> is the value returned,
    /// the rejection, or the exception.
    /// </summary>
    void ExitCall(int call, int stage, int line, CallExit exit, object? value);
}

/// <summary>Receives the actual deliveries of one flow history, in execution order.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVerificationFlowRecorder
{
    /// <summary>Records the route before the row reports its verdict.</summary>
    void RecordFlow(string trace);

    /// <summary>Records one selected recipient, with its display key.</summary>
    void RecordDelivery(string sender, string message, string recipient, string key);
}
