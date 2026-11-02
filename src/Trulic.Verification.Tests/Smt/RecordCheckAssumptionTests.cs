using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The solver's assumptions over records (#751, plan step 5): no path builds
/// a record its checks refuse (the guard runs at every construction, every
/// Trulic <c>with</c> and every host entry), so a proof may read a record
/// parameter, a <c>forall</c> binding and a field that holds a record as
/// passing its type's checks. Without them, Z3 offers a record its checks
/// refuse (<c>Account { Balance: -1 }</c>) as a counterexample. A check Z3
/// does not read gives no fact and fails nothing. A record without checks
/// carries no fact, so the same claim over it still fails.
/// </summary>
public class RecordCheckAssumptionTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        // A claim is only worth discharging over a program a build admits.
        // The fixture states the claim under test and no example row, so the
        // missing happy-path row (TRULIC3001) is the one error it may carry.
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    private const string Account = @"
shape Account {
  Balance: Integer
  Limit: Integer

  check Balance >= 0 rejects Negative
  check Balance <= Limit rejects OverLimit
}
";

    [Fact]
    public void AProofOverARecordBinding_AssumesItsChecks()
    {
        // Both checks are needed: `Limit - Balance >= 0` is `Balance <= Limit`.
        var r = Discharge(@"
module T
" + Account + @"
pure Headroom(a: Account): Integer
  verify ""headroom is never negative"" forall (a) {
    (a) >= 0
  }
{
  return a.Limit - a.Balance;
}
");
        Assert.True(r.Outcome == ProofDischargeEngine.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
    }

    [Fact]
    public void AProofOverARecordWithoutChecks_StillFails()
    {
        // Control: the same claim over a record with no checks has a
        // counterexample.
        var r = Discharge(@"
module T

shape Account {
  Balance: Integer
  Limit: Integer
}

pure Headroom(a: Account): Integer
  verify ""headroom is never negative"" forall (a) {
    (a) >= 0
  }
{
  return a.Limit - a.Balance;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void AFieldThatHoldsARecord_AssumesItsChecks()
    {
        // `w.Main` is an Account, so its checks hold of it too.
        var r = Discharge(@"
module T
" + Account + @"
shape Wallet {
  Main: Account
  Name: String
}

pure Spare(w: Wallet): Integer
  verify ""the main account's balance is never negative"" forall (w) {
    (w) >= 0
  }
{
  return w.Main.Balance;
}
");
        Assert.True(r.Outcome == ProofDischargeEngine.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
    }

    [Fact]
    public void ACheckZ3DoesNotRead_GivesNoFactAndFailsNothing()
    {
        // The tier does not read the index, so that check gives no fact; the
        // record's other check still holds, and the proof that needs only it
        // closes.
        var r = Discharge(@"
module T

shape Tagged {
  Count: Integer
  Tags: List<Integer>

  check Count >= 0 rejects Negative
  check [Count, 0][0] >= 0 rejects Odd
}

pure Counted(t: Tagged): Integer
  verify ""the count is never negative"" forall (t) {
    (t) >= 0
  }
{
  return t.Count;
}
");
        Assert.True(r.Outcome == ProofDischargeEngine.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
    }

    [Fact]
    public void ARecordParameterInAVerifyRowProof_AssumesItsChecks()
    {
        // A bare parameter a proof reads, not rebound by `forall`, is the
        // function's input: a record its caller built, so its checks hold.
        var r = Discharge(@"
module T
" + Account + @"
pure Headroom(a: Account, n: Integer): Integer
  verify ""headroom is never negative"" forall (n) where n >= 0 && n <= 1000 {
    (a, n) >= 0
  }
{
  return a.Limit - a.Balance;
}
");
        Assert.True(r.Outcome == ProofDischargeEngine.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
    }
}
