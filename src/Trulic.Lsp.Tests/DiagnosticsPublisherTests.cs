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
            new(DiagnosticCodes.TransitionNotExhaustive, "Transition not exhaustive",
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
}
