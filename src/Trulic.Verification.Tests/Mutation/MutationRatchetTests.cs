using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// The `--fail-on-new` Logic-Hash ratchet's stored side: the baseline file is
/// deterministic and sorted, round-trips, declines (null) on anything it
/// cannot positively read, and <see cref="MutationRatchet.IsNew"/> classifies
/// the full (current, stored) grid — absent-anywhere and changed are new,
/// only a byte-equal stored hash is tolerated debt.
/// </summary>
public sealed class MutationRatchetTests
{
    private const string Source = """
        module Probe.RatchetFixture

        /// Identity.
        pure Same(n: Integer): Integer
          verify "identity" {
            (1) == 1
          }
        {
          return n;
        }

        /// Successor.
        pure Next(n: Integer): Integer
          verify "successor" {
            (1) == 2
          }
        {
          return n + 1;
        }
        """;

    private static Trulic.Compiler.Ast.ModuleDecl ParseFixture()
    {
        var (module, diagnostics) = TrulicParser.TryParse(Source);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);
        // Analysis-clean gate: the ratchet keys on the same reference graph
        // the analyzed pipeline uses, so the fixture must be a program the
        // pipeline would accept.
        var analysis = SemanticAnalyzer.Analyze(new[] { module! });
        Assert.DoesNotContain(analysis.Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        return module!;
    }

    [Fact]
    public void WriteBaseline_IsSortedDeterministicAndRoundTrips()
    {
        var module = ParseFixture();

        var first = MutationRatchet.WriteBaseline(new[] { module });
        var second = MutationRatchet.WriteBaseline(new[] { module });
        Assert.Equal(first, second);

        var stored = MutationRatchet.ReadBaseline(first);
        Assert.NotNull(stored);
        // Both declarations, keyed by FQN, hashes in the canonical 16-hex form.
        var expected = LogicHasher.ComputeTargetHashes(new[] { module });
        Assert.Equal(
            expected.Keys.OrderBy(k => k, StringComparer.Ordinal),
            stored!.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (fqn, hash) in expected)
            Assert.Equal(MutationRunExporter.FormatLogicHash(hash), stored[fqn]);

        // The serialized key order is itself sorted (diff-friendly file).
        using var doc = JsonDocument.Parse(first);
        var keys = doc.RootElement.GetProperty("Declarations").EnumerateObject()
            .Select(p => p.Name).ToList();
        Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), keys);

        // A committed baseline ends with a newline (.editorconfig), and the
        // WRITER puts it there: the file has to reproduce byte for byte from
        // `--write-baseline`, so a newline added by hand would make the next
        // regeneration a diff. A bare line feed, never Environment.NewLine,
        // because the rest of the content does not vary by platform.
        Assert.EndsWith("}\n", first, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", first, StringComparison.Ordinal);
        // And the reader still takes it: a trailing newline is not garbage.
        Assert.NotNull(MutationRatchet.ReadBaseline(first));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("""{ "SchemaVersion": "9.9", "Declarations": {} }""")]
    [InlineData("""{ "Declarations": { "A.B": "0000000000000000" } }""")]
    // A malformed stored HASH is a decline too — flowing it into IsNew's
    // string compare would misreport the declaration as changed (a gate
    // failure, exit 3) instead of the malformed-baseline rejection (exit 1)
    // the --fail-on-new contract promises.
    [InlineData("""{ "SchemaVersion": "0.1", "Declarations": { "A.B": "not-a-hash" } }""")]
    [InlineData("""{ "SchemaVersion": "0.1", "Declarations": { "A.B": "00000000DEADBEEF" } }""")]
    [InlineData("""{ "SchemaVersion": "0.1", "Declarations": { "A.B": "0000" } }""")]
    [InlineData("""{ "SchemaVersion": "0.1", "Declarations": { "A.B": "00000000000000000" } }""")]
    [InlineData("""{ "SchemaVersion": "0.1", "Declarations": { "Ok": "0000000000000000", "Bad": "" } }""")]
    public void ReadBaseline_DeclinesOnAnythingItCannotPositivelyRead(string text)
    {
        Assert.Null(MutationRatchet.ReadBaseline(text));
    }

    [Fact]
    public void IsNew_ClassifiesTheFullGrid()
    {
        var current = new Dictionary<string, ulong>(StringComparer.Ordinal)
        {
            ["M.Unchanged"] = 0x1UL,
            ["M.Changed"] = 0x2UL,
            ["M.Unstored"] = 0x3UL,
        };
        var stored = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["M.Unchanged"] = MutationRunExporter.FormatLogicHash(0x1UL),
            ["M.Changed"] = MutationRunExporter.FormatLogicHash(0xFUL),
            ["M.Retired"] = MutationRunExporter.FormatLogicHash(0x4UL),
        };

        // The full (current, stored) grid: only a byte-equal stored hash is
        // tolerated; changed, never-stored, and not-currently-hashable are new.
        Assert.False(MutationRatchet.IsNew("M.Unchanged", current, stored));
        Assert.True(MutationRatchet.IsNew("M.Changed", current, stored));
        Assert.True(MutationRatchet.IsNew("M.Unstored", current, stored));
        Assert.True(MutationRatchet.IsNew("M.Retired", current, stored));
    }
}
