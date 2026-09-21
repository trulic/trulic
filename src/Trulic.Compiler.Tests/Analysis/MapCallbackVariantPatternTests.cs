using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2124: a <c>match</c> arm names a union variant while its subject is a
/// CALLBACK lambda parameter the call could not type.
/// </summary>
/// <remarks>
/// <para>PR #1032 typed a callback parameter from the receiver's ELEMENT, which
/// closed this for every <c>List</c>. A <c>Map</c> has no element to give:
/// §3.9.6 says a map walks as a sequence of ENTRIES and that such a walk hands
/// back "a host sequence, not a Trulic value — and no Trulic type names
/// either". The parameter therefore has no Trulic type by DECISION, the arms
/// were never owner-qualified, and the program passed <c>compile check</c> and
/// failed Roslyn with CS0103.</para>
/// <para><b>The silence half is the load-bearing one, and it is not here.</b>
/// <c>MapCallbackSilenceTests</c> in the E2E assembly runs every silent shape
/// through emit → Roslyn → execute and asserts zero diagnostics at EVERY
/// severity, which is what <c>docs/agents/testing.md</c> asks and what an
/// analyzer-only assertion cannot give: it cannot see a shape that starts
/// emitting a warning, nor one that stops lowering — and the second is the
/// failure mode this code exists to remove. The corpus half is
/// <c>probes/1033-a-map-walked-through-values</c>.</para>
/// <para>What stays here is the FIRE half, plus the one silent case that is
/// not a working program: <see cref="AMatchOverAnUntypeableLet_DoesNotReachThisCode"/>
/// asserts only that this code is absent from a module another owner refuses.
/// An earlier attempt used "bound and untyped" as the predicate and fired on
/// <c>probes/640-emitting-callee-match-subject</c>; the predicate is now
/// <c>BoundSite.UntypedCallbacks</c>.</para>
/// </remarks>
public class MapCallbackVariantPatternTests
{
    /// <summary>
    /// EVERY diagnostic, at every severity. An error-only filter would let a
    /// future WARNING through unseen, which is the gate defect PR #1031 was
    /// blocked for two items ago in this plan.
    /// </summary>
    private static List<Diagnostic> Diagnostics(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.ToList();

    private const string Header = """
        module Test.MapCallback

        union Status {
          Online
          Offline
        }

        """;

    private static string Module(string body) => Header + body;

    // ---- fire ---------------------------------------------------------------

    /// <summary>Every walk a `Map` offers a callback fires it, because every one
    /// hands the lambda an entry.</summary>
    [Theory]
    [InlineData("any")]
    [InlineData("all")]
    [InlineData("filter")]
    [InlineData("map")]
    public void AVariantArmOverAMapCallback_IsRefused(string member)
    {
        var errors = Diagnostics(Module($$"""
            pure Walk(m: Map<String, Status>): Boolean
              verify "walks" { (Map<String, Status> { "a": Status.Online }) == true }
            {
              return m.{{member}}(kv => match kv {
                Online => true
                Offline => false
              }).length > 0;
            }
            """));

        Assert.All(errors, d => Assert.Equal(DiagnosticCodes.VariantPatternOverUntypedCallback, d.Code));
        Assert.Equal(2, errors.Count);
        Assert.Contains("'kv' is a callback parameter with no Trulic type", errors[0].Message, StringComparison.Ordinal);
        Assert.Contains("Online", errors[0].Message, StringComparison.Ordinal);
        Assert.True(errors[0].Location.Line > 0 && errors[0].Location.Column > 0);
    }

    /// <summary>A guard changes nothing: the parameter still has no type for the
    /// pattern to answer to.</summary>
    [Fact]
    public void AGuardedVariantArmOverAMapCallback_IsRefused()
    {
        var errors = Diagnostics(Module("""
            pure Walk(m: Map<String, Status>, limit: Integer): Boolean
              verify "walks" { (Map<String, Status> { "a": Status.Online }, 1) == true }
            {
              return m.any(kv => match kv {
                Online when limit > 0 => true
                _ => false
              });
            }
            """));

        var diagnostic = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.VariantPatternOverUntypedCallback, diagnostic.Code);
    }

    /// <summary>`fold` is curried, and the ELEMENT stage is the untyped one, so
    /// the refusal reaches the inner lambda rather than the accumulator.</summary>
    [Fact]
    public void AVariantArmInAFoldOverAMap_IsRefused()
    {
        var errors = Diagnostics(Module("""
            pure Tally(m: Map<String, Status>): Integer
              verify "tallies" { (Map<String, Status> { "a": Status.Online }) == 1 }
            {
              return m.fold(0, acc => kv => acc + match kv {
                Online => 1
                Offline => 0
              });
            }
            """));

        Assert.Equal(2, errors.Count);
        Assert.All(errors, d => Assert.Equal(DiagnosticCodes.VariantPatternOverUntypedCallback, d.Code));
    }

    /// <summary>The message carries the remedy, because the remedy is what the
    /// author does next.</summary>
    [Fact]
    public void TheRefusal_NamesTheRemedy()
    {
        var diagnostic = Assert.Single(Diagnostics(Module("""
            pure Walk(m: Map<String, Status>): Boolean
              verify "walks" { (Map<String, Status> { "a": Status.Online }) == true }
            {
              return m.any(kv => match kv {
                Online => true
                _ => false
              });
            }
            """)));

        Assert.Contains("keys()", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("values()", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("§3.9.6", diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A `Map` callback NESTED inside a typed `List` callback fires, so the set
    /// really propagates past the first lambda.
    /// </summary>
    /// <remarks>
    /// The other shadowing direction. <c>BoundSites.Without</c> is pinned by
    /// the typed-inner case in <c>MapCallbackSilenceTests</c>; this pins
    /// <c>Extend</c> AT DEPTH. Without it the suite would stay green if the set
    /// stopped propagating into a nested lambda, and a silent case is the
    /// weaker of the two directions to rely on.
    /// </remarks>
    [Fact]
    public void AMapCallbackNestedInAListCallback_IsRefused()
    {
        var errors = Diagnostics(Module("""
            pure AnyOnline(ms: List<Map<String, Status>>): Boolean
              verify "walks a list of maps" {
                ([Map<String, Status> { "a": Status.Online }]) == true
              }
            {
              return ms.any(m => m.any(kv => match kv {
                Online => true
                Offline => false
              }));
            }
            """));

        Assert.Equal(2, errors.Count);
        Assert.All(errors, d => Assert.Equal(DiagnosticCodes.VariantPatternOverUntypedCallback, d.Code));
        Assert.All(errors, d => Assert.Contains("'kv'", d.Message, StringComparison.Ordinal));
    }

    // ---- silence ------------------------------------------------------------

    /// <summary>
    /// A `let` whose initializer is untypeable — the shape
    /// `probes/640-emitting-callee-match-subject` holds, and the measured false
    /// positive of the earlier "bound and untyped" predicate. A `let` never
    /// enters `UntypedCallbacks`, so this is silent by construction.
    /// </summary>
    /// <remarks>
    /// The program is NOT clean: it is the recorded invariant violation #669
    /// tracks, which the probe classifies as `invariant-violation CS0029
    /// CS0103`. What this asserts is narrower and is the whole point — TRULIC2124
    /// is not among its diagnostics, so this code did not widen into a case
    /// another owner holds.
    /// </remarks>
    [Fact]
    public void AMatchOverAnUntypeableLet_DoesNotReachThisCode()
    {
        var errors = Diagnostics("""
            module Test.Emitting

            union Ping {
              Pinged(N: Integer)
            }

            union Status {
              Draft
              Active
            }

            pure Send(n: Integer): Status
              verify "emits and returns" {
                (1) == Status.Draft emits [Ping.Pinged { N: 1 }]
              }
            {
              emit Ping.Pinged { N: n };
              return Status.Draft;
            }

            pure Pick(n: Integer): Integer
              verify "picks" { (1) == 1 }
            {
              let s = Send(n);
              return match s {
                Draft => 1
                Active => 2
              };
            }
            """);

        Assert.DoesNotContain(
            errors, d => d.Code == DiagnosticCodes.VariantPatternOverUntypedCallback);
    }
}
