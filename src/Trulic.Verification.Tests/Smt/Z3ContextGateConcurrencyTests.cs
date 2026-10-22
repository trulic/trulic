using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Regression guard for #524: the CI flake where parallel SMT discharges raced
/// Z3's one-time native global init and segfaulted the host (exit 139) with no
/// managed failure. This drives many <see cref="ProofDischargeEngine.Discharge"/>
/// calls concurrently — the exact shape of the LSP worker pool and xUnit's
/// parallel collections — each constructing its own Z3 context through
/// <c>Z3ContextGate</c>. Before the gate serialized construction this fan-out
/// could crash the runner; a clean pass with every discharge returning its
/// expected outcome is the signal the native-init race is closed.
/// </summary>
public class Z3ContextGateConcurrencyTests
{
    private const string Source = @"
module Test.Concurrent

pure Double(n: Integer): Integer
  verify ""double is plus self"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) == n + n
  }
{
  return n * 2;
}
";

    [Fact]
    public async Task Parallel_Discharges_Do_Not_Crash_And_All_Verify()
    {
        var module = TrulicParser.Parse(Source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        var proof = fn.ForallBlocks[0];

        const int degree = 32;
        var outcomes = new ConcurrentBag<ProofDischargeEngine.Outcome>();

        // Materialize immediately so the enumerable can't be re-iterated —
        // a second enumeration would re-run Task.Run and spawn duplicate tasks.
        var tasks = Enumerable.Range(0, degree).Select(_ => Task.Run(() =>
        {
            // A fresh discharge per task constructs and disposes its own Z3
            // context, so all `degree` contexts are created concurrently.
            var result = ProofDischargeEngine.Discharge(proof, fn, module);
            outcomes.Add(result.Outcome);
        })).ToArray();

        await Task.WhenAll(tasks);

        Assert.Equal(degree, outcomes.Count);
        Assert.All(outcomes, o => Assert.Equal(ProofDischargeEngine.Outcome.Verified, o));
    }

    [Fact]
    public void Gate_Returns_A_Usable_Context()
    {
        using var ctx = Z3ContextGate.Create(new System.Collections.Generic.Dictionary<string, string> { ["model"] = "true" });
        using var solver = ctx.MkSolver();
        // Bound the solve so a pathological formula can never hang the host.
        using var p = ctx.MkParams();
        p.Add("timeout", 5000U);
        solver.Parameters = p;
        solver.Assert(ctx.MkGt((Microsoft.Z3.ArithExpr)ctx.MkIntConst("x"), ctx.MkInt(0)));
        Assert.Equal(Microsoft.Z3.Status.SATISFIABLE, solver.Check());
    }
}
