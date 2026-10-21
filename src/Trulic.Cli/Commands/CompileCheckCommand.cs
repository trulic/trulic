using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Cli.Commands;

public sealed class CompileCheckCommand : Command<CompileCheckCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-v|--verbose")]
        [Description("Show detailed output including parsed module info")]
        public bool Verbose { get; init; }

        [CommandOption("--allow-empty")]
        [Description("Exit 0 when the system holds no .trulic file (without it, an empty system fails the run)")]
        public bool AllowEmpty { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (CommandInput.FindSystem(out var noRoot) is not { } system)
            return noRoot;

        // Config error-diagnostics gate the exit code (#479): an unreadable or
        // malformed trulic.json means the requested severity overrides never
        // took effect, so proceeding would run CI without the project's rules.
        foreach (var diag in system.Diagnostics)
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);
        if (system.HasErrors)
        {
            AnsiConsole.MarkupLine("[red]Error:[/] invalid trulic.json; aborting check.");
            return 1;
        }

        var config = system.Config;
        var files = system.Sources;
        if (CommandInput.StopsOnNoSources(files.Count, system.Directory, settings.AllowEmpty, out var emptyExit))
            return emptyExit;

        var formattingOptions = config.Formatting ?? FormattingOptions.Default;

        var sw = Stopwatch.StartNew();
        var parsedModules = new List<ModuleDecl>();
        // Diagnostic locations carry only line/column, so map each module back
        // to its file to attribute semantic diagnostics across a multi-file
        // project — without it every semantic error prints a bare (line,col)
        // that is ambiguous between files whose line numbers overlap.
        var moduleFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        // Per-module file names, aligned with parsedModules, so moduleFiles can
        // be rebuilt on the derived identities analysis assigns (ADR-0014).
        var relativeNames = new List<string>();
        var absolutePaths = new List<string>();
        var errorCount = 0;
        var warningCount = 0;
        var formatDiagnostics = new List<(string FileName, Diagnostic Diagnostic)>();

        var configDirectory = system.Directory;

        // Parse
        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Relative to the root so nested files with the same leaf name
            // (a/M.trulic vs b/M.trulic) stay distinguishable in diagnostics
            // (#481) — matching `compile format`/`fix`.
            var fileName = Path.GetRelativePath(system.Directory, filePath);
            var source = File.ReadAllText(filePath);
            var (module, diagnostics, lex) = TrulicParser.TryParseWithLex(source);

            if (module is not null)
            {
                parsedModules.Add(module);
                relativeNames.Add(fileName);
                absolutePaths.Add(Path.GetFullPath(filePath));
                if (settings.Verbose)
                {
                    var declCount = module.Declarations.Count;
                    AnsiConsole.MarkupLine($"  [green]\u2713[/] {fileName} ({declCount} declarations)");
                }

                // Canonical-formatting check (#217). Reuse the lex+parse above
                // rather than re-parsing inside the formatter.
                var formatted = Formatter.FormatParsed(source, lex, module, formattingOptions);
                if (formatted.Output is not null)
                {
                    // One TRULIC9001 per file whose content differs from canonical.
                    if (formatted.Output != source)
                    {
                        formatDiagnostics.Add((fileName, new Diagnostic(
                            DiagnosticCodes.FileNotFormatted,
                            "File is not formatted. Run `compile format`.",
                            DiagnosticSeverity.Warning,
                            new SourceLocation(1, 1))));
                    }
                }
                else
                {
                    // The formatter refused (e.g. TRULIC9002 dropped-comment
                    // backstop). Surface it so the file is not silently reported
                    // as clean when `compile format` cannot canonicalize it.
                    foreach (var d in formatted.Diagnostics)
                        formatDiagnostics.Add((fileName, d));
                }
            }
            else
            {
                errorCount++;
                AnsiConsole.MarkupLine($"  [red]\u2717[/] {Markup.Escape(fileName)}");
                DiagnosticOutput.WriteParseDiagnostics(diagnostics, source, fileName);
            }
        }

        if (errorCount > 0)
        {
            AnsiConsole.MarkupLine($"[red]{errorCount} file(s) failed to parse.[/]");
            return 1;
        }

        // Analyze
        var result = SemanticAnalyzer.Analyze(parsedModules, config, absolutePaths, configDirectory);

        // Attribute diagnostics on the identities analysis resolved (folder mode
        // rewrites names, ADR-0014), so semantic diagnostics find their file.
        for (var i = 0; i < result.Modules.Count && i < relativeNames.Count; i++)
            moduleFiles[result.Modules[i].Name] = relativeNames[i];

        var effectiveDiagnostics = TrulicProjectConfigLoader.ApplyOverrides(result.ModuleDiagnostics, config);

        foreach (var moduleDiag in effectiveDiagnostics)
        {
            var diag = moduleDiag.Diagnostic;
            var fileName = moduleDiag.ModuleName is not null
                && moduleFiles.TryGetValue(moduleDiag.ModuleName, out var f) ? f : null;
            DiagnosticOutput.WriteDiagnosticLine(diag, fileName);
            if (diag.Severity == DiagnosticSeverity.Error) errorCount++;
            if (diag.Severity == DiagnosticSeverity.Warning) warningCount++;
        }

        // Formatting diagnostics carry a file name, so render and count them
        // after applying any trulic.json severity override (TRULIC9001 is
        // overridable; the Trulic repo escalates it to Error).
        foreach (var (fileName, diag) in formatDiagnostics)
        {
            var effective = TrulicProjectConfigLoader.ApplyOverrides(new[] { diag }, config);
            if (effective.Count == 0)
                continue; // overridden to None
            var d = effective[0];
            DiagnosticOutput.WriteDiagnosticLine(d, fileName);
            if (d.Severity == DiagnosticSeverity.Error) errorCount++;
            if (d.Severity == DiagnosticSeverity.Warning) warningCount++;
        }

        sw.Stop();

        if (errorCount > 0)
        {
            AnsiConsole.MarkupLine($"[red]Check failed:[/] {errorCount} error(s), {warningCount} warning(s) in {sw.ElapsedMilliseconds}ms.");
            return 1;
        }

        AnsiConsole.MarkupLine($"[green]Check passed:[/] {files.Count} file(s), {warningCount} warning(s) in {sw.ElapsedMilliseconds}ms.");
        return 0;
    }

}
