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

    // AddZero(r) inlines to r + 0.0, and the claim asserts AddZero(r) == r —
    // true once `r` encodes as a Real. With `Rate` left unresolved the
    // parameter becomes an uninterpreted sort and `r + 0.0` cannot encode. A
    // sum with zero is the operand, which a Decimal holds; a sum of two inputs
    // can need more digits than a Decimal holds, and that claim is refused
    // (#751).
    private const string AddSelfApp = """
        module App.Rates

        import Lib.Types

        pure AddZero(r: Rate): Rate
          verify "plus zero is itself" forall (r) {
            (r) == r
          }
        {
          return r + 0.0;
        }
        """;

    private const string Entry = "forall_AddZero_plus_zero_is_itself";

    [Fact]
    public void Z3_OverImportedAliasParam_ResolvesToBaseSort_AndProves()
    {
        var output = Run(RateLib, AddSelfApp);

        var proof = output.Results.Single(r => r.EntryName == Entry);
        Assert.Equal("App.Rates.AddZero", proof.TargetFunction);
        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.Null(proof.SampledCases);
    }

    [Fact]
    public void TheSampler_OverImportedAliasParam_ResolvesToBaseSort_AndSamples()
    {
        var modules = new[] { RateLib, AddSelfApp }.Select(TrulicParser.Parse).ToList();

        var sampled = SamplerTier.Answer(modules, ["m0.trulic", "m1.trulic"], Entry);
        Assert.Equal("App.Rates.AddZero", sampled.TargetFunction);
        // Was spuriously Refused ("no generator exists yet") before the imported
        // alias resolved to Decimal.
        Assert.Equal(VerificationState.Verified, sampled.State);
        Assert.True(sampled.SampledCases > 0, $"expected sampled cases, got {sampled.SampledCases}");
    }
}
