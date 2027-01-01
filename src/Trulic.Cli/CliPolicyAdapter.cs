using Trulic.Cli.BuildPolicy;
using Trulic.Cli.ProofChecking;
using Trulic.Compiler.Config;
using PolicyProofArtifactStatus = Trulic.Cli.CliPolicy.ProofArtifactStatus;

namespace Trulic.Cli;

internal static class CliPolicyAdapter
{
    internal static FailOn FailureRules(TrulicProjectConfig? config)
    {
        var names = config?.Verify?.FailOn ?? VerifyConfig.DefaultFailOn;
        return new(Failed: names.Contains("failed"), Unverified: names.Contains("unverified"),
            Refused: names.Contains("refused"), Sampled: names.Contains("sampled"));
    }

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
