using System.ComponentModel;

namespace Trulic.Runtime.Internal.Verification;

/// <summary>
/// Runtime-internal capability token minted exclusively by the Trulic verification runtime (#1762, #1765).
/// Prevents same-assembly and external production host code from invoking verification-only examples or builders.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class VerificationToken
{
    internal VerificationToken() { }
}
