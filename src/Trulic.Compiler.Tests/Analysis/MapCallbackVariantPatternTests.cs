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
/// <para><b>The silence half is the load-bearing one.</b> An earlier attempt
/// used "bound and untyped" as the predicate and fired on
/// <c>probes/640-emitting-callee-match-subject</c>, a documented silent case.
/// The predicate is now <c>BoundSite.UntypedCallbacks</c>, which only the
/// binder's lambda walk adds to, so a <c>let</c> cannot enter it BY
/// CONSTRUCTION rather than by a list of exceptions. Every silent case below
/// asserts zero errors, and the ones that describe a working program are
/// carried end to end by their own probes and tests.</para>
/// </remarks>
public class MapCallbackVariantPatternTests
{
    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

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
        var errors = Errors(Module($$"""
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
        var errors = Errors(Module("""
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
        var errors = Errors(Module("""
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
        var diagnostic = Assert.Single(Errors(Module("""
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

    // ---- silence ------------------------------------------------------------

    /// <summary>
    /// The remedy the message names. `values()` hands its callback a Trulic
    /// value, so the parameter types, the arms qualify, and the program is
    /// clean.
    /// </summary>
    [Fact]
    public void WalkingValues_IsSilent()
    {
        Assert.Empty(Errors(Module("""
            pure Walk(m: Map<String, Status>): Boolean
              verify "walks the values" { (Map<String, Status> { "a": Status.Online }) == true }
            {
              return m.values().any(s => match s {
                Online => true
                Offline => false
              });
            }
            """)));
    }

    /// <summary>A `List` callback, which PR #1032 typed. The neighbouring case
    /// to every fire above, and the one that would break if the predicate read
    /// "untyped" rather than "untyped CALLBACK".</summary>
    [Fact]
    public void AVariantArmOverAListCallback_IsSilent()
    {
        Assert.Empty(Errors(Module("""
            pure Walk(xs: List<Status>): Boolean
              verify "walks a list" { ([Status.Online]) == true }
            {
              return xs.any(s => match s {
                Online => true
                Offline => false
              });
            }
            """)));
    }

    /// <summary>A `Map` callback with no `match` at all. The parameter is just
    /// as untyped; nothing names a variant, so nothing is refused.</summary>
    [Fact]
    public void AMapCallbackWithNoMatch_IsSilent()
    {
        Assert.Empty(Errors(Module("""
            pure Walk(m: Map<String, Status>): Boolean
              verify "walks" { (Map<String, Status> { "a": Status.Online }) == true }
            {
              return m.any(kv => true);
            }
            """)));
    }

    /// <summary>A `match` over a `Map` callback parameter whose arms name no
    /// variant. A wildcard arm lowers, so the refusal must not reach it.</summary>
    [Fact]
    public void AWildcardOnlyMatchOverAMapCallback_IsSilent()
    {
        Assert.Empty(Errors(Module("""
            pure Walk(m: Map<String, Status>): Boolean
              verify "walks" { (Map<String, Status> { "a": Status.Online }) == true }
            {
              return m.any(kv => match kv {
                _ => true
              });
            }
            """)));
    }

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
        var errors = Errors("""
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

    /// <summary>A nested lambda whose OWN parameter types: the inner receiver is
    /// a `List`, so the inner parameter leaves the untyped set even though the
    /// outer one is in it.</summary>
    [Fact]
    public void ATypedInnerLambdaUnderAnUntypedOuterOne_IsSilent()
    {
        Assert.Empty(Errors(Module("""
            pure Walk(m: Map<String, Status>, xs: List<Status>): Boolean
              verify "walks" { (Map<String, Status> { "a": Status.Online }, [Status.Online]) == true }
            {
              return m.any(kv => xs.any(s => match s {
                Online => true
                Offline => false
              }));
            }
            """)));
    }
}
