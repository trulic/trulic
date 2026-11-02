using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A field named like its union type (<c>Phase: Phase</c>) reads in a check
/// as the language reads it (Codex round 3 on #1286): <c>Phase == Phase.Open</c>
/// is the field on the left and the union's case on the right. Read as a
/// projection <c>Open</c> off the field, the case was an integer, and the
/// check's satisfiability failed to encode (<c>TRULIC8001</c>).
/// </summary>
public sealed class FieldNamedLikeItsUnionTests
{
    private static readonly Lazy<VerifyRun> SharedRun = new(RunAll);

    private static VerifyRun RunAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-field-like-union-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Door.trulic"), Door);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string Door = """
        module Fu.Door

        union Phase {
          Open
          Shut
        }

        shape Door {
          Phase: Phase
          N: Integer

          check N > 0 || Phase == Phase.Open rejects Closed
        }

        shape Stuck {
          Phase: Phase

          check Phase == Phase.Open && Phase == Phase.Shut rejects Never
        }
        """;

    private static VerificationResult Check(string entry) =>
        Assert.Single(SharedRun.Value.Results, r => r.EntryName == entry);

    [Fact]
    public void AFieldNamedLikeItsUnion_ReadsTheCaseOnTheRight()
    {
        var result = Check("vc.check.Door");
        Assert.True(result.State == VerificationState.Verified, $"{result.State}: {result.Message}");
        Assert.DoesNotContain(SharedRun.Value.ModuleDiagnostics, d => d.Diagnostic.Code == "TRULIC8001");
    }

    /// <summary>The field is read on the left: a record whose field is two
    /// cases at once is uninhabited.</summary>
    [Fact]
    public void TheFieldIsReadOnTheLeft()
    {
        var result = Check("vc.check.Stuck");
        Assert.True(result.State == VerificationState.Failed, $"{result.State}: {result.Message}");
    }
}
