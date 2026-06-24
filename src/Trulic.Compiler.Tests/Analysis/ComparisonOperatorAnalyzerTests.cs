using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="ComparisonOperatorAnalyzer"/> (#404): an ordering
/// operator (<c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c>) in a verify /
/// conjecture row whose verified function's success type has no defined
/// ordering (e.g. <c>Bytes</c>) is rejected with a located TRULIC2055
/// diagnostic instead of crashing the manifest emitter with an
/// <c>InvalidOperationException</c>.
/// </summary>
public class ComparisonOperatorAnalyzerTests
{
    private static System.Collections.Generic.IReadOnlyList<Diagnostic> Analyze(string src) =>
        ComparisonOperatorAnalyzer.Analyze(TrulicParser.Parse(src));

    [Theory]
    [InlineData("<")]
    [InlineData("<=")]
    [InlineData(">")]
    [InlineData(">=")]
    public void Flags_OrderingOperator_OnBytesSuccessType(string op)
    {
        var d = Analyze($$"""
            extern module Test.Ext impl "M.impl.cs"

            public extern Sha256(data: Bytes): Bytes
              verify "ordering" {
                (Bytes.Empty) {{op}} Bytes.FromHex("0102")
              }
            """);

        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.UnsupportedComparisonOperator, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("Bytes", hit.Message);
        Assert.Contains(op, hit.Message);
        // Location points at the offending row, not (0,0).
        Assert.True(hit.Location.Line > 0);
    }

    [Fact]
    public void Allows_Equality_OnBytesSuccessType()
    {
        // == / != are the meaningful comparisons on Bytes (structural).
        var d = Analyze("""
            extern module Test.Ext impl "M.impl.cs"

            public extern Sha256(data: Bytes): Bytes
              verify "vector" {
                (Bytes.Empty) == Bytes.FromHex("00ff")
              }
            """);

        Assert.Empty(d);
    }

    [Fact]
    public void Allows_OrderingOperator_OnIntegerSuccessType()
    {
        // Integer has a defined ordering — ordering rows are fine there.
        var d = Analyze("""
            module T

            pure Double(n: Integer): Integer
              verify "monotone" {
                (3) > 5
              }
            {
              return n * 2;
            }
            """);

        Assert.Empty(d);
    }

    [Fact]
    public void Flags_OrderingOperator_OnAliasOverBytes()
    {
        // An alias over Bytes inherits Bytes's lack of ordering.
        var d = Analyze("""
            extern module Test.Ext impl "M.impl.cs"

            type Digest: Bytes

            public extern Hash(data: Bytes): Digest
              verify "ordering" {
                (Bytes.Empty) < Bytes.FromHex("0102")
              }
            """);

        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.UnsupportedComparisonOperator, hit.Code);
    }

    [Fact]
    public void CrossModuleAliasCollision_ResolvesInDeclaringModuleScope()
    {
        // Two modules declare a same-named alias `Digest` over different bases.
        // Resolution is scoped per declaring module, so the Integer alias can no
        // longer (depending on processing order) mask the Bytes one.
        var bytesMod = TrulicParser.Parse("""
            extern module Hashing impl "H.impl.cs"
            type Digest: Bytes
            public extern Hash(data: Bytes): Digest
              verify "ordering" {
                (Bytes.Empty) < Bytes.FromHex("0102")
              }
            """);
        var intMod = TrulicParser.Parse("""
            module Counting
            type Digest: Integer
            pure Count(n: Integer): Digest
              verify "monotone" { (3) > 5 }
            { return n; }
            """);
        var both = new[] { bytesMod, intMod };

        // The Bytes-aliased module is still flagged for the ordering row.
        var bytesDiags = ComparisonOperatorAnalyzer.Analyze(bytesMod, both);
        Assert.Single(bytesDiags, d => d.Code == DiagnosticCodes.UnsupportedComparisonOperator);

        // The Integer-aliased module is orderable — the foreign Bytes alias
        // must not bleed in and produce a false positive.
        var intDiags = ComparisonOperatorAnalyzer.Analyze(intMod, both);
        Assert.Empty(intDiags);
    }
}
