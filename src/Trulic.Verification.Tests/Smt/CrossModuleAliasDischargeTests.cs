using System.Linq;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Dispatcher-level tests for cross-module alias resolution in both tiers of a
/// <c>verify … forall</c> claim. A claim over a parameter whose type is an
/// alias declared in a *sibling* module must resolve that alias to its
/// primitive base sort — otherwise the Z3 encoder sees an uninterpreted sort
/// ("expected arithmetic operand, got Rate") and the sampler refuses ("type
/// Rate for which no generator exists yet").
/// The analysis is built over the whole module set, so the imported alias
/// resolves the same way it would in a single-module program.
/// </summary>
public class CrossModuleAliasDischargeTests
{
    private static ProofConjectureDispatcher.Output Run(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var paths = modules.Select((_, i) => $"m{i}.trulic").ToList();
        return ProofConjectureDispatcher.Run(modules, paths);
    }

    private const string RateLib = """
        module Lib.Types

        type Rate: Decimal
        """;

    // AddSelf(r) inlines to r + r, and the claim asserts AddSelf(r) == r + r —
    // trivially true once `r` encodes as a Real. With `Rate` left unresolved the
    // parameter becomes an uninterpreted sort and `r + r` cannot encode. The
    // `where` bound answers ADR-0009 rather than the claim: `r + r` is a checked
    // decimal add that throws near the top of the `Decimal` range (#910).
    private const string AddSelfApp = """
        module App.Rates

        import Lib.Types

        pure AddSelf(r: Rate): Rate
          verify "double is plus self" forall (r) where r >= -1000.0 && r <= 1000.0 {
            (r) == r + r
          }
        {
          return r + r;
        }
        """;

    private const string Entry = "forall_AddSelf_double_is_plus_self";

    [Fact]
    public void Z3_OverImportedAliasParam_ResolvesToBaseSort_AndProves()
    {
        var output = Run(RateLib, AddSelfApp);

        var proof = output.Results.Single(r => r.EntryName == Entry);
        Assert.Equal("App.Rates.AddSelf", proof.TargetFunction);
        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.SampledCases);
    }

    [Fact]
    public void TheSampler_OverImportedAliasParam_ResolvesToBaseSort_AndSamples()
    {
        var modules = new[] { RateLib, AddSelfApp }.Select(TrulicParser.Parse).ToList();

        var sampled = SamplerTier.Answer(modules, ["m0.trulic", "m1.trulic"], Entry);
        Assert.Equal("App.Rates.AddSelf", sampled.TargetFunction);
        // Was spuriously Refused ("no generator exists yet") before the imported
        // alias resolved to Decimal.
        Assert.Equal(VerificationState.Verified, sampled.State);
        Assert.True(sampled.SampledCases > 0, $"expected sampled cases, got {sampled.SampledCases}");
    }
}
