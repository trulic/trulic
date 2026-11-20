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

    /// <summary>The checkout the runner resolves an annotation's file
    /// against (<c>GITHUB_WORKSPACE</c>), or null when it gives none.</summary>
    public string? Workspace { get; }

    private GitHubActions(string? stepSummaryPath, string? workspace)
    {
        StepSummaryPath = stepSummaryPath;
        Workspace = workspace;
    }

    /// <summary>The workflow this process runs in, or null outside GitHub Actions.</summary>
    public static GitHubActions? Current
    {
        get
        {
            if (Override.Value is { } forced) return forced;
            return Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
                ? new GitHubActions(Variable("GITHUB_STEP_SUMMARY"), Variable("GITHUB_WORKSPACE"))
                : null;

            static string? Variable(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
        }
    }

    /// <summary>Test seam: the build in this call context runs as if in a
    /// workflow with this job summary file and checkout. Dispose to restore.</summary>
    internal static IDisposable Simulate(string? stepSummaryPath = null, string? workspace = null)
    {
        var previous = Override.Value;
        Override.Value = new GitHubActions(stepSummaryPath, workspace);
        return new Restore(() => Override.Value = previous);
    }

    public static string GroupStart(string title) => "::group::" + EscapeData(title);

    public const string GroupEnd = "::endgroup::";

    /// <summary>The annotation for <paramref name="diagnostic"/>, at its line
    /// in <paramref name="sourceFile"/> when the build knows the file. A file
    /// relative to <paramref name="sourceRoot"/> is named relative to
    /// <see cref="Workspace"/>, which the runner resolves it against.</summary>
    public string Annotation(Diagnostic diagnostic, string? sourceFile, string? sourceRoot = null)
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
            if (Workspace is not null && sourceRoot is not null
                && Path.GetRelativePath(Workspace, Path.GetFullPath(Path.Combine(sourceRoot, sourceFile))) is var inWorkspace
                && !inWorkspace.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(inWorkspace))
                sourceFile = inWorkspace;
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
