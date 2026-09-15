using System.Text;
using Microsoft.Z3;
using Trulic.Verification.Smt;

namespace Trulic.Cli.ProofChecking;

internal static class InternalProofCheckWorker
{
    internal const string Mode = "--trulic-internal-proof-check-worker";

    public static int? TryRun(string[] arguments)
    {
        if (arguments.Length == 0 || arguments[0] != Mode)
            return null;

        if (arguments.Length != 4)
            return 2;

        Global.SetParameter("solver.proof.check", "true");
        using var context = Z3ContextGate.Create([]);
        using var solver = SolverBounds.NewSolver(context);
        solver.FromFile(arguments[1]);
        File.WriteAllText(arguments[2], arguments[3], new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return 0;
    }
}
