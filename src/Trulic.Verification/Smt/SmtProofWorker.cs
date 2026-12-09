using System.IO;
using System.Text;
using Microsoft.Z3;

namespace Trulic.Verification.Smt;

/// <summary>
/// Out-of-process Z3 proof-check and proof-generation worker entry points.
/// Shared between the <c>Trulic.Verification</c> worker host and <c>Trulic.Cli</c>
/// so all direct <c>Microsoft.Z3</c> invocation stays inside <c>Trulic.Verification</c>.
/// </summary>
public static class SmtProofWorker
{
    public const string CheckMode = "--trulic-internal-proof-check-worker";
    public const string GenerationMode = "--trulic-internal-proof-generation-worker";

    public static int? TryRun(string[] arguments)
    {
        if (arguments.Length == 0)
            return null;

        if (arguments[0] == CheckMode)
            return arguments.Length == 4 ? Check(arguments) : 2;

        if (arguments[0] == GenerationMode)
            return arguments.Length == 5 ? Generate(arguments) : 2;

        return null;
    }

    private static int Check(string[] arguments)
    {
        Global.SetParameter("solver.proof.check", "true");
        using var context = new Context();
        using var solver = SolverBounds.NewNativeWorkerSolver(
            context, SolverBounds.EffectiveRlimit(), SolverBounds.BackstopTimeoutMs);
        solver.FromFile(arguments[1]);
        File.WriteAllText(arguments[2], arguments[3], new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return 0;
    }

    private static int Generate(string[] arguments)
    {
        var proofLogPath = Path.GetFullPath(arguments[2]);
        Global.SetParameter("sat.euf", "true");
        Global.SetParameter("tactic.default_tactic", "smt");
        Global.SetParameter("solver.proof.log", proofLogPath);
        Global.SetParameter("solver.proof.check", "false");

        Status status;
        using (var context = new Context())
        using (var solver = SolverBounds.NewNativeWorkerSolver(
            context, SolverBounds.EffectiveRlimit(), SolverBounds.BackstopTimeoutMs))
        {
            solver.FromFile(arguments[1]);
            status = solver.Check();
        }

        if (status != Status.UNSATISFIABLE || !File.Exists(proofLogPath) || new FileInfo(proofLogPath).Length == 0)
            return 3;

        File.WriteAllText(arguments[3], arguments[4], new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return 0;
    }
}
