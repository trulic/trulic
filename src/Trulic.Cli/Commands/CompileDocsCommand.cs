using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Cli.Commands;

/// <summary>
/// <c>trulic compile docs</c> — renders living documentation artifacts for every
/// <c>.trulic</c> file under <c>--input</c>. Output format is selected via
/// <c>--format</c> (<c>json</c>, <c>markdown</c>, or <c>all</c>; default
/// <c>all</c>). Mermaid state diagrams are embedded inline in the Markdown
/// output; pass <c>--include-mermaid</c> to additionally emit standalone
/// <c>.mmd</c> files alongside the primary format(s).
/// </summary>
public sealed class CompileDocsCommand : Command<CompileDocsCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-i|--input <DIR>")]
        [Description("Directory containing .trulic source files")]
        public required string InputDir { get; init; }

        [CommandOption("-o|--output <DIR>")]
        [Description("Directory for generated documentation artifacts")]
        public string OutputDir { get; init; } = "./docs-out";

        [CommandOption("-f|--format <FORMAT>")]
        [Description("Output format(s): json, markdown, or all (default: all)")]
        public string Format { get; init; } = "all";

        [CommandOption("--include-mermaid")]
        [Description("Also emit standalone .mmd state diagrams alongside the primary format(s)")]
        public bool IncludeMermaid { get; init; }

        [CommandOption("--config <PATH>")]
        [Description("Path to trulic.json project config (default: auto-discovered from --input)")]
        public string? ConfigPath { get; init; }

        [CommandOption("--deterministic")]
        [Description("Emit reproducible output: omit `generatedAt` from docs.json so regeneration produces identical bytes")]
        public bool Deterministic { get; init; }

        [CommandOption("--no-verification-status")]
        [Description("Skip verification when generating docs. By default `compile docs` runs verification and annotates each verify/proof/conjecture claim with its outcome (verified/failed/refused/unverified) so docs never present a refused or unverified claim as established behavior; pass this to generate AST-only docs without running verification")]
        public bool NoVerificationStatus { get; init; }

        [CommandOption("-v|--verbose")]
        [Description("Show detailed output")]
        public bool Verbose { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(settings.InputDir))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Input directory not found: [yellow]{Markup.Escape(settings.InputDir)}[/]");
            return 1;
        }

        // Ordinal sort: filesystem enumeration order is not guaranteed across
        // platforms, which would otherwise produce noisy diffs in committed
        // docs/generated/ output when files are reordered on disk.
        var files = Directory.GetFiles(settings.InputDir, "*.trulic", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        if (files.Length == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No .trulic files found.[/]");
            return 0;
        }

        var emitJson = settings.Format.Equals("json", StringComparison.OrdinalIgnoreCase)
                       || settings.Format.Equals("all", StringComparison.OrdinalIgnoreCase);
        var emitMarkdown = settings.Format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
                           || settings.Format.Equals("all", StringComparison.OrdinalIgnoreCase);

        if (!emitJson && !emitMarkdown)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Unknown --format '{Markup.Escape(settings.Format)}'. Expected one of: json, markdown, all.");
            return 1;
        }

        // Load config
        var (config, configDiagnostics) = settings.ConfigPath is not null
            ? TrulicProjectConfigLoader.Load(settings.ConfigPath)
            : TrulicProjectConfigLoader.Discover(settings.InputDir);

        foreach (var diag in configDiagnostics)
            RenderDiagnostic(diag);

        var sw = Stopwatch.StartNew();
        var parsedModules = new List<ModuleDecl>();
        var hasErrors = false;

        // Phase 1 — Parse
        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = File.ReadAllText(filePath);
            var (module, diagnostics) = TrulicParser.TryParse(source);

            var fileName = Path.GetFileName(filePath);

            if (module is not null)
            {
                parsedModules.Add(module);
                if (settings.Verbose)
                    // File names may contain '[' / ']', which Spectre would
                    // treat as markup. Always escape before interpolating.
                    AnsiConsole.MarkupLine($"  [green]\u2713[/] {Markup.Escape(fileName)}");
            }
            else
            {
                hasErrors = true;
                AnsiConsole.MarkupLine($"  [red]\u2717[/] {Markup.Escape(fileName)}");
                DiagnosticOutput.WriteParseDiagnostics(diagnostics, source, fileName);
            }
        }

        if (hasErrors)
        {
            AnsiConsole.MarkupLine("[red]Documentation aborted due to parse errors.[/]");
            return 1;
        }

        // Phase 2 — Analyze (whole-project, so cross-module references resolve)
        var result = SemanticAnalyzer.Analyze(parsedModules, config);
        var effectiveDiagnostics = TrulicProjectConfigLoader.ApplyOverrides(result.Diagnostics, config);
        foreach (var diag in effectiveDiagnostics)
        {
            RenderDiagnostic(diag);
            if (diag.Severity == DiagnosticSeverity.Error)
                hasErrors = true;
        }

        if (hasErrors)
        {
            AnsiConsole.MarkupLine("[red]Documentation aborted due to semantic errors.[/]");
            return 1;
        }

        Directory.CreateDirectory(settings.OutputDir);

        // Run verification and thread each claim's outcome into the emitters by
        // default (#407): a refused proof — warning-level, exit 0 — would
        // otherwise render identically to a verified one, contradicting "Refuse
        // Rather Than Pretend". `--no-verification-status` opts out to AST-only
        // docs (no Z3, no annotation), leaving verificationStatus null.
        IReadOnlyDictionary<string, string>? verificationStatus = null;
        if (!settings.NoVerificationStatus)
        {
            var run = VerifyRunner.Run(
                settings.InputDir,
                cacheRoot: null,
                config: config,
                cancellationToken: cancellationToken);
            verificationStatus = BuildVerificationStatus(parsedModules, run.Results);
        }

        // Track every file we write this run. At the end, we compare this
        // against the manifest from the previous run so we can delete files
        // that were emitted before but are no longer produced (e.g. a module
        // was renamed or deleted). Crucially, we only delete files recorded
        // in a prior manifest — files the user places in the output directory
        // (README.md, notes, etc.) are never tracked and therefore never
        // deleted. Paths are stored absolute and compared via the
        // platform-aware comparer exposed by DocumentationManifest so matches
        // between this run's writtenPaths and the previous manifest work
        // reliably on Windows / macOS (case-insensitive) and Linux
        // (case-sensitive).
        var writtenPaths = new HashSet<string>(DocumentationManifest.PathComparer);
        var manifestPath = Path.Combine(settings.OutputDir, DocumentationManifest.FileName);
        var previousManifest = DocumentationManifest.Read(manifestPath, settings.OutputDir);

        // Phase 3 — JSON (single file containing all modules; matches DocumentationJsonEmitter contract)
        var artifactCount = 0;
        if (emitJson)
        {
            var json = DocumentationJsonEmitter.Emit(
                parsedModules,
                result,
                omitTimestamp: settings.Deterministic,
                config: config,
                verificationStatus: verificationStatus);
            var jsonPath = Path.Combine(settings.OutputDir, "docs.json");
            File.WriteAllText(jsonPath, json);
            writtenPaths.Add(Path.GetFullPath(jsonPath));
            artifactCount++;
        }

        // Phase 4 — Markdown (one file per module, plus top-level
        // REQUIREMENTS.md and GOVERNANCE.md when the corresponding
        // derived views have at least one entry)
        if (emitMarkdown)
        {
            // One taint analysis over the whole set so cross-module extern
            // reach resolves for every module's `reachesExtern` rendering (#280).
            var externTaint = ExternTaintAnalyzer.Analyze(parsedModules);
            foreach (var module in parsedModules)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var md = DocumentationMarkdownEmitter.Emit(module, config, externTaint, out var mdDiagnostics, verificationStatus);
                foreach (var diag in mdDiagnostics) RenderDiagnostic(diag);
                var mdPath = Path.Combine(settings.OutputDir, module.Name + ".md");
                File.WriteAllText(mdPath, md);
                writtenPaths.Add(Path.GetFullPath(mdPath));
                artifactCount++;
            }

            var requirements = DocumentationMarkdownEmitter.EmitRequirements(parsedModules);
            if (requirements is not null)
            {
                var reqPath = Path.Combine(settings.OutputDir, "REQUIREMENTS.md");
                File.WriteAllText(reqPath, requirements);
                writtenPaths.Add(Path.GetFullPath(reqPath));
                artifactCount++;
            }

            var governance = DocumentationMarkdownEmitter.EmitTagGovernance(parsedModules);
            if (governance is not null)
            {
                var govPath = Path.Combine(settings.OutputDir, "GOVERNANCE.md");
                File.WriteAllText(govPath, governance);
                writtenPaths.Add(Path.GetFullPath(govPath));
                artifactCount++;
            }
        }

        // Phase 5 — Mermaid state diagrams (optional)
        if (settings.IncludeMermaid)
        {
            foreach (var module in parsedModules)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var unions = module.Declarations.OfType<UnionDecl>().ToList();

                foreach (var shape in module.Declarations.OfType<ShapeDecl>())
                {
                    if (shape.Transitions is null) continue;
                    var statusUnion = MermaidEmitter.ResolveStatusUnion(shape.Transitions, shape.Fields, unions);
                    var mermaid = MermaidEmitter.Emit(shape, statusUnion);
                    foreach (var diag in mermaid.Diagnostics) RenderDiagnostic(diag);
                    if (string.IsNullOrWhiteSpace(mermaid.Diagram)) continue;
                    var path = Path.Combine(settings.OutputDir, $"{module.Name}.{shape.Name}.mmd");
                    File.WriteAllText(path, mermaid.Diagram);
                    writtenPaths.Add(Path.GetFullPath(path));
                    artifactCount++;
                }

                foreach (var entity in module.Declarations.OfType<EntityDecl>())
                {
                    if (entity.Transitions is null) continue;
                    var statusUnion = MermaidEmitter.ResolveStatusUnion(entity.Transitions, entity.Fields, unions);
                    var mermaid = MermaidEmitter.Emit(entity, statusUnion);
                    foreach (var diag in mermaid.Diagnostics) RenderDiagnostic(diag);
                    if (string.IsNullOrWhiteSpace(mermaid.Diagram)) continue;
                    var path = Path.Combine(settings.OutputDir, $"{module.Name}.{entity.Name}.mmd");
                    File.WriteAllText(path, mermaid.Diagram);
                    writtenPaths.Add(Path.GetFullPath(path));
                    artifactCount++;
                }
            }
        }

        // Phase 6 — Stale output cleanup (manifest-based, loss-safe).
        // Delegated to DocumentationManifest (in Trulic.Compiler) so the
        // logic has no Spectre.Console dependency and stays unit-testable
        // without pulling the CLI into the coverage surface.
        var cleanup = DocumentationManifest.CleanupStale(previousManifest, writtenPaths);
        foreach (var deleted in cleanup.DeletedPaths)
        {
            if (settings.Verbose)
                AnsiConsole.MarkupLine($"  [yellow]removed stale[/] {Markup.Escape(Path.GetFileName(deleted))}");
        }
        foreach (var (path, error) in cleanup.Errors)
        {
            AnsiConsole.MarkupLine($"  [red]could not delete stale[/] {Markup.Escape(Path.GetFileName(path))}: {Markup.Escape(error)}");
        }
        var staleCount = cleanup.DeletedPaths.Count;

        // Always refresh the manifest, even if nothing was stale, so a future
        // run can diff against an accurate baseline.
        DocumentationManifest.Write(manifestPath, settings.OutputDir, writtenPaths);

        sw.Stop();

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Metric");
        table.AddColumn(new TableColumn("Value").RightAligned());
        table.AddRow("Source files", $"{files.Length}");
        table.AddRow("Modules parsed", $"{parsedModules.Count}");
        table.AddRow("Artifacts written", $"{artifactCount}");
        table.AddRow("Stale files removed", $"{staleCount}");
        table.AddRow("Output directory", Markup.Escape(settings.OutputDir));
        table.AddRow("Time", $"{sw.ElapsedMilliseconds}ms");

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine("[green]Documentation complete.[/]");
        return 0;
    }

    /// <summary>
    /// Build the <c>claim → status</c> map the doc emitters consume (#407) from
    /// a verification run's result rows. Proof and conjecture rows carry the
    /// block's own location, so they key directly; verify rows are per-assertion,
    /// so a verify block's badge is the worst outcome across its assertions
    /// (failed &gt; unverified &gt; refused &gt; verified). Keys are computed with
    /// the same <see cref="DocVerificationStatus.KeyFor"/> the emitters use.
    /// </summary>
    private static Dictionary<string, string> BuildVerificationStatus(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<VerificationResult> results)
    {
        // Index claim/property rows by target function for quick per-function
        // lookup. Module-VC rows (Claim != None) are not verify/proof/conjecture
        // claims, so they're excluded.
        var byTarget = results
            .Where(r => r.Claim == ModuleVcClaim.None)
            .ToLookup(r => r.TargetFunction, StringComparer.Ordinal);

        var map = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var module in modules)
        {
            foreach (var f in module.Declarations.OfType<FunctionDecl>())
            {
                var target = module.Name + "." + f.Name;
                var rows = byTarget[target].ToList();
                if (rows.Count == 0) continue;

                // Proof / conjecture: the row's (Line, Column) is the block's
                // own location (the dispatcher stamps block.Location).
                foreach (var p in f.ProofBlocks)
                    Record(map, target, DocVerificationStatus.Proof, p.Location,
                        rows.Where(r => IsKind(r, DocVerificationStatus.Proof) && At(r, p.Location)));
                foreach (var c in f.ConjectureBlocks)
                    Record(map, target, DocVerificationStatus.Conjecture, c.Location,
                        rows.Where(r => IsKind(r, DocVerificationStatus.Conjecture) && At(r, c.Location)));

                // Verify: rows are per-assertion, so collect every row landing on
                // one of the block's assertion locations and fold to a badge.
                foreach (var v in f.VerifyBlocks)
                {
                    var lines = v.Assertions.Select(a => (a.Location.Line, a.Location.Column)).ToHashSet();
                    Record(map, target, DocVerificationStatus.Verify, v.Location,
                        rows.Where(r => IsKind(r, DocVerificationStatus.Verify)
                            && lines.Contains((r.Line, r.Column))));
                }
            }
        }

        return map;
    }

    private static bool IsKind(VerificationResult r, string kind)
    {
        var name = r.EntryName;
        if (name.StartsWith("proof_", StringComparison.Ordinal)) return kind == DocVerificationStatus.Proof;
        if (name.StartsWith("conjecture_", StringComparison.Ordinal)) return kind == DocVerificationStatus.Conjecture;
        return kind == DocVerificationStatus.Verify;
    }

    private static bool At(VerificationResult r, SourceLocation loc) =>
        r.Line == loc.Line && r.Column == loc.Column;

    private static void Record(
        Dictionary<string, string> map, string target, string kind, SourceLocation loc,
        IEnumerable<VerificationResult> matches)
    {
        VerificationState? worst = null;
        foreach (var r in matches)
            worst = worst is null ? r.State : Worse(worst.Value, r.State);
        if (worst is null) return;
        map[DocVerificationStatus.KeyFor(target, kind, loc.Line, loc.Column)] = StatusString(worst.Value);
    }

    // Precedence for folding a verify block's per-assertion outcomes into one
    // badge: a single failed assertion makes the block failed, and so on down.
    private static VerificationState Worse(VerificationState a, VerificationState b)
    {
        int Rank(VerificationState s) => s switch
        {
            VerificationState.Failed => 3,
            VerificationState.Unverified => 2,
            VerificationState.Refused => 1,
            _ => 0,
        };
        return Rank(a) >= Rank(b) ? a : b;
    }

    private static string StatusString(VerificationState s) => s switch
    {
        VerificationState.Verified => "verified",
        VerificationState.Failed => "failed",
        VerificationState.Refused => "refused",
        _ => "unverified",
    };

    private static void RenderDiagnostic(Diagnostic diag, string? fileName = null)
    {
        var (color, prefix) = diag.Severity switch
        {
            DiagnosticSeverity.Error => ("red", "ERR"),
            DiagnosticSeverity.Warning => ("yellow", "WRN"),
            _ => ("blue", "INF")
        };

        // File names and diagnostic messages can legally contain characters
        // that Spectre.Console treats as markup (`[`, `]`). Escape both before
        // interpolating into the MarkupLine template.
        var location = fileName is not null
            ? $"{Markup.Escape(fileName)}({diag.Location.Line},{diag.Location.Column})"
            : $"({diag.Location.Line},{diag.Location.Column})";

        AnsiConsole.MarkupLine($"  [{color}]{prefix} {diag.Code}[/] {location}: {Markup.Escape(diag.Message)}");
    }

}
