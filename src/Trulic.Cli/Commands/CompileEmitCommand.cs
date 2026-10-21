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
/// Emits the generated C# for a .trulic source tree to a directory — the
/// source-based alternative to the build-time source generator, and the
/// regeneration tool for checked-in bootstrap snapshots (ADR-0018). Both
/// paths go through
/// <see cref="CodeGenPipeline.EmitProject(System.Collections.Generic.IReadOnlyList{ModuleDecl}, System.Collections.Generic.IReadOnlyList{string}, TrulicProjectConfig?)"/>,
/// so the emitted code is the same modulo the input-dependent stamped
/// <c>SourceFile</c> strings (this command normalizes them to
/// working-directory-relative forward-slash form for machine-independent
/// snapshots; the generator stamps the paths MSBuild hands it) and this
/// command's golden-writer newline normalization.
/// </summary>
public sealed class CompileEmitCommand : Command<CompileEmitCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-i|--input <DIR>")]
        [Description("Directory containing .trulic source files")]
        public required string InputDir { get; init; }

        [CommandOption("-o|--output <DIR>")]
        [Description("Directory to write the generated .g.cs files to (existing *.g.cs in it are replaced)")]
        public required string OutputDir { get; init; }

        [CommandOption("--config <PATH>")]
        [Description("Path to trulic.json project config (default: auto-discovered from --input)")]
        public string? ConfigPath { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(settings.InputDir))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Input directory not found: [yellow]{Markup.Escape(settings.InputDir)}[/]");
            return 1;
        }

        // Ordinal-sorted so module order — which the emitter folds over (e.g.
        // effective error-decl assembly) — is machine-independent and matches
        // the BootstrapSnapshotTests convention; raw GetFiles order is
        // filesystem-dependent.
        var files = Directory.GetFiles(settings.InputDir, "*.trulic", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
        if (files.Length == 0)
        {
            // Deliberately does NOT delete existing *.g.cs: an empty input is
            // more often a mistyped --input than a project that removed its
            // last module, and wiping the output on a typo would be
            // destructive. Warn that stale output remains instead.
            AnsiConsole.MarkupLine("[yellow]No .trulic files found; output directory left untouched.[/]");
            return 0;
        }

        var (config, configDiagnostics) = settings.ConfigPath is not null
            ? TrulicProjectConfigLoader.Load(settings.ConfigPath)
            : TrulicProjectConfigLoader.Discover(settings.InputDir);

        // Config error-diagnostics gate the exit code (#479), matching every
        // other compile command: an unreadable or malformed trulic.json means
        // overrides/namespace_prefix never took effect, and a snapshot emitted
        // under default settings would silently differ from the project's.
        var configHasError = false;
        foreach (var diag in configDiagnostics)
        {
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);
            if (diag.Severity == DiagnosticSeverity.Error)
                configHasError = true;
        }
        if (configHasError)
        {
            AnsiConsole.MarkupLine("[red]Error:[/] invalid trulic.json; aborting emit.");
            return 1;
        }

        var configFilePath = settings.ConfigPath ?? TrulicProjectConfigLoader.FindConfigFile(settings.InputDir);
        var configDirectory = configFilePath is not null ? Path.GetDirectoryName(Path.GetFullPath(configFilePath)) : null;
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
                modulePaths.Add(NormalizeSourcePath(path));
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

    /// <summary>
    /// The emitted manifest stamps each module's SourceFile, so the path must
    /// not depend on where the repo is checked out or the OS separator:
    /// working-directory-relative with forward slashes (falling back to the
    /// forward-slashed absolute path when the input lies outside the working
    /// directory). Matches the convention of the checked-in bootstrap
    /// snapshots gated by BootstrapSnapshotTests.
    /// </summary>
    private static string NormalizeSourcePath(string path)
    {
        var full = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), full);
        // A first segment that merely begins with two dots (a directory named
        // `..cache`) is still inside the working directory — only `..` itself
        // or `../…` means outside.
        var outsideCwd = relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith("../", StringComparison.Ordinal)
            || Path.IsPathRooted(relative);
        return (outsideCwd ? full : relative).Replace('\\', '/');
    }
}
