using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;

namespace Trulic.Cli.Commands;

/// <summary>
/// <c>compile fix</c> — applies the auto-applicable refactoring suggestions
/// (#209) across a source tree: the removed-<c>namespace</c>-clause strip
/// (TRULIC1010, ADR-0014) and the <c>if</c>-reject → <c>check</c> precondition
/// rewrite (TRULIC6001 / TRULIC6002); advisory-only suggestions (conjunctions,
/// chains) are reported by <c>compile check</c> and left for the author.
/// In-place by default; <c>--check</c> reports what would change without
/// writing. Parse errors bail; a file whose rewrite would drop a comment is
/// left untouched and reported.
/// </summary>
public sealed class CompileFixCommand : Command<CompileFixCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-i|--input <DIR>")]
        [Description("Directory containing .trulic source files")]
        public required string InputDir { get; init; }

        [CommandOption("--config <PATH>")]
        [Description("Path to trulic.json project config (default: auto-discovered from --input)")]
        public string? ConfigPath { get; init; }

        [CommandOption("--check")]
        [Description("Exit 1 if any file would change; print the list and write nothing")]
        public bool Check { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (CommandInput.IsInvalid(settings.InputDir, out var badInput))
            return badInput;

        var files = Directory.GetFiles(settings.InputDir, "*.trulic", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        if (files.Length == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No .trulic files found.[/]");
            return 0;
        }

        var (config, configDiagnostics) = settings.ConfigPath is not null
            ? TrulicProjectConfigLoader.Load(settings.ConfigPath)
            : TrulicProjectConfigLoader.Discover(settings.InputDir);

        var configError = false;
        foreach (var diag in configDiagnostics)
        {
            var color = diag.Severity == DiagnosticSeverity.Error ? "red" : "yellow";
            var tag = diag.Severity == DiagnosticSeverity.Error ? "ERR" : "WRN";
            AnsiConsole.MarkupLine($"  [{color}]{tag} {diag.Code}[/]: {Markup.Escape(diag.Message)}");
            if (diag.Severity == DiagnosticSeverity.Error)
                configError = true;
        }
        if (configError)
        {
            AnsiConsole.MarkupLine("[red]Error:[/] invalid trulic.json; not fixing.");
            return 1;
        }

        var options = config.Formatting ?? FormattingOptions.Default;

        var filesChanged = 0;
        var totalApplied = 0;

        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileName = Path.GetRelativePath(settings.InputDir, filePath);
            var source = File.ReadAllText(filePath);

            // Strip any removed `namespace` clause first (ADR-0014). It is a
            // parse error, so the parse-dependent rewriters below could not run
            // until it is gone. Purely textual (removes the flagged line), so it
            // works on the otherwise-unparseable file.
            var (strippedSource, namespaceStripped) = StripNamespaceClauses(source);
            source = strippedSource;

            var result = IfRejectRewriter.Rewrite(source, options);

            if (result.Output is null)
            {
                // A comment-drop refusal is a per-file safety skip; a parse/lex
                // error is fatal — there is no AST to rewrite.
                if (result.Diagnostics.Any(d => d.Code == DiagnosticCodes.FormatterWouldDropComment))
                {
                    AnsiConsole.MarkupLine($"  [yellow]skipped[/] {Markup.Escape(fileName)} (rewrite would drop a comment)");
                    continue;
                }

                AnsiConsole.MarkupLine($"  [red]✗[/] {Markup.Escape(fileName)} (cannot parse)");
                DiagnosticOutput.WriteParseDiagnostics(result.Diagnostics, source, fileName);
                return 1;
            }

            var applied = result.Applied;
            var output = result.Output;

            // Verify-surface grammar migrations (ADR-0012 / ADR-0013): positional
            // → named variant construction, and the colon binder for single-field
            // `is { … }` comparisons. Applied after the precondition rewrite over
            // its (already comment-safe) output.
            var grammar = VerifyGrammarRewriter.Rewrite(output);
            if (grammar.Output is null)
            {
                AnsiConsole.MarkupLine($"  [red]✗[/] {Markup.Escape(fileName)} (cannot parse)");
                DiagnosticOutput.WriteParseDiagnostics(grammar.Diagnostics, output, fileName);
                return 1;
            }
            applied += grammar.Applied;
            output = grammar.Output;
            applied += namespaceStripped;

            if (applied == 0)
                continue;

            filesChanged++;
            totalApplied += applied;

            if (settings.Check)
            {
                AnsiConsole.MarkupLine($"  [yellow]would fix[/] {Markup.Escape(fileName)} ({applied} change(s))");
            }
            else
            {
                File.WriteAllText(filePath, output);
                AnsiConsole.MarkupLine($"  [green]fixed[/] {Markup.Escape(fileName)} ({applied} change(s))");
            }
        }

        if (settings.Check)
        {
            if (filesChanged > 0)
            {
                AnsiConsole.MarkupLine($"[red]{totalApplied} change(s) in {filesChanged} file(s) can be applied.[/] Run [yellow]compile fix --input {Markup.Escape(settings.InputDir)}[/].");
                return 1;
            }
            AnsiConsole.MarkupLine($"[green]Nothing to fix across {files.Length} file(s).[/]");
            return 0;
        }

        AnsiConsole.MarkupLine(totalApplied == 0
            ? $"[green]Nothing to fix across {files.Length} file(s).[/]"
            : $"[green]Applied {totalApplied} change(s) across {filesChanged} file(s).[/]");
        return 0;
    }

    /// <summary>
    /// Removes every removed-<c>namespace</c> clause (ADR-0014) from
    /// <paramref name="source"/>, returning the stripped text and the count
    /// removed. Each pass re-parses and deletes the line the parser flags with
    /// TRULIC1010, so it needs no clause-position assumptions and tolerates the
    /// clause being an otherwise-fatal parse error.
    /// </summary>
    internal static (string Output, int Applied) StripNamespaceClauses(string source)
    {
        var applied = 0;
        while (applied < 64)
        {
            var (_, diagnostics) = Trulic.Compiler.Syntax.TrulicParser.TryParse(source);
            var clause = diagnostics.FirstOrDefault(
                d => d.Code == DiagnosticCodes.NamespaceClauseRemoved);
            if (clause is null)
                break;
            var nextSource = RemoveLine(source, clause.Location.Line);
            if (nextSource == source)
                break; // couldn't remove the flagged line (out-of-bounds / line-ending mismatch) — stop instead of spinning to the cap
            source = nextSource;
            applied++;
        }
        return (source, applied);
    }

    internal static string RemoveLine(string source, int oneBasedLine)
    {
        var lines = source.Split('\n');
        var index = oneBasedLine - 1;
        if (index < 0 || index >= lines.Length)
            return source;
        var kept = new List<string>(lines.Length - 1);
        for (var i = 0; i < lines.Length; i++)
            if (i != index)
                kept.Add(lines[i]);
        return string.Join("\n", kept);
    }
}
