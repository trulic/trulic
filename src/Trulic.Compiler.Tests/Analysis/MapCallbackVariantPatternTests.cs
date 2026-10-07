using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A <c>match</c> arm names a union variant while its subject is a callback
/// lambda parameter. A callback over a <c>Map</c> receives an
/// <c>Entry&lt;K, V&gt;</c> (#1103), which declares no variants, so the arm is
/// TRULIC2100. A callback whose call has an untyped receiver has no type at
/// all, and the arm is TRULIC2124.
/// </summary>
/// <remarks>
/// <para><b>The silence half is the load-bearing one, and it is not here.</b>
/// <c>MapCallbackSilenceTests</c> in the E2E assembly runs every silent shape
/// through emit → Roslyn → execute and asserts zero diagnostics at EVERY
/// severity, which is what <c>docs/agents/testing.md</c> asks and what an
/// analyzer-only assertion cannot give. The corpus half is
/// <c>probes/1033-a-map-walked-through-values</c> and
/// <c>probes/1032-variant-pattern-over-a-map-callback</c>.</para>
/// <para>What stays here is the FIRE half, plus the one silent case that is
/// not a working program: <see cref="AMatchOverAnUntypeableLet_DoesNotReachThisCode"/>
/// asserts only that TRULIC2124 is absent from a module another owner refuses.
/// The predicate is <c>BoundSite.UntypedCallbacks</c>.</para>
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

    /// <summary>Every walk a `Map` offers a callback hands the lambda an entry,
    /// and an entry declares no variants.</summary>
    [Theory]
    [InlineData("any", "")]
    [InlineData("all", "")]
    [InlineData("filter", ".length > 0")]
    [InlineData("map", ".length > 0")]
    public void AVariantArmOverAMapCallback_IsRefused(string member, string toBoolean)
    {
        var errors = Diagnostics(Module($$"""
            pure Walk(m: Map<String, Status>): Boolean
              verify "walks" { (Map<String, Status> { "a": Status.Online }) == true }
            {
              return m.{{member}}(kv => match kv {
                Online => true
                Offline => false
              }){{toBoolean}};
            }
            """));

        Assert.All(errors, d => Assert.Equal(DiagnosticCodes.UnknownVariantPattern, d.Code));
        Assert.Equal(2, errors.Count);
        Assert.Equal(
            "Pattern 'Online' names no variant: match subject 'kv' is an entry of a 'Map<String, Status>', "
            + "which declares no variants, and Trulic has no binding pattern. The arm can never match; "
            + "write `_`, a literal or a comparison, and read the subject in a guard.",
            errors[0].Message);
        Assert.Equal(new Ast.SourceLocation(11, 5), errors[0].Location);
    }

    /// <summary>A guard changes nothing: an entry still declares no
    /// variants.</summary>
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
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diagnostic.Code);
    }

    /// <summary>`fold` is curried, and the ELEMENT stage is the entry, so the
    /// refusal reaches the inner lambda rather than the accumulator.</summary>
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
        Assert.All(errors, d => Assert.Equal(DiagnosticCodes.UnknownVariantPattern, d.Code));
    }

    /// <summary>The arm over the entry's VALUE answers to the value's union,
    /// so the remedy is clean. <c>MapCallbackSilenceTests.MatchingTheEntryValue_RunsClean</c>
    /// runs it through emit and the host.</summary>
    [Fact]
    public void AVariantArmOverTheEntryValue_IsClean() =>
        Assert.Empty(Diagnostics(Module("""
            pure Walk(m: Map<String, Status>): Boolean
              verify "walks" { (Map<String, Status> { "a": Status.Online }) == true }
            {
              return m.any(kv => match kv.Value {
                Online => true
                Offline => false
              });
            }
            """)));

    /// <summary>
    /// A `Map` callback NESTED inside a typed `List` callback is typed too, so
    /// the entry reaches past the first lambda.
    /// </summary>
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
        Assert.All(errors, d => Assert.Equal(DiagnosticCodes.UnknownVariantPattern, d.Code));
        Assert.All(errors, d => Assert.Contains("'kv'", d.Message, StringComparison.Ordinal));
    }

    /// <summary>
    /// A callback whose call has an UNTYPED receiver has no type at all: the
    /// receiver is a <c>let</c> over an emitting callee, which the binder does
    /// not type (<c>probes/640-emitting-callee-match-subject</c>).
    /// </summary>
    [Fact]
    public void AVariantArmOverAnUntypedCallback_IsRefused()
    {
        var errors = Diagnostics("""
            module Test.UntypedCallback

            union Ping {
              Pinged(N: Integer)
            }

            union Status {
              Online
              Offline
            }

            pure Send(n: Integer): List<Status>
              verify "emits and returns" {
                (1) == [Status.Online] emits [Ping.Pinged { N: 1 }]
              }
            {
              emit Ping.Pinged { N: n };
              return [Status.Online];
            }

            pure Pick(n: Integer): Boolean
              verify "picks" { (1) == true }
            {
              let s = Send(n);
              return s.any(x => match x {
                Online => true
                Offline => false
              });
            }
            """).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        Assert.Equal(2, errors.Count);
        Assert.All(errors, d => Assert.Equal(DiagnosticCodes.VariantPatternOverUntypedCallback, d.Code));
        Assert.Equal(
            "Match arm names variant 'Online', but 'x' is a callback parameter with no Trulic type: "
            + "nothing types the receiver of its call, so the arm answers to no union.",
            errors[0].Message);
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
