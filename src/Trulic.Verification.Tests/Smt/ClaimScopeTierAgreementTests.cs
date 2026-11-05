using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Which names a claim row may reference is decided THREE times — once by the
/// typing consumers, which read <c>ExpressionRootEnumerator.ClaimRoots</c>'s
/// scope, and once by each tier that can answer a <c>verify … forall</c> claim.
/// Z3 (<c>SmtEncoder.DischargeInternal</c>) introduces every enclosing
/// parameter the <c>forall</c> list did not claim. The sampler, which answers
/// the claim when Z3 refuses it, draws every parameter the claim reads
/// (<c>ConjectureSampler.DrawnBindings</c>, #922). So one scope serves both.
///
/// <para>
/// This class pins that correspondence, and it DERIVES both sides: the
/// analysis side from the enumerator, the discharge side by actually running
/// each tier and asking whether the name resolved. A tier that stops binding
/// the parameter reddens here and forces the typing scope to move with it.
/// </para>
/// </summary>
public class ClaimScopeTierAgreementTests
{
    /// <summary>`s` is an enclosing parameter the claim never quantifies.</summary>
    private const string Source = """
        module Test.Claim

        pure Rate(s: Integer, n: Integer): Integer
          verify "base" {
            (0, 1) == 1
          }
          verify "rate is at or above zero" forall (n) where n >= 0 && n <= 8 {
            (s, n) >= 0
          }
        {
          return n + s * s;
        }
        """;

    private static IReadOnlyDictionary<string, string> ClaimScope()
    {
        var module = TrulicParser.Parse(Source);
        return ExpressionRootEnumerator.ClaimRoots(module)
            .Select(r => r.Scope)
            .First();
    }

    /// <summary>
    /// Whether the named tier could bind `s`. Read off the tier's own report
    /// rather than from a second copy of its rules — the discharge engine and
    /// the sampler both name an unresolvable identifier in their message, so a
    /// tier that cannot bind the name says it.
    /// </summary>
    private static bool TierBindsTheParameter(string tier)
    {
        var module = TrulicParser.Parse(Source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();

        if (tier == "z3")
        {
            var r = ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
            return r.Detail?.Contains("`s`", System.StringComparison.Ordinal) != true;
        }

        var sampled = ConjectureSampler.Sample(
            fn.ForallBlocks[0], fn, module, seed: 0xC0FFEE, caseCount: 25);
        return sampled.Detail?.Contains("unbound `s`", System.StringComparison.Ordinal) != true;
    }

    [Theory]
    [InlineData("z3")]
    [InlineData("sampler")]
    public void TheClaimScope_OffersAParameter_AndEachTierBindsIt(string tier)
    {
        Assert.True(ClaimScope().ContainsKey("s"));
        Assert.True(TierBindsTheParameter(tier));
    }

    /// <summary>
    /// The quantified name is common ground: both tiers bind it, so the scope
    /// carries it. Without this the theory above is satisfiable by a scope
    /// that holds the parameters alone.
    /// </summary>
    [Fact]
    public void TheClaimScope_AlwaysOffersTheQuantifiedName()
    {
        Assert.Equal("Integer", ClaimScope()["n"]);
    }

    [Fact]
    public void ARetypedShadow_HasTheWrittenTypeInBothTiers()
    {
        var module = TrulicParser.Parse("""
            module Test.RetypedShadow

            union PositiveError {
              NotPositive
            }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "boundary" {
                (0) rejects PositiveError.NotPositive
              }

            pure Pick(q: Positive, x: Integer): Integer
              verify "concrete" {
                (1, 5) == 5
              }
              verify "pick is positive" forall (q: Integer) {
                (1, q) > 0
              }
            {
              return x;
            }
            """);
        Assert.DoesNotContain(
            Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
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

            union PositiveError {
              NotPositive
            }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "boundary" {
                (0) rejects PositiveError.NotPositive
              }

            pure Echo(q: Positive): Integer
              verify "concrete" {
                (1) == 1
              }
              verify "positive slot" forall (q: Integer) {
                (q) > 0
              }
            {
              return q;
            }
            """);
        Assert.DoesNotContain(
            Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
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

            type Positive: Integer
              check value > 0 rejects E.NotPositive

            pure Pick(q: Positive, x: Integer): Integer
              verify "concrete" { (q: 1, x: 1) == 1 }
              verify "named reordered" forall (q: Integer) {
                (x: q, q: 1) > 0
              }
            { return x; }
            """);
        Assert.DoesNotContain(
            Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var claim = fn.ForallBlocks.Single();

        var z3 = ProofDischargeEngine.Discharge(claim, fn, module);
        var sampled = ConjectureSampler.Sample(claim, fn, module, seed: 0xC0FFEE, caseCount: 200);

        Assert.Equal(ProofDischargeEngine.Outcome.Failed, z3.Outcome);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
    }

    /// <summary>
    /// The sampler draws the parameter, so a claim that is false for some
    /// value of it fails on the sampler as it fails on Z3. A sampler that read
    /// `s` as unbound would answer Unverified instead, and one that never drew
    /// it could not find the value.
    /// </summary>
    [Fact]
    public void TheSampler_FindsACounterexampleInAnUnquantifiedParameter()
    {
        var module = TrulicParser.Parse("""
            module Test.Claim

            pure Rate(s: Integer, n: Integer): Integer
              verify "base" {
                (0, 1) == 1
              }
              verify "never negative" forall (n) where n >= 0 && n <= 8 {
                (s, n) >= 0
              }
            {
              return n + s;
            }
            """);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();

        var sampled = ConjectureSampler.Sample(
            fn.ForallBlocks[0], fn, module, seed: 0xC0FFEE, caseCount: 200);

        Assert.True(sampled.Outcome == ConjectureSampler.Outcome.Failed, $"{sampled.Outcome}: {sampled.Detail}");
    }
}
