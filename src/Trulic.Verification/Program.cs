using Trulic.Verification.Smt;

if (SmtWorkerProtocol.TryRun(args, out var exitCode))
    return exitCode;

return 2;
