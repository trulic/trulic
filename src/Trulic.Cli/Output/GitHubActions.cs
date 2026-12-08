using System.Text;
using Trulic.Compiler.Diagnostics;
using BuildSeverity = Trulic.Cli.OutputPolicy.BuildSeverity;

namespace Trulic.Cli.Output;

internal sealed class GitHubActions
{
    private static readonly AsyncLocal<GitHubActions?> Override = new();

    public string? StepSummaryPath { get; }

    public string? Workspace { get; }

    private GitHubActions(string? stepSummaryPath, string? workspace)
    {
        StepSummaryPath = stepSummaryPath;
        Workspace = workspace;
    }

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

    internal static IDisposable Simulate(string? stepSummaryPath = null, string? workspace = null)
    {
        var previous = Override.Value;
        Override.Value = new GitHubActions(stepSummaryPath, workspace);
        return new Restore(() => Override.Value = previous);
    }

    public const string MutationGroupStart = "::group::Mutation analysis";
    public const string GroupEnd = "::endgroup::";

    public string Annotation(Diagnostic diagnostic, string? sourceFile, string? sourceRoot = null)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var command = OutputPolicy.OutputPolicyFunctions.AnnotationCommandOf(diagnostic.Severity switch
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
                && Trulic.Compiler.Config.TrulicSources.RelativeToRoot(Workspace, Path.Combine(sourceRoot, sourceFile)) is { } inWorkspace)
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
