using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Which names a claim row may reference is decided TWICE — once by the typing
/// consumers, which read <c>ExpressionRootEnumerator.ClaimRoots</c>'s scope,
/// and once by the tier that discharges the claim. The two tiers do not agree
/// with each other: <c>SmtEncoder.DischargeInternal</c> introduces every
/// enclosing parameter the <c>forall</c> list did not claim, while
/// <c>ConjectureSampler</c> builds its runtime assignment from
/// <c>conjecture.Bindings</c> alone. So the typing scope cannot be one scope.
///
/// <para>
/// This class pins the correspondence per tier, and it DERIVES both sides: the
/// analysis side from the enumerator, the discharge side by actually running
/// the tier and asking whether the name resolved. Giving the sampler parameter
/// semantics — a real option, and a language change rather than a fix — reddens
/// the conjecture row here and forces the typing scope to move with it.
/// </para>
/// </summary>
public class ClaimScopeTierAgreementTests
{
    /// <summary>`s` is an enclosing parameter the claim never quantifies.</summary>
    private static string Source(string keyword) => $$"""
        module Test.Claim

        pure Rate(s: Integer, n: Integer): Integer
          verify "base" {
            (0, 1) == 1
          }
          {{keyword}} "rate is at or above zero" forall (n) where n >= 0 && n <= 8 {
            (s, n) >= 0
          }
        {
          return n + s * s;
        }
        """;

    private static IReadOnlyDictionary<string, string> ClaimScope(string keyword)
    {
        var kind = keyword == "proof" ? ClaimKind.Proof : ClaimKind.Conjecture;
        var module = TrulicParser.Parse(Source(keyword));
        return ExpressionRootEnumerator.ClaimRoots(module)
            .Where(r => r.Kind == kind)
            .Select(r => r.Root.Scope)
            .First();
    }

    /// <summary>
    /// Whether the tier that discharges the claim could bind `s`. Read off the
    /// tier's own report rather than from a second copy of its rules — the
    /// discharge engine and the sampler both name an unresolvable identifier in
    /// their message, so a tier that learns to bind the name stops saying it.
    /// </summary>
    private static bool DischargeBindsTheParameter(string keyword)
    {
        var module = TrulicParser.Parse(Source(keyword));
        var fn = module.Declarations.OfType<FunctionDecl>().Single();

        if (keyword == "proof")
        {
            var r = ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, module);
            return r.Detail?.Contains("`s`", System.StringComparison.Ordinal) != true;
        }

        var sampled = ConjectureSampler.Sample(
            fn.ConjectureBlocks[0], fn, module, seed: 0xC0FFEE, caseCount: 25);
        return sampled.Detail?.Contains("unbound `s`", System.StringComparison.Ordinal) != true;
    }

    [Theory]
    [InlineData("proof")]
    [InlineData("conjecture")]
    public void TheClaimScope_OffersAParameter_ExactlyWhenItsTierCanBindIt(string keyword)
    {
        Assert.Equal(
            DischargeBindsTheParameter(keyword),
            ClaimScope(keyword).ContainsKey("s"));
    }

    /// <summary>
    /// The quantified name is common ground: both tiers bind it, so both scopes
    /// carry it. Without this the theory above is satisfiable by an empty scope.
    /// </summary>
    [Theory]
    [InlineData("proof")]
    [InlineData("conjecture")]
    public void TheClaimScope_AlwaysOffersTheQuantifiedName(string keyword)
    {
        Assert.Equal("Integer", ClaimScope(keyword)["n"]);
    }

    /// <summary>
    /// The two tiers genuinely differ, so the theory above is not one answer
    /// twice. This is the disagreement itself, stated: a claim written
    /// identically under the two keywords discharges under one and reports the
    /// name unbound under the other.
    /// </summary>
    [Fact]
    public void TheTwoTiers_DisagreeAboutAnUnquantifiedParameter()
    {
        Assert.True(DischargeBindsTheParameter("proof"));
        Assert.False(DischargeBindsTheParameter("conjecture"));
    }
}
