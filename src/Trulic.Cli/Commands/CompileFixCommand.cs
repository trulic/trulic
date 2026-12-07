using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Cli.Commands;

/// <summary>
/// Applies automatic fixes to the system and formats its sources.
/// Check mode lists changes without writing files or executing verify rows.
/// </summary>
public sealed class CompileFixCommand : Command<CompileFixCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--check")]
        [Description("Write nothing; list the files a fix or the formatter would change, or must skip, and exit 1 when there is one")]
        public bool Check { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (CommandInput.FindSystem(out var noRoot) is not { } system)
            return noRoot;
        using var sourceRoot = DiagnosticOutput.WithSourceRoot(system.Directory);

        // An invalid formatting value would otherwise rewrite files with the
        // wrong line width or indent style without a word.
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
        // A skipped file is one the fix or the formatter refuses (it would
        // drop a comment), so it stays unfixed and unformatted: `--check`
        // fails on it, or CI would pass over a file it never checked.
        var filesSkipped = 0;

        var pending = new List<(string Path, string FileName, string Original)>();
        var systemSources = new List<string>();
        var systemPaths = new List<string>();
        var modules = new List<ModuleDecl>();
        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileName = Path.GetRelativePath(system.Directory, filePath);
            var original = File.ReadAllText(filePath);
            var (module, diagnostics) = TrulicParser.TryParse(original);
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

        var forallBindings = systemSources.Select(source => ForallBindingRewriter.Rewrite(source, modules)).ToArray();
        var imports = MissingImportRewriter.Rewrite(
            forallBindings.Select(result => result.Output!).ToList(), system.Config, systemPaths, system.Directory);

        // Phase 2b, over the system: a PascalCase value name takes its value
        // spelling (#1241, D16, TRULIC2165). Its reads are the ones the typing
        // pass resolves to it, so a same-spelled type or case is left alone.
        var valueNames = ValueNameCaseRewriter.Rewrite(
            imports.Select(r => r.Output).ToList(), system.Config, systemPaths, system.Directory);
        // Phase 2c, over the system: a built-in member takes its value
        // spelling (#1249, TRULIC2175): `s.length` becomes `s.Length`, and
        // `xs.Head()` becomes `xs.Head`. Its sites
        // are the ones analysis reports, so a declared field, a case and a
        // function keep their spelling.
        var members = MemberSpellingRewriter.Rewrite(
            valueNames.Select(r => r.Output).ToList(), system.Config, systemPaths, system.Directory);
        // Analyze the repaired guards together so a spelling repair and its
        // precondition conversion can land in the same run.
        var guardModules = members.Select(r => TrulicParser.Parse(r.Output)).ToArray();
        var guards = SemanticAnalyzer.Analyze(guardModules, system.Config, systemPaths, system.Directory);
        var preconditions = new IfRejectRewriter.RewriteResult[guardModules.Length];
        for (var i = 0; i < guardModules.Length; i++)
        {
            var rewrites = guards.PreconditionRewrites?[i] ?? [];
            var result = IfRejectRewriter.Rewrite(members[i].Output, guardModules[i], rewrites, options);
            if (result.Output is null)
            {
                var path = systemPaths[i];
                var name = Path.GetRelativePath(system.Directory, path);
                AnsiConsole.MarkupLine($"  [yellow]skipped[/] {Markup.Escape(name)} (rewrite would drop a comment)");
                filesSkipped += pending.RemoveAll(file => file.Path == path);
            }
            preconditions[i] = result;
        }
        // Phase 2d: exact-case capability labels and the same-type positional
        // row lint both have mechanical label rewrites (#1305, #748).
        var rowLabels = VerifyRowLabelRewriter.Rewrite(
            preconditions.Select((result, i) => result.Output ?? members[i].Output).ToList(),
            system.Config, systemPaths, system.Directory);
        // Phase 2e, over the system: a decision outcome Z3 proves no legal
        // input reaches (#1276, TRULIC3022) is removed where the system still
        // analyzes without a new error: a dead `else` (the last `else if`
        // becomes `else`), a dead `then` without an `else`, a dead match arm.
        var deadOutcomes = Trulic.Verification.DeadOutcomeRemoval.Rewrite(
            rowLabels.Select(r => r.Output).ToList(), system.Config, systemPaths, system.Directory, cancellationToken);
        // Phase 2f, over the system: a verify row for each outcome no row
        // takes (#1276 Q2, TRULIC3005), with the inputs Z3 finds and `___`
        // as its expected value, which the author states: the build stays
        // red until they do. The rows run, so this phase asks what
        // `trulic compile` asks, with the same proof cache.
        // `--check` skips it (review B3): a row this phase would add is an
        // untaken outcome, which `trulic compile` fails on and names the row
        // for, so `--check` gates the rewrites of a build that can pass and
        // CI's cold `compile` is the one run of the rows.
        var rows = settings.Check
            ? deadOutcomes.Select(r => new Trulic.Verification.RowSuggestion.RewriteResult(r.Output, 0)).ToList()
            : Trulic.Verification.RowSuggestion.Rewrite(
                deadOutcomes.Select(r => r.Output).ToList(), system.Config, systemPaths, system.Directory,
                cacheRoot: system.Directory, cancellationToken);
        var spellingByPath = new Dictionary<string, (string Output, int Applied)>(StringComparer.Ordinal);
        for (var i = 0; i < systemPaths.Count; i++)
            spellingByPath[systemPaths[i]] =
                (rows[i].Output,
                 forallBindings[i].Applied + imports[i].Applied + valueNames[i].Applied + members[i].Applied + deadOutcomes[i].Applied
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
                    AnsiConsole.MarkupLine($"  [yellow]skipped[/] {Markup.Escape(fileName)} (formatting would drop a comment)");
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
                AnsiConsole.MarkupLine($"  [green]fixed[/] {Markup.Escape(fileName)} ({what})");
            }
        }

        if (settings.Check && filesChanged > 0)
        {
            AnsiConsole.MarkupLine($"[red]{filesChanged} of {files.Count} file(s) would change.[/] Run [yellow]trulic compile fix[/].");
            return 1;
        }

        if (settings.Check && filesSkipped > 0)
        {
            AnsiConsole.MarkupLine($"[red]{filesSkipped} of {files.Count} file(s) skipped:[/] move the comment the formatter would drop, then run [yellow]trulic compile fix[/].");
            return 1;
        }

        // A skipped file was not fixed, so it is never "nothing to fix".
        if (filesSkipped > 0)
        {
            AnsiConsole.MarkupLine(
                $"[yellow]Fixed {filesChanged} of {files.Count} file(s); {filesSkipped} skipped:[/] move the comment the formatter would drop, then run [yellow]trulic compile fix[/] again.");
            return 0;
        }

        AnsiConsole.MarkupLine(filesChanged == 0
            ? $"[green]Nothing to fix across {files.Count} file(s).[/]"
            : $"[green]Fixed {filesChanged} of {files.Count} file(s).[/]");
        return 0;
    }
}
