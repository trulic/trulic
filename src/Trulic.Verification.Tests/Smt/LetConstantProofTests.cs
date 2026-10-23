using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A <c>let</c> over a whole-number constant is an <c>Integer</c> (#1241, D1,
/// AC5), so the program and the proof read <c>m + 1</c> past
/// <c>2147483647</c> as the same number: a claim that it stays past
/// <c>Int32</c> is Verified, and a claim that it wraps is Failed.
/// </summary>
public class LetConstantProofTests
{
    private const string Source = """
        module Test.Let

        pure Big(n: Integer): Integer
          verify "past Int32" {
            (0) == 2147483648
          }
          verify "stays past Int32" forall (n: Integer) where n >= 0 && n <= 1000 {
            (n) > 2147483647
          }
          verify "wraps below zero" forall (n: Integer) where n >= 0 && n <= 1000 {
            (n) < 0
          }
        {
          let m = 2147483647;
          let big = m + 1;
          return big + n;
        }
        """;

    private static ProofDischargeEngine.Result Discharge(string fragment)
    {
        var module = TrulicParser.Parse(Source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        return ProofDischargeEngine.Discharge(
            fn.ForallBlocks.Single(p => p.Name.Contains(fragment, StringComparison.Ordinal)), fn, module);
    }

    [Fact]
    public void TheLets_AreIntegers_AndAnalysisIsClean()
    {
        var module = TrulicParser.Parse(Source);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var typed = ModuleAnalysis.Build(module, [module]).Typed;
        var lets = module.Declarations.OfType<FunctionDecl>().Single().Body!.Statements.OfType<LetStatement>();
        Assert.All(lets, let => Assert.Equal("Integer", typed.TypeOf(let)?.Type.Name));
    }

    [Fact]
    public void AClaimPastInt32_IsVerified()
    {
        var result = Discharge("stays past");
        Assert.True(result.Outcome == ProofDischargeEngine.Outcome.Verified, $"{result.Outcome}: {result.Detail}");
    }

    [Fact]
    public void AClaimThatTheSumWraps_IsFailed() =>
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, Discharge("wraps").Outcome);
}
