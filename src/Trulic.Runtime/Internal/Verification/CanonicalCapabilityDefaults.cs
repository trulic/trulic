using System;
using System.ComponentModel;

namespace Trulic.Runtime.Internal.Verification;

/// <summary>
/// Canonical capability values the verification runtime freezes per verify row
/// (ADR-0002 "Capability defaults — centralized"): <c>ctx.Now</c> /
/// <c>ctx.CauseId</c> resolve to these when a row does not supply them, and the
/// sampler seeds from <see cref="Seed"/>. They live in
/// <c>Trulic.Runtime</c> (netstandard2.0, Roslyn-free) so the single source of
/// truth reaches the verification runtime without dragging the compiler
/// (ADR-0023); <c>Trulic.Verification.CapabilityDefaults</c> forwards to them.
/// <para>
/// These are <b>verification</b> constants only. Codegen does not inject
/// capability defaults into generated host code (ADR-0011), and the Logic Hash
/// does not fold them — it is purely source-derived.
/// </para>
/// <para>
/// The values are pinned exactly by
/// <c>Trulic.Compiler.Tests.Runtime.CanonicalCapabilityDefaultsTests</c>. A
/// changed value changes a shipped verification outcome.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class CanonicalCapabilityDefaults
{
    /// <summary>The default <c>Moment</c> observed by <c>contextual</c> verifies.</summary>
    public static readonly DateTimeOffset Moment =
        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The default <c>CauseId</c> observed by <c>contextual</c> verifies.</summary>
    public static readonly Guid CauseId =
        new Guid("00000000-0000-0000-0000-000000000001");

    /// <summary>The ordinal default for a contextual <c>Collation</c>.</summary>
    public static readonly Collation Collation = Collation.Ordinal;

    /// <summary>Default seed for stochastic operations.</summary>
    public const ulong Seed = 0xC0DE_DEAD_BEEF_F00DUL;
}
