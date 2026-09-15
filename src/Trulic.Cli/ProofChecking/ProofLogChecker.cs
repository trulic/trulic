using Trulic.Verification.Smt;

namespace Trulic.Cli.ProofChecking;

internal enum ProofLogCheckStatus
{
    Checked,
    InspectionRejected,
    CheckerRejected,
    TimedOut
}

internal sealed record ProofLogCheckResult(ProofLogCheckStatus Status);

internal sealed class ProofLogChecker(IProofWorkerProcessFactory processFactory)
{
    public async Task<ProofLogCheckResult> CheckAsync(
        string queryPath,
        string proofLogPath,
        CancellationToken deadlineToken,
        CancellationToken cancellationToken)
    {
        var inspection = ProofLogInspector.Inspect(queryPath, proofLogPath);
        if (inspection.Failure != ProofLogInspectionFailure.None)
            return new(ProofLogCheckStatus.InspectionRejected);

        var completion = await ProofWorkerCompletion.RunAsync(
            (completionPath, completionToken) => processFactory.StartCheck(
                new(proofLogPath, completionPath, completionToken)),
            deadlineToken,
            cancellationToken).ConfigureAwait(false);
        return completion switch
        {
            ProofWorkerCompletionStatus.Completed => new(ProofLogCheckStatus.Checked),
            ProofWorkerCompletionStatus.TimedOut => new(ProofLogCheckStatus.TimedOut),
            _ => new(ProofLogCheckStatus.CheckerRejected)
        };
    }
}
