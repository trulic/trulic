using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// A <c>Map</c> key must be orderable. A built-in scalar key works
/// (<see cref="AStringKeyedMap_FoldsAndCounts"/>), and so does an alias over
/// one (<see cref="AnAliasKeyedMap_FoldsAndCounts"/>). A user-declared
/// <c>shape</c> or <c>union</c> key does not: it throws when the row runs
/// (#791).
/// <para>
/// <c>TrulicMap</c> is a sorted store (<c>keys</c> is documented as ascending key
/// order), so its key type must implement <c>IComparable</c>. A generated
/// <c>shape</c> or <c>union</c> record carries equality and not ordering, so a
/// user-declared key ANALYSES clean, EMITS C# Roslyn accepts, and throws when the
/// row runs — "At least one object must implement IComparable."
/// </para>
/// <para>
/// This tier is the only one that can see it. The <c>probes/</c> corpus classifies
/// on analysis plus emit-compiles, so it scores such a program <c>clean</c>; the
/// construct matrix does the same. Only parse → analyze → emit → Roslyn → execute
/// reaches the throw.
/// </para>
/// <para>
/// The two controls below are the side that works, and they hold the fold and
/// this harness green. #791 carries the union and shape rows.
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
    /// A built-in scalar key works.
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
    /// A refined alias over a built-in scalar orders as its base type does.
    /// #791's boundary table records the row — a constrained alias over
    /// <c>Decimal</c>, verified — and this test is what keeps the summary's
    /// claim from going stale in silence.
    ///
    /// <para>Two obligations, not one: the fold row, and the alias's own
    /// check-satisfiability obligation.</para>
    /// </summary>
    [Fact]
    public void AnAliasKeyedMap_FoldsAndCounts()
    {
        WriteSource("alias-key.trulic", """
            module Test.AliasKey

            error InvalidMoney {
              Negative(Why: String)
            }

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney.Negative("Money cannot be negative")

            pure Distinct(xs: List<Money>): Integer
              verify "repeated amounts collapse" {
                ([1.50, 1.50, 2.00]) == 2
              }
            {
              return xs.fold(Map<Money, Integer> { }, acc => k => acc.set(k, 1)).length;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, result =>
            Assert.Equal(VerificationState.Verified, result.State));
        Assert.Contains(run.Results, result => result.TargetFunction == "Test.AliasKey.Distinct");
        Assert.Contains(run.Results, result =>
            result.EntryName == "vc.check.Money"
            && result.Claim == ModuleVcClaim.CheckSatisfiability);
    }

    [Fact]
    public void ShapeKeys_OrderLexicographicallyByDeclarationOrder()
    {
        WriteSource("shape-key.trulic", """
            module Test.ShapeKey

            shape Key { Major: Integer, Minor: Integer }

            pure Ordered(xs: List<Key>): Boolean
              verify "later field orders and equal keys collapse" {
                ([Key { Major: 1, Minor: 2 }, Key { Major: 1, Minor: 1 }, Key { Major: 1, Minor: 1 }]) == true
              }
            {
              let map = xs.fold(Map<Key, Integer> { }, acc => k => acc.set(k, k.Minor));
              return map.keys[0] == Key { Major: 1, Minor: 1 } && map.keys[1] == Key { Major: 1, Minor: 2 } && map.length == 2;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
    }

    [Fact]
    public void UnionKeys_OrderByVariantThenPayloadAndCollapseEqualKeys()
    {
        WriteSource("union-key.trulic", """
            module Test.UnionKey

            union Key { Alpha(Major: Integer, Minor: Integer), Beta }

            pure Summary(xs: List<Key>): Boolean
              verify "variant order and key identity" {
                ([Key.Beta, Key.Alpha { Major: 1, Minor: 2 }, Key.Alpha { Major: 1, Minor: 1 }, Key.Alpha { Major: 1, Minor: 1 }]) == true
              }
            {
              let map = xs.fold(Map<Key, Integer> { }, acc => k => acc.set(k, 1));
              return map.keys[0] == Key.Alpha { Major: 1, Minor: 1 } && map.keys[1] == Key.Alpha { Major: 1, Minor: 2 } && map.keys[2] == Key.Beta && map.length == 3;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
    }

    [Fact]
    public void ComputedUnionKey_MapLiteralExecutes()
    {
        WriteSource("literal-key.trulic", """
            module Test.LiteralKey

            union Channel { Alpha, Beta }

            pure One(key: Channel): Boolean
              verify "computed key" { (Channel.Beta) == true }
            {
              return Map<Channel, Integer> { key: 1 }.containsKey(key);
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
    }

    [Fact]
    public void InstantiatedGenericShape_OrdersByItsConcreteArgument()
    {
        WriteSource("generic-key.trulic", """
            module Test.GenericKey

            shape Box<T> { Value: T }

            pure First(): Integer
              verify "concrete argument supplies ordering" { () == 1 }
            {
              let map = Map<Box<Integer>, Integer> { Box<Integer> { Value: 2 }: 2, Box<Integer> { Value: 1 }: 1 };
              return map.keys[0].Value;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
    }

    [Fact]
    public void ProductionPipeline_RejectsEveryUnsupportedMapAndSortKey()
    {
        WriteSource("types.trulic", """
            module Test.OrderabilityTypes
            shape Box<T> { Value: T }
            """);
        WriteSource("bad-keys.trulic", """
            module Test.BadKeys
            import Test.OrderabilityTypes { Box }

            shape Holder { Values: Map<List<Integer>, Integer> }
            trait ImportedContract { Values: Map<Box<List<Integer>>, Integer> }

            pure SortOptions(xs: List<Option<Integer>>): Integer
              verify "not reached" { ([]) == 0 }
            { let sorted = xs.sort(x => x); return xs.length; }
            pure SortLists(xs: List<List<Integer>>): Integer
              verify "not reached" { ([]) == 0 }
            { let sorted = xs.sort(x => x); return xs.length; }
            pure SortMaps(xs: List<Map<String, Integer>>): Integer
              verify "not reached" { ([]) == 0 }
            { let sorted = xs.sort(x => x); return xs.length; }

            pure Sentinel(): Integer
              verify "analysis errors prevent execution" { () == 1 }
            { return 1; }
            """);

        var run = VerifyRunner.Run(_tempDir);
        var errors = run.Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .OrderBy(diagnostic => diagnostic.Location.Line)
            .ThenBy(diagnostic => diagnostic.Location.Column)
            .ToList();

        Assert.True(errors.Count == 5,
            $"Expected five orderability errors:{Environment.NewLine}"
            + string.Join(Environment.NewLine, errors.Select(error =>
                $"{error.Code} ({error.Location.Line},{error.Location.Column}): {error.Message}")));
        Assert.All(errors, diagnostic => Assert.Equal(DiagnosticCodes.UnorderableKey, diagnostic.Code));
        Assert.Contains(errors, diagnostic => diagnostic.Message.Contains("Map key `List<Integer>`", StringComparison.Ordinal));
        Assert.Contains(errors, diagnostic => diagnostic.Message.Contains("Map key `Box<List<Integer>>`", StringComparison.Ordinal)
            && diagnostic.Message.Contains("List<Integer>", StringComparison.Ordinal));
        Assert.Contains(errors, diagnostic => diagnostic.Message.Contains("Sort key `Option<Integer>`", StringComparison.Ordinal));
        Assert.Contains(errors, diagnostic => diagnostic.Message.Contains("Sort key `List<Integer>`", StringComparison.Ordinal));
        Assert.Contains(errors, diagnostic => diagnostic.Message.Contains("Sort key `Map<String, Integer>`", StringComparison.Ordinal));
        Assert.Equal(
            [(4, 28), (5, 38), (9, 24), (12, 24), (15, 24)],
            errors.Select(error => (error.Location.Line, error.Location.Column)).ToList());
        Assert.Equal(5, run.Diagnostics.Count);
        Assert.Empty(run.Results);
    }
}
