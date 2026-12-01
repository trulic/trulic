using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Cli.Commands;

/// <summary>
/// <c>trulic compile fix</c> rewrites the system's sources: it applies the
/// auto-applicable refactorings (#209) — the removed-<c>namespace</c>-clause
/// strip (TRULIC1010, ADR-0014), the <c>if</c>-reject → <c>check</c>
/// precondition rewrite (TRULIC6001 / TRULIC6002), the verify-grammar
/// migrations, the retired-<c>projection</c> merge (#744), the
/// <c>DateTime</c> → <c>LocalDateTime</c> rename (TRULIC2159, ADR-0038) and
/// the value-name rename (TRULIC2165, #1241) and the removal of a dead outcome
/// (TRULIC3022, #1276), and adds omitted claim bindings (TRULIC2184, #1310) -
/// and then reprints each file in Trulic's canonical format
/// (#217). Advisory-only suggestions are left for the author. In place by
/// default; <c>--check</c> lists what would change, writes nothing, and fails
/// when anything would. The suggested verify rows (TRULIC3005, #1276 Q2) are
/// the exception: <c>--check</c> runs no row, since an untaken outcome is a
/// red <c>trulic compile</c> that names the row. Parse errors bail; a file whose rewrite would drop a
/// comment is left untouched and reported.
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
        // A projection the fix cannot merge still fails analysis, so
        // `--check` fails on it too.
        var projectionsLeft = 0;

        // Phase 1, per file: strip the retired namespace clause and parse the system.
        var pending = new List<(string Path, string FileName, string Original, string Source, int Fixes)>();
        var systemSources = new List<string>();
        var systemPaths = new List<string>();
        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileName = Path.GetRelativePath(system.Directory, filePath);
            var original = File.ReadAllText(filePath);

            // Strip any removed `namespace` clause first (ADR-0014). It is a
            // parse error, so the parse-dependent rewriters below could not run
            // until it is gone. Purely textual (removes the flagged line), so it
            // works on the otherwise-unparseable file.
            var (source, namespaceStripped) = StripNamespaceClauses(original);

            var (module, diagnostics) = TrulicParser.TryParse(source);
            if (module is null || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                AnsiConsole.MarkupLine($"  [red]✗[/] {Markup.Escape(fileName)} (cannot parse)");
                DiagnosticOutput.WriteParseDiagnostics(diagnostics, source, fileName);
                return 1;
            }

            pending.Add((filePath, fileName, original, source, namespaceStripped));
            systemSources.Add(source);
            systemPaths.Add(filePath);
        }

        // Verify-surface grammar migrations (ADR-0012 / ADR-0013): positional
        // → named variant construction, and the colon binder for single-field
        // `is { … }` comparisons. The positional rewrite reads each call's case from
        // the system, so it writes the fields of the case the binder resolves.
        var grammarSystem = systemSources.Select(TrulicParser.Parse).ToList();
        for (var i = 0; i < pending.Count; i++)
        {
            var (filePath, fileName, original, input, fixes) = pending[i];
            var grammar = VerifyGrammarRewriter.Rewrite(input, grammarSystem);
            if (grammar.Output is null)
            {
                AnsiConsole.MarkupLine($"  [red]✗[/] {Markup.Escape(fileName)} (cannot parse)");
                DiagnosticOutput.WriteParseDiagnostics(grammar.Diagnostics, input, fileName);
                return 1;
            }
            pending[i] = (filePath, fileName, original, grammar.Output, fixes + grammar.Applied);
            systemSources[systemPaths.IndexOf(filePath)] = grammar.Output;
        }

        // A claim predicate can name a field of an imported return type. Plan
        // omitted bindings only after every grammar rewrite has supplied the
        // full system that resolves that subject.
        var bindingModules = systemSources.Select(TrulicParser.Parse).ToList();
        for (var i = 0; i < pending.Count; i++)
        {
            var (filePath, fileName, original, input, fixes) = pending[i];
            var forallBindings = ForallBindingRewriter.Rewrite(input, bindingModules);
            if (forallBindings.Output is null)
            {
                AnsiConsole.MarkupLine($"  [red]✗[/] {Markup.Escape(fileName)} (cannot parse)");
                DiagnosticOutput.WriteParseDiagnostics(forallBindings.Diagnostics, input, fileName);
                return 1;
            }
            pending[i] = (filePath, fileName, original, forallBindings.Output,
                fixes + forallBindings.Applied);
            systemSources[systemPaths.IndexOf(filePath)] = forallBindings.Output;
        }

        // Phase 1b, over the system: the retired `projection` (#744), merged
        // into the shape of its name as that shape's `transitions` block, or
        // left as written with the reason. It reads every module, because a
        // projection over an alias is merged as `handles` the union the alias
        // renames, wherever that union is declared. A skipped file joins the
        // system as written and is not rewritten.
        var merges = ProjectionMergeRewriter.Rewrite(
            systemSources, system.Config, systemPaths, system.Directory);
        var mergeByPath = new Dictionary<string, (ProjectionMergeRewriter.RewriteResult Result, string Input)>(StringComparer.Ordinal);
        for (var i = 0; i < systemPaths.Count; i++)
            mergeByPath[systemPaths[i]] = (merges[i], systemSources[i]);
        for (var i = 0; i < pending.Count; i++)
        {
            var (filePath, fileName, original, input, fixes) = pending[i];
            var merged = mergeByPath[filePath].Result;
            if (merged.Output is null)
            {
                AnsiConsole.MarkupLine($"  [red]✗[/] {Markup.Escape(fileName)} (cannot parse)");
                DiagnosticOutput.WriteParseDiagnostics(merged.Diagnostics, input, fileName);
                return 1;
            }
            foreach (var reason in merged.Refused)
            {
                AnsiConsole.MarkupLine($"  [yellow]left as written[/] {Markup.Escape(fileName)}: {Markup.Escape(reason)}");
                projectionsLeft++;
            }
            pending[i] = (filePath, fileName, original, merged.Output, fixes + merged.Applied);
            systemSources[systemPaths.IndexOf(filePath)] = merged.Output;
        }

        // Phase 1c, over the system: a fact's head in the retired spelling
        // (#744, #1241 D16, TRULIC2160), `Captured(c)` where a pattern would
        // bind otherwise, becomes `Captured c`. The heads are the ones
        // analysis reports, read over every module's unions.
        var heads = RetiredFactBindings.Rewrite(systemSources);
        for (var i = 0; i < pending.Count; i++)
        {
            var (filePath, fileName, original, input, fixes) = pending[i];
            var index = systemPaths.IndexOf(filePath);
            var head = heads[index];
            if (head.Applied == 0)
                continue;
            pending[i] = (filePath, fileName, original, head.Output, fixes + head.Applied);
            systemSources[index] = head.Output;
        }

        // Phase 2, over the system: the one foreign spelling with a fix
        // (#1246). `DateTime` was a Trulic name, and `LocalDateTime` means
        // what it meant. Its sites are the ones analysis reports, so a name
        // the system declares or binds is left alone.
        var foreignSpellings = ForeignSpellingRewriter.Rewrite(
            systemSources, system.Config, systemPaths, system.Directory);
        // Phase 2a, over the system: a name one other module declares and
        // this module does not import gets that import (#1365). Its names
        // are the ones analysis reports, so a name several modules declare
        // is left for the author to choose.
        var imports = MissingImportRewriter.Rewrite(
            foreignSpellings.Select(r => r.Output).ToList(), system.Config, systemPaths, system.Directory);
        var spellings = foreignSpellings
            .Select((r, i) => new ForeignSpellingRewriter.RewriteResult(imports[i].Output, r.Applied + imports[i].Applied))
            .ToList();
        // Phase 2b, over the system: a PascalCase value name takes its value
        // spelling (#1241, D16, TRULIC2165). Its reads are the ones the typing
        // pass resolves to it, so a same-spelled type or case is left alone.
        var valueNames = ValueNameCaseRewriter.Rewrite(
            spellings.Select(r => r.Output).ToList(), system.Config, systemPaths, system.Directory);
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
            var rewrites = guards.PreconditionRewrites?[guards.Modules[i].Name]?.ToList() ?? [];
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
                 spellings[i].Applied + valueNames[i].Applied + members[i].Applied + deadOutcomes[i].Applied
                 + preconditions[i].Applied + rowLabels[i].Applied
                 + rows[i].Applied);

        // Phase 3, per file: the canonical format, then the write.
        foreach (var (filePath, fileName, original, _, fixesSoFar) in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var spelling = spellingByPath[filePath];
            var fixes = fixesSoFar + spelling.Applied;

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

        if (settings.Check && projectionsLeft > 0)
        {
            AnsiConsole.MarkupLine($"[red]{projectionsLeft} projection(s) left as written:[/] rewrite each as facts of its shape's `transitions` block.");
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

    /// <summary>
    /// Removes every removed-<c>namespace</c> clause (ADR-0014) from
    /// <paramref name="source"/>, returning the stripped text and the count
    /// removed. Each pass re-parses and deletes exactly the span the parser
    /// flags with TRULIC1010 (location + length), so it needs no
    /// clause-position assumptions, tolerates the clause being an
    /// otherwise-fatal parse error, and never deletes a declaration sharing
    /// the clause's line. A line left holding only whitespace is dropped.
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
            var nextSource = RemoveClauseSpan(
                source, clause.Location.Line, clause.Location.Column, clause.Length);
            if (nextSource == source)
                break; // couldn't remove the flagged span (out-of-bounds / line-ending mismatch) — stop instead of spinning to the cap
            source = nextSource;
            applied++;
        }
        return (source, applied);
    }

    /// <summary>
    /// Removes the flagged clause span (plus any trailing spaces/tabs) from its
    /// line; drops the whole line when nothing but whitespace would remain.
    /// Returns <paramref name="source"/> unchanged when the span is out of
    /// bounds or the text there is not the <c>namespace</c> clause — the strip
    /// loop treats that as its stop signal.
    /// </summary>
    internal static string RemoveClauseSpan(
        string source, int oneBasedLine, int oneBasedColumn, int length)
    {
        var lines = source.Split('\n');
        var index = oneBasedLine - 1;
        if (index < 0 || index >= lines.Length)
            return source;

        var line = lines[index];
        var start = oneBasedColumn - 1;
        if (start < 0 || length < 1 || start + length > line.Length
            || !line.AsSpan(start).StartsWith("namespace".AsSpan(), StringComparison.Ordinal))
        {
            return source;
        }

        var end = start + length;
        while (end < line.Length && (line[end] == ' ' || line[end] == '\t'))
            end++;

        var remainder = line.Remove(start, end - start);
        if (string.IsNullOrWhiteSpace(remainder))
            return RemoveLine(source, oneBasedLine);

        lines[index] = remainder;
        return string.Join("\n", lines);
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
