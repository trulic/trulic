using System;
using System.Collections.Generic;
using Microsoft.Z3;

namespace Trulic.Verification.Smt;

/// <summary>
/// Process-wide serialization of Z3 <see cref="Context"/> construction.
///
/// <para>The bundled Z3 native library performs one-time global initialization
/// (its memory manager and parameter registry) the first time a context is
/// created in the process. When two threads construct a context at the same
/// instant they race that native init and segfault the host (exit 139) with no
/// managed test failure — the crash the release-coordination session tracked
/// across the Verification suite and benchmark smoke (#524). The concurrency is
/// real and intentional: the LSP's SMT worker pool discharges up to
/// <c>Min(8, ProcessorCount-1)</c> modules in parallel, and xUnit runs the
/// verification test collections in parallel, so several
/// <see cref="SmtEncoder"/> / module-VC discharges construct contexts
/// concurrently.</para>
///
/// <para>Independent Z3 contexts are safe to <em>use</em> concurrently once
/// constructed (upstream guarantees per-context thread affinity, not a global
/// solve lock), and global init is never torn down mid-process. Serializing
/// only construction therefore closes the native-init race while leaving
/// concurrent solving — the LSP's deliberate throughput feature — untouched.
/// Every <c>new Context(...)</c> site in the SMT tier routes through here.</para>
/// </summary>
internal static class Z3ContextGate
{
    private static readonly object ConstructionLock = new();

    /// <summary>
    /// Construct a Z3 <see cref="Context"/> under the process-wide construction
    /// lock. The lock is held only for the duration of the native constructor,
    /// so it serializes the one-time global init without gating any subsequent
    /// solving on the returned context.
    /// </summary>
    public static Context Create(Dictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (ConstructionLock)
        {
            return new Context(settings);
        }
    }
}
