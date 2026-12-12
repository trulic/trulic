using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Build;
using Trulic.Cli.ProofChecking;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Smt;
using ReportKind = Trulic.Cli.CliPolicy.ReportKind;
using VerificationPolicyFunctions = Trulic.Verification.VerificationPolicy.VerificationPolicyFunctions;

namespace Trulic.Cli.Commands;

public sealed class CompileCommand : AsyncCommand<CompileCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-v|--verbose")]
        [Description("Show every claim's outcome, not just the ones that need attention")]
        public bool Verbose { get; init; }

        [CommandOption("--report <KIND=PATH>")]
        [Description("Write a report: junit=<file>, trx=<file>, cobertura=<file> (.trulic line and decision coverage) or proofs=<dir> (checked Z3 proof artifacts). Repeat for several kinds")]
        public string[] Reports { get; init; } = [];

        [CommandOption("--update-baseline")]
        [Description("Write mutation-baseline.json at the root with each declaration's hashes, typed variant verdicts and sample evidence")]
        public bool UpdateBaseline { get; init; }
    }

    private static readonly AsyncLocal<bool> SkipClaimsOverride = new();

    internal static IDisposable WithoutClaims()
    {
        var previous = SkipClaimsOverride.Value;
        SkipClaimsOverride.Value = true;
        return new Restore(() => SkipClaimsOverride.Value = previous);
    }

    public const int CancelledExitCode = 130;

    protected override async Task<int> ExecuteAsync(
        CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        try
        {
            return await BuildAsync(settings, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AnsiConsole.MarkupLine("[yellow]Build cancelled.[/]");
            return CancelledExitCode;
        }
    }

    private static async Task<int> BuildAsync(Settings settings, CancellationToken cancellationToken)
    {
        if (!ReportRequests.TryParse(settings.Reports, CommandInput.StartDirectory, out var reports, out var reportError))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(reportError)}");
            return 1;
        }

        if (CommandInput.FindSystem(out var noRoot) is not { } system)
        {
            ResultOutput.WriteAbortReports(reports, "no trulic.json found", CommandInput.StartDirectory, []);
            return noRoot;
        }
        using var sourceRoot = DiagnosticOutput.WithSourceRoot(system.Directory);

        foreach (var diag in system.Diagnostics)
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);
        if (system.HasErrors)
        {
            var firstError = system.Diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
            var cause = CommandInput.ErrorCause(system);
            ResultOutput.WriteAbortReports(
                reports,
                cause,
                system.ConfigPath,
                ResultOutput.AbortLines(system.Diagnostics.Select(d => (d, (string?)null))),
                firstError.Location.Line,
                firstError.Location.Column);
            AnsiConsole.MarkupLine($"[red]Error:[/] {cause}; aborting the build.");
            return 1;
        }

        var config = system.Config;
        var verifies = !SkipClaimsOverride.Value;
        var sw = Stopwatch.StartNew();

        var formatting = config.Formatting ?? FormattingOptions.Default;
        var sources = new List<ParsedSource>(system.Sources.Count);
        var formatDiagnostics = new List<(Diagnostic Diagnostic, string? SourceFile)>();
        foreach (var path in system.Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = File.ReadAllText(path);
            var (module, parseDiagnostics, lex) = TrulicParser.TryParseWithLex(text);
            sources.Add(new ParsedSource(path, module, parseDiagnostics));
            if (module is null)
                continue;

            var relative = Path.GetRelativePath(system.Directory, path);
            var formatted = Formatter.FormatParsed(text, lex, module, formatting);
            if (formatted.Output is null)
            {
                foreach (var d in formatted.Diagnostics)
                    formatDiagnostics.Add((d, relative));
            }
            else if (formatted.Output != text)
            {
                formatDiagnostics.Add((new Diagnostic(
                    DiagnosticCodes.FileNotFormatted,
                    "File is not formatted. Run `trulic compile fix`.",
                    DiagnosticSeverity.Warning,
                    new Trulic.Compiler.Ast.SourceLocation(1, 1)), relative));
            }
        }

        var projects = ProjectBoundaries.For(system);
        foreach (var path in projects?.ReferenceFiles ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (module, parseDiagnostics) = TrulicParser.TryParse(File.ReadAllText(path));
            sources.Add(new ParsedSource(path, module, parseDiagnostics));
        }

        var proofQueries = reports.PathOf(k => k is ReportKind.Variants.Proofs) is null
            ? null
            : new List<VerifiedProofQuery>();
        var run = VerifyRunner.RunParsed(
            sources,
            cacheRoot: system.Directory,
            config,
            system.Directory,
            proofQueries is null ? null : proofQueries.Add,
            cancellationToken,
            execute: verifies,
            projects);
        sw.Stop();

        var attributed = TrulicProjectConfigLoader.ApplyOverrides(run.ModuleDiagnostics, config)
            .Select(m => (
                m.Diagnostic,
                SourceFile: m.ModuleName is not null && run.ModuleFiles.TryGetValue(m.ModuleName, out var f)
                    ? Path.GetRelativePath(system.Directory, f)
                    : null))
            .ToList();
        foreach (var (diag, sourceFile) in attributed)
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile);

        if (run.Results.Count == 0 && attributed.Any(a => a.Diagnostic.Severity == DiagnosticSeverity.Error))
        {
            var first = attributed.First(a => a.Diagnostic.Severity == DiagnosticSeverity.Error);
            ResultOutput.WriteAbortReports(
                reports,
                "compilation errors",
                first.SourceFile ?? system.Directory,
                ResultOutput.AbortLines(attributed),
                first.Diagnostic.Location.Line,
                first.Diagnostic.Location.Column);
            AnsiConsole.MarkupLine("[red]Build aborted due to compilation errors.[/]");
            return 1;
        }

        var errors = attributed.Count(a => a.Diagnostic.Severity == DiagnosticSeverity.Error);
        var untaken = attributed.Count(a => a.Diagnostic.Severity == DiagnosticSeverity.Error
            && a.Diagnostic.Code == DiagnosticCodes.UntakenOutcome);
        foreach (var (diag, sourceFile) in formatDiagnostics)
        {
            if (!TrulicProjectConfigLoader.TryApplyOverride(diag, config, out var effective))
                continue;
            DiagnosticOutput.WriteDiagnosticLine(effective, sourceFile);
            if (effective.Severity == DiagnosticSeverity.Error)
                errors++;
        }

        foreach (var result in run.Results)
        {
            if (!settings.Verbose && !ResultOutput.PrintsByDefault(result))
                continue;
            ResultOutput.RenderResult(result, system.Directory);
        }
        foreach (var claim in run.SkippedClaims)
            ResultOutput.RenderSkipped(claim, system.Directory);

        if (proofQueries is not null)
            errors += await WriteProofArtifactsAsync(reports, proofQueries, cancellationToken).ConfigureAwait(false);

        ResultOutput.WriteResultReports(reports, run.Results);
        IReadOnlyList<Trulic.Verification.Coverage.FunctionCoverage>? computedCoverage = null;
        if (reports.PathOf(k => k is ReportKind.Variants.Cobertura) is { } coveragePath)
        {
            computedCoverage = Trulic.Verification.Coverage.TrulicCoverage.Compute(run);
            if (Path.GetDirectoryName(coveragePath) is { Length: > 0 } coverageDirectory)
                Directory.CreateDirectory(coverageDirectory);
            File.WriteAllText(
                coveragePath,
                Trulic.Verification.Coverage.CoberturaExporter.ToCoberturaXml(computedCoverage, system.Directory));
            AnsiConsole.MarkupLine($"Coverage report written to [blue]{Markup.Escape(coveragePath)}[/].");
        }

        var (verified, failed, unverified, refused) = run.Counts();
        var summary = new Table().Border(TableBorder.Rounded);
        summary.AddColumn("State");
        summary.AddColumn(new TableColumn("Count").RightAligned());
        summary.AddRow("[green]Verified[/]", $"{verified}");
        if (failed > 0) summary.AddRow("[red]Failed[/]", $"{failed}");
        if (unverified > 0) summary.AddRow("[red]Unverified[/]", $"{unverified}");
        if (refused > 0) summary.AddRow("[yellow]Refused[/]", $"{refused}");
        if (run.SkippedClaims.Count > 0) summary.AddRow("[yellow]Skipped[/]", $"{run.SkippedClaims.Count}");
        summary.AddRow("Total", $"{run.Results.Count}");
        summary.AddRow("Time", $"{sw.ElapsedMilliseconds}ms");
        AnsiConsole.Write(summary);
        var answered = run.Results.Where(r => r.CrossCheck is not null).ToList();
        if (answered.Count > 0)
        {
            var confirmed = answered.Count(r => r.CrossCheck!.Kind == CrossCheckKind.Confirmed);
            var disputed = answered.Count(r => r.CrossCheck!.Kind == CrossCheckKind.Disputed);
            var vacuous = answered.Count(r => r.CrossCheck!.Kind == CrossCheckKind.EmptyDomain);
            var notRun = answered.Count - confirmed - disputed - vacuous;
            AnsiConsole.MarkupLine(
                $"Cross-check: the run confirmed {confirmed} of {answered.Count} Z3 answer(s)"
                + (disputed > 0 ? $", [red]disputed {disputed}[/]" : "")
                + (vacuous > 0 ? $", [red]found {vacuous} vacuous[/]" : "")
                + (notRun > 0 ? $", and could not run {notRun} (named above)" : "")
                + ".");
        }

        var failOnStates = config.Verify?.FailOn ?? VerifyConfig.DefaultFailOn;
        var failOn = new HashSet<VerificationState>(failOnStates.SelectMany(ToState));
        var failOnSampled = failOnStates.Contains("sampled");
        var sampled = run.Results.Count(r => r.State == VerificationState.Verified && r.SampledCases is not null);
        var stateExit = (int)VerificationPolicyFunctions.VerifyExitCode(
            failed, unverified, refused, sampled,
            failOn.Contains(VerificationState.Failed),
            failOn.Contains(VerificationState.Unverified),
            failOn.Contains(VerificationState.Refused),
            failOnSampled);

        var mutation = verifies
            ? MutationGate.Run(system, run, settings.UpdateBaseline,
                hasErrorDiagnostics: errors > untaken,
                hasFailingStates: stateExit != 0 || untaken > 0,
                cancellationToken, settings.Verbose)
            : new MutationGateResult(0, null);
        errors += mutation.Errors;

        // Docs consume this build's measured or retained mutation evidence.
        var docs = DocsOutput.Write(system, run, verifies, mutation.Evidence, cancellationToken, computedCoverage);
        errors += docs.Errors;
        if (docs.Replaced)
        {
            AnsiConsole.MarkupLine(
                $"Docs: {docs.Artifacts} file(s) written to [blue]{Markup.Escape(docs.OutputDirectory)}[/].");
        }

        var excluded = new List<string>();
        if (failed > 0 && !failOn.Contains(VerificationState.Failed)) excluded.Add($"{failed} failed");
        if (unverified > 0 && !failOn.Contains(VerificationState.Unverified)) excluded.Add($"{unverified} unverified");
        if (refused > 0 && !failOn.Contains(VerificationState.Refused)) excluded.Add($"{refused} refused");

        var clauses = new List<string>();
        if (verifies && run.Results.Count == 0)
            clauses.Add(VerificationRunNotes.NoRowsEvaluated);
        if (!verifies)
        {
            clauses.Add("claims not run");
            clauses.Add("mutation not run");
        }
        if (failOnSampled && sampled > 0)
            clauses.Add($"{sampled} sampled claim(s) fail by verify.failOn");
        if (excluded.Count > 0)
        {
            clauses.Add($"{string.Join(", ", excluded)} excluded by "
                + $"{(config.Verify?.FailOn is not null ? "verify.failOn" : "the default failing set")}"
                + " — see the rows above");
        }
        var note = clauses.Count == 0 ? "" : $" [yellow]({string.Join("; ", clauses)})[/]";

        if (stateExit != 0 || errors > 0)
        {
            AnsiConsole.MarkupLine($"[red]Build failed[/]{note}.");
            return 1;
        }

        AnsiConsole.MarkupLine($"[green]Build passed[/]{note}.");
        return 0;
    }

    private static IEnumerable<VerificationState> ToState(string name) => name switch
    {
        "failed" => [VerificationState.Failed],
        "unverified" => [VerificationState.Unverified],
        "refused" => [VerificationState.Refused],
        "sampled" => [],
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "the loader admits no other state"),
    };

    private static async Task<int> WriteProofArtifactsAsync(
        ReportRequests reports, List<VerifiedProofQuery> queries, CancellationToken cancellationToken)
    {
        var directory = reports.PathOf(k => k is ReportKind.Variants.Proofs)!;
        try
        {
            var result = await ProofArtifactWriter.WriteAsync(directory, queries, cancellationToken)
                .ConfigureAwait(false);
            foreach (var failure in result.Failures)
            {
                AnsiConsole.MarkupLine(
                    $"[red]Proof artifact failed:[/] {Markup.Escape(failure.Claim)} ({failure.Status}).");
            }
            if (result.CheckedCount > 0)
                AnsiConsole.MarkupLine($"Checked proof artifacts written to [blue]{Markup.Escape(directory)}[/].");
            return result.Failures.Count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine($"[red]Proof artifact failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
