using Spectre.Console;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Smt;
using ReportKind = Trulic.Cli.CliPolicy.ReportKind;

namespace Trulic.Cli.Build;

internal static class ResultOutput
{
    public static void WriteResultReports(ReportRequests reports, IReadOnlyList<VerificationResult> results)
    {
        foreach (var report in reports.All)
        {
            switch (report.Kind)
            {
                case ReportKind.Variants.Trx:
                    Write(report.Path, TrxExporter.ToTrx(results));
                    AnsiConsole.MarkupLine($"[dim]TRX written:[/] {Markup.Escape(report.Path)}");
                    break;
                case ReportKind.Variants.Junit:
                    Write(report.Path, JUnitExporter.ToJUnitXml(results));
                    AnsiConsole.MarkupLine($"[dim]JUnit XML written:[/] {Markup.Escape(report.Path)}");
                    break;
            }
        }
    }

    public static void WriteAbortReports(
        ReportRequests reports,
        string cause,
        string sourceFile,
        IReadOnlyList<string> lines,
        int line = 0,
        int column = 0)
    {
        var message = $"Build aborted: {cause}.";
        if (lines.Count > 0)
            message += Environment.NewLine + string.Join(Environment.NewLine, lines);

        WriteResultReports(reports, [new VerificationResult(
            EntryName: "trulic compile (aborted)",
            SourceFile: sourceFile,
            Line: line,
            Column: column,
            State: VerificationState.Unverified,
            Message: message)]);
    }

    public static List<string> AbortLines(IEnumerable<(Diagnostic Diagnostic, string? SourceFile)> diagnostics) =>
    [
        .. diagnostics
            .Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(d =>
                $"{d.Diagnostic.Code}: {d.Diagnostic.Message}"
                + DiagnosticOutput.Location(d.Diagnostic, d.SourceFile)),
    ];

    public static bool CarriesADomainNote(VerificationResult result) =>
        result.Message is { } message
        && (message.Contains(ConjectureSampler.ExclusionMarker, StringComparison.Ordinal)
            || message.Contains(ConjectureSampler.TruncationMarker, StringComparison.Ordinal));

    public static bool IsNotCrossChecked(VerificationResult result) =>
        result.CrossCheck is { Kind: CrossCheckKind.NotRun or CrossCheckKind.EmptyDomain };

    public static bool LostEvidence(VerificationResult result) =>
        result.State == VerificationState.Verified
        && result.Reason == VerificationFailureReason.OperationalResourceFailure;

    public static bool PrintsByDefault(VerificationResult result) =>
        result.State != VerificationState.Verified
        || CarriesADomainNote(result) || IsNotCrossChecked(result) || LostEvidence(result);

    internal static string? CrossCheckLine(VerificationResult result) => result.CrossCheck switch
    {
        null => null,
        { Detail: var detail } when string.Equals(detail, result.Message, StringComparison.Ordinal) => null,
        { Kind: CrossCheckKind.Confirmed, Detail: var detail } => $"cross-checked: {detail}",
        { Kind: CrossCheckKind.Disputed, Detail: var detail } => $"disputed by the run: {detail}",
        { Kind: CrossCheckKind.EmptyDomain, Detail: var detail } => $"empty assertion domain: {detail}",
        { Detail: var detail } => $"not cross-checked: {detail}",
    };

    public static void RenderResult(VerificationResult result, string rootDirectory)
    {
        var (color, label) = result.State switch
        {
            VerificationState.Verified => ("green", "PASS"),
            VerificationState.Failed => ("red", "FAIL"),
            VerificationState.Unverified => ("red", "UNV "),
            VerificationState.Refused => ("yellow", "REF "),
            _ => ("blue", "?   "),
        };

        var loc = DiagnosticOutput.Position(Relative(rootDirectory, result.SourceFile), result.Line, result.Column);
        AnsiConsole.MarkupLine(
            $"  [{color}]{label}[/] [dim]{Markup.Escape(loc)}[/] {Markup.Escape(result.EntryName)}");
        if (result.State == VerificationState.Failed && (result.Actual is not null || result.Expected is not null))
        {
            AnsiConsole.MarkupLine($"       expected [green]{Markup.Escape(result.Expected ?? "?")}[/]");
            AnsiConsole.MarkupLine($"       actual   [red]{Markup.Escape(result.Actual ?? "?")}[/]");
        }
        if (result.Message is not null
            && (result.State != VerificationState.Verified || CarriesADomainNote(result) || LostEvidence(result) || result.Witness is not null))
        {
            AnsiConsole.MarkupLine($"       {Markup.Escape(result.Message).Replace("\n", "\n       ", StringComparison.Ordinal)}");
            if (result.Help is not null)
                AnsiConsole.MarkupLine($"       {Markup.Escape(result.Help).Replace("\n", "\n       ", StringComparison.Ordinal)}");
        }

        if (CrossCheckLine(result) is { } crossCheck)
            AnsiConsole.MarkupLine($"       {Markup.Escape(crossCheck)}");

        // #344: the parameter and let values a failed row ran with.
        if (result.Trace is { IsEmpty: false } trace)
        {
            foreach (var line in ExecutionTraceRenderer.Render(trace))
                AnsiConsole.MarkupLine($"       [dim]{Markup.Escape(line)}[/]");
        }
    }

    public static void RenderSkipped(SkippedClaim claim, string rootDirectory)
    {
        var loc = DiagnosticOutput.Position(Relative(rootDirectory, claim.SourceFile), claim.Line, claim.Column);
        AnsiConsole.MarkupLine(
            $"  [yellow]SKIP[/] [dim]{Markup.Escape(loc)}[/] {Markup.Escape(claim.EntryName)} (rows failed)");
    }

    public static string? Relative(string rootDirectory, string? path) =>
        path is null || !Path.IsPathRooted(path) ? path : Path.GetRelativePath(rootDirectory, path);

    private static void Write(string path, string contents)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        File.WriteAllText(path, contents, new System.Text.UTF8Encoding(false));
    }
}
