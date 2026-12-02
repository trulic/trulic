using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A <c>match</c> arm names a union variant while its subject is a callback
/// lambda parameter. A callback over a <c>Map</c> receives an
/// <c>Entry&lt;K, V&gt;</c> (#1103), which declares no variants, so an arm
/// naming a variant of another union is TRULIC2098 (#1241, D16). A callback whose call has an untyped receiver has no type at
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
    /// and an entry declares no variants. The `filter` row reads its
    /// result's `.Length`, which also earns the #745 suggestion to write `count`
    /// (TRULIC6008, Info): that is the only other report, and only on that row.</summary>
    [Theory]
    [InlineData("any", "")]
    [InlineData("all", "")]
    [InlineData("filter", ".Length > 0")]
    [InlineData("map", ".Length > 0")]
    public void AVariantArmOverAMapCallback_IsRefused(string member, string toBoolean)
    {
        var diagnostics = Diagnostics(Module($$"""
            pure Walk(m: Map<String, Status>): Boolean
              verify "walks" { (Map<String, Status> { "a": Status.Online }) == true }
            {
              return m.{{member}}(kv => match kv {
                Online => true
                Offline => false
              }){{toBoolean}};
            }
            """));

        string[] expected = member == "filter"
            ? [DiagnosticCodes.ForeignUnionVariantPattern, DiagnosticCodes.ForeignUnionVariantPattern, DiagnosticCodes.CountByFilteredLength]
            : [DiagnosticCodes.ForeignUnionVariantPattern, DiagnosticCodes.ForeignUnionVariantPattern];
        Assert.Equal(expected, diagnostics.Select(d => d.Code).ToArray());
        var errors = diagnostics.Where(d => d.Code == DiagnosticCodes.ForeignUnionVariantPattern).ToList();
        Assert.Equal(
            "Pattern 'Online' is a variant of 'Status', and match subject 'kv' is an entry of a "
            + "'Map<String, Status>', which declares no variants. The arm can never match; write `_`, a "
            + "literal, a comparison, or a lowercase name such as `online` to bind the value.",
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
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diagnostic.Code);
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
        Assert.All(errors, d => Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, d.Code));
    }

    /// <summary>A callback whose call has a receiver nothing types has no
    /// type at all, so a variant arm over it answers to no union
    /// (TRULIC2124), bare or with a payload; a wildcard arm is not one.</summary>
    [Fact]
    public void AVariantArmOverACallbackOfAnUntypedReceiver_IsRefused()
    {
        var errors = Diagnostics(Module("""
            pure Walk(n: Integer): Boolean {
              return missing.any(x => match x {
                Online => true
                Offline(_) => true
                _ => false
              });
            }
            """)).Where(d => d.Code == DiagnosticCodes.VariantPatternOverUntypedCallback).ToList();

        Assert.Equal(["Online", "Offline"], errors.Select(d => d.Message.Split('\'')[1]));
        Assert.All(errors, d => Assert.Contains("'x' is a callback parameter", d.Message, StringComparison.Ordinal));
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
        Assert.All(errors, d => Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, d.Code));
        Assert.All(errors, d => Assert.Contains("'kv'", d.Message, StringComparison.Ordinal));
    }

    /// <summary>
    /// A <c>let</c> over a rejecting callee inside a function that rejects
    /// the same errors holds the success value, and the typed table types it
    /// so (#1241): the callback over it is typed by the receiver's element,
    /// and the arms answer to its union. This was <c>TRULIC2124</c> while the
    /// binder read the <c>let</c> as the callee's <c>Result</c>; the emitter
    /// unwraps the call before the <c>let</c>, so the host compiles it.
    /// </summary>
    [Fact]
    public void AVariantArmOverACallbackOnASuccessValue_IsTyped()
    {
        var errors = Diagnostics("""
            module Test.UntypedCallback

            error E {
              Bad
            }

            union Status {
              Online
              Offline
            }

            pure Send(n: Integer): List<Status>
              rejects E
              verify "returns" {
                (1) == [Status.Online]
                (-1) rejects E.Bad
              }
            {
              if (n < 0) { reject E.Bad; }
              return [Status.Online];
            }

            pure Pick(n: Integer): Boolean
              rejects E
              verify "picks" { (1) == true }
            {
              let s = Send(n);
              return s.any(x => match x {
                Online => true
                Offline => false
              });
            }
            """).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        Assert.Empty(errors);
    }

    // ---- silence ------------------------------------------------------------

    /// <summary>
    /// A `let` over an emitting callee — the shape
    /// `probes/640-emitting-callee-match-subject` holds, and the measured false
    /// positive of the earlier "bound and untyped" predicate while that `let`
    /// was untyped. A `let` never enters `UntypedCallbacks`, so this is silent
    /// by construction, whether or not the binder types it (it does, since
    /// #694).
    /// </summary>
    /// <remarks>
    /// What this asserts is narrower than cleanness and is the whole point —
    /// TRULIC2124 is not among its diagnostics, so this code did not widen into
    /// a case another owner holds.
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
