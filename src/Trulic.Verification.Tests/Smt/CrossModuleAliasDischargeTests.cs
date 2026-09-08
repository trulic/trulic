using System.Linq;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Dispatcher-level tests for cross-module alias resolution in proof discharge
/// and conjecture sampling. A <c>proof</c> / <c>conjecture</c> over a parameter
/// whose type is an alias declared in a *sibling* module must resolve that alias
/// to its primitive base sort — otherwise the proof encoder sees an
/// uninterpreted sort ("expected arithmetic operand, got Rate") and the
/// conjecture sampler refuses ("type Rate for which no generator exists yet").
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

    // AddSelf(r) inlines to r + r, and the proof asserts AddSelf(r) == r + r —
    // trivially true once `r` encodes as a Real. With `Rate` left unresolved the
    // parameter becomes an uninterpreted sort and `r + r` cannot encode. The
    // `where` bound answers ADR-0009 rather than the claim: `r + r` is a checked
    // decimal add that throws near the top of the `Decimal` range (#910).
    private const string AddSelfApp = """
        module App.Rates

        import Lib.Types

        pure AddSelf(r: Rate): Rate
          proof "double is plus self" forall (r) where r >= -1000.0 && r <= 1000.0 {
            (r) == r + r
          }
          conjecture "double is plus self" forall (r) where r >= -1000.0 && r <= 1000.0 {
            (r) == r + r
          }
        {
          return r + r;
        }
        """;

    [Fact]
    public void Proof_OverImportedAliasParam_ResolvesToBaseSort_AndVerifies()
    {
        var output = Run(RateLib, AddSelfApp);

        var proof = output.Results.Single(r =>
            r.EntryName.StartsWith("proof_", System.StringComparison.Ordinal));
        Assert.Equal("App.Rates.AddSelf", proof.TargetFunction);
        Assert.Equal(VerificationState.Verified, proof.State);
    }

    [Fact]
    public void Conjecture_OverImportedAliasParam_ResolvesToBaseSort_AndSamples()
    {
        var output = Run(RateLib, AddSelfApp);

        var conjecture = output.Results.Single(r =>
            r.EntryName.StartsWith("conjecture_", System.StringComparison.Ordinal));
        Assert.Equal("App.Rates.AddSelf", conjecture.TargetFunction);
        // Was spuriously Refused ("no generator exists yet") before the imported
        // alias resolved to Decimal.
        Assert.Equal(VerificationState.Verified, conjecture.State);
        Assert.NotEqual(VerificationState.Refused, conjecture.State);
    }
}
