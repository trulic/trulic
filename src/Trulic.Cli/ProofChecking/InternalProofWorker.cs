using Trulic.Verification.Smt;

namespace Trulic.Cli.ProofChecking;

internal static class InternalProofWorker
{
    internal const string CheckMode = SmtProofWorker.CheckMode;
    internal const string GenerationMode = SmtProofWorker.GenerationMode;

    public static int? TryRun(string[] arguments) => SmtProofWorker.TryRun(arguments);
}
