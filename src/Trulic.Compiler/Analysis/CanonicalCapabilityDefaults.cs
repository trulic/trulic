using System;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Canonical capability values the verification runtime freezes per verify row
/// (ADR-0002 "Capability defaults — centralized"): <c>ctx.Now</c> /
/// <c>ctx.CauseId</c> resolve to these when a row does not supply them, and the
/// conjecture sampler seeds from <see cref="Seed"/>. They live in
/// <c>Trulic.Compiler</c> (netstandard2.0, no pinned ABI) so the single source
/// of truth is reachable from the verification runtime, whose
/// <c>Trulic.Verification.CapabilityDefaults</c> forwards to these.
/// <para>
/// These are <b>verification</b> constants only. Codegen no longer injects
/// capability defaults into generated host code (ADR-0011), and the Logic Hash
/// no longer folds them — it is purely source-derived.
/// </para>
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
