using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Many <see cref="ProofDischargeEngine.Discharge"/> calls at once, each on its
/// own Z3 context: the shape of the LSP worker pool and of parallel test
/// collections. Every discharge must return its expected outcome.
/// </summary>
public class ParallelDischargeTests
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
}
