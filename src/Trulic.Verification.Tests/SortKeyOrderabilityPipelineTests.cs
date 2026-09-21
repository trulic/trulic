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
            union Choice { First(Value: Pair), Last }

            pure ShapeOrder(): Integer
              verify "shape fields" { () == 1 }
            {
              return [Pair { A: 2, B: 0 }, Pair { A: 1, B: 9 }].sort(x => x)[0].A;
            }

            pure UnionOrder(): Boolean
              verify "variant then payload" { () == true }
            {
              return [Choice.Last, Choice.First(Pair { A: 1, B: 9 })].sort(x => x)[0] == Choice.First(Pair { A: 1, B: 9 });
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }
}
