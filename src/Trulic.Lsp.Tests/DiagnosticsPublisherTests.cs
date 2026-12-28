using Trulic.Lsp.Handlers;
using TrulicDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Lsp.Tests;

public class DiagnosticsPublisherTests
{
    [Fact]
    public void ConvertDiagnostics_MapsSeverityCorrectly()
    {
        var diagnostics = new List<TrulicDiagnostic>
        {
            new(DiagnosticCodes.UndefinedType, "Type 'Foo' not found",
                DiagnosticSeverity.Error, new SourceLocation(5, 10)),
            new(DiagnosticCodes.UnreachableState, "State 'Stuck' is unreachable",
                DiagnosticSeverity.Warning, new SourceLocation(10, 1)),
            new(DiagnosticCodes.DeadContractMember, "Dead member",
                DiagnosticSeverity.Info, new SourceLocation(15, 1)),
        };

        var result = DiagnosticsPublisher.ConvertDiagnostics(diagnostics);

        Assert.Equal(3, result.Count);
        // LSP severity: 1=Error, 2=Warning, 3=Information
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error, result[0].Severity);
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Warning, result[1].Severity);
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Information, result[2].Severity);
    }

    [Fact]
    public void ConvertDiagnostics_MapsLocationToRange()
    {
        var diagnostics = new List<TrulicDiagnostic>
        {
            new(DiagnosticCodes.UndefinedType, "Type 'Foo' not found",
                DiagnosticSeverity.Error, new SourceLocation(5, 10)),
        };

        var result = DiagnosticsPublisher.ConvertDiagnostics(diagnostics);

        // LSP uses 0-based lines, Trulic uses 1-based
        Assert.Equal(4, result[0].Range.Start.Line);
        Assert.Equal(9, result[0].Range.Start.Character);
    }

    [Fact]
    public void ConvertDiagnostics_LinksACodeToItsExplanation()
    {
        var result = DiagnosticsPublisher.ConvertDiagnostics(
        [
            new(DiagnosticCodes.UnprovenLanding, "`x` may not be a valid Quantity", DiagnosticSeverity.Error, new SourceLocation(1, 1)),
            new(DiagnosticCodes.UndefinedType, "Type 'Foo' not found", DiagnosticSeverity.Error, new SourceLocation(1, 1)),
        ]);

        Assert.EndsWith("/docs/explanations/TRULIC3020.md", result[0].CodeDescription?.Href.AbsoluteUri, StringComparison.Ordinal);
        Assert.Null(result[1].CodeDescription);
    }

    [Fact]
    public void ConvertDiagnostics_MapsCode()
    {
        var diagnostics = new List<TrulicDiagnostic>
        {
            new(DiagnosticCodes.UndefinedType, "Type 'Foo' not found",
                DiagnosticSeverity.Error, new SourceLocation(1, 1)),
        };

        var result = DiagnosticsPublisher.ConvertDiagnostics(diagnostics);

        Assert.Equal(DiagnosticCodes.UndefinedType, result[0].Code!.Value.String);
    }

    [Fact]
    public void ConvertDiagnostics_MapsMessage()
    {
        var diagnostics = new List<TrulicDiagnostic>
        {
            new(DiagnosticCodes.UndefinedType, "Type 'Foo' not found",
                DiagnosticSeverity.Error, new SourceLocation(1, 1)),
        };

        var result = DiagnosticsPublisher.ConvertDiagnostics(diagnostics);

        Assert.Equal("Type 'Foo' not found", result[0].Message);
    }

    [Fact]
    public void ConvertDiagnostics_EmptyList_ReturnsEmpty()
    {
        var result = DiagnosticsPublisher.ConvertDiagnostics([]);
        Assert.Empty(result);
    }

    [Fact]
    public void ConvertDiagnostics_SetsSourceToTrulic()
    {
        var diagnostics = new List<TrulicDiagnostic>
        {
            new(DiagnosticCodes.UndefinedType, "err",
                DiagnosticSeverity.Error, new SourceLocation(1, 1)),
        };

        var result = DiagnosticsPublisher.ConvertDiagnostics(diagnostics);

        Assert.Equal("trulic", result[0].Source);
    }

    // --- Edge cases ---

    [Fact]
    public void ConvertDiagnostics_ZeroLocation_ClampsToZero()
    {
        var diagnostics = new List<TrulicDiagnostic>
        {
            new(DiagnosticCodes.UndefinedType, "err",
                DiagnosticSeverity.Error, new SourceLocation(0, 0)),
        };

        var result = DiagnosticsPublisher.ConvertDiagnostics(diagnostics);

        // Line and character should be 0 (clamped, since 0-1 = -1 → Max(0, -1) = 0)
        Assert.Equal(0, result[0].Range.Start.Line);
        Assert.Equal(0, result[0].Range.Start.Character);
    }

    [Fact]
    public void ConvertDiagnostics_UsesDiagnosticLength()
    {
        var diagnostics = new List<TrulicDiagnostic>
        {
            new(DiagnosticCodes.UndefinedType, "default length",
                DiagnosticSeverity.Error, new SourceLocation(10, 5)),
            new(DiagnosticCodes.UndefinedType, "explicit length",
                DiagnosticSeverity.Error, new SourceLocation(11, 3)) { Length = 7 },
            new(DiagnosticCodes.UndefinedType, "zero clamped to one",
                DiagnosticSeverity.Error, new SourceLocation(12, 2)) { Length = 0 },
        };

        var result = DiagnosticsPublisher.ConvertDiagnostics(diagnostics);

        Assert.Equal(result[0].Range.Start.Line, result[0].Range.End.Line);
        Assert.Equal(result[0].Range.Start.Character + 1, result[0].Range.End.Character);

        Assert.Equal(result[1].Range.Start.Line, result[1].Range.End.Line);
        Assert.Equal(result[1].Range.Start.Character + 7, result[1].Range.End.Character);

        Assert.Equal(result[2].Range.Start.Line, result[2].Range.End.Line);
        Assert.Equal(result[2].Range.Start.Character + 1, result[2].Range.End.Character);
    }

    [Fact]
    public void ConvertDiagnostics_MultipleDiagnostics_PreservesOrder()
    {
        var diagnostics = new List<TrulicDiagnostic>
        {
            new("CODE_A", "first", DiagnosticSeverity.Error, new SourceLocation(1, 1)),
            new("CODE_B", "second", DiagnosticSeverity.Warning, new SourceLocation(2, 1)),
            new("CODE_C", "third", DiagnosticSeverity.Info, new SourceLocation(3, 1)),
        };

        var result = DiagnosticsPublisher.ConvertDiagnostics(diagnostics);

        Assert.Equal(3, result.Count);
        Assert.Equal("first", result[0].Message);
        Assert.Equal("second", result[1].Message);
        Assert.Equal("third", result[2].Message);
    }
}
