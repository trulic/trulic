using System;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Canonical capability default values observed during verification
/// (ADR-0002 "Capability defaults — centralized"). They live in
/// <c>Trulic.Compiler</c> (netstandard2.0, no pinned ABI) so the single
/// source of truth is reachable from both the source generator — through
/// <see cref="LogicHasher"/>, which folds them into a <c>contextual</c>
/// function's Logic Hash — and the verification runtime, whose
/// <c>Trulic.Verification.CapabilityDefaults</c> forwards to these. A change
/// to any default must invalidate cached results that observed it (#207),
/// which only holds if every consumer reads identical values.
/// </summary>
public static class CanonicalCapabilityDefaults
{
    /// <summary>The default <c>Moment</c> observed by <c>contextual</c> verifies.</summary>
    public static readonly DateTimeOffset Moment =
        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The default <c>CauseId</c> observed by <c>contextual</c> verifies.</summary>
    public static readonly Guid CauseId =
        new Guid("00000000-0000-0000-0000-000000000001");

    /// <summary>Default seed for stochastic operations.</summary>
    public const ulong Seed = 0xC0DE_DEAD_BEEF_F00DUL;
}
