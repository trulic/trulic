using Trulic.Cli.ProofChecking;
using Trulic.Verification;
using PolicyProofArtifactStatus = Trulic.Cli.CliPolicy.ProofArtifactStatus;
using PolicySnapshotTrust = Trulic.Cli.CheckPolicy.SnapshotTrust;

namespace Trulic.Cli;

internal static class CliPolicyAdapter
{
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

    public static PolicySnapshotTrust ToPolicyTrust(SnapshotTrustKind trust) => trust switch
    {
        SnapshotTrustKind.Trusted => PolicySnapshotTrust.Trusted,
        SnapshotTrustKind.Missing => PolicySnapshotTrust.Missing,
        SnapshotTrustKind.Corrupt => PolicySnapshotTrust.Corrupt,
        SnapshotTrustKind.PartialCoverage => PolicySnapshotTrust.PartialCoverage,
        SnapshotTrustKind.ToolchainChanged => PolicySnapshotTrust.ToolchainChanged,
        SnapshotTrustKind.GlobalizationChanged => PolicySnapshotTrust.GlobalizationChanged,
        SnapshotTrustKind.ConfigChanged => PolicySnapshotTrust.ConfigChanged,
        SnapshotTrustKind.ExternImplChanged => PolicySnapshotTrust.ExternImplChanged,
        SnapshotTrustKind.StructureUncertain => PolicySnapshotTrust.StructureUncertain,
        _ => throw new ArgumentOutOfRangeException(nameof(trust), trust, null),
    };

    public static bool MustWiden(SnapshotTrustKind trust) =>
        CheckPolicy.CheckPolicyFunctions.MustWiden(ToPolicyTrust(trust));

    public static string WideningReason(SnapshotTrustKind trust) =>
        CheckPolicy.CheckPolicyFunctions.WideningReason(ToPolicyTrust(trust));

    public static CheckTrustPolicy TrustPolicy { get; } = new(MustWiden, WideningReason);
}
