using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;
using TrulicDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using LspSeverity = OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity;
using TrulicSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Lsp.Handlers;

/// <summary>
/// Converts Trulic diagnostics to LSP diagnostics.
/// </summary>
public static class DiagnosticsPublisher
{
    public static IReadOnlyList<LspDiagnostic> ConvertDiagnostics(
        IReadOnlyList<TrulicDiagnostic> diagnostics)
    {
        var result = new List<LspDiagnostic>(diagnostics.Count);

        foreach (var d in diagnostics)
        {
            // Trulic uses 1-based lines/columns; LSP uses 0-based
            var line = Math.Max(0, d.Location.Line - 1);
            var col = Math.Max(0, d.Location.Column - 1);

            result.Add(new LspDiagnostic
            {
                Range = new LspRange(
                    new Position(line, col),
                    new Position(line, col)),
                Severity = MapSeverity(d.Severity),
                Code = d.Code,
                Source = "trulic",
                Message = d.Message,
            });
        }

        return result;
    }

    private static LspSeverity MapSeverity(TrulicSeverity severity) => severity switch
    {
        TrulicSeverity.Error => LspSeverity.Error,
        TrulicSeverity.Warning => LspSeverity.Warning,
        TrulicSeverity.Info => LspSeverity.Information,
        _ => LspSeverity.Information,
    };
}
