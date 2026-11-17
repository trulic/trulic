using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// ADR-0010 tier 1: a passing verify row that executes a rejection kind is a
/// concrete witness. <see cref="RejectionWitnessIndex"/> joins executed verify
/// results back to the AST assertions that produced them.
/// </summary>
public class RejectionWitnessIndexTests
{
    private const string Source = @"
module M

error E { Bad }

pure F(b: Integer): Integer
  rejects E
  verify ""rejects zero"" {
    (0) rejects E.Bad
  }
  check b != 0 rejects E.Bad
{
  return b;
}
";

    private static VerificationResult VerifyRow(ModuleDecl module, VerificationState state)
    {
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var block = fn.VerifyBlocks.Single();
        var entryName = VerifyEntryNaming.EntryName(fn.Name, block.Name, 0, block.Assertions.Count);
        return new VerificationResult(
            EntryName: entryName,
            SourceFile: "m.trulic",
            Line: 1,
            Column: 1,
            State: state,
            TargetFunction: "M.F");
    }

    [Fact]
    public void PassingRejectsRow_WitnessesTheVariant()
    {
        var module = TrulicParser.Parse(Source);
        var witnesses = RejectionWitnessIndex.Build(
            new[] { module }, new[] { VerifyRow(module, VerificationState.Verified) });

        Assert.Contains("M.F::M.E.Bad", witnesses);
    }

    [Fact]
    public void FailingRejectsRow_DoesNotWitness()
    {
        var module = TrulicParser.Parse(Source);
        var witnesses = RejectionWitnessIndex.Build(
            new[] { module }, new[] { VerifyRow(module, VerificationState.Failed) });

        Assert.DoesNotContain("M.F::M.E.Bad", witnesses);
        Assert.Empty(witnesses);
    }

    [Fact]
    public void PassingRow_RejectingVariantWithPayload_Witnesses()
    {
        // A `rejects E.Bad(0)` expectation is a CallExpr, not a bare qualified
        // name — the index must still normalise it to the E.Bad variant key.
        var source = @"
module M

error E { Bad(Amount: Integer) }

pure F(b: Integer): Integer
  rejects E
  verify ""rejects"" {
    (0) rejects E.Bad(0)
  }
  check b != 0 rejects E.Bad(b)
{
  return b;
}
";
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var block = fn.VerifyBlocks.Single();
        var entryName = VerifyEntryNaming.EntryName(fn.Name, block.Name, 0, block.Assertions.Count);
        var row = new VerificationResult(
            EntryName: entryName, SourceFile: "m.trulic", Line: 1, Column: 1,
            State: VerificationState.Verified, TargetFunction: "M.F");

        var witnesses = RejectionWitnessIndex.Build(new[] { module }, new[] { row });
        Assert.Contains("M.F::M.E.Bad", witnesses);
    }

    [Fact]
    public void ProofStyleResultRow_DoesNotFalselyWitness()
    {
        // The prefix filter on `forall_` entry names is unnecessary: the join
        // keys strictly on verify-derived entry names, so a forall result
        // (Claim None, `forall_`-prefixed name) never matches a
        // verify assertion and cannot witness. Without the filter, a verify row
        // that legitimately shares such an entry name is not excluded either.
        var module = TrulicParser.Parse(Source);
        var proofRow = new VerificationResult(
            EntryName: "forall_F_holds", SourceFile: "m.trulic", Line: 1, Column: 1,
            State: VerificationState.Verified, TargetFunction: "M.F");

        var witnesses = RejectionWitnessIndex.Build(new[] { module }, new[] { proofRow });
        Assert.Empty(witnesses);
    }

    /// <summary>A clause that names the error under the module's own name
    /// (<c>rejects P.An.E</c>) is the module's <c>E</c>, so a passing row
    /// that names <c>E.Low</c> witnesses that member.</summary>
    [Fact]
    public void PassingRow_UnderTheModulesOwnName_WitnessesTheLocalMember()
    {
        var module = TrulicParser.Parse(@"
module P.An

error E { Low }

pure F(n: Integer): Integer
  rejects P.An.E
  check n > 0 rejects E.Low
  verify ""f"" {
    (0) rejects E.Low
  }
{
  return n;
}
");
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var block = fn.VerifyBlocks.Single();
        var row = new VerificationResult(
            EntryName: VerifyEntryNaming.EntryName(fn.Name, block.Name, 0, block.Assertions.Count),
            SourceFile: "m.trulic", Line: 1, Column: 1,
            State: VerificationState.Verified, TargetFunction: "P.An.F");

        var witnesses = RejectionWitnessIndex.Build(new[] { module }, new[] { row });

        Assert.Equal(new[] { "P.An.F::P.An.E.Low" }, witnesses);
    }

    [Fact]
    public void NoExecutedRows_YieldsNoWitnesses()
    {
        var module = TrulicParser.Parse(Source);
        var witnesses = RejectionWitnessIndex.Build(
            new[] { module }, System.Array.Empty<VerificationResult>());

        Assert.Empty(witnesses);
    }
}
