using Trulic.Cli.ProofChecking;
using Trulic.Verification;
using PolicyInvalidationKind = Trulic.Cli.CheckPolicy.CheckInvalidationKind;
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

    public static CheckInvalidationKind FromPolicyInvalidation(PolicyInvalidationKind kind) => kind switch
    {
        PolicyInvalidationKind.Variants.Reused => CheckInvalidationKind.Reused,
        PolicyInvalidationKind.Variants.ChangedLogicHash => CheckInvalidationKind.ChangedLogicHash,
        PolicyInvalidationKind.Variants.EditedExample => CheckInvalidationKind.EditedExample,
        PolicyInvalidationKind.Variants.ChangedSettings => CheckInvalidationKind.ChangedSettings,
        PolicyInvalidationKind.Variants.NewToolchain => CheckInvalidationKind.NewToolchain,
        PolicyInvalidationKind.Variants.MissingResult => CheckInvalidationKind.MissingResult,
        PolicyInvalidationKind.Variants.ForcedFresh => CheckInvalidationKind.ForcedFresh,
        PolicyInvalidationKind.Variants.Unknown => CheckInvalidationKind.Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static PolicyInvalidationKind ToPolicyInvalidation(CheckInvalidationKind kind) => kind switch
    {
        CheckInvalidationKind.Reused => PolicyInvalidationKind.Reused,
        CheckInvalidationKind.ChangedLogicHash => PolicyInvalidationKind.ChangedLogicHash,
        CheckInvalidationKind.EditedExample => PolicyInvalidationKind.EditedExample,
        CheckInvalidationKind.ChangedSettings => PolicyInvalidationKind.ChangedSettings,
        CheckInvalidationKind.NewToolchain => PolicyInvalidationKind.NewToolchain,
        CheckInvalidationKind.MissingResult => PolicyInvalidationKind.MissingResult,
        CheckInvalidationKind.ForcedFresh => PolicyInvalidationKind.ForcedFresh,
        CheckInvalidationKind.Unknown => PolicyInvalidationKind.Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static bool MustWiden(SnapshotTrustKind trust) =>
        CheckPolicy.CheckPolicyFunctions.MustWiden(ToPolicyTrust(trust));

    public static string WideningReason(SnapshotTrustKind trust) =>
        CheckPolicy.CheckPolicyFunctions.WideningReason(ToPolicyTrust(trust));

    public static CheckInvalidationKind ClassifyGlobalInvalidation(SnapshotTrustKind trust, bool forceFresh) =>
        FromPolicyInvalidation(CheckPolicy.CheckPolicyFunctions.ClassifyGlobalInvalidation(ToPolicyTrust(trust), forceFresh));

    public static CheckInvalidationKind ClassifyEntryInvalidation(
        bool hasPriorEntry,
        bool hasPriorTargetHash,
        bool targetHashChanged,
        bool dependencyLogicHashChanged,
        bool rowOwnHashChanged,
        bool referencedExampleChanged,
        bool blockRenamed,
        bool priorDetailMissing) =>
        FromPolicyInvalidation(CheckPolicy.CheckPolicyFunctions.ClassifyEntryInvalidation(
            hasPriorEntry, hasPriorTargetHash, targetHashChanged, dependencyLogicHashChanged, rowOwnHashChanged, referencedExampleChanged, blockRenamed, priorDetailMissing));

    public static string InvalidationReasonText(CheckInvalidationKind kind) =>
        CheckPolicy.CheckPolicyFunctions.InvalidationReasonText(ToPolicyInvalidation(kind));

    public static CheckTrustPolicy TrustPolicy { get; } = new(
        MustWiden,
        WideningReason,
        ClassifyGlobalInvalidation,
        ClassifyEntryInvalidation,
        InvalidationReasonText);
}
