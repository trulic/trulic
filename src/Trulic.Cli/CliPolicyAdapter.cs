using Trulic.Verification;
using Trulic.Cli.ProofChecking;
using PolicyCachedState = Trulic.Cli.CliPolicy.CachedProofState;
using PolicyLoggerFormat = Trulic.Cli.CliPolicy.LoggerFormat;
using PolicyProofArtifactStatus = Trulic.Cli.CliPolicy.ProofArtifactStatus;

namespace Trulic.Cli;

/// <summary>
/// Bridges the CLI's C# vocabulary onto the policy functions compiled from
/// <c>CliPolicy.trulic</c> — the verified single source of truth for the
/// <c>--logger</c> selection decision and the <c>proof status</c> row
/// labels. These methods translate representations only; every decision
/// lives in the Trulic module.
/// </summary>
internal static class CliPolicyAdapter
{
    /// <summary>Raw <c>--logger</c> option value → policy vocabulary.</summary>
    public static PolicyLoggerFormat ToLoggerFormat(string? logger) => logger?.ToLowerInvariant() switch
    {
        null => PolicyLoggerFormat.NoLogger,
        "trx" => PolicyLoggerFormat.Trx,
        "junit" => PolicyLoggerFormat.Junit,
        _ => PolicyLoggerFormat.Unknown,
    };

    /// <summary>
    /// A <c>proof status</c> row's nullable cached state → policy vocabulary
    /// (null means the claim exists in source but was never discharged).
    /// </summary>
    public static PolicyCachedState ToCachedProofState(VerificationState? state) => state switch
    {
        VerificationState.Verified => PolicyCachedState.Verified,
        VerificationState.Failed => PolicyCachedState.Failed,
        VerificationState.Unverified => PolicyCachedState.Unverified,
        VerificationState.Refused => PolicyCachedState.Refused,
        _ => PolicyCachedState.Uncached,
    };

    public static bool ProofArtifactIsChecked(ProofLogGenerationStatus status) =>
        CliPolicy.CliPolicyFunctions.ProofArtifactIsChecked(status switch
        {
            ProofLogGenerationStatus.Generated => PolicyProofArtifactStatus.Generated,
            ProofLogGenerationStatus.GeneratedAndChecked => PolicyProofArtifactStatus.GeneratedAndChecked,
            ProofLogGenerationStatus.ArtifactPathCollision => PolicyProofArtifactStatus.ArtifactPathCollision,
            ProofLogGenerationStatus.GenerationRejected => PolicyProofArtifactStatus.GenerationRejected,
            ProofLogGenerationStatus.ProofRejected => PolicyProofArtifactStatus.ProofRejected,
            ProofLogGenerationStatus.TimedOut => PolicyProofArtifactStatus.TimedOut,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        });

    /// <summary>
    /// The status label rendered for one <c>proof status</c> row. A sampled
    /// claim carries its case count, <c>sampled(200)</c>, as the doc badge does.
    /// </summary>
    public static string StatusLabelOf(ProofStatus.StatusRow row)
    {
        var label = CliPolicy.CliPolicyFunctions.ProofStatusLabel(
            row.IsStale,
            taintedByExtern: row.Reason == VerificationFailureReason.ExternTaint,
            sampled: row.SampledCases is not null,
            state: ToCachedProofState(row.State));
        return label == "sampled" ? $"sampled({row.SampledCases})" : label;
    }
}
