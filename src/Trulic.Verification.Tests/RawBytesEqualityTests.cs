using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The one position `Bytes` content equality does not reach: a BARE
/// <c>Bytes</c> operand of <c>==</c> in domain logic (#723).
///
/// <para>Value equality lives in the emitted type (ADR-0020), so every
/// composite carrying a <c>Bytes</c> compares by content. A bare operand goes
/// through no emitted record — <c>ExpressionEmitter.EmitBinary</c> lowers it to
/// C# <c>byte[] == byte[]</c>, which is reference identity. Analysis is clean
/// and the emitted C# compiles, so the program is simply wrong.</para>
///
/// <para>The companion test below is NOT skipped: it pins the composite half,
/// so the pair states the boundary exactly rather than describing it in
/// prose.</para>
/// </summary>
public class RawBytesEqualityTests : IDisposable
{
    private readonly string _tempDir;

    public RawBytesEqualityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-raw-bytes-eq-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    [Fact(Skip = "Requires #723: a bare Bytes operand of == still compares by reference")]
    public void ABareBytesComparison_ComparesByContent()
    {
        WriteSource("raw.trulic", """
            module Test.RawBytesEquality

            pure SameBytes(a: Bytes, b: Bytes): Boolean
              verify "two equal byte strings are equal" {
                (Bytes.FromHex("00ff"), Bytes.FromHex("00ff")) == true
              }
            {
              return a == b;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "two equal byte strings").State);
    }

    [Fact]
    public void AShapeCarryingBytes_ComparesByContent_InDomainLogic()
    {
        // The other side of the boundary, and the reason the skip above is a
        // boundary rather than a gap in the same mechanism: the comparison here
        // reaches an emitted record, which knows how to compare itself.
        WriteSource("composite.trulic", """
            module Test.CompositeBytesEquality

            shape Blob {
              Content: Bytes
            }

            pure SameBlob(a: Blob, b: Blob): Boolean
              verify "two blobs of equal content are equal" {
                (Blob { Content: Bytes.FromHex("00ff") }, Blob { Content: Bytes.FromHex("00ff") }) == true
              }
              verify "two blobs of differing content are not" {
                (Blob { Content: Bytes.FromHex("00ff") }, Blob { Content: Bytes.FromHex("0100") }) == false
              }
            {
              return a == b;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "equal content are equal").State);
        Assert.Equal(VerificationState.Verified, Row(run, "differing content are not").State);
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
