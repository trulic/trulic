using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using CliPolicyFunctions = Trulic.Cli.CliPolicy.CliPolicyFunctions;
using VerificationPolicyFunctions = Trulic.Verification.VerificationPolicy.VerificationPolicyFunctions;

namespace Trulic.Cli.Commands;

/// <summary>
/// The canonical Trulic verification command (ADR-0002 #264). Drives
/// the in-process pipeline: parse → analyze → emit → Roslyn compile →
/// manifest load → execute. Exits non-zero on parse / semantic errors,
/// failed verifications, or unverified outcomes; <c>refused</c> is
/// warning-level by default.
/// </summary>
public sealed class CompileVerifyCommand : Command<CompileVerifyCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-i|--input <DIR>")]
        [Description("Directory containing .trulic source files")]
        public required string InputDir { get; init; }

        [CommandOption("--config <PATH>")]
        [Description("Path to trulic.json project config (default: auto-discovered from --input)")]
        public string? ConfigPath { get; init; }

        [CommandOption("-v|--verbose")]
        [Description("Show every verify entry's status, not just failures")]
        public bool Verbose { get; init; }

        [CommandOption("--logger <FORMAT>")]
        [Description("Emit results in 'trx' or 'junit' format to the file given by --logger-file")]
        public string? Logger { get; init; }

        [CommandOption("--logger-file <PATH>")]
        [Description("Output file for --logger (defaults to trulic-results.trx / trulic-results.xml)")]
        public string? LoggerFile { get; init; }

        [CommandOption("--no-cache")]
        [Description("Discharge every proof/conjecture fresh, ignoring the .trulic/proof-cache")]
        public bool NoCache { get; init; }

        [CommandOption("--fail-on <STATES>")]
        [Description("Comma-separated states that join the default failing set failed,unverified: failed,unverified,refused,none ('none' is the empty set)")]
        public string? FailOn { get; init; }

        [CommandOption("--fail-on-only <STATES>")]
        [Description("Comma-separated states that replace the default failing set: failed,unverified,refused,none. Cannot be combined with --fail-on")]
        public string? FailOnOnly { get; init; }

        [CommandOption("--allow-empty")]
        [Description("Exit 0 when the input directory holds no .trulic file (without it, an empty tree fails the run)")]
        public bool AllowEmpty { get; init; }

        [CommandOption("--coverage <PATH>")]
        [Description("Write a Cobertura XML report of .trulic source coverage (lines and decision outcomes exercised by the executed verifications) to PATH")]
        public string? Coverage { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (CommandInput.IsInvalid(settings.InputDir, out var badInput))
            return badInput;

        // Validate the logger selection before doing any expensive work. An
        // unknown --logger format (or --logger-file with no --logger) is a hard
        // error, not a silent no-op: a CI job that asked for a TRX/JUnit artifact
        // and got none — exit 0 — would report a green build with no evidence
        // (#481). This mirrors --fail-on and docs --format, which already reject
        // unknown values.
        if (ValidateLoggerOptions(settings, out var loggerError))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(loggerError)}");
            return 1;
        }

        // Option validation completes before any workspace decision, so a
        // malformed command line reports itself rather than a property of the
        // tree it was pointed at.
        var failOn = ResolveFailOn(settings, out var failOnError);
        if (failOnError is not null)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(failOnError)}");
            return 1;
        }

        // Discover or load trulic.json — same flow as `compile check` /
        // `compile docs`. Without this, projects relying on per-diagnostic
        // overrides (e.g. demoting TRULIC3005 to warning while a function
        // is in flight) saw `compile verify` fail on diagnostics they had
        // explicitly configured as non-errors.
        var (config, configDiagnostics) = settings.ConfigPath is not null
            ? TrulicProjectConfigLoader.Load(settings.ConfigPath)
            : TrulicProjectConfigLoader.Discover(settings.InputDir);

        // Config error-diagnostics gate the exit code (#479): a malformed or
        // unreadable trulic.json means the project's severity overrides never
        // applied, so a verify run under it is not the run CI asked for. Fail
        // rather than render the error and exit 0.
        var configHasError = false;
        foreach (var diag in configDiagnostics)
        {
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);
            if (diag.Severity == DiagnosticSeverity.Error)
                configHasError = true;
        }
        if (configHasError)
        {
            WriteAbortLoggerOutput(settings, "invalid trulic.json", AbortLines(configDiagnostics));
            AnsiConsole.MarkupLine("[red]Error:[/] invalid trulic.json; aborting verification.");
            return 1;
        }

        // Zero input files is a refusal, not a pass: the scaffolded workflow
        // gates on this command, so a renamed or emptied domain directory
        // must not read as a green build.
        var sources = Directory.GetFiles(settings.InputDir, "*.trulic", SearchOption.AllDirectories);
        if (CommandInput.HasNoSources(sources.Length, settings.InputDir, settings.AllowEmpty, out var emptyExit))
            return emptyExit;

        var sw = Stopwatch.StartNew();
        // Caching folds transparently into compile verify (#207): the cache
        // root is the input tree unless --no-cache is set. The config carries
        // namespace_prefix (#306) into emission.
        var run = VerifyRunner.Run(
            settings.InputDir,
            cacheRoot: settings.NoCache ? null : settings.InputDir,
            config: config,
            cancellationToken: cancellationToken);
        sw.Stop();

        var effectiveDiagnostics = TrulicProjectConfigLoader.ApplyOverrides(run.ModuleDiagnostics, config);

        var anyErrors = false;
        foreach (var moduleDiag in effectiveDiagnostics)
        {
            var diag = moduleDiag.Diagnostic;
            // ModuleFiles stores absolute source paths; render them relative to
            // the input dir so diagnostics read like the other commands and stay
            // distinguishable across same-leaf-name files (#481).
            var sourceFile = moduleDiag.ModuleName is not null
                && run.ModuleFiles.TryGetValue(moduleDiag.ModuleName, out var f)
                    ? Path.GetRelativePath(settings.InputDir, f)
                    : null;
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile);
            if (diag.Severity == DiagnosticSeverity.Error)
                anyErrors = true;
        }

        if (anyErrors)
        {
            WriteAbortLoggerOutput(
                settings,
                "compilation errors",
                AbortLines(effectiveDiagnostics.Select(m => m.Diagnostic)));
            AnsiConsole.MarkupLine("[red]Verification aborted due to compilation errors.[/]");
            return 1;
        }

        var (verified, failed, unverified, refused) = run.Counts();

        if (settings.Logger is not null)
        {
            WriteLoggerOutput(settings, run.Results);
        }

        if (settings.Coverage is not null)
        {
            var coverage = Trulic.Verification.Coverage.TrulicCoverage.Compute(
                run.Modules, run.ModulePaths, run.Results, run.BranchTables);
            var xml = Trulic.Verification.Coverage.CoberturaExporter.ToCoberturaXml(
                coverage, Path.GetFullPath(settings.InputDir));
            File.WriteAllText(settings.Coverage, xml);
            AnsiConsole.MarkupLine($"Coverage report written to [blue]{Markup.Escape(settings.Coverage)}[/].");
        }

        foreach (var result in run.Results)
        {
            if (result.State == VerificationState.Verified && !settings.Verbose)
                continue;
            RenderResult(result);
        }

        var summary = new Table().Border(TableBorder.Rounded);
        summary.AddColumn("State");
        summary.AddColumn(new TableColumn("Count").RightAligned());
        summary.AddRow("[green]Verified[/]", $"{verified}");
        if (failed > 0) summary.AddRow("[red]Failed[/]", $"{failed}");
        if (unverified > 0) summary.AddRow("[red]Unverified[/]", $"{unverified}");
        if (refused > 0) summary.AddRow("[yellow]Refused[/]", $"{refused}");
        summary.AddRow("Total", $"{run.Results.Count}");
        summary.AddRow("Time", $"{sw.ElapsedMilliseconds}ms");
        AnsiConsole.Write(summary);

        // The counts × --fail-on → exit-code decision lives in
        // VerificationPolicy.trulic (VerifyExitCode).
        var exitCode = (int)VerificationPolicyFunctions.VerifyExitCode(
            failed, unverified, refused,
            failOn.Contains(VerificationState.Failed),
            failOn.Contains(VerificationState.Unverified),
            failOn.Contains(VerificationState.Refused));

        if (exitCode != 0)
        {
            AnsiConsole.MarkupLine("[red]Verification failed.[/]");
            return exitCode;
        }

        // States present but excluded from --fail-on don't flip the exit code;
        // the summary still flags them so an "all passed" line isn't misleading.
        var notes = new List<string>();
        if (refused > 0 && !failOn.Contains(VerificationState.Refused)) notes.Add($"{refused} refused");
        if (notes.Count > 0)
            AnsiConsole.MarkupLine($"[green]All verifications passed[/] [yellow]({string.Join(", ", notes)} — see warnings above)[/].");
        else
            AnsiConsole.MarkupLine("[green]All verifications passed.[/]");
        return exitCode;
    }

    /// <summary>
    /// The states ADR-0002 fails the build on when the caller selects
    /// nothing. <c>VerificationPolicy.CountsAsFailure</c> states the same
    /// membership for the export counters.
    /// </summary>
    private static bool InDefaultFailOnSet(VerificationState state) =>
        state is VerificationState.Failed or VerificationState.Unverified;

    private static readonly VerificationState[] SelectableStates =
    [
        VerificationState.Failed,
        VerificationState.Unverified,
        VerificationState.Refused,
    ];

    /// <summary>
    /// Resolves the failing-state set from <c>--fail-on</c> (which adds to
    /// the default set) and <c>--fail-on-only</c> (which replaces it). The
    /// mode selection and the per-state fold live in the dogfooded
    /// CliPolicy.trulic (FailOnSelection, StateFailsBuild); this method
    /// parses the tokens and translates vocabulary.
    /// </summary>
    private static HashSet<VerificationState> ResolveFailOn(Settings settings, out string? error)
    {
        error = null;
        var set = new HashSet<VerificationState>();
        var spec = settings.FailOn ?? settings.FailOnOnly;
        var flag = settings.FailOnOnly is not null ? "--fail-on-only" : "--fail-on";

        var mode = CliPolicyFunctions.FailOnSelection(
            hasAdditive: settings.FailOn is not null,
            hasReplacing: settings.FailOnOnly is not null,
            noneRequested: NamesNone(spec));

        if (mode is CliPolicy.FailOnMode.Variants.RejectBothFlags)
        {
            error = "--fail-on and --fail-on-only are mutually exclusive: "
                + "--fail-on adds to the default set, --fail-on-only replaces it.";
            return set;
        }

        // An empty value would otherwise resolve to the default set under
        // --fail-on and to no gate at all under --fail-on-only, which is a
        // silent answer to an explicit request.
        if (spec is not null && Tokens(spec).Count == 0)
        {
            error = $"{flag} needs at least one state. Use 'none' for the empty set.";
            return set;
        }

        var mentioned = new HashSet<VerificationState>();
        foreach (var token in Tokens(spec))
        {
            switch (token.ToLowerInvariant())
            {
                case "failed": mentioned.Add(VerificationState.Failed); break;
                case "unverified": mentioned.Add(VerificationState.Unverified); break;
                case "refused": mentioned.Add(VerificationState.Refused); break;
                case "none":
                    if (Tokens(spec).Count > 1)
                    {
                        error = $"{flag} none is the empty set; it takes no other state.";
                        return set;
                    }
                    break;
                default:
                    error = $"Unknown {flag} state '{token}'. Valid: failed, unverified, refused, none.";
                    return set;
            }
        }

        foreach (var state in SelectableStates)
        {
            if (CliPolicyFunctions.StateFailsBuild(mode, mentioned.Contains(state), InDefaultFailOnSet(state)))
                set.Add(state);
        }
        return set;
    }

    private static List<string> Tokens(string? spec) =>
        string.IsNullOrWhiteSpace(spec)
            ? []
            : [.. spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static bool NamesNone(string? spec) =>
        Tokens(spec).Any(t => string.Equals(t, "none", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Validates the <c>--logger</c> / <c>--logger-file</c> pair. Returns
    /// <see langword="true"/> and sets <paramref name="error"/> when the
    /// selection is unusable: an unknown format, or <c>--logger-file</c> given
    /// with no <c>--logger</c> (which would otherwise be silently dropped).
    /// The accept/reject decision lives in the dogfooded CliPolicy.trulic
    /// (LoggerSelection); this method only translates vocabulary.
    /// </summary>
    private static bool ValidateLoggerOptions(Settings settings, out string error)
    {
        var decision = CliPolicyFunctions.LoggerSelection(
            CliPolicyAdapter.ToLoggerFormat(settings.Logger),
            hasLoggerFile: settings.LoggerFile is not null);

        error = decision switch
        {
            Trulic.Cli.CliPolicy.LoggerDecision.Variants.RejectUnknownFormat =>
                $"Unknown --logger format '{settings.Logger}'. Valid: trx, junit.",
            Trulic.Cli.CliPolicy.LoggerDecision.Variants.RejectFileWithoutFormat =>
                "--logger-file requires --logger; pass --logger trx or --logger junit to choose a format.",
            _ => "",
        };
        return error.Length > 0;
    }

    private static void WriteLoggerOutput(Settings settings, IReadOnlyList<VerificationResult> results)
    {
        // Format is pre-validated in ValidateLoggerOptions; only the two known
        // values reach here.
        var format = settings.Logger?.ToLowerInvariant();
        switch (format)
        {
            case "trx":
                {
                    var path = settings.LoggerFile ?? "trulic-results.trx";
                    File.WriteAllText(path, TrxExporter.ToTrx(results), new System.Text.UTF8Encoding(false));
                    AnsiConsole.MarkupLine($"[dim]TRX written:[/] {Markup.Escape(path)}");
                    break;
                }
            case "junit":
                {
                    var path = settings.LoggerFile ?? "trulic-results.xml";
                    File.WriteAllText(path, JUnitExporter.ToJUnitXml(results), new System.Text.UTF8Encoding(false));
                    AnsiConsole.MarkupLine($"[dim]JUnit XML written:[/] {Markup.Escape(path)}");
                    break;
                }
        }
    }

    /// <summary>
    /// The <c>--logger</c> artifact for a run that aborted before any
    /// verification executed. A publisher that receives no file sees no
    /// suite, which reads like a run that never started; it must see a
    /// failed suite instead. The one entry carries the diagnostics that
    /// stopped the run.
    /// </summary>
    private static void WriteAbortLoggerOutput(Settings settings, string cause, List<string> lines)
    {
        if (settings.Logger is null)
            return;

        var message = $"Verification aborted: {cause}.";
        if (lines.Count > 0)
            message += Environment.NewLine + string.Join(Environment.NewLine, lines);

        WriteLoggerOutput(settings, [new VerificationResult(
            EntryName: "compile verify (aborted)",
            SourceFile: settings.InputDir,
            Line: 1,
            Column: 1,
            State: VerificationState.Failed,
            Message: message)]);
    }

    private static List<string> AbortLines(IEnumerable<Diagnostic> diagnostics) =>
    [
        .. diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message} ({d.Location.Line},{d.Location.Column})"),
    ];

    private static void RenderResult(VerificationResult result)
    {
        var (color, label) = result.State switch
        {
            VerificationState.Verified => ("green", "PASS"),
            VerificationState.Failed => ("red", "FAIL"),
            VerificationState.Unverified => ("red", "UNV "),
            VerificationState.Refused => ("yellow", "REF "),
            _ => ("blue", "?   "),
        };

        var loc = $"{result.SourceFile}({result.Line},{result.Column})";
        AnsiConsole.MarkupLine($"  [{color}]{label}[/] [dim]{Markup.Escape(loc)}[/] {Markup.Escape(result.EntryName)}");
        if (result.State == VerificationState.Failed && (result.Actual is not null || result.Expected is not null))
        {
            AnsiConsole.MarkupLine($"       expected [green]{Markup.Escape(result.Expected ?? "?")}[/]");
            AnsiConsole.MarkupLine($"       actual   [red]{Markup.Escape(result.Actual ?? "?")}[/]");
        }
        if (result.Message is not null && result.State != VerificationState.Verified)
        {
            AnsiConsole.MarkupLine($"       {Markup.Escape(result.Message)}");
        }

        // #344: value-level execution trace, captured on the failure re-run.
        // Shows the parameter / let binding values (and branch path) that
        // explain why the row failed — no debugger, no stepping.
        if (result.Trace is { IsEmpty: false } trace)
        {
            foreach (var line in ExecutionTraceRenderer.Render(trace))
                AnsiConsole.MarkupLine($"       [dim]{Markup.Escape(line)}[/]");
        }
    }

}
