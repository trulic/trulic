using System;
using Canonical = Trulic.Runtime.Verification.CanonicalCapabilityDefaults;

namespace Trulic.Verification;

/// <summary>
/// Single source of truth for capability defaults observed during
/// verification (per ADR-0002 "Capability defaults — centralized").
/// The canonical values live in <c>Trulic.Runtime</c>, which is
/// Roslyn-free, so a consumer of the values does not pay for the compiler
/// (ADR-0023); this type forwards to them so the runtime-facing API is
/// unchanged.
/// </summary>
public static class CapabilityDefaults
{
    /// <summary>The default <c>Moment</c> observed by <c>contextual</c> verifies.</summary>
    public static DateTimeOffset Moment => Canonical.Moment;

    /// <summary>The default <c>CauseId</c> observed by <c>contextual</c> verifies.</summary>
    public static Guid CauseId => Canonical.CauseId;

    /// <summary>The default <c>Collation</c> observed by contextual verifies.</summary>
    public static Trulic.Runtime.Collation Collation => Canonical.Collation;

    /// <summary>
    /// Default seed for stochastic operations. The conjecture sampler
    /// overrides this per block by deriving from <c>{logicHash, trulicVersion}</c>
    /// (#207); this constant is the fallback when no per-block seed applies.
    /// </summary>
    public const ulong Seed = Canonical.Seed;
}
