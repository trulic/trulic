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
                Message = d.Help is { } help && d.Code is DiagnosticCodes.UnhandledRejection or DiagnosticCodes.MissingRejectionVerification
                    ? d.Message + "\n" + help
                    : d.Message,
                // The row a TRULIC3005 suggests, for the quick fix to read
                // (review N7): the client sends a diagnostic's data back
                // with the code-action request.
                Data = d.SuggestedRow is { } row ? RowData(row)
                    : d.MissingImport is { } import ? ImportData(import)
                    : null,
            });
        }

        return result;
    }

    /// <summary>The key of the suggested row's function in a diagnostic's data.</summary>
    public const string RowDataFunction = "function";

    /// <summary>The key of the suggested row in a diagnostic's data.</summary>
    public const string RowDataRow = "row";

    /// <summary>The key of the hash the row was named under, as 16 lowercase
    /// hex digits (Copilot r4441051896).</summary>
    public const string RowDataHash = "hash";

    private static Newtonsoft.Json.Linq.JObject RowData(SuggestedVerifyRow row)
    {
        var data = new Newtonsoft.Json.Linq.JObject { [RowDataFunction] = row.Function, [RowDataRow] = row.Row };
        if (row.Hash is { } hash)
            data[RowDataHash] = hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
        return data;
    }

    /// <summary>The key of the module a missing import names in a diagnostic's data.</summary>
    public const string ImportDataModule = "importModule";

    /// <summary>The key of the name a missing import brings in, in a diagnostic's data.</summary>
    public const string ImportDataName = "importName";

    private static Newtonsoft.Json.Linq.JObject ImportData(MissingImport import) =>
        new() { [ImportDataModule] = import.Module, [ImportDataName] = import.Name };

    /// <summary>The import an undefined name's data carries (#1365), or null
    /// when it carries none.</summary>
    public static MissingImport? MissingImportOf(LspDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        return diagnostic.Data is Newtonsoft.Json.Linq.JObject data
            && data[ImportDataModule]?.Type == Newtonsoft.Json.Linq.JTokenType.String
            && data[ImportDataName]?.Type == Newtonsoft.Json.Linq.JTokenType.String
                ? new MissingImport((string)data[ImportDataModule]!, (string)data[ImportDataName]!)
                : null;
    }

    /// <summary>The function, the row and the hash it was named under that
    /// a TRULIC3005's data carries, or null when it carries no row. A hash
    /// that is missing or not 16 hex digits is null.</summary>
    public static (string Function, string Row, ulong? Hash)? SuggestedRowOf(LspDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        if (diagnostic.Data is not Newtonsoft.Json.Linq.JObject data
            || data[RowDataFunction]?.Type != Newtonsoft.Json.Linq.JTokenType.String
            || data[RowDataRow]?.Type != Newtonsoft.Json.Linq.JTokenType.String)
            return null;
        ulong? hash = data[RowDataHash]?.Type == Newtonsoft.Json.Linq.JTokenType.String
            && ((string)data[RowDataHash]!).Length == 16
            && ulong.TryParse((string)data[RowDataHash]!, System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
        return ((string)data[RowDataFunction]!, (string)data[RowDataRow]!, hash);
    }

    /// <summary>
    /// A written type the compiler would infer, as a hint tagged
    /// <c>Unnecessary</c> so the editor greys it. It has no code: the
    /// annotation is legal, and nothing reports it (#1241, D10).
    /// </summary>
    public static IReadOnlyList<LspDiagnostic> ConvertRedundantAnnotations(
        IReadOnlyList<RedundantAnnotation> annotations) =>
        [.. annotations.Select(annotation => new LspDiagnostic
        {
            Range = new LspRange(
                new Position(annotation.Line - 1, annotation.Column - 1),
                new Position(annotation.EndLine - 1, annotation.EndColumn - 1)),
            Severity = LspSeverity.Hint,
            Source = "trulic",
            Message = $"The compiler infers `{annotation.Type}` here; the written type is optional.",
            Tags = new Container<DiagnosticTag>(DiagnosticTag.Unnecessary),
        })];

    /// <summary>
    /// Dead outcomes (TRULIC3022, #1276), each over the whole dead code, from
    /// its diagnostic's location to <c>End</c>, and tagged
    /// <c>Unnecessary</c> so the editor fades it as it fades other dead
    /// code. The severity is the one the caller configured, so the squiggle
    /// stays what <c>trulic compile</c> reports. With no end, no fade tag is
    /// emitted and the range is the diagnostic's point, as <see cref="ConvertDiagnostics"/> gives it.
    /// </summary>
    public static IReadOnlyList<LspDiagnostic> ConvertDeadOutcomes(
        IReadOnlyList<(TrulicDiagnostic Diagnostic, Trulic.Compiler.Ast.SourceLocation? End)> deadOutcomes) =>
        [.. deadOutcomes.Select(dead =>
        {
            var start = new Position(Math.Max(0, dead.Diagnostic.Location.Line - 1), Math.Max(0, dead.Diagnostic.Location.Column - 1));
            return new LspDiagnostic
            {
                Range = new LspRange(
                    start,
                    dead.End is { } end ? new Position(Math.Max(0, end.Line - 1), Math.Max(0, end.Column - 1)) : start),
                Severity = MapSeverity(dead.Diagnostic.Severity),
                Code = dead.Diagnostic.Code,
                Source = "trulic",
                Message = dead.Diagnostic.Message,
                Tags = dead.End is not null ? new Container<DiagnosticTag>(DiagnosticTag.Unnecessary) : null,
            };
        })];

    private static LspSeverity MapSeverity(TrulicSeverity severity) => severity switch
    {
        TrulicSeverity.Error => LspSeverity.Error,
        TrulicSeverity.Warning => LspSeverity.Warning,
        TrulicSeverity.Info => LspSeverity.Information,
        _ => LspSeverity.Information,
    };
}
