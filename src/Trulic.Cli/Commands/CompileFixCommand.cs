using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.CommandPolicy;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Cli.Commands;

public sealed class CompileFixCommand : Command<CompileFixCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--check")]
        [Description("Write nothing; list the files a fix or the formatter would change, or must skip, and exit 1 when there is one (untaken-outcome row suggestions are checked by `trulic compile`)")]
        public bool Check { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        try
        {
            return ExecuteCore(settings, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AnsiConsole.MarkupLine("[yellow]Fix cancelled.[/]");
            return CompileCommand.CancelledExitCode;
        }
    }

    private static int ExecuteCore(Settings settings, CancellationToken cancellationToken)
    {
        if (CommandInput.FindSystem(out var noRoot) is not { } system)
            return noRoot;
        if (!system.IsWorkspace || system.HasErrors)
            return FixProject(system, settings, cancellationToken);

        // A workspace fixes every member in the order of its references (ADR-0050).
        using (DiagnosticOutput.WithSourceRoot(system.Directory))
        {
            foreach (var diag in system.Diagnostics)
                DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);
        }
        var exit = 0;
        var referenceFailureCache = new Dictionary<string, ModuleDiagnostic?>(ProjectFolders.Comparer);
        foreach (var member in CompileCommand.InReferenceOrder(system.Members))
        {
            var folder = Path.GetRelativePath(system.Directory, member.Directory).Replace('\\', '/');
            AnsiConsole.MarkupLine($"[bold]Member {Markup.Escape(folder)}[/]");
            var memberExit = FixProject(member, settings, cancellationToken, referenceFailureCache);
            exit = Math.Max(exit, memberExit);
        }
        return exit;
    }

    private static int FixProject(
        TrulicRoot system,
        Settings settings,
        CancellationToken cancellationToken,
        Dictionary<string, ModuleDiagnostic?>? referenceFailureCache = null)
    {
        using var sourceRoot = DiagnosticOutput.WithSourceRoot(system.Directory);

        foreach (var diag in system.Diagnostics)
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);
        if (system.HasErrors)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {CommandInput.ErrorCause(system)}; not fixing.");
            return 1;
        }

        var options = system.Config.Formatting ?? FormattingOptions.Default;
        var files = system.Sources;
        var filesChanged = 0;
        var filesSkipped = 0;

        var pending = new List<(string Path, string FileName, string Original)>();
        var systemSources = new List<string>();
        var systemPaths = new List<string>();
        var modules = new List<SourceModule>();
        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileName = Path.GetRelativePath(system.Directory, filePath);
            var original = File.ReadAllText(filePath);
            var (module, diagnostics) = SourceModule.TryParse(original, filePath);
            if (module is null || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                AnsiConsole.MarkupLine($"  [red]✗[/] {Markup.Escape(fileName)} (cannot parse)");
                DiagnosticOutput.WriteParseDiagnostics(diagnostics, original, fileName);
                return 1;
            }

            pending.Add((filePath, fileName, original));
            systemSources.Add(original);
            systemPaths.Add(filePath);
            modules.Add(module);
        }

        // A reference's modules resolve names for the fixes; the command writes only this project's files, and
        // fixes nothing while a reference does not analyze clean (ADR-0050).
        var projects = Trulic.Compiler.Analysis.ProjectBoundaries.For(system);
        if (projects is not null)
        {
            var parsedReferences = new List<Trulic.Verification.ParsedSource>();
            var referenceSources = new List<(string Path, string Source, SourceModule? Module)>();
            foreach (var filePath in projects.ReferenceFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = File.ReadAllText(filePath);
                var parsed = Trulic.Verification.ParsedSource.Parse(filePath, source);
                parsedReferences.Add(parsed);
                referenceSources.Add((filePath, source, parsed.Source));
            }
            var failures = Trulic.Verification.VerifyRunner.ReferenceFailures(
                projects, parsedReferences, referenceFailureCache, cancellationToken).ToList();
            if (failures.Count > 0)
            {
                foreach (var failure in failures)
                    DiagnosticOutput.WriteDiagnosticLine(failure.Diagnostic, sourceFile: null);
                AnsiConsole.MarkupLine("[red]Error:[/] a referenced project does not analyze clean; not fixing.");
                return 1;
            }
            foreach (var (filePath, source, module) in referenceSources)
            {
                systemSources.Add(source);
                systemPaths.Add(filePath);
                modules.Add(module!);
            }
        }

        // Verification before a body moves into it first: the passes after it read the layout it writes.
        var layouts = systemSources.Select(VerificationLayout.Rewrite).ToArray();
        for (var i = 0; i < layouts.Length; i++)
        {
            if (layouts[i].Applied == 0) continue;
            systemSources[i] = layouts[i].Output;
            modules[i] = SourceModule.TryParse(layouts[i].Output, systemPaths[i]).Module!;
        }
        // A row that starts with `it(` starts with `(` (TRULIC2214), and `is v` is `== v` (TRULIC2220).
        var subjects = systemSources.Select(source =>
        {
            var leading = LeadingSubjectRows.Rewrite(source);
            var retired = RetiredRowForms.Rewrite(leading.Output);
            return (retired.Output, Applied: leading.Applied + retired.Applied);
        }).ToArray();
        for (var i = 0; i < subjects.Length; i++)
        {
            if (subjects[i].Applied == 0) continue;
            systemSources[i] = subjects[i].Output;
            modules[i] = SourceModule.TryParse(subjects[i].Output, systemPaths[i]).Module!;
        }
        // A decision written with `table` is a `match` (TRULIC2225).
        var tables = systemSources.Select(RetiredTableSpelling.Rewrite).ToArray();
        for (var i = 0; i < tables.Length; i++)
        {
            if (tables[i].Applied == 0) continue;
            systemSources[i] = tables[i].Output;
            modules[i] = SourceModule.TryParse(tables[i].Output, systemPaths[i]).Module!;
        }
        AnalysisResult? sharedAnalysis = null;
        AnalysisResult? TryGetAnalysis(IReadOnlyList<string> sources)
        {
            if (sharedAnalysis is not null) return sharedAnalysis;
            var parsed = new ParsedModule[sources.Count];
            for (var i = 0; i < sources.Count; i++)
            {
                var (mod, _) = TrulicParser.TryParse(sources[i]);
                if (mod is null) return null;
                parsed[i] = mod;
            }
            sharedAnalysis = SemanticAnalyzer.Analyze(parsed, system.Config, systemPaths, system.Directory, projects);
            return sharedAnalysis;
        }

        // Reuse one analysis across all files in ForallBindingRewriter instead of analyzing O(N) times.
        // Fall back to per-file analysis for modules that collide on a resolved name, because
        // SemanticAnalyzer suppresses non-TRULIC2060 diagnostics for duplicate module names.
        var initialForallAnalysis = TryGetAnalysis(systemSources);
        var resolvedNameCounts = initialForallAnalysis is not null && initialForallAnalysis.Modules.Count == systemSources.Count
            ? initialForallAnalysis.Modules
                .GroupBy(m => m.Name, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal)
            : null;
        var forallBindings = systemSources.Select((source, i) =>
        {
            if (i >= files.Count)
                return new ForallBindingRewriter.RewriteResult(source, 0, [], []);
            var resolvedName = resolvedNameCounts is not null ? initialForallAnalysis!.Modules[i].Name : null;
            var canUseShared = resolvedName is not null && resolvedNameCounts![resolvedName] == 1;
            return ForallBindingRewriter.Rewrite(
                source,
                modules,
                canUseShared ? initialForallAnalysis : null,
                canUseShared ? resolvedName : null);
        }).ToArray();
        var currentSources = forallBindings.Select(result => result.Output!).ToList();
        if (forallBindings.Any(r => r.Applied > 0))
            sharedAnalysis = null;

        var qualifiers = QualifierSpellingRewriter.Rewrite(
            currentSources, system.Config, systemPaths, system.Directory, projects, TryGetAnalysis(currentSources));
        if (qualifiers.Any(r => r.Applied > 0)) { sharedAnalysis = null; currentSources = qualifiers.Select(r => r.Output).ToList(); }

        var imports = MissingImportRewriter.Rewrite(
            currentSources, system.Config, systemPaths, system.Directory, projects, TryGetAnalysis(currentSources));
        if (imports.Any(r => r.Applied > 0)) { sharedAnalysis = null; currentSources = imports.Select(r => r.Output).ToList(); }

        var valueNames = ValueNameCaseRewriter.Rewrite(
            currentSources, system.Config, systemPaths, system.Directory, projects, TryGetAnalysis(currentSources));
        if (valueNames.Any(r => r.Applied > 0)) { sharedAnalysis = null; currentSources = valueNames.Select(r => r.Output).ToList(); }

        var members = MemberSpellingRewriter.Rewrite(
            currentSources, system.Config, systemPaths, system.Directory, projects, TryGetAnalysis(currentSources));
        if (members.Any(r => r.Applied > 0)) { sharedAnalysis = null; currentSources = members.Select(r => r.Output).ToList(); }

        var letMatches = LetMatchRejectionRewriter.Rewrite(
            currentSources, system.Config, systemPaths, system.Directory, projects, TryGetAnalysis(currentSources));
        if (letMatches.Any(r => r.Applied > 0)) { sharedAnalysis = null; currentSources = letMatches.Select(r => r.Output).ToList(); }

        AnalysisResult guards;
        if (sharedAnalysis is not null)
        {
            guards = sharedAnalysis;
        }
        else
        {
            var guardModules = new SourceModule[letMatches.Count];
            for (var i = 0; i < letMatches.Count; i++)
            {
                var (guardModule, guardDiags) = SourceModule.TryParse(letMatches[i].Output, systemPaths[i]);
                if (guardModule is null)
                {
                    var name = Path.GetRelativePath(system.Directory, systemPaths[i]);
                    AnsiConsole.MarkupLine($"  [red]✗[/] {Markup.Escape(name)} (cannot parse after rewrite)");
                    DiagnosticOutput.WriteParseDiagnostics(guardDiags, letMatches[i].Output, name);
                    return 1;
                }
                guardModules[i] = guardModule;
            }
            guards = SemanticAnalyzer.Analyze(
                guardModules.Select(m => m.Module).ToArray(), system.Config, systemPaths, system.Directory, projects);
            sharedAnalysis = guards;
        }
        var preconditions = new IfRejectRewriter.RewriteResult[currentSources.Count];
        for (var i = 0; i < currentSources.Count; i++)
        {
            var rewrites = guards.PreconditionRewrites?[i] ?? [];
            var result = IfRejectRewriter.Rewrite(currentSources[i], rewrites, options);
            if (result.Output is null)
            {
                var path = systemPaths[i];
                var name = Path.GetRelativePath(system.Directory, path);
                var reason = result.Diagnostics.Any(d => d.Code == DiagnosticCodes.FormatterWouldDropComment)
                    ? "rewrite would drop or move a comment"
                    : "rewrite failed";
                AnsiConsole.MarkupLine($"  [yellow]skipped[/] {Markup.Escape(name)} ({reason})");
                filesSkipped += pending.RemoveAll(file => file.Path == path);
            }
            preconditions[i] = result;
        }
        if (preconditions.Any(r => r.Applied > 0))
        {
            sharedAnalysis = null;
            currentSources = preconditions.Select((result, i) => result.Output ?? letMatches[i].Output).ToList();
        }
        var rowLabels = VerifyRowLabelRewriter.Rewrite(
            currentSources, system.Config, systemPaths, system.Directory, projects, TryGetAnalysis(currentSources));
        if (rowLabels.Any(r => r.Applied > 0)) { sharedAnalysis = null; currentSources = rowLabels.Select(r => r.Output).ToList(); }

        var deadOutcomes = Trulic.Verification.DeadOutcomeRemoval.Rewrite(
            currentSources, system.Config, systemPaths, system.Directory, projects,
            ownSourceCount: files.Count, precomputedAnalysis: TryGetAnalysis(currentSources), cancellationToken);
        // `--check` skips verify-row suggestions so CI runs rows once in `trulic compile` (#1276).
        var rows = settings.Check
            ? deadOutcomes.Select(r => new Trulic.Verification.RowSuggestion.RewriteResult(r.Output, 0)).ToList()
            : Trulic.Verification.RowSuggestion.Rewrite(
                deadOutcomes.Select(r => r.Output).ToList(), system.Config, systemPaths, system.Directory,
                cacheRoot: system.Directory, projects, cancellationToken);
        var spellingByPath = new Dictionary<string, (string Output, int Applied)>(StringComparer.Ordinal);
        for (var i = 0; i < systemPaths.Count; i++)
            spellingByPath[systemPaths[i]] =
                (rows[i].Output,
                 layouts[i].Applied + subjects[i].Applied + tables[i].Applied + forallBindings[i].Applied + qualifiers[i].Applied + imports[i].Applied + valueNames[i].Applied + members[i].Applied + letMatches[i].Applied + deadOutcomes[i].Applied
                 + preconditions[i].Applied + rowLabels[i].Applied
                 + rows[i].Applied);

        // Phase 3, per file: the canonical format, then the write.
        foreach (var (filePath, fileName, original) in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var spelling = spellingByPath[filePath];
            var fixes = spelling.Applied;

            var formatted = Formatter.Format(spelling.Output, options);
            if (formatted.Output is null)
            {
                if (formatted.Diagnostics.Any(d => d.Code == DiagnosticCodes.FormatterWouldDropComment))
                {
                    AnsiConsole.MarkupLine($"  [yellow]skipped[/] {Markup.Escape(fileName)} (formatting would drop or move a comment)");
                    filesSkipped++;
                    continue;
                }

                AnsiConsole.MarkupLine($"  [red]✗[/] {Markup.Escape(fileName)} (cannot format)");
                DiagnosticOutput.WriteParseDiagnostics(formatted.Diagnostics, spelling.Output, fileName);
                return 1;
            }

            if (formatted.Output == original)
                continue;

            filesChanged++;
            var what = fixes > 0 ? $"{fixes} fix(es)" : "formatting";
            if (settings.Check)
            {
                AnsiConsole.MarkupLine($"  [yellow]would fix[/] {Markup.Escape(fileName)} ({what})");
            }
            else
            {
                File.WriteAllText(filePath, formatted.Output);
                referenceFailureCache?.Remove(ProjectFolders.Canonical(system.Directory));
                AnsiConsole.MarkupLine($"  [green]fixed[/] {Markup.Escape(fileName)} ({what})");
            }
        }

        var summary = CommandPolicyFunctions.Fix(settings.Check, filesChanged > 0, filesSkipped > 0);
        if (summary == FixSummary.WouldChange)
        {
            AnsiConsole.MarkupLine($"[red]{filesChanged} of {files.Count} file(s) would change.[/] Run [yellow]trulic compile fix[/].");
            return 1;
        }

        if (summary == FixSummary.WouldSkip)
        {
            AnsiConsole.MarkupLine($"[red]{filesSkipped} of {files.Count} file(s) skipped:[/] move the comment the formatter would drop or move, then run [yellow]trulic compile fix[/].");
            return 1;
        }

        if (summary == FixSummary.Skipped)
        {
            AnsiConsole.MarkupLine(
                $"[yellow]Fixed {filesChanged} of {files.Count} file(s); {filesSkipped} skipped:[/] move the comment the formatter would drop or move, then run [yellow]trulic compile fix[/] again.");
            return 0;
        }

        AnsiConsole.MarkupLine(summary == FixSummary.Unchanged
            ? $"[green]Nothing to fix across {files.Count} file(s).[/]"
            : $"[green]Fixed {filesChanged} of {files.Count} file(s).[/]");
        return 0;
    }
}
