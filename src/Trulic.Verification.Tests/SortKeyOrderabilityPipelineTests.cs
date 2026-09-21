using System;
using System.IO;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

public sealed class SortKeyOrderabilityPipelineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(), "trulic-sort-key-" + Guid.NewGuid().ToString("N"));

    public SortKeyOrderabilityPipelineTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ShapeAndUnionKeys_UseTheirDeclaredOrder()
    {
        File.WriteAllText(Path.Combine(_tempDir, "sort-key.trulic"), """
            module Test.SortKey

            shape Pair { A: Integer, B: Integer }
            union Choice { First(A: Integer, B: Integer), Last }

            pure ShapeOrder(): Boolean
              verify "later shape field" { () == true }
            {
              let sorted = [Pair { A: 1, B: 2 }, Pair { A: 1, B: 1 }].sort(x => x);
              return sorted[0] == Pair { A: 1, B: 1 } && sorted[1] == Pair { A: 1, B: 2 };
            }

            pure UnionOrder(): Boolean
              verify "variant then later payload" { () == true }
            {
              let sorted = [Choice.Last, Choice.First { A: 1, B: 2 }, Choice.First { A: 1, B: 1 }].sort(x => x);
              return sorted[0] == Choice.First { A: 1, B: 1 } && sorted[1] == Choice.First { A: 1, B: 2 } && sorted[2] == Choice.Last;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }
}
