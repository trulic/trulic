using System.Text;
using Trulic.Compiler.Diagnostics;
using BuildSeverity = Trulic.Cli.CliPolicy.BuildSeverity;

namespace Trulic.Cli.Output;

/// <summary>
/// The GitHub Actions workflow commands the build writes when it runs in a
/// GitHub workflow: a collapsible log group, an annotation per diagnostic at
/// its source line, and the job summary page.
/// </summary>
internal sealed class GitHubActions
{
    private static readonly AsyncLocal<GitHubActions?> Override = new();

    /// <summary>The job summary file, or null when the runner gives none.</summary>
    public string? StepSummaryPath { get; }

    private GitHubActions(string? stepSummaryPath) => StepSummaryPath = stepSummaryPath;

    /// <summary>The workflow this process runs in, or null outside GitHub Actions.</summary>
    public static GitHubActions? Current
    {
        get
        {
            if (Override.Value is { } forced) return forced == Outside ? null : forced;
            return Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
                ? new GitHubActions(Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary ? summary : null)
                : null;
        }
    }

    private static readonly GitHubActions Outside = new(null);

    /// <summary>Whether <see cref="Simulate"/> decides this call context.</summary>
    internal static bool IsSimulated => Override.Value is not null;

    /// <summary>Test seam: the build in this call context runs as if in a
    /// workflow with this job summary file, or outside one when
    /// <paramref name="inWorkflow"/> is false. Dispose to restore.</summary>
    internal static IDisposable Simulate(bool inWorkflow, string? stepSummaryPath = null)
    {
        var previous = Override.Value;
        Override.Value = inWorkflow ? new GitHubActions(stepSummaryPath) : Outside;
        return new Restore(() => Override.Value = previous);
    }

    public static string GroupStart(string title) => "::group::" + EscapeData(title);

    public const string GroupEnd = "::endgroup::";

    /// <summary>The annotation for <paramref name="diagnostic"/>, at its line
    /// in <paramref name="sourceFile"/> when the build knows the file.</summary>
    public static string Annotation(Diagnostic diagnostic, string? sourceFile)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var command = CliPolicy.CliPolicyFunctions.AnnotationCommandOf(diagnostic.Severity switch
        {
            DiagnosticSeverity.Error => BuildSeverity.Error,
            DiagnosticSeverity.Warning => BuildSeverity.Warning,
            DiagnosticSeverity.Info => BuildSeverity.Info,
            _ => throw new ArgumentOutOfRangeException(nameof(diagnostic), diagnostic.Severity, null),
        });
        var properties = new List<string>();
        if (sourceFile is not null)
        {
            properties.Add("file=" + EscapeProperty(sourceFile.Replace('\\', '/')));
            if (diagnostic.Location.Line > 0)
            {
                properties.Add("line=" + diagnostic.Location.Line);
                if (diagnostic.Location.Column > 0) properties.Add("col=" + diagnostic.Location.Column);
            }
        }
        properties.Add("title=" + EscapeProperty(diagnostic.Code));
        return $"::{command} {string.Join(",", properties)}::{EscapeData(diagnostic.Message)}";
    }

    /// <summary>Appends <paramref name="markdown"/> to the job summary. A
    /// write that fails is skipped: the log holds the same facts.</summary>
    public void AppendStepSummary(string markdown)
    {
        if (StepSummaryPath is null) return;
        try { File.AppendAllText(StepSummaryPath, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { /* The log holds the same facts. */ }
    }

    // https://github.com/actions/toolkit/blob/main/packages/core/src/command.ts
    internal static string EscapeData(string value) =>
        value.Replace("%", "%25", StringComparison.Ordinal)
            .Replace("\r", "%0D", StringComparison.Ordinal)
            .Replace("\n", "%0A", StringComparison.Ordinal);

    internal static string EscapeProperty(string value) =>
        EscapeData(value)
            .Replace(":", "%3A", StringComparison.Ordinal)
            .Replace(",", "%2C", StringComparison.Ordinal);

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
