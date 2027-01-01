using Trulic.Lsp.ResultPolicy;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Verification;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;
using TrulicDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using LspSeverity = OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity;
using TrulicSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Lsp.Handlers;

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
            var length = Math.Max(1, d.Length);

            result.Add(new LspDiagnostic
            {
                Range = new LspRange(
                    new Position(line, col),
                    new Position(line, col + length)),
                Severity = MapSeverity(d.Severity),
                Code = d.Code,
                CodeDescription = DiagnosticExplanations.Codes.Contains(d.Code)
                    ? new CodeDescription { Href = DiagnosticLinks.For(d.Code) }
                    : null,
                Source = "trulic",
                Message = PublishedMessage(d),
                Data = d.SuggestedRow is { } row ? RowData(row)
                    : d.MissingImport is { } import ? ImportData(import)
                    : null,
            });
        }

        return result;
    }

    internal static string PublishedMessage(TrulicDiagnostic diagnostic) =>
        diagnostic.Help is { } help && diagnostic.Code is DiagnosticCodes.UnhandledRejection
            or DiagnosticCodes.MissingRejectionVerification or DiagnosticCodes.IncompleteDecision
            or DiagnosticCodes.UnprovenLanding
            ? diagnostic.Message + "\n" + help
            : diagnostic.Message;

    public const string RowDataFunction = "function";

    public const string RowDataRow = "row";

    public const string RowDataHash = "hash";

    private static Newtonsoft.Json.Linq.JObject RowData(SuggestedVerifyRow row)
    {
        var data = new Newtonsoft.Json.Linq.JObject { [RowDataFunction] = row.Function, [RowDataRow] = row.Row };
        if (row.Hash is { } hash)
            data[RowDataHash] = hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
        return data;
    }

    public const string ImportDataModule = "importModule";

    public const string ImportDataName = "importName";

    public const string ImportDataQualifier = "importQualifier";

    private static Newtonsoft.Json.Linq.JObject ImportData(MissingImport import)
    {
        var data = new Newtonsoft.Json.Linq.JObject { [ImportDataModule] = import.Module, [ImportDataName] = import.Name };
        if (import.Qualifier is { } qualifier)
            data[ImportDataQualifier] = qualifier;
        return data;
    }

    public static MissingImport? MissingImportOf(LspDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        return diagnostic.Data is Newtonsoft.Json.Linq.JObject data
            && data[ImportDataModule]?.Type == Newtonsoft.Json.Linq.JTokenType.String
            && data[ImportDataName]?.Type == Newtonsoft.Json.Linq.JTokenType.String
                ? new MissingImport((string)data[ImportDataModule]!, (string)data[ImportDataName]!)
                {
                    Qualifier = data[ImportDataQualifier]?.Type == Newtonsoft.Json.Linq.JTokenType.String
                        ? (string)data[ImportDataQualifier]!
                        : null,
                }
                : null;
    }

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

    public static IReadOnlyList<LspDiagnostic> ConvertDeadOutcomes(
        IReadOnlyList<(TrulicDiagnostic Diagnostic, Trulic.Compiler.Syntax.SourceLocation? End)> deadOutcomes) =>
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

    private static LspSeverity MapSeverity(TrulicSeverity severity) =>
        (LspSeverity)ResultPolicyFunctions.DiagnosticLevel(severity switch
        {
            TrulicSeverity.Error => CompilerLevel.Error,
            TrulicSeverity.Warning => CompilerLevel.Warning,
            TrulicSeverity.Info => CompilerLevel.Info,
            _ => CompilerLevel.Unknown,
        });
}
