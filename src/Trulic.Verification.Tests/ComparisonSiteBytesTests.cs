using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// One cell for each verify-expectation site that COMPARES a value, carrying a
/// <c>Bytes</c> below its top level.
///
/// <para>The comparison is no longer written per site: each emitted record
/// compares itself, so every site inherits the same answer. These cells pin
/// that inheritance — a site that grows its own comparison again fails
/// here.</para>
///
/// <para>Each cell reproduces a defect that had no issue: an <c>emits</c> event
/// field, an <c>==</c> expectation, an <c>is { }</c> pattern and a list
/// membership test each compared a <c>Bytes</c> by REFERENCE, so a correct row
/// failed. Nothing but these cells records them.</para>
///
/// <para>The <c>rejects</c> site is NOT covered here. It compares a payload
/// only once the expectation classifier lands (#589), so a cell written now
/// could not go red for the right reason.</para>
/// </summary>
public class ComparisonSiteBytesTests : IDisposable
{
    private readonly string _tempDir;

    public ComparisonSiteBytesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-sites-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AnEmitsRow_ComparesAnEventsBytesFieldByContent()
    {
        WriteSource("emits.trulic", """
            module Test.EmitsBytes

            union Ev {
              Hashed(H: Bytes)
            }

            pure Hash(n: Integer): Integer
              verify "the event carries the bytes the code emitted" {
                (1) == 1 emits [
                  Ev.Hashed { H: Bytes.FromHex("00ff") },
                ]
              }
              verify "a different payload is not the one emitted" {
                (1) == 1 emits [
                  Ev.Hashed { H: Bytes.FromHex("0100") },
                ]
              }
            {
              emit Ev.Hashed(Bytes.FromHex("00ff"));
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "the bytes the code emitted").State);
        Assert.Equal(VerificationState.Failed, Row(run, "not the one emitted").State);
    }

    [Fact]
    public void AnEqualityRow_ComparesAShapeCarryingBytesByContent()
    {
        // The top-level `Bytes` return already compared by content. A shape
        // CARRYING one did not: the comparison reached the record, and the
        // record compared its member by reference.
        WriteSource("equality.trulic", """
            module Test.EqualityBytes

            shape Blob {
              Content: Bytes
            }

            pure Wrap(n: Integer): Blob
              verify "the shape the code returns" {
                (1) == Blob { Content: Bytes.FromHex("00ff") }
              }
              verify "a shape the code does not return" {
                (1) == Blob { Content: Bytes.FromHex("0100") }
              }
            {
              return Blob { Content: Bytes.FromHex("00ff") };
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "the shape the code returns").State);
        Assert.Equal(VerificationState.Failed, Row(run, "does not return").State);
    }

    [Fact]
    public void APatternRow_ComparesABytesFieldByContent()
    {
        WriteSource("pattern.trulic", """
            module Test.PatternBytes

            shape Blob {
              Content: Bytes
              Label: String
            }

            pure Wrap(n: Integer): Blob
              verify "the field the code produced" {
                (1) is { Content: Bytes.FromHex("00ff") }
              }
              verify "a field the code did not produce" {
                (1) is { Content: Bytes.FromHex("0100") }
              }
            {
              return Blob { Content: Bytes.FromHex("00ff"), Label: "b" };
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "the field the code produced").State);
        Assert.Equal(VerificationState.Failed, Row(run, "did not produce").State);
    }

    [Fact]
    public void AListMembershipTest_FindsABytesElementByContent()
    {
        // `contains` is an equality site like any other, and §3.7.5 says it
        // follows the element's declared equality. The immutable list's own
        // Contains uses the host default comparer, so it missed a byte string
        // the list held.
        WriteSource("contains.trulic", """
            module Test.ContainsBytes

            pure Known(known: List<Bytes>, probe: Bytes): Boolean
              verify "a byte string the list holds is found" {
                ([Bytes.FromHex("00ff"), Bytes.FromHex("aa")], Bytes.FromHex("00ff")) == true
              }
              verify "a byte string the list does not hold is not" {
                ([Bytes.FromHex("00ff"), Bytes.FromHex("aa")], Bytes.FromHex("0100")) == false
              }
            {
              return known.contains(probe);
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "the list holds is found").State);
        Assert.Equal(VerificationState.Verified, Row(run, "does not hold is not").State);
    }

    [Fact]
    public void AFailingEmitsRow_RendersItsBytesFieldAsContent()
    {
        // The comparison moved to content, so these rows can now FAIL — and a
        // failure a reader cannot act on is not a fix. A raw `Bytes` field
        // reaches ctx.Fail without passing through any emitted record, so it
        // rendered as its type name on both sides.
        WriteSource("emitsrender.trulic", """
            module Test.EmitsRender

            union Ev {
              Hashed(H: Bytes)
            }

            pure Hash(n: Integer): Integer
              verify "an event payload the code never emits" {
                (1) == 1 emits [
                  Ev.Hashed { H: Bytes.FromHex("0100") },
                ]
              }
            {
              emit Ev.Hashed(Bytes.FromHex("00ff"));
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        var row = Row(run, "never emits");
        Assert.Equal(VerificationState.Failed, row.State);
        Assert.Contains("00ff", row.Actual ?? "", StringComparison.Ordinal);
        Assert.Contains("0100", row.Expected ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void AFailingPatternRow_NamesTheFieldThatMismatched()
    {
        // A pattern row reports WHICH field mismatched rather than the two
        // values — its contract for every type, unchanged here. Pinned so the
        // rendering fixes above cannot silently narrow it to a bare
        // "<pattern>" that names nothing.
        WriteSource("patternrender.trulic", """
            module Test.PatternRender

            shape Blob {
              Content: Bytes
            }

            pure Wrap(n: Integer): Blob
              verify "a field the code did not produce" {
                (1) is { Content: Bytes.FromHex("0100") }
              }
            {
              return Blob { Content: Bytes.FromHex("00ff") };
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        var row = Row(run, "did not produce");
        Assert.Equal(VerificationState.Failed, row.State);
        Assert.Contains("Content", row.Actual ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void AFieldNamedLikeARuntimeHelper_StillEmitsCompilingCode()
    {
        // The emitted equality and rendering name runtime types, and a record's
        // own member wins over a type name in that position — so a field called
        // `TrulicEquality` bound the helper call to a string. Legal Trulic
        // emitting invalid C# is the invariant this repository is built around.
        WriteSource("shadow.trulic", """
            module Test.HelperShadow

            shape Odd {
              TrulicEquality: String
              TrulicRender: String
            }

            pure Make(n: Integer): Odd
              verify "builds the shape the code returns" {
                (1) == Odd { TrulicEquality: "a", TrulicRender: "b" }
              }
            {
              return Odd { TrulicEquality: "a", TrulicRender: "b" };
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "the shape the code returns").State);
    }

    [Fact]
    public void ATypeNamedLikeARuntimeHelper_StillEmitsACompilingManifest()
    {
        // The manifest's comparison sites name the runtime helpers, and the
        // manifest is emitted into the MODULE's namespace — so a declared type
        // called `TrulicEquality` wins over the `using Trulic.Runtime;` and the
        // helper call binds to the domain shape. The record emitter has the
        // same exposure through a member name; this cell is the manifest's.
        WriteSource("typeshadow.trulic", """
            module Test.TypeShadow

            shape TrulicEquality {
              Value: String
            }

            shape TrulicRender {
              Value: String
            }

            pure Pick(n: Integer): TrulicEquality
              verify "builds the value the code returns" {
                (1) == TrulicEquality { Value: "a" }
              }
            {
              return TrulicEquality { Value: "a" };
            }

            pure Twice(n: Integer): Integer
              verify "orders the value the code returns" {
                (2) <= 5
              }
            {
              return n * 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "builds the value").State);
        // The ordering row renders its expected side INSIDE an interpolation
        // hole, which is a second position the qualified name has to survive.
        Assert.Equal(VerificationState.Verified, Row(run, "orders the value").State);
    }

    private static void AssertAnalysisClean(VerifyRun run)
    {
        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    private static VerificationResult Row(VerifyRun run, string nameFragment) =>
        run.Results.Single(r =>
            r.EntryName.Contains(
                nameFragment.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase));

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
