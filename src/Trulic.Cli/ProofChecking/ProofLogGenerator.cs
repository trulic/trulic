using Trulic.Cli.CliPolicy;

namespace Trulic.Cli.ProofChecking;

internal sealed record ProofLogGenerationResult(
    ProofArtifactStatus Status,
    string? ProofLogPath = null,
    long ProofLogBytes = 0);

internal sealed class ProofLogGenerator(IProofWorkerProcessFactory processFactory)
{
    public async Task<ProofLogGenerationResult> GenerateAsync(
        string queryPath,
        string proofLogPath,
        CancellationToken deadlineToken,
        CancellationToken cancellationToken)
    {
        var fullProofLogPath = Path.GetFullPath(proofLogPath);
        var keepArtifact = false;
        try
        {
            using var reservation = new FileStream(fullProofLogPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }
        catch (IOException) when (File.Exists(fullProofLogPath))
        {
            return new(ProofArtifactStatus.ArtifactPathCollision);
        }

        try
        {
            var completion = await ProofWorkerCompletion.RunAsync(
                (completionPath, completionToken) => processFactory.StartGeneration(
                    new(Path.GetFullPath(queryPath), fullProofLogPath, completionPath, completionToken)),
                deadlineToken,
                cancellationToken).ConfigureAwait(false);

            var bytes = completion == ProofWorkerCompletionStatus.Completed && File.Exists(fullProofLogPath)
                ? new FileInfo(fullProofLogPath).Length : 0;
            var status = ProofCheckingFunctions.Generation(completion, bytes > 0);
            keepArtifact = status == ProofArtifactStatus.Generated;
            return keepArtifact ? new(status, fullProofLogPath, bytes) : new(status);
        }
        finally
        {
            if (!keepArtifact && File.Exists(fullProofLogPath))
                File.Delete(fullProofLogPath);
        }
    }

    public async Task<ProofLogGenerationResult> GenerateAndCheckAsync(
        string queryPath,
        string proofLogPath,
        CancellationToken deadlineToken,
        CancellationToken cancellationToken)
    {
        var generated = await GenerateAsync(
            queryPath,
            proofLogPath,
            deadlineToken,
            cancellationToken).ConfigureAwait(false);
        if (generated.Status != ProofArtifactStatus.Generated)
            return generated;

        var checkedSuccessfully = false;
        try
        {
            var checkedProof = await new ProofLogChecker(processFactory).CheckAsync(
                queryPath,
                generated.ProofLogPath!,
                deadlineToken,
                cancellationToken).ConfigureAwait(false);
            var status = ProofCheckingFunctions.AfterCheck(checkedProof.Status);
            checkedSuccessfully = CliPolicyFunctions.ProofArtifactIsChecked(status);
            return checkedSuccessfully ? generated with { Status = status } : new(status);
        }
        finally
        {
            if (!checkedSuccessfully && File.Exists(generated.ProofLogPath))
                File.Delete(generated.ProofLogPath);
        }
    }
}
