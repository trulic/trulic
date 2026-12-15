using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// Runtime-internal capability token minted exclusively by <see cref="DomainRestorer"/> (#1766).
/// Neither same-assembly nor external host code can construct this token, preventing direct bypass
/// of generated restoration hooks.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class RestorationToken
{
    internal RestorationToken() { }
}
