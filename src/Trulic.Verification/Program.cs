using Trulic.Verification.Smt;

if (SmtWorkerProtocol.TryRun(args, out var exitCode))
    return exitCode;

if (SmtProofWorker.TryRun(args) is { } proofExitCode)
    return proofExitCode;

return 2;
