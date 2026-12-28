using Microsoft.CodeAnalysis;

namespace Trulic.Analyzers.Tests;

/// <summary>
/// Covers #1560 (explicit C# default diagnostics for constrained aliases across every spelling,
/// classification, and assembly layout) and #1775 (cross-assembly parity with in-host builds).
/// </summary>
public sealed class AliasDefaultAnalyzerTests
{
    private const string AliasModule = """
        module Host.Aliases

        type NonNeg: Integer
          check value >= 0 rejects Negative("must be non-negative")

        type Positive: Integer
          check value > 0 rejects NotPositive("must be positive")

        type Code: String
          check value.Length == 3 rejects BadCode("three chars")

        type AfterYear2000: Date
          check value.Year >= 2000 rejects TooEarly("year >= 2000")

        type PlainInt: Integer
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllFourDefaultSpellings_ReportExpectedSeverityAndLocations(bool referenced)
    {
        const string host = """
            using Host.Aliases;

            public static class HostCode
            {
                public static void InvalidCases()
                {
                    var a = default(Positive);
                    Positive b = default;
                    var c = new Positive();
                    Positive d = new();
                    var e = default(Code);
                    Code f = new();
                    var g = new Positive() { };
                    _ = (a, b, c, d, e, f, g);
                }

                public static void UnknownCases()
                {
                    var a = default(AfterYear2000);
                    AfterYear2000 b = default;
                    var c = new AfterYear2000();
                    AfterYear2000 d = new();
                    _ = (a, b, c, d);
                }
            }
            """;

        var diagnostics = HostCompilation.AnalyzeAliasDefaults(host, AliasModule, referenced)
            .OrderBy(d => d.Location.GetLineSpan().StartLinePosition.Line)
            .ThenBy(d => d.Location.GetLineSpan().StartLinePosition.Character)
            .ToList();

        Assert.Equal(11, diagnostics.Count);

        // 7 invalid cases -> TRULICA003 Error
        for (var i = 0; i < 7; i++)
        {
            Assert.Equal(AliasDefaultAnalyzer.InvalidDefaultDiagnosticId, diagnostics[i].Id);
            Assert.Equal(DiagnosticSeverity.Error, diagnostics[i].Severity);
            Assert.Equal(HostCompilation.HostFilePath, diagnostics[i].Location.GetLineSpan().Path);
        }
        Assert.Equal(6, diagnostics[0].Location.GetLineSpan().StartLinePosition.Line);  // default(Positive)
        Assert.Equal(7, diagnostics[1].Location.GetLineSpan().StartLinePosition.Line);  // Positive b = default
        Assert.Equal(8, diagnostics[2].Location.GetLineSpan().StartLinePosition.Line);  // new Positive()
        Assert.Equal(9, diagnostics[3].Location.GetLineSpan().StartLinePosition.Line);  // Positive d = new()
        Assert.Equal(10, diagnostics[4].Location.GetLineSpan().StartLinePosition.Line); // default(Code)
        Assert.Equal(11, diagnostics[5].Location.GetLineSpan().StartLinePosition.Line); // Code f = new()
        Assert.Equal(12, diagnostics[6].Location.GetLineSpan().StartLinePosition.Line); // new Positive() { }

        // 4 unknown cases -> TRULICA004 Warning
        for (var i = 7; i < 11; i++)
        {
            Assert.Equal(AliasDefaultAnalyzer.UnknownDefaultDiagnosticId, diagnostics[i].Id);
            Assert.Equal(DiagnosticSeverity.Warning, diagnostics[i].Severity);
            Assert.Equal(HostCompilation.HostFilePath, diagnostics[i].Location.GetLineSpan().Path);
        }
        Assert.Equal(18, diagnostics[7].Location.GetLineSpan().StartLinePosition.Line);
        Assert.Equal(19, diagnostics[8].Location.GetLineSpan().StartLinePosition.Line);
        Assert.Equal(20, diagnostics[9].Location.GetLineSpan().StartLinePosition.Line);
        Assert.Equal(21, diagnostics[10].Location.GetLineSpan().StartLinePosition.Line);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ValidDefaultsCheckedConstructionAndOrdinaryCSharpTypes_AreSilent(bool referenced)
    {
        const string host = """
            using System;
            using Host.Aliases;

            public readonly struct OrdinaryStruct
            {
                public int X { get; init; }
            }

            public static class HostCode
            {
                public static void Legal()
                {
                    var a = default(NonNeg);
                    NonNeg b = default;
                    var c = new NonNeg();
                    NonNeg d = new();
                    var e = default(PlainInt);
                    var f = Positive.Create(1);
                    var g = new Positive(1);
                    var h = (Positive)1;
                    var i = new Positive() { Value = 1 };
                    Positive? j = default;
                    var k = default(int);
                    var l = new Guid();
                    var m = default(OrdinaryStruct);
                    OrdinaryStruct n = new();
                    _ = (a, b, c, d, e, f, g, h, i, j, k, l, m, n);
                }
            }
            """;

        var diagnostics = HostCompilation.AnalyzeAliasDefaults(host, AliasModule, referenced);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void CrossAssemblyAndInHostLayouts_ProduceIdenticalAliasDiagnostics()
    {
        const string host = """
            using Host.Aliases;

            public static class HostCode
            {
                public static void Check()
                {
                    Positive a = default;
                    AfterYear2000 b = new();
                    _ = (a, b);
                }
            }
            """;

        var inHost = HostCompilation.AnalyzeAliasDefaults(host, AliasModule, referenced: false);
        var referenced = HostCompilation.AnalyzeAliasDefaults(host, AliasModule, referenced: true);

        Assert.Equal(
            inHost.Select(d => (d.Id, d.Severity, d.Location.GetLineSpan().StartLinePosition, d.GetMessage())),
            referenced.Select(d => (d.Id, d.Severity, d.Location.GetLineSpan().StartLinePosition, d.GetMessage())));
    }
}
