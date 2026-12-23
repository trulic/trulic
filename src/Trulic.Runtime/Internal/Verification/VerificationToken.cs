using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Trulic.Runtime.Internal.Verification;

/// <summary>
/// Runtime-internal capability token minted exclusively by the Trulic verification runtime (#1762, #1765).
/// Prevents same-assembly and external production host code from invoking verification-only examples or builders.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class VerificationToken
{
    private Dictionary<string, object?>? _examples;

    internal VerificationToken() { }

    /// <summary>Each execution has its own token, so a row records its example checks even when it runs alone.</summary>
    public T Example<T>(string name, Func<T> build)
    {
        if (build is null) throw new ArgumentNullException(nameof(build));
        _examples ??= new(StringComparer.Ordinal);
        if (_examples.TryGetValue(name, out var cached))
            return (T)cached!;
        var value = build();
        _examples.Add(name, value);
        return value;
    }
}
