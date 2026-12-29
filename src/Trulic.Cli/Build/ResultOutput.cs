using Spectre.Console;
using Trulic.Verification;
using Trulic.Verification.Smt;

namespace Trulic.Cli.Build;

internal static class ResultOutput
{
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

    public static void RenderResult(VerificationResult result, string rootDirectory, string? title = null, IAnsiConsole? console = null)
    {
        var output = console ?? AnsiConsole.Console;
        var (color, label) = result.State switch
        {
            VerificationState.Verified => ("green", "PASS"),
            VerificationState.Failed => ("red", "FAIL"),
            VerificationState.Unverified => ("red", "UNV "),
            VerificationState.Refused => ("yellow", "REF "),
            _ => ("blue", "?   "),
        };

        var loc = DiagnosticOutput.Position(Relative(rootDirectory, result.SourceFile), result.Line, result.Column);
        output.MarkupLine(
            $"  [{color}]{label}[/] [dim]{Markup.Escape(loc)}[/] {Markup.Escape(title ?? result.EntryName)}");
        if (result.State == VerificationState.Failed && (result.Actual is not null || result.Expected is not null))
        {
            output.MarkupLine($"       expected [green]{Markup.Escape(result.Expected ?? "?")}[/]");
            output.MarkupLine($"       actual   [red]{Markup.Escape(result.Actual ?? "?")}[/]");
        }
        if (result.Message is not null
            && (result.State != VerificationState.Verified || CarriesADomainNote(result) || LostEvidence(result)
                || result.Witness is not null || result.Claim == ModuleVcClaim.DecisionTableReachability))
        {
            output.MarkupLine($"       {Markup.Escape(result.Message).Replace("\n", "\n       ", StringComparison.Ordinal)}");
            if (result.Help is not null)
                output.MarkupLine($"       {Markup.Escape(result.Help).Replace("\n", "\n       ", StringComparison.Ordinal)}");
        }

        if (CrossCheckLine(result) is { } crossCheck)
            output.MarkupLine($"       {Markup.Escape(crossCheck)}");

        // #344: the parameter and let values a failed row ran with.
        if (result.Trace is { IsEmpty: false } trace)
        {
            foreach (var line in ExecutionTraceRenderer.Render(trace))
                output.MarkupLine($"       [dim]{Markup.Escape(line)}[/]");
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
}
