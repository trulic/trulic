using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.ProofChecking;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Smt;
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
public sealed class CompileVerifyCommand : AsyncCommand<CompileVerifyCommand.Settings>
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
        [Description("Comma-separated states that join the default failing set failed,unverified: failed,unverified,refused")]
        public string? FailOn { get; init; }

        [CommandOption("--fail-on-only <STATES>")]
        [Description("Comma-separated states that replace the default failing set: failed,unverified,refused, or none for the empty set. Cannot be combined with --fail-on")]
        public string? FailOnOnly { get; init; }

        [CommandOption("--allow-empty")]
        [Description("Exit 0 when the input directory holds no .trulic file; --logger then writes an empty passing suite and --coverage a 0-line report (without it, an empty tree fails the run)")]
        public bool AllowEmpty { get; init; }

        [CommandOption("--coverage <PATH>")]
        [Description("Write a Cobertura XML report of .trulic source coverage (lines and decision outcomes exercised by the executed verifications) to PATH")]
        public string? Coverage { get; init; }

        [CommandOption("--proof-artifacts <DIR>")]
        [Description("Write checked Z3 proof artifacts for verified proof claims to DIR")]
        public string? ProofArtifacts { get; init; }
    }

    protected override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken)
    {
        // Validate the logger selection before doing any expensive work. An
        // unknown --logger format (or --logger-file with no --logger) is a hard
        // error, not a silent no-op: a CI job that asked for a TRX/JUnit artifact
        // and got none — exit 0 — would report a green build with no evidence
        // (#481). This mirrors --fail-on and docs --format, which already reject
        // unknown values. It runs first so every abort below can write the
        // artifact through a selection already known good.
        if (ValidateLoggerOptions(settings, out var loggerError))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(loggerError)}");
            return 1;
        }

        // Option validation completes before every workspace decision, so a
        // malformed command line reports itself rather than a property of the
        // tree it was pointed at — and writes no artifact, which is the
        // exception WriteAbortLoggerOutput's own contract names.
        var failOnError = ResolveFailOn(settings, out var failOn);
        if (failOnError is not null)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(failOnError)}");
            return 1;
        }

        if (CommandInput.IsInvalid(settings.InputDir, out var badInput, out var directoryMissing))
        {
            // A renamed or deleted directory is the other half of the accident
            // the zero-input gate catches, so it writes the same failing suite
            // the emptied half writes.
            if (directoryMissing)
                WriteAbortLoggerOutput(settings, "input directory not found", settings.InputDir, []);
            return badInput;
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
            var configFile = settings.ConfigPath
                ?? TrulicProjectConfigLoader.FindConfigFile(settings.InputDir)
                ?? settings.InputDir;
            // A config diagnostic that reached a token carries its position
            // (TRULIC4001 names where the parse failed); one that failed
            // before any token carries line 0. The entry takes the first
            // error's location either way and lets the renderers decide
            // whether that is a position worth naming.
            var firstConfigError = configDiagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
            WriteAbortLoggerOutput(
                settings,
                "invalid trulic.json",
                configFile,
                // Each config diagnostic's message already names the file it
                // was read from, so a second copy on the line says nothing.
                AbortLines(configDiagnostics.Select(d => (Diagnostic: d, SourceFile: (string?)null))),
                firstConfigError.Location.Line,
                firstConfigError.Location.Column);
            AnsiConsole.MarkupLine("[red]Error:[/] invalid trulic.json; aborting verification.");
            return 1;
        }

        // CommandInput.SourcesVerdict states the zero-input rule. An allowed
        // empty tree runs on from here, so --logger and --coverage still
        // produce the artifact CI asked for.
        var sources = Directory.GetFiles(settings.InputDir, "*.trulic", SearchOption.AllDirectories);
        if (CommandInput.SourcesVerdict(sources.Length, settings.InputDir, settings.AllowEmpty)
            is CliPolicy.EmptyInputDecision.Variants.RejectEmpty)
        {
            WriteAbortLoggerOutput(settings, "no .trulic files found", settings.InputDir, []);
            return 1;
        }

        var sw = Stopwatch.StartNew();
        // Caching folds transparently into compile verify (#207): the cache
        // root is the input tree unless --no-cache is set. The config carries
        // namespace_prefix (#306) into emission.
        var proofQueries = settings.ProofArtifacts is null ? null : new List<VerifiedProofQuery>();
        var run = proofQueries is null
            ? VerifyRunner.Run(
                settings.InputDir,
                cacheRoot: settings.NoCache ? null : settings.InputDir,
                config: config,
                cancellationToken: cancellationToken)
            : VerifyRunner.RunWithProofQueries(
                settings.InputDir,
                config,
                proofQueries.Add,
                cancellationToken);
        sw.Stop();

        var effectiveDiagnostics = TrulicProjectConfigLoader.ApplyOverrides(run.ModuleDiagnostics, config);

        // ModuleFiles stores absolute source paths; render them relative to the
        // input dir so diagnostics read like the other commands and stay
        // distinguishable across same-leaf-name files (#481).
        var attributed = effectiveDiagnostics
            .Select(m => (
                m.Diagnostic,
                SourceFile: m.ModuleName is not null && run.ModuleFiles.TryGetValue(m.ModuleName, out var f)
                    ? Path.GetRelativePath(settings.InputDir, f)
                    : null))
            .ToList();

        var anyErrors = false;
        foreach (var (diag, sourceFile) in attributed)
        {
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile);
            if (diag.Severity == DiagnosticSeverity.Error)
                anyErrors = true;
        }

        if (anyErrors)
        {
            // The abort entry keeps the module-to-file attribution resolved
            // above: a publisher must be able to open the file each diagnostic
            // names, and the entry itself points at the first offender.
            var first = attributed.First(a => a.Diagnostic.Severity == DiagnosticSeverity.Error);
            WriteAbortLoggerOutput(
                settings,
                "compilation errors",
                first.SourceFile ?? settings.InputDir,
                AbortLines(attributed),
                first.Diagnostic.Location.Line,
                first.Diagnostic.Location.Column);
            AnsiConsole.MarkupLine("[red]Verification aborted due to compilation errors.[/]");
            return 1;
        }

        var proofArtifactFailure = false;
        if (settings.ProofArtifacts is not null)
        {
            try
            {
                var artifactResult = await ProofArtifactWriter.WriteAsync(
                    settings.ProofArtifacts,
                    proofQueries!,
                    cancellationToken).ConfigureAwait(false);
                foreach (var failure in artifactResult.Failures)
                {
                    proofArtifactFailure = true;
                    AnsiConsole.MarkupLine(
                        $"[red]Proof artifact failed:[/] {Markup.Escape(failure.Claim)} ({failure.Status}).");
                }

                if (artifactResult.CheckedCount > 0)
                {
                    AnsiConsole.MarkupLine(
                        $"Checked proof artifacts written to [blue]{Markup.Escape(settings.ProofArtifacts)}[/].");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                proofArtifactFailure = true;
                AnsiConsole.MarkupLine(
                    $"[red]Proof artifact failed:[/] {Markup.Escape(ex.Message)}");
            }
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
            if (result.State == VerificationState.Verified
                && !settings.Verbose
                && !CarriesADomainNote(result))
            {
                continue;
            }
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

        // A state present but outside the failing set does not flip the exit
        // code. Both verdicts name every one of them, so neither "All
        // verifications passed." nor "Verification failed." hides a state the
        // selection dropped — a run can hold both at once.
        var excluded = new List<string>();
        if (failed > 0 && !failOn.Contains(VerificationState.Failed)) excluded.Add($"{failed} failed");
        if (unverified > 0 && !failOn.Contains(VerificationState.Unverified)) excluded.Add($"{unverified} unverified");
        if (refused > 0 && !failOn.Contains(VerificationState.Refused)) excluded.Add($"{refused} refused");

        // A tree whose declarations carry no verification passes the
        // zero-input gate and then evaluates nothing, so a bare `All
        // verifications passed.` is a green over an unmeasured tree — the
        // same shape as the empty directory, one layer in. The clause rides
        // on both verdicts and, through VerificationRunNotes, into the logger
        // artifact. The exit code is unchanged: a tree may legitimately hold
        // only data declarations, and naming the run is what was missing.
        var clauses = new List<string>();
        if (run.Results.Count == 0)
            clauses.Add(VerificationRunNotes.NoRowsEvaluated);
        if (excluded.Count > 0)
        {
            clauses.Add($"{string.Join(", ", excluded)} excluded by "
                + $"{(settings.FailOnOnly is not null ? "--fail-on-only" : "the default failing set")}"
                + " — see the rows above");
        }
        var note = clauses.Count == 0 ? "" : $" [yellow]({string.Join("; ", clauses)})[/]";

        if (exitCode != 0)
        {
            AnsiConsole.MarkupLine($"[red]Verification failed[/]{note}.");
            return exitCode;
        }

        if (proofArtifactFailure)
        {
            AnsiConsole.MarkupLine("[red]Verification passed, but the requested proof artifact operation failed.[/]");
            return 1;
        }

        AnsiConsole.MarkupLine($"[green]All verifications passed[/]{note}.");
        return exitCode;
    }

    /// <summary>
    /// The states the default failing set holds. ADR-0002 states the rule and
    /// <see cref="Trulic.Verification.VerificationPolicy.VerificationPolicyFunctions.CountsAsFailure"/>
    /// owns the membership; this method translates vocabulary onto it.
    /// </summary>
    private static bool InDefaultFailOnSet(VerificationState state) =>
        VerificationPolicyFunctions.CountsAsFailure(state.ToPolicy());

    /// <summary>
    /// The states either <c>--fail-on</c> flag can name. Every
    /// <see cref="VerificationState"/> except <see cref="VerificationState.Verified"/>
    /// belongs here; <c>EverySelectableState_IsAcceptedByBothFlags</c> bounds
    /// the population against the enum rather than against this list.
    /// </summary>
    private static readonly VerificationState[] SelectableStates =
    [
        VerificationState.Failed,
        VerificationState.Unverified,
        VerificationState.Refused,
    ];

    /// <summary>
    /// Resolves the failing-state set from <c>--fail-on</c> (which adds to
    /// the default set) and <c>--fail-on-only</c> (which replaces it).
    /// <see cref="CliPolicy.CliPolicyFunctions.FailOnSelection"/> and
    /// <see cref="CliPolicy.CliPolicyFunctions.StateFailsBuild"/> own the
    /// mode selection and the per-state fold; this method parses the tokens
    /// and translates vocabulary. Returns the error when the command line
    /// names no set, and <see langword="null"/> when
    /// <paramref name="failOn"/> is the answer.
    /// </summary>
    private static string? ResolveFailOn(Settings settings, out HashSet<VerificationState> failOn)
    {
        failOn = [];
        var spec = settings.FailOn ?? settings.FailOnOnly;
        var flag = settings.FailOnOnly is not null ? "--fail-on-only" : "--fail-on";
        var tokens = Tokens(spec);
        var namesNone = tokens.Any(t => string.Equals(t, "none", StringComparison.OrdinalIgnoreCase));

        switch (CliPolicyFunctions.FailOnSelection(
            hasAdditive: settings.FailOn is not null,
            hasReplacing: settings.FailOnOnly is not null,
            noneRequested: namesNone))
        {
            case CliPolicy.FailOnMode.Variants.RejectBothFlags:
                return "--fail-on and --fail-on-only are mutually exclusive: "
                    + "--fail-on adds to the default set, --fail-on-only replaces it.";
            case CliPolicy.FailOnMode.Variants.RejectNoneOnAdditive:
                return "--fail-on none contradicts --fail-on, which adds to the default set. "
                    + "Use --fail-on-only none for the empty set.";
            case CliPolicy.FailOnMode.Variants.Select select:
                return SelectStates(select.Set, spec, flag, tokens, failOn);
            default:
                throw new NotSupportedException("unmapped --fail-on mode");
        }
    }

    private static string? SelectStates(
        CliPolicy.FailOnSet set,
        string? spec,
        string flag,
        List<string> tokens,
        HashSet<VerificationState> failOn)
    {
        // An empty value would otherwise resolve to the default set under
        // --fail-on and to no gate at all under --fail-on-only, which is a
        // silent answer to an explicit request.
        if (spec is not null && tokens.Count == 0)
            return $"{flag} needs at least one state. Use --fail-on-only none for the empty set.";

        var mentioned = new HashSet<VerificationState>();
        foreach (var token in tokens)
        {
            switch (token.ToLowerInvariant())
            {
                case "failed": mentioned.Add(VerificationState.Failed); break;
                case "unverified": mentioned.Add(VerificationState.Unverified); break;
                case "refused": mentioned.Add(VerificationState.Refused); break;
                case "none":
                    if (tokens.Count > 1)
                        return $"{flag} none is the empty set; it takes no other state.";
                    break;
                default:
                    // `none` empties the set, so only the replacing flag takes
                    // it; the list a reader is offered must match the flag.
                    var valid = flag == "--fail-on-only"
                        ? "failed, unverified, refused, none"
                        : "failed, unverified, refused";
                    return $"Unknown {flag} state '{token}'. Valid: {valid}.";
            }
        }

        foreach (var state in SelectableStates)
        {
            if (CliPolicyFunctions.StateFailsBuild(set, mentioned.Contains(state), InDefaultFailOnSet(state)))
                failOn.Add(state);
        }
        return null;
    }

    private static List<string> Tokens(string? spec) =>
        string.IsNullOrWhiteSpace(spec)
            ? []
            : [.. spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];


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
    /// failing suite instead. The one entry names the file and the location
    /// the abort points at, and carries every diagnostic that stopped the
    /// run. Every abort that is a property of the WORKSPACE writes it — an
    /// invalid config, a compilation error, an empty tree. An invalid
    /// command line does not: it reports itself and the run never chose a
    /// tree to report on.
    /// <para>An abort that names no position leaves the entry's line and
    /// column at zero, which both exporters read as "unknown" and omit —
    /// the rule <see cref="DiagnosticOutput.Location"/> keeps for the console.
    /// A compile abort does have a position and passes it.</para>
    /// <para>The entry is <see cref="VerificationState.Unverified"/>, not
    /// <see cref="VerificationState.Failed"/>: no claim was attempted, so
    /// nothing was false (ADR-0002). Both exporters still fail the suite,
    /// because
    /// <see cref="Trulic.Verification.VerificationPolicy.VerificationPolicyFunctions.CountsAsFailure"/>
    /// counts an unverified row as a failure.</para>
    /// </summary>
    private static void WriteAbortLoggerOutput(
        Settings settings,
        string cause,
        string sourceFile,
        List<string> lines,
        int line = 0,
        int column = 0)
    {
        if (settings.Logger is null)
            return;

        var message = $"Verification aborted: {cause}.";
        if (lines.Count > 0)
            message += Environment.NewLine + string.Join(Environment.NewLine, lines);

        WriteLoggerOutput(settings, [new VerificationResult(
            EntryName: "compile verify (aborted)",
            SourceFile: sourceFile,
            Line: line,
            Column: column,
            State: VerificationState.Unverified,
            Message: message)]);
    }

    private static List<string> AbortLines(
        IEnumerable<(Diagnostic Diagnostic, string? SourceFile)> diagnostics) =>
    [
        .. diagnostics
            .Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error)
            // Where the diagnostic points is DiagnosticOutput.Location's
            // decision, so the artifact and the console line answer it once:
            // a host-compile diagnostic carries no module key and names its
            // generated source in the message instead, and an unknown line
            // yields no position rather than (0,0).
            .Select(d =>
                $"{d.Diagnostic.Code}: {d.Diagnostic.Message}"
                + DiagnosticOutput.Location(d.Diagnostic, d.SourceFile)),
    ];

    /// <summary>
    /// Whether a PASSING row says something about the domain it actually
    /// measured: samples the claim's domain could not be evaluated on, or a
    /// boundary sweep the case budget cut short.
    /// <para>A `Verified` row's message is otherwise the run's own bookkeeping
    /// and is noise on every line. These two are not: the reference justifies
    /// the exclusion rule with "a filter that raises on every draw cannot read
    /// as a clean run over a narrow domain" (§6.10), and a default run that
    /// prints a bare `PASS` is exactly the clean-looking run that sentence says
    /// must not exist. So they print WITHOUT `-v`, and the markers have one
    /// owner in the sampler rather than a phrase invented here.</para>
    /// </summary>
    private static bool CarriesADomainNote(VerificationResult result) =>
        result.Message is { } message
        && (message.Contains(ConjectureSampler.ExclusionMarker, StringComparison.Ordinal)
            || message.Contains(ConjectureSampler.TruncationMarker, StringComparison.Ordinal));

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

        // Where a result points is DiagnosticOutput.Position's decision, the
        // same one the artifact renderers read: a row whose line is unknown
        // names its file alone rather than `(0,0)`.
        var loc = DiagnosticOutput.Position(result.SourceFile, result.Line, result.Column);
        AnsiConsole.MarkupLine(
            $"  [{color}]{label}[/] [dim]{Markup.Escape(loc)}[/] {Markup.Escape(result.EntryName)}");
        if (result.State == VerificationState.Failed && (result.Actual is not null || result.Expected is not null))
        {
            AnsiConsole.MarkupLine($"       expected [green]{Markup.Escape(result.Expected ?? "?")}[/]");
            AnsiConsole.MarkupLine($"       actual   [red]{Markup.Escape(result.Actual ?? "?")}[/]");
        }
        if (result.Message is not null
            && (result.State != VerificationState.Verified || CarriesADomainNote(result)))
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
