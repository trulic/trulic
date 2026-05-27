using System.Collections.Generic;

namespace Trulic.Verification;

/// <summary>
/// Outcome states produced by the unified verification runtime
/// (ADR-0002). The four-state model is locked from #200's grilling.
/// </summary>
public enum VerificationState
{
    /// <summary>Runner executed and assertion held.</summary>
    Verified,

    /// <summary>Runner executed and assertion did not hold.</summary>
    Failed,

    /// <summary>
    /// Runner timeout, runtime defect inside an assertion body, or
    /// undischargeable proof.
    /// </summary>
    Unverified,

    /// <summary>
    /// Encoder or runner deliberately declined (e.g. Decimal rounding
    /// refusal, raw-<c>String</c> conjecture refusal).
    /// </summary>
    Refused,
}

/// <summary>
/// The runtime's result record per executed verification entry. One
/// record per <c>verify</c> assertion (and, when #200 lands, per
/// <c>proof</c> / <c>conjecture</c> claim). Severity rendering happens
/// at diagnostic emission, not here.
/// </summary>
/// <param name="EntryName">Manifest entry name (function or transition + block label).</param>
/// <param name="SourceFile">Path to the <c>.trulic</c> source file.</param>
/// <param name="Line">Source line of the verify block / assertion.</param>
/// <param name="Column">Source column of the verify block / assertion.</param>
/// <param name="State">Four-state outcome.</param>
/// <param name="Message">Optional human-readable detail (failure reason, refusal cause, etc.).</param>
/// <param name="Actual">Actual value rendered for <c>failed</c> outcomes; null otherwise.</param>
/// <param name="Expected">Expected value rendered for <c>failed</c> outcomes; null otherwise.</param>
/// <param name="TraceHashes">
/// xxHash64 trace hashes recorded during execution (#42). Empty for non-traced runs.
/// Used by the <c>InsufficientHappyPathDistinctTraces</c> analyzer when aggregating
/// across the verify-block siblings sharing the same target function.
/// </param>
public sealed record VerificationResult(
    string EntryName,
    string SourceFile,
    int Line,
    int Column,
    VerificationState State,
    string? Message = null,
    string? Actual = null,
    string? Expected = null,
    IReadOnlyList<ulong>? TraceHashes = null);
