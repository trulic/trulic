using Spectre.Console;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Smt;
using ReportKind = Trulic.Cli.CliPolicy.ReportKind;

namespace Trulic.Cli.Build;

/// <summary>
/// How <c>trulic compile</c> shows verification results: one console line per
/// result worth reading, and the JUnit and TRX reports.
/// </summary>
internal static class ResultOutput
{
    /// <summary>Writes the JUnit and TRX reports <paramref name="reports"/> asks for.</summary>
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

    /// <summary>
    /// The JUnit and TRX reports of a build that stopped before any claim
    /// ran. A publisher that receives no file sees no suite, which reads like
    /// a run that never started; it must see a failing suite instead. The
    /// one entry names the file and the location the abort points at, and
    /// carries every diagnostic that stopped the build.
    /// <para>The entry is <see cref="VerificationState.Unverified"/>, not
    /// <see cref="VerificationState.Failed"/>: no claim was attempted, so
    /// nothing was false (ADR-0002). Both exporters still fail the suite,
    /// because an unverified row counts as a failure. An abort that names no
    /// position leaves line and column at zero, which both exporters read as
    /// unknown and omit.</para>
    /// </summary>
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

    /// <summary>The error diagnostics among <paramref name="diagnostics"/>, one abort line each.</summary>
    public static List<string> AbortLines(IEnumerable<(Diagnostic Diagnostic, string? SourceFile)> diagnostics) =>
    [
        .. diagnostics
            .Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(d =>
                $"{d.Diagnostic.Code}: {d.Diagnostic.Message}"
                + DiagnosticOutput.Location(d.Diagnostic, d.SourceFile)),
    ];

    /// <summary>
    /// Whether a PASSING row says something about the domain it measured:
    /// samples the claim's domain could not be evaluated on, or a boundary
    /// sweep the case budget cut short. A run that prints a bare `PASS` for
    /// either reads as a clean run over a narrow domain (§6.10), so these
    /// print without <c>-v</c>.
    /// </summary>
    public static bool CarriesADomainNote(VerificationResult result) =>
        result.Message is { } message
        && (message.Contains(ConjectureSampler.ExclusionMarker, StringComparison.Ordinal)
            || message.Contains(ConjectureSampler.TruncationMarker, StringComparison.Ordinal));

    /// <summary>
    /// Whether a PASSING row is a Z3 answer the run could not check, or a
    /// proof that holds vacuously (#1049). The build names every such claim
    /// without <c>-v</c>, so an unchecked proof does not read as a checked one.
    /// </summary>
    public static bool IsNotCrossChecked(VerificationResult result) =>
        result.CrossCheck is { Kind: CrossCheckKind.NotRun or CrossCheckKind.EmptyDomain };

    public static bool LostEvidence(VerificationResult result) =>
        result.State == VerificationState.Verified
        && result.Reason == VerificationFailureReason.OperationalResourceFailure;

    public static bool PrintsByDefault(VerificationResult result) =>
        result.State != VerificationState.Verified
        || CarriesADomainNote(result) || IsNotCrossChecked(result) || LostEvidence(result);

    /// <summary>The line a row's cross-check prints, or null when its message
    /// already says it.</summary>
    internal static string? CrossCheckLine(VerificationResult result) => result.CrossCheck switch
    {
        null => null,
        { Detail: var detail } when string.Equals(detail, result.Message, StringComparison.Ordinal) => null,
        { Kind: CrossCheckKind.Confirmed, Detail: var detail } => $"cross-checked: {detail}",
        { Kind: CrossCheckKind.Disputed, Detail: var detail } => $"disputed by the run: {detail}",
        { Kind: CrossCheckKind.EmptyDomain, Detail: var detail } => $"vacuous: {detail}",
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
        // A passing row that carries a witness names the inputs it found: a
        // guarded chain's fallthrough to `otherwise` (#744).
        if (result.Message is not null
            && (result.State != VerificationState.Verified || CarriesADomainNote(result) || LostEvidence(result) || result.Witness is not null))
        {
            // A landing row carries its remedies on the lines after the
            // first; each keeps the indent.
            AnsiConsole.MarkupLine($"       {Markup.Escape(result.Message).Replace("\n", "\n       ", StringComparison.Ordinal)}");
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

    /// <summary>A source path relative to the root, as every other line of the build names files.</summary>
    public static string? Relative(string rootDirectory, string? path) =>
        path is null || !Path.IsPathRooted(path) ? path : Path.GetRelativePath(rootDirectory, path);

    private static void Write(string path, string contents)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        File.WriteAllText(path, contents, new System.Text.UTF8Encoding(false));
    }
}
