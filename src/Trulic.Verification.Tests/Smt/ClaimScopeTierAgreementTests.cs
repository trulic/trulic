using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The claim scope and both verification tiers use exactly the bindings written
/// in the <c>forall</c> list.
/// </summary>
public class ClaimScopeTierAgreementTests
{
    /// <summary><c>s</c> is an enclosing parameter the claim never quantifies.</summary>
    private const string Source = """
        module Test.Claim

        pure Rate(s: Integer, n: Integer): Integer
          verify "base" { (0, 1) == 1 }
          verify "rate is at or above zero" forall (n) where n >= 0 && n <= 8 {
            (s, n) >= 0
          }
        { return n + s * s; }
        """;

    private static IReadOnlyDictionary<string, string> ClaimScope()
    {
        var module = TrulicParser.Parse(Source);
        return ExpressionRootEnumerator.ClaimRoots(module)
            .Select(root => root.Scope)
            .First();
    }

    [Fact]
    public void TheClaimScope_IsExactlyTheBindings() =>
        Assert.Equal(["n"], ClaimScope().Keys);

    [Fact]
    public void BothTiers_RefuseAnOmittedNameWhenAnalysisIsBypassed()
    {
        var module = TrulicParser.Parse(Source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var claim = fn.ForallBlocks[0];

        var sampled = ConjectureSampler.Sample(claim, fn, module, seed: 1, caseCount: 1);
        var proved = ProofDischargeEngine.Discharge(claim, fn, module);

        Assert.NotEqual(ConjectureSampler.Outcome.Verified, sampled.Outcome);
        Assert.NotEqual(ConjectureSampler.Outcome.Failed, sampled.Outcome);
        Assert.NotEqual(ProofDischargeEngine.Outcome.Verified, proved.Outcome);
        Assert.NotEqual(ProofDischargeEngine.Outcome.Failed, proved.Outcome);
    }

    [Fact]
    public void ClaimOutcomeCredit_UsesOnlyTheListedInputsAndTheirConstraints()
    {
        var module = TrulicParser.Parse("""
            module Test.OutcomeScope
            error Bad { Invalid }
            type Qty: Integer check [value].all(x => x > 0) rejects Bad.Invalid
            pure Use(s: Qty, n: Integer): Integer
              verify "scope" forall (n) { (1, n) == n }
            { return n; }
            """);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        using var encoder = new SmtEncoder(fn, module);

        var encoded = Assert.IsType<SmtEncoder.OutcomeEncoding>(
            encoder.EncodeOutcomes(fn.ForallBlocks[0]));

        Assert.Equal(["n"], encoded.Inputs.Select(input => input.Name));
        Assert.Empty(encoded.Aliases);
    }

    [Fact]
    public void MissingMapKeyDiagnostic_IsNotAcceptedByEitherTierWhenAnalysisIsBypassed()
    {
        var module = TrulicParser.Parse($$"""
            module Test.Bypass
            pure Use(omitted: Integer, listed: Integer): Integer
              verify "scope" forall (listed) {
                (omitted: 0, listed: listed) == Map<Integer, Integer> { omitted: listed }
              }
            { return listed; }
            """);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var claim = fn.ForallBlocks.Single();

        var sampled = ConjectureSampler.Sample(claim, fn, module, seed: 1, caseCount: 1);
        var proved = ProofDischargeEngine.Discharge(claim, fn, module);

        Assert.Equal(ConjectureSampler.Outcome.Unverified, sampled.Outcome);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, proved.Outcome);
        Assert.Contains("ConstructExpr", sampled.Detail, StringComparison.Ordinal);
        Assert.Contains("ConstructExpr", proved.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ARetypedShadow_HasTheWrittenTypeInBothTiers()
    {
        var module = TrulicParser.Parse("""
            module Test.RetypedShadow
            union PositiveError { NotPositive }
            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "boundary" { (0) rejects PositiveError.NotPositive }
            pure Pick(q: Positive, x: Integer): Integer
              verify "concrete" { (1, 5) == 5 }
              verify "pick is positive" forall (q: Integer) { (1, q) > 0 }
            { return x; }
            """);
        AssertAnalysisClean(module);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var claim = fn.ForallBlocks.Single();
        var scope = ExpressionRootEnumerator.ClaimRoots(module)
            .First(root => root.Scope.ContainsKey("q"))
            .Scope;

        var z3 = ProofDischargeEngine.Discharge(claim, fn, module);
        var sampled = ConjectureSampler.Sample(claim, fn, module, seed: 0xC0FFEE, caseCount: 25);

        Assert.Equal("Integer", scope["q"]);
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, z3.Outcome);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
    }

    [Fact]
    public void ARetypedShadow_LandsOnTheSameParameterDomainInBothTiers()
    {
        var module = TrulicParser.Parse("""
            module Test.RetypedLanding
            union PositiveError { NotPositive }
            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "boundary" { (0) rejects PositiveError.NotPositive }
            pure Echo(q: Positive): Integer
              verify "concrete" { (1) == 1 }
              verify "positive slot" forall (q: Integer) { (q) > 0 }
            { return q; }
            """);
        AssertAnalysisClean(module);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var claim = fn.ForallBlocks.Single();

        var z3 = ProofDischargeEngine.Discharge(claim, fn, module);
        var sampled = ConjectureSampler.Sample(claim, fn, module, seed: 0xC0FFEE, caseCount: 25);

        Assert.Equal(ProofDischargeEngine.Outcome.Verified, z3.Outcome);
        Assert.Equal(ConjectureSampler.Outcome.Verified, sampled.Outcome);
    }

    [Fact]
    public void ANamedReorderedRetypedShadow_LandsOnTheSameSlotsInBothTiers()
    {
        var module = TrulicParser.Parse("""
            module Test.NamedRetypedLanding
            error E { NotPositive }
            type Positive: Integer check value > 0 rejects E.NotPositive
            pure Pick(q: Positive, x: Integer): Integer
              verify "concrete" { (q: 1, x: 1) == 1 }
              verify "named reordered" forall (q: Integer) {
                (x: q, q: 1) > 0
              }
            { return x; }
            """);
        AssertAnalysisClean(module);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var claim = fn.ForallBlocks.Single();

        var z3 = ProofDischargeEngine.Discharge(claim, fn, module);
        var sampled = ConjectureSampler.Sample(claim, fn, module, seed: 0xC0FFEE, caseCount: 200);

        Assert.Equal(ProofDischargeEngine.Outcome.Failed, z3.Outcome);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
    }

    private static void AssertAnalysisClean(ModuleDecl module) =>
        Assert.DoesNotContain(
            Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
}
