using System.ComponentModel;

namespace Trulic.Runtime.Internal.Verification;

/// <summary>
/// How one call of an instrumented function left it, as its body-entry
/// record states (#1281).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public enum CallExit
{
    /// <summary>The call returned a value.</summary>
    Returned,

    /// <summary>The call rejected: a <c>check</c> clause, a <c>reject</c>, a
    /// landing or a callee's rejection.</summary>
    Rejected,

    /// <summary>An exception left the call.</summary>
    Threw,
}
