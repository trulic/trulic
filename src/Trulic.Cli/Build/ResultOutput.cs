using Spectre.Console;
using Trulic.Cli.OutputPolicy;
using Trulic.Verification;
using Trulic.Verification.Smt;
using Check = Trulic.Cli.OutputPolicy.CrossCheck;

namespace Trulic.Cli.Build;

internal static class ResultOutput
{
    private static bool CarriesADomainNote(VerificationResult result) =>
        result.Message is { } message
        && (message.Contains(ConjectureSampler.ExclusionMarker, StringComparison.Ordinal)
            || message.Contains(ConjectureSampler.TruncationMarker, StringComparison.Ordinal));

    private static Check CheckOf(VerificationResult result) => result.CrossCheck?.Kind switch
    {
        null => Check.Absent,
        CrossCheckKind.Confirmed => Check.Confirmed,
        CrossCheckKind.Disputed => Check.Disputed,
        CrossCheckKind.EmptyDomain => Check.EmptyDomain,
        CrossCheckKind.NotRun => Check.NotRun,
        _ => throw new ArgumentOutOfRangeException(nameof(result)),
    };

    private static bool NeedsAttention(VerificationResult result) =>
        OutputPolicyFunctions.NeedsAttention(result.State.ToPolicy(), CarriesADomainNote(result),
            result.Reason == VerificationFailureReason.OperationalResourceFailure);

    public static bool PrintsByDefault(VerificationResult result) =>
        OutputPolicyFunctions.PrintResult(NeedsAttention(result), CheckOf(result));

    private static string? CrossCheckLine(VerificationResult result)
    {
        var label = OutputPolicyFunctions.CheckLabel(CheckOf(result), result.CrossCheck?.Detail == result.Message);
        return label.Length == 0 ? null : $"{label}: {result.CrossCheck?.Detail}";
    }

    public static void RenderResult(VerificationResult result, string rootDirectory, string? title = null)
    {
        var mark = OutputPolicyFunctions.ResultMark(result.State.ToPolicy());
        var loc = DiagnosticOutput.Position(Relative(rootDirectory, result.SourceFile), result.Line, result.Column);
        AnsiConsole.MarkupLine(
            $"  [{mark.Color}]{mark.Label}[/] [dim]{Markup.Escape(loc)}[/] {Markup.Escape(title ?? result.EntryName)}");
        if (result.State == VerificationState.Failed && (result.Actual is not null || result.Expected is not null))
        {
            AnsiConsole.MarkupLine($"       expected [green]{Markup.Escape(result.Expected ?? "?")}[/]");
            AnsiConsole.MarkupLine($"       actual   [red]{Markup.Escape(result.Actual ?? "?")}[/]");
        }
        if (result.Message is not null
            && OutputPolicyFunctions.PrintMessage(NeedsAttention(result), result.Witness is not null,
                result.Claim == ModuleVcClaim.DecisionTableReachability))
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
}
