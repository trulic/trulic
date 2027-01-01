using Trulic.Verification.Smt;

namespace Trulic.Cli.ProofChecking;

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
        return new(ProofCheckingFunctions.CheckResult(completion));
    }
}
