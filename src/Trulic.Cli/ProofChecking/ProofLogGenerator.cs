namespace Trulic.Cli.ProofChecking;

internal enum ProofLogGenerationStatus
{
    Generated,
    GeneratedAndChecked,
    ArtifactPathCollision,
    GenerationRejected,
    ProofRejected,
    TimedOut
}

internal sealed record ProofLogGenerationResult(
    ProofLogGenerationStatus Status,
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
            return new(ProofLogGenerationStatus.ArtifactPathCollision);
        }

        try
        {
            var completion = await ProofWorkerCompletion.RunAsync(
                (completionPath, completionToken) => processFactory.StartGeneration(
                    new(Path.GetFullPath(queryPath), fullProofLogPath, completionPath, completionToken)),
                deadlineToken,
                cancellationToken).ConfigureAwait(false);

            if (completion == ProofWorkerCompletionStatus.TimedOut)
                return new(ProofLogGenerationStatus.TimedOut);

            if (completion != ProofWorkerCompletionStatus.Completed
                || !File.Exists(fullProofLogPath)
                || new FileInfo(fullProofLogPath).Length == 0)
                return new(ProofLogGenerationStatus.GenerationRejected);

            keepArtifact = true;
            return new(
                ProofLogGenerationStatus.Generated,
                fullProofLogPath,
                new FileInfo(fullProofLogPath).Length);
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
        if (generated.Status != ProofLogGenerationStatus.Generated)
            return generated;

        var checkedSuccessfully = false;
        try
        {
            var checkedProof = await new ProofLogChecker(processFactory).CheckAsync(
                queryPath,
                generated.ProofLogPath!,
                deadlineToken,
                cancellationToken).ConfigureAwait(false);
            if (checkedProof.Status == ProofLogCheckStatus.Checked)
            {
                checkedSuccessfully = true;
                return generated with { Status = ProofLogGenerationStatus.GeneratedAndChecked };
            }

            return new(checkedProof.Status == ProofLogCheckStatus.TimedOut
                ? ProofLogGenerationStatus.TimedOut
                : ProofLogGenerationStatus.ProofRejected);
        }
        finally
        {
            if (!checkedSuccessfully && File.Exists(generated.ProofLogPath))
                File.Delete(generated.ProofLogPath);
        }
    }
}
