using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Cli.Commands;

/// <summary>
/// Emits the generated C# for the whole system to a directory — the
/// source-based alternative to the build-time source generator. Both
/// paths go through
/// <see cref="CodeGenPipeline.EmitProject(System.Collections.Generic.IReadOnlyList{ModuleDecl}, System.Collections.Generic.IReadOnlyList{string}, TrulicProjectConfig?)"/>,
/// so the emitted code is the same modulo the input-dependent stamped
/// <c>SourceFile</c> strings (this command normalizes them to
/// root-relative forward-slash form for machine-independent output; the
/// generator stamps the paths MSBuild hands it) and this command's
/// golden-writer newline normalization.
/// </summary>
public sealed class CompileEmitCommand : Command<CompileEmitCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-o|--output <DIR>")]
        [Description("Directory to write the generated .g.cs files to (existing *.g.cs in it are replaced)")]
        public required string OutputDir { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (CommandInput.FindSystem(out var noRoot) is not { } system)
            return noRoot;

        // Config error-diagnostics gate the exit code (#479), matching every
        // other compile command: an unreadable or malformed trulic.json means
        // overrides/namespace_prefix never took effect, and code emitted
        // under default settings would silently differ from the project's.
        foreach (var diag in system.Diagnostics)
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);
        if (system.HasErrors)
        {
            AnsiConsole.MarkupLine("[red]Error:[/] invalid trulic.json; aborting emit.");
            return 1;
        }

        // The sources come in ordinal order, so module order — which the
        // emitter folds over (e.g. effective error-decl assembly) — is
        // machine-independent.
        var files = system.Sources;
        if (files.Count == 0)
        {
            // Deliberately does NOT delete existing *.g.cs: an empty system is
            // more often a misplaced exclude glob than a project that removed
            // its last module, and wiping the output on that would be
            // destructive. Warn that stale output remains instead.
            AnsiConsole.MarkupLine("[yellow]No .trulic files found; output directory left untouched.[/]");
            return 0;
        }

        var config = system.Config;
        var configDirectory = system.Directory;
        var modules = new List<ModuleDecl>();
        var modulePaths = new List<string>();
        // Absolute paths anchor folder-mode identity derivation (ADR-0014),
        // independent of the working directory; the manifest keeps the
        // normalized (source-mapping) paths in modulePaths.
        var absolutePaths = new List<string>();
        var hasErrors = false;
        foreach (var path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (module, diagnostics) = TrulicParser.TryParse(File.ReadAllText(path));
            foreach (var diag in diagnostics)
            {
                DiagnosticOutput.WriteDiagnosticLine(diag, Path.GetFileName(path));
                hasErrors |= diag.Severity == DiagnosticSeverity.Error;
            }
            if (module is not null)
            {
                modules.Add(module);
                modulePaths.Add(Path.GetRelativePath(system.Directory, path).Replace('\\', '/'));
                absolutePaths.Add(Path.GetFullPath(path));
            }
        }

        IReadOnlyList<ModuleDecl> emitModules = modules;
        if (modules.Count > 0)
        {
            var analysis = SemanticAnalyzer.Analyze(modules, config, absolutePaths, configDirectory);
            emitModules = analysis.Modules;
            foreach (var diag in analysis.Diagnostics)
            {
                DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);
                hasErrors |= diag.Severity == DiagnosticSeverity.Error;
            }
        }

        if (hasErrors)
        {
            AnsiConsole.MarkupLine("[red]Emit aborted due to errors.[/]");
            return 1;
        }

        var sources = CodeGenPipeline.EmitProject(emitModules, modulePaths, config);

        Directory.CreateDirectory(settings.OutputDir);
        // Replace, don't accumulate: a renamed module must not leave its old
        // file behind, or the snapshot would compile stale code.
        foreach (var stale in Directory.GetFiles(settings.OutputDir, "*.g.cs", SearchOption.TopDirectoryOnly))
            File.Delete(stale);

        var count = 0;
        foreach (var (hintName, sourceText) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // LF + exactly one trailing newline: the same normalization the
            // snapshot gate's golden writer applies, so `compile emit` and
            // UPDATE_GOLDENS regenerate byte-identical files.
            var normalized = sourceText.Replace("\r\n", "\n").TrimEnd('\n') + "\n";
            File.WriteAllText(Path.Combine(settings.OutputDir, hintName), normalized);
            count++;
        }

        AnsiConsole.MarkupLine($"Emitted [green]{count}[/] file(s) to [blue]{Markup.Escape(settings.OutputDir)}[/].");
        return 0;
    }
}
