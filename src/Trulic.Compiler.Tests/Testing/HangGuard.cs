using System;

namespace Trulic.Testing;

/// <summary>
/// Bounds for waits on progress that a correct component always makes. Such
/// a wait passes as soon as the step happens, so a bound never decides a
/// pass; it only turns a hang into a red test. The bounds are long because a
/// loaded test host can hold a queued thread-pool item for over a minute.
/// </summary>
/// <remarks>
/// A window that must stay quiet (assert that something did NOT happen) is a
/// different wait and keeps its own short delay. This file is
/// <c>Compile</c>-linked into each test project that uses it, as
/// <c>GoldenFile</c> is.
/// </remarks>
internal static class HangGuard
{
    /// <summary>The bound on a test's wait for a step of the component under test.</summary>
    internal static readonly TimeSpan Bound = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long a gated fake holds before it gives up. It outlasts
    /// <see cref="Bound"/>, so a stalled component fails the test's own wait
    /// before the fake can end the hold and complete the stalled step. A red
    /// run of an SMT worker-kill test can leave a <c>dotnet Trulic.Verification.dll</c>
    /// worker alive for up to this long, holding the test bin, so rebuild after it exits.
    /// </summary>
    internal static readonly TimeSpan GateBound = Bound * 2;
}
