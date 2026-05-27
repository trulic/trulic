using System.Threading;

namespace Trulic.Runtime.Verification;

/// <summary>
/// AsyncLocal-backed ambient context used by branch instrumentation in
/// emitted Trulic function bodies (#42). Emitted code reads
/// <see cref="Current"/> at every branch site and calls
/// <see cref="RecordBranch"/> when set, no-op when null — so production
/// callers (no verification in flight) pay only an AsyncLocal indirection
/// plus a null check.
/// <para>
/// The manifest's <c>Run</c> delegate sets the current context at the
/// start of a verification execution and clears it in a <c>finally</c>;
/// the executor passes its capturing context through this slot.
/// </para>
/// </summary>
public static class VerificationContext
{
    private static readonly AsyncLocal<IVerificationRunContext?> _current = new();

    /// <summary>
    /// The active <see cref="IVerificationRunContext"/>, or <c>null</c>
    /// when no verification is in flight on this async flow.
    /// </summary>
    public static IVerificationRunContext? Current => _current.Value;

    /// <summary>
    /// Sets the active context for the current async flow. The manifest's
    /// <c>Run</c> delegate calls this with the executor-supplied context
    /// before invoking the function under test, and clears it with
    /// <c>null</c> in a <c>finally</c> block afterwards.
    /// </summary>
    public static void SetCurrent(IVerificationRunContext? context) =>
        _current.Value = context;

    /// <summary>
    /// Records a branch visit when a verification is in flight; no-op
    /// otherwise. Called by emitted function code at every branch site
    /// enumerated by <c>BranchSites</c>.
    /// </summary>
    public static void RecordBranch(int branchId, int outcomeId) =>
        _current.Value?.RecordBranch(branchId, outcomeId);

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
        _current.Value?.RecordBranch(branchId, outcomeId);
        return value;
    }
}
