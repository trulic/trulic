using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// #791 — a <c>Map</c> key must be orderable, and no user-declared type is.
/// <para>
/// <c>TrulicMap</c> is a sorted store (<c>keys</c> is documented as ascending key
/// order), so its key type must implement <c>IComparable</c>. A generated
/// <c>shape</c> or <c>union</c> record carries equality and not ordering, so a
/// user-declared key ANALYSES clean, EMITS C# Roslyn accepts, and throws when the
/// row runs — "At least one object must implement IComparable."
/// </para>
/// <para>
/// This tier is the only one that can see it. The <c>probes/</c> corpus classifies
/// on analysis plus emit-compiles, so it scores this program <c>clean</c>; the
/// construct matrix does the same. Only parse → analyze → emit → Roslyn → execute
/// reaches the throw, which is why the repro lives here rather than as a probe.
/// </para>
/// <para>
/// The <c>String</c> control is NOT skipped, deliberately: it proves the fold, the
/// harness and this file all work, so the two skipped tests are pinned against a
/// green sibling rather than against nothing.
/// </para>
/// </summary>
public class MapKeyOrderabilityPipelineTests : IDisposable
{
    private readonly string _tempDir;

    public MapKeyOrderabilityPipelineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-map-key-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    private void WriteSource(string fileName, string source) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), source);

    /// <summary>
    /// A built-in scalar key works. The control for both tests below.
    /// </summary>
    [Fact]
    public void AStringKeyedMap_FoldsAndCounts()
    {
        WriteSource("string-key.trulic", """
            module Test.StringKey

            pure Distinct(xs: List<String>): Integer
              verify "repeated keys collapse" {
                (["a", "a", "b"]) == 2
              }
            {
              return xs.fold(Map<String, Integer> { }, acc => k => acc.set(k, 1)).length;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
    }

    /// <summary>
    /// A per-union aggregate — <c>Dictionary&lt;Channel, decimal&gt;</c> in the host
    /// this was found in. Ordinary business code.
    /// </summary>
    [Fact(Skip = "Requires #791: a union Map key throws IComparable at run time")]
    public void AUnionKeyedMap_FoldsAndCounts()
    {
        WriteSource("union-key.trulic", """
            module Test.UnionKey

            union Channel {
              GoogleAds
              Meta
            }

            pure Distinct(xs: List<Channel>): Integer
              verify "repeated channels collapse" {
                ([Channel.GoogleAds, Channel.GoogleAds, Channel.Meta]) == 2
              }
            {
              return xs.fold(Map<Channel, Integer> { }, acc => k => acc.set(k, 1)).length;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
    }

    /// <summary>
    /// The composite key C# spells <c>Dictionary&lt;(Guid, int, int), _&gt;</c>. A
    /// <c>shape</c> is the natural Trulic spelling and is what makes the "Trulic needs
    /// tuples" diagnosis wrong — a tuple RETURN is already just a shape; only the key
    /// position is blocked.
    /// </summary>
    [Fact(Skip = "Requires #791: a shape Map key throws IComparable at run time")]
    public void AShapeKeyedMap_FoldsAndCounts()
    {
        WriteSource("shape-key.trulic", """
            module Test.ShapeKey

            shape PeriodKey {
              Year: Integer
              Month: Integer
            }

            pure Distinct(xs: List<PeriodKey>): Integer
              verify "distinct periods do not collapse" {
                ([PeriodKey { Year: 2026, Month: 1 }, PeriodKey { Year: 2026, Month: 2 }]) == 2
              }
            {
              return xs.fold(Map<PeriodKey, Integer> { }, acc => k => acc.set(k, 1)).length;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
    }
}
