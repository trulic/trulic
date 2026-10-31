using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The SILENCE half of TRULIC2124, run end to end.
/// </summary>
/// <remarks>
/// <para><c>docs/agents/testing.md</c> asks a new diagnostic for silence cases
/// that assert zero diagnostics and a clean emit-compile, and prefers
/// emit → Roslyn → execute over analyzer-only assertions. An analyzer-only
/// silence suite cannot see the two regressions that matter here: a shape that
/// starts emitting a WARNING, and a shape that stops LOWERING. The second is
/// the failure mode TRULIC2124 exists to remove — a program that passes
/// analysis and fails at Roslyn — so asserting it away with an error filter
/// would leave the guard blind to its own relapse.</para>
/// <para>So each fixture below runs the whole pipeline: analysis, emit, Roslyn,
/// and the happy-path <c>verify</c> row it carries. The assertion is zero
/// diagnostics at EVERY severity and a Verified row.</para>
/// <para>The sharpest of them is <c>Values</c>. TRULIC2124's message tells
/// every author to write it, so the remedy has to be exercised by something —
/// and `status: rejected` probes cannot carry it. The corpus half lives in
/// <c>probes/1033-a-map-walked-through-values</c>; this is the unit half.</para>
/// </remarks>
public class MapCallbackSilenceTests : IDisposable
{
    private readonly string _root;

    public MapCallbackSilenceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "trulic-map-silence-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    private const string Header = """
        module Test.MapSilence

        union Status {
          Online
          Offline
        }


        """;

    /// <summary>
    /// Runs the fixture through the pipeline and asserts it is silent at every
    /// severity and that its row actually ran.
    /// </summary>
    private void AssertRunsClean(string body, int rows = 1)
    {
        File.WriteAllText(
            Path.Combine(_root, "M.trulic"),
            (Header + body).ReplaceLineEndings("\n"));

        var run = VerifyRunner.Run(_root);

        // Every severity, not just Error. A warning here is a claim nobody
        // made, and the error-only filter is what let PR #1031's gate admit a
        // TRULIC2102 warning.
        Assert.Empty(run.Diagnostics);
        Assert.DoesNotContain(
            run.Diagnostics,
            d => string.Equals(d.Code, DiagnosticCodes.VariantPatternOverUntypedCallback, StringComparison.Ordinal));

        // The row EXECUTED. Emit, Roslyn and the runtime all answered, which is
        // the half an analyzer-only assertion cannot reach.
        Assert.Equal(rows, run.Results.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    /// <summary>
    /// The remedy for a variant arm over an entry: match the entry's VALUE. The
    /// arms qualify against the value's union, and the program runs (#1103).
    /// </summary>
    [Fact]
    public void MatchingTheEntryValue_RunsClean()
    {
        AssertRunsClean("""
            pure AnyOnline(m: Map<String, Status>): Boolean
              verify "matches the value" {
                (Map<String, Status> { "a": Status.Offline, "b": Status.Online }) == true
              }
            {
              return m.any(kv => match kv.Value {
                Online => true
                Offline => false
              });
            }
            """);
    }

    /// <summary>The same remedy over the entry a <c>Some(e)</c> arm binds from
    /// <c>m.min(…)</c>.</summary>
    [Fact]
    public void MatchingTheValueOfAnOptionalEntry_RunsClean()
    {
        AssertRunsClean("""
            pure FirstOnline(m: Map<String, Status>): Boolean
              verify "the first key's value" {
                (Map<String, Status> { "b": Status.Offline, "a": Status.Online }) == true
                (Map<String, Status> { "a": Status.Offline }) == false
                (Map<String, Status> { }) == false
              }
            {
              return match m.min(kv => kv.Key) {
                Some(e) => match e.Value {
                  Online => true
                  Offline => false
                }
                None => false
              };
            }
            """, rows: 3);
    }

    /// <summary>A user function called on a string's element and on an
    /// entry's key (UFCS) lowers over the typed element (#1103).</summary>
    [Fact]
    public void AFunctionCalledOnTheElement_RunsClean()
    {
        AssertRunsClean("""
            pure IsA(c: String): Boolean
              verify "a" {
                ("a") == true
              }
            {
              return c == "a";
            }

            pure AnyA(s: String, m: Map<String, Status>): Boolean
              verify "both walks" {
                ("bab", Map<String, Status> { "a": Status.Online }) == true
              }
            {
              return s.any(c => c.IsA()) && m.any(kv => kv.Key.IsA());
            }
            """, rows: 2);
    }

    /// <summary>
    /// A collated <c>sort</c> over a map orders the entries by the
    /// collation, not by the map's own key order. Swedish puts <c>Ä</c> after
    /// <c>Z</c>; English sorts it as <c>A</c>, so <c>Ärla</c> comes before <c>aron</c>. The map's own order is
    /// ordinal: <c>Zed</c>, <c>aron</c>, <c>Ärla</c>.
    /// </summary>
    [Fact]
    public void ACollatedSortOverAMap_RunsInTheCollationsOrder()
    {
        AssertRunsClean("""
            contextual Sorted(m: Map<String, Integer>): List<String>
              using [Collation]
              verify "Swedish" {
                (Map<String, Integer> { "Zed": 1, "aron": 2, "Ärla": 3 }, "sv-SE") == ["aron", "Zed", "Ärla"]
              }
              verify "English" {
                (Map<String, Integer> { "Zed": 1, "aron": 2, "Ärla": 3 }, "en-US") == ["Ärla", "aron", "Zed"]
              }
            {
              return m.sort(kv => kv.Key, Collation).map(kv => kv.Key);
            }

            pure Own(m: Map<String, Integer>): List<String>
              verify "the map's own order" {
                (Map<String, Integer> { "Zed": 1, "aron": 2, "Ärla": 3 }) == ["Zed", "aron", "Ärla"]
              }
            {
              return m.Keys;
            }
            """, rows: 3);
    }

    /// <summary>
    /// The remedy the diagnostic names. `Values` hands its callback a Trulic
    /// value, so the parameter types, the arms qualify, and the program runs.
    /// </summary>
    [Fact]
    public void WalkingValues_RunsClean()
    {
        AssertRunsClean("""
            pure AnyOnline(m: Map<String, Status>): Boolean
              verify "walks the values" {
                (Map<String, Status> { "a": Status.Online }) == true
                (Map<String, Status> { "a": Status.Offline }) == false
              }
            {
              return m.Values.any(s => match s {
                Online => true
                Offline => false
              });
            }
            """, rows: 2);
    }

    /// <summary>The other half of the remedy: `Keys` hands over the key type,
    /// which is a Trulic value too.</summary>
    [Fact]
    public void WalkingKeys_RunsClean()
    {
        AssertRunsClean("""
            pure HasShortKey(m: Map<String, Status>): Boolean
              verify "walks the keys" {
                (Map<String, Status> { "a": Status.Online }) == true
              }
            {
              return m.Keys.any(k => k.Length < 5);
            }
            """);
    }

    /// <summary>A `List` callback, typed from the element by #1032. The
    /// neighbouring case to every fire, and the one that breaks if the
    /// predicate ever reads "untyped" rather than "untyped CALLBACK".</summary>
    [Fact]
    public void AListCallbackMatch_RunsClean()
    {
        AssertRunsClean("""
            pure AnyOnline(xs: List<Status>): Boolean
              verify "walks a list" {
                ([Status.Offline, Status.Online]) == true
              }
            {
              return xs.any(s => match s {
                Online => true
                Offline => false
              });
            }
            """);
    }

    /// <summary>A `Map` callback with no `match`. The parameter is just as
    /// untyped; nothing names a variant, so nothing is refused — and the
    /// program lowers, which is why the refusal must not widen to the
    /// subject.</summary>
    [Fact]
    public void AMapCallbackWithNoMatch_RunsClean()
    {
        AssertRunsClean("""
            pure Any(m: Map<String, Status>): Boolean
              verify "walks" {
                (Map<String, Status> { "a": Status.Online }) == true
              }
            {
              return m.any(kv => true);
            }
            """);
    }

    /// <summary>A `match` over a `Map` callback parameter whose only arm is a
    /// wildcard. It lowers, so the refusal must not reach it.</summary>
    [Fact]
    public void AWildcardOnlyMatchOverAMapCallback_RunsClean()
    {
        AssertRunsClean("""
            pure Any(m: Map<String, Status>): Boolean
              verify "walks" {
                (Map<String, Status> { "a": Status.Online }) == true
              }
            {
              return m.any(kv => match kv {
                _ => true
              });
            }
            """);
    }

    /// <summary>
    /// A typed inner lambda under an untyped outer one: the inner receiver is a
    /// `List`, so the inner parameter LEAVES the untyped set even though the
    /// outer one is in it. This is the direction `BoundSites.Without` exists
    /// for.
    /// </summary>
    [Fact]
    public void ATypedInnerLambdaUnderAnUntypedOuterOne_RunsClean()
    {
        AssertRunsClean("""
            pure Any(m: Map<String, Status>, xs: List<Status>): Boolean
              verify "walks both" {
                (Map<String, Status> { "a": Status.Online }, [Status.Online]) == true
                (Map<String, Status> { "a": Status.Online }, [Status.Offline]) == false
              }
            {
              return m.any(kv => xs.any(s => match s {
                Online => true
                Offline => false
              }));
            }
            """, rows: 2);
    }
}
