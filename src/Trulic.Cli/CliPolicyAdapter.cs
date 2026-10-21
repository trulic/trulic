using Trulic.Cli.ProofChecking;
using PolicyProofArtifactStatus = Trulic.Cli.CliPolicy.ProofArtifactStatus;

namespace Trulic.Cli;

/// <summary>
/// Bridges the CLI's C# vocabulary onto the policy functions compiled from
/// <c>CliPolicy.trulic</c>. These methods translate representations only;
/// every decision lives in the Trulic module.
/// </summary>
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
}
