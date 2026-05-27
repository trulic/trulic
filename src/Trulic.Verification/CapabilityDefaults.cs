using System;

namespace Trulic.Verification;

/// <summary>
/// Single source of truth for capability defaults observed during
/// verification (per ADR-0002 "Capability defaults — centralized").
/// Any code path that needs a default <c>Moment</c>, <c>CauseId</c>, or
/// <c>Seed</c> reads from here.
/// </summary>
public static class CapabilityDefaults
{
    /// <summary>
    /// The default <c>Moment</c> observed by <c>contextual</c> verifies.
    /// Fixed timestamp so verification outcomes are deterministic across
    /// runs and machines. Uses <see cref="DateTimeOffset"/> to match
    /// how Trulic's <c>DateTime</c> type is emitted as C#.
    /// </summary>
    public static DateTimeOffset Moment { get; } =
        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The default <c>CauseId</c> observed by <c>contextual</c> verifies.
    /// Fixed GUID; nil-GUID-derived so the value is recognisable in diagnostics.
    /// </summary>
    public static Guid CauseId { get; } =
        new Guid("00000000-0000-0000-0000-000000000001");

    /// <summary>
    /// Default seed for stochastic operations. The runtime overrides
    /// this per entry by deriving from <c>{logicHash, trulicVersion}</c>
    /// once #207's cache lands; until then, this constant is used.
    /// </summary>
    public const ulong Seed = 0xC0DE_DEAD_BEEF_F00DUL;
}
