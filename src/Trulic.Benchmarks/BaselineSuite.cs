using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Coverage;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;

namespace Trulic.Benchmarks;

/// <summary>
/// Reproducible in-process performance suite for stage-by-stage <c>trulic compile</c>
/// profiling (<c>--compile-stages</c>) and committed repository baselines
/// (<c>--baseline</c> / <c>--baseline --write &lt;path&gt;</c> / <c>--compare-baseline &lt;path&gt;</c>).
/// </summary>
internal static class BaselineSuite
{
    internal sealed record BaselineFile(
        string RecordedAtUtc,
        string CommitSha,
        string Machine,
        string Runtime,
        int CpuCount,
        IReadOnlyList<BaselineEntry> Benchmarks);

    internal sealed record BaselineEntry(
        string Id,
        string Category,
        double MedianMs,
        double P95Ms,
        double AllocatedKb);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Profiles every stage of compiling <c>examples/</c> (20 modules), both cold and warm.</summary>
    internal static Task<int> RunCompileStagesAsync()
    {
        var examplesSource = Path.Combine(AppContext.BaseDirectory, "examples");
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-compile-stages-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            foreach (var file in Directory.GetFiles(examplesSource, "*.trulic"))
                File.Copy(file, Path.Combine(tempDir, Path.GetFileName(file)));
            var cfgSrc = Path.Combine(examplesSource, "trulic.json");
            File.WriteAllText(Path.Combine(tempDir, "trulic.json"), File.Exists(cfgSrc) ? File.ReadAllText(cfgSrc) : "{}");

            var files = Directory.GetFiles(tempDir, "*.trulic").OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var config = TrulicProjectConfig.Empty;

            // Warm up JIT once with a throwaway mini parse+analyze so measurements reflect steady-state JIT.
            var warmupMod = TrulicParser.Parse("module Warmup\npure Id(x: Integer): Integer { return x }\n");
            _ = SemanticAnalyzer.Analyze([warmupMod]);

            Console.WriteLine($"Profiling compile stages on examples/ ({files.Length} files) in {tempDir}");
            Console.WriteLine();
            RunPass("COLD PASS (empty proof cache)", files, tempDir, config);
            Console.WriteLine();
            RunPass("WARM PASS (populated proof cache)", files, tempDir, config);
            return Task.FromResult(0);
        }
        finally
        {
            BenchmarkHelpers.DeleteDirectoryBestEffort(tempDir);
        }
    }

    private static void RunPass(string title, string[] files, string tempDir, TrulicProjectConfig config)
    {
        Console.WriteLine($"=== {title} ===");
        Console.WriteLine("| Stage | Elapsed (ms) | Alloc (MB) | Detail |");
        Console.WriteLine("| --- | ---: | ---: | --- |");

        double totalMs = 0;
        double totalMb = 0;
        T Stage<T>(string name, Func<T> action, Func<T, string>? detail = null)
        {
            var beforeBytes = GC.GetTotalAllocatedBytes(precise: true);
            var start = Stopwatch.GetTimestamp();
            var result = action();
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var mb = (GC.GetTotalAllocatedBytes(precise: true) - beforeBytes) / (1024.0 * 1024.0);
            totalMs += ms;
            totalMb += mb;
            var note = detail?.Invoke(result) ?? "";
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "| {0} | {1:F2} | {2:F2} | {3} |", name, ms, mb, note));
            return result;
        }

        var rawTexts = Stage("1. Read files from disk", () =>
            files.Select(f => (Path: f, Text: File.ReadAllText(f))).ToArray(),
            r => $"{r.Length} files");

        var parsed = Stage("2. Parse all modules (sequential)", () =>
            rawTexts.Select(f =>
            {
                var (mod, diags, tree) = SourceModule.TryParseWithTree(f.Text, f.Path);
                return new ParsedSource(f.Path, mod, diags) { Tree = tree };
            }).ToArray(),
            r => $"{r.Count(s => s.Module is not null)} modules");

        _ = Stage("3. Formatter check (sequential)", () =>
        {
            var ok = 0;
            foreach (var s in parsed)
                if (s.Tree is not null && Formatter.Format(s.Tree).Output is not null)
                    ok++;
            return ok;
        }, ok => $"{ok} formatted");

        var modules = parsed.Select(p => p.Module!).ToList();
        var paths = parsed.Select(p => p.Path).ToList();

        var analysis = Stage("4. SemanticAnalyzer.AnalyzeProject", () =>
            SemanticAnalyzer.AnalyzeProject(modules, complete: true, config, paths, tempDir, projects: null),
            a => $"{a.Diagnostics.Count} diags");

        var emitted = Stage("5. CodeGenPipeline.EmitProject (with precomputed analyses)", () =>
        {
            var src = CodeGenPipeline.EmitProject(modules, paths, config, computeLogicHashes: true, out var bt, analysis.Analyses);
            return (Sources: src, BranchTables: bt);
        }, r => $"{r.Sources.Count} .g.cs files");

        var references = VerificationPipeline.BuildReferences();
        var fragment = Stage("6. Roslyn Compile + Load + Execute rows (ExecutionStage.LoadEmitted + Run)", () =>
        {
            using var load = ExecutionStage.LoadEmitted(
                new List<(string, string)>(emitted.Sources), emitted.BranchTables, modules, paths, references, CancellationToken.None).Stage!;
            return load.ExecuteSelected(entryFilter: null, CancellationToken.None, recordCalls: true);
        }, r => $"{r.Count} rows");

        var maxParallelSmt = SmtParallelism.Resolve(null);
        var dead = Stage("7. DeadOutcomeRule.Run (SMT)", () =>
            DeadOutcomeRule.Run(modules, maxParallelSmt: maxParallelSmt),
            d => $"{d.Findings.Count} findings");

        var targetHashes = Stage("8. LogicHasher.ComputeTargetHashes", () =>
            LogicHasher.ComputeTargetHashes(modules),
            h => $"{h.Count} targets");

        var cache = ProofCache.ForRoot(tempDir);
        var proofs = Stage("9. ProofConjectureDispatcher.Run", () =>
        {
            var outp = ProofConjectureDispatcher.Run(modules, paths, cache, targetHashes, maxParallelSmt: maxParallelSmt);
            cache.Flush();
            return outp;
        }, p => $"{p.Results.Count} claims");

        var allResults = fragment.Concat(proofs.Results).ToList();
        var run = new VerifyRun([], allResults)
        {
            Modules = modules,
            ModulePaths = paths,
            BranchTables = emitted.BranchTables,
            Analysis = analysis,
            ClaimOutcomes = proofs.ClaimOutcomes,
            DeadOutcomes = dead.Dead,
        };

        var coverage = Stage("10. TrulicCoverage.Compute", () =>
            TrulicCoverage.Compute(run),
            c => $"{c.Count} owners");

        _ = Stage("11. OutcomeObligationRule.Check", () =>
            OutcomeObligationRule.Check(modules, coverage, suggest: true, config: config),
            o => $"{o.Count} findings");

        var landingCache = new LandingProofCache(cache, targetHashes);
        _ = Stage("12. ModuleVcGenerator.Run", () =>
        {
            var mvc = ModuleVcGenerator.Run(modules, paths, maxParallelSmt: maxParallelSmt, landingCache: landingCache);
            cache.Flush();
            return mvc;
        }, m => $"{m.Results.Count} VCs");

        _ = Stage("13. ProjectExploration.Run (budget 1000)", () =>
            ProjectExploration.Run(run, new ExplorationConfig(Budget: 1000, Seed: 42), CancellationToken.None),
            e => $"{e.Count} checks");

        var docSystem = Stage("14. DocSystemBuilder.Build", () =>
            DocSystemBuilder.Build(modules, analysis, config).System,
            d => $"{d.Modules.Count} doc modules");

        var badgeMark = DocumentationHtmlEmitter.NewBadgeMark();
        var mdPages = Stage("15. Docs Markdown emit (all module pages + views)", () =>
        {
            var modPages = DocumentationMarkdownEmitter.ModulePages(docSystem, badgeMark).ToList();
            _ = DocumentationMarkdownEmitter.EmitGlossary(docSystem);
            _ = DocumentationMarkdownEmitter.EmitRequirements(docSystem);
            _ = DocumentationMarkdownEmitter.EmitEvents(docSystem);
            _ = DocumentationMarkdownEmitter.EmitFlows(docSystem);
            _ = DocumentationMarkdownEmitter.EmitTagGovernance(docSystem);
            var idx = DocumentationMarkdownEmitter.IndexPage(docSystem, hasRequirements: false, hasGovernance: false, badgeMark, hasJson: true);
            return (Index: idx, Modules: modPages);
        }, r => $"{r.Modules.Count + 1} pages");

        _ = Stage("16. Docs HTML emit (index.html)", () =>
        {
            List<HtmlDocPage> pages = [mdPages.Index, .. mdPages.Modules];
            return DocumentationHtmlEmitter.Emit(docSystem, pages, "", badgeMark, hasJson: true);
        }, html => $"{html.Length / 1024} KB");

        _ = Stage("17. Docs JSON + OpenAPI emit", () =>
            DocumentationJsonEmitter.Emit(docSystem).Length + DocumentationOpenApiEmitter.Emit(docSystem).Length,
            len => $"{len / 1024} KB");

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "| **TOTAL** | **{0:F2}** | **{1:F2}** | |", totalMs, totalMb));
    }

    internal static async Task<int> RunBaselineAsync(string[] args)
    {
        string? writePath = null;
        string? comparePath = null;
        double regressionThresholdPct = 15.0;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--write" && i + 1 < args.Length)
                writePath = args[++i];
            else if (args[i] == "--compare" && i + 1 < args.Length)
                comparePath = args[++i];
            else if (args[i] == "--threshold" && i + 1 < args.Length)
                regressionThresholdPct = double.Parse(args[++i], CultureInfo.InvariantCulture);
        }

        var entries = new List<BaselineEntry>();

        void Measure(string id, string category, Action action, int warmups = 3, int iters = 11)
        {
            for (var i = 0; i < warmups; i++) action();
            var times = new double[iters];
            long allocTotal = 0;
            for (var i = 0; i < iters; i++)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                var start = Stopwatch.GetTimestamp();
                action();
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                allocTotal += GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Array.Sort(times);
            var median = times[iters / 2];
            var p95 = times[Math.Min(iters - 1, (int)Math.Ceiling(iters * 0.95) - 1)];
            entries.Add(new BaselineEntry(id, category, Math.Round(median, 4), Math.Round(p95, 4), Math.Round(allocTotal / (double)iters / 1024.0, 2)));
        }

        void MeasureMultiThread(string id, string category, Action action, int warmups = 2, int iters = 7)
        {
            for (var i = 0; i < warmups; i++) action();
            var times = new double[iters];
            long allocTotal = 0;
            for (var i = 0; i < iters; i++)
            {
                var before = GC.GetTotalAllocatedBytes(precise: true);
                var start = Stopwatch.GetTimestamp();
                action();
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                allocTotal += GC.GetTotalAllocatedBytes(precise: true) - before;
            }
            Array.Sort(times);
            var median = times[iters / 2];
            var p95 = times[Math.Min(iters - 1, (int)Math.Ceiling(iters * 0.95) - 1)];
            entries.Add(new BaselineEntry(id, category, Math.Round(median, 4), Math.Round(p95, 4), Math.Round(allocTotal / (double)iters / 1024.0, 2)));
        }

        // 1. Lexer & Parser
        var lexer = new LexerBenchmarks();
        lexer.Setup();
        Measure("lexer.shared", "Frontend", () => _ = lexer.Tokenize_Shared(), warmups: 10, iters: 51);
        Measure("lexer.large", "Frontend", () => _ = lexer.Tokenize_Large(), warmups: 10, iters: 51);

        var parser = new ParserBenchmarks();
        parser.Setup();
        Measure("parser.shared", "Frontend", () => _ = parser.Parse_Shared(), warmups: 10, iters: 51);
        Measure("parser.mixed_large", "Frontend", () => _ = parser.Parse_MixedLarge(), warmups: 10, iters: 31);
        Measure("parser.v03", "Frontend", () => _ = parser.Parse_V03Features(), warmups: 10, iters: 51);

        // 2. Formatter
        var fmt = new FormatterBenchmarks();
        fmt.Setup();
        Measure("formatter.shared", "Frontend", () => _ = fmt.Format_Shared(), warmups: 5, iters: 21);
        Measure("formatter.orders", "Frontend", () => _ = fmt.Format_Orders(), warmups: 5, iters: 21);
        Measure("formatter.examples_20", "Frontend", () => _ = fmt.Format_ExamplesCorpus(), warmups: 3, iters: 9);

        // 3. Semantic Analysis & Scaling
        var analysis = new AnalysisBenchmarks();
        analysis.Setup();
        Measure("analysis.shared", "Analysis", () => _ = analysis.Analyze_Shared(), warmups: 3, iters: 15);
        Measure("analysis.large", "Analysis", () => _ = analysis.Analyze_Large(), warmups: 3, iters: 11);
        Measure("analysis.five_modules", "Analysis", () => _ = analysis.Analyze_FiveModules(), warmups: 3, iters: 11);
        Measure("analysis.v03", "Analysis", () => _ = analysis.Analyze_V03Features(), warmups: 5, iters: 15);

        var scaling = new SemanticScalingBenchmarks();
        scaling.Setup();
        MeasureMultiThread("scaling.1_mod", "Analysis", () => _ = scaling.Analyze_1Module(), warmups: 5, iters: 15);
        MeasureMultiThread("scaling.50_mods", "Analysis", () => _ = scaling.Analyze_50Modules(), warmups: 2, iters: 7);
        MeasureMultiThread("scaling.200_mods", "Analysis", () => _ = scaling.Analyze_200Modules(), warmups: 1, iters: 5);

        // 4. CodeGen & Full Pipeline & Source Generator
        var codegen = new CodeGenBenchmarks();
        codegen.Setup();
        Measure("codegen.shared", "CodeGen", () => _ = codegen.Emit_Shared(), warmups: 5, iters: 21);
        Measure("codegen.large", "CodeGen", () => _ = codegen.Emit_Large(), warmups: 3, iters: 11);

        var full = new FullPipelineBenchmarks();
        full.Setup();
        MeasureMultiThread("pipeline.shared", "Pipeline", () => _ = full.EndToEnd_Shared(), warmups: 3, iters: 11);
        MeasureMultiThread("pipeline.10_mods", "Pipeline", () => _ = full.EndToEnd_10Modules(), warmups: 2, iters: 7);
        MeasureMultiThread("pipeline.50_mods", "Pipeline", () => _ = full.EndToEnd_50Modules(), warmups: 1, iters: 5);

        var sg = new SourceGeneratorBenchmarks();
        sg.Setup();
        MeasureMultiThread("sourcegen.cold_50", "SourceGen", () => _ = sg.Cold_50Files(), warmups: 1, iters: 5);
        MeasureMultiThread("sourcegen.warm_50", "SourceGen", () => _ = sg.WarmUnchanged_50Files(), warmups: 3, iters: 11);
        MeasureMultiThread("sourcegen.incr_body_50", "SourceGen", () => _ = sg.IncrementalBodyEdit_50Files(), warmups: 2, iters: 7);

        // 5. Docs (Model, Markdown, HTML, JSON, OpenAPI, Glossary, Decisions)
        var docFull = new DocumentationFullBenchmarks();
        docFull.Setup();
        Measure("docs.model_examples_20", "Docs", () => _ = docFull.DocModel_ExamplesCorpus(), warmups: 2, iters: 7);
        Measure("docs.html_examples_20", "Docs", () => _ = docFull.HtmlGuide_ExamplesCorpus(), warmups: 2, iters: 9);
        Measure("docs.openapi_examples_20", "Docs", () => _ = docFull.OpenApi_ExamplesCorpus(), warmups: 5, iters: 21);
        Measure("docs.glossary_examples_20", "Docs", () => _ = docFull.Glossary_ExamplesCorpus(), warmups: 5, iters: 21);
        Measure("docs.decisions_log_20", "Docs", () => _ = docFull.DecisionsLog_20Decisions(), warmups: 5, iters: 21);

        var docMd = new DocumentationMarkdownBenchmarks();
        docMd.Setup();
        Measure("docs.md_examples_20", "Docs", () => _ = docMd.ExamplesCorpus(), warmups: 3, iters: 11);

        var docJson = new DocumentationJsonBenchmarks();
        docJson.Setup();
        Measure("docs.json_5_mods", "Docs", () => _ = docJson.MultiModule(), warmups: 5, iters: 21);

        // 6. Business Decisions & Extraction
        var decisions = new DecisionReviewBenchmarks();
        decisions.Setup();
        try
        {
            Measure("decisions.bind_20", "Decisions", () => _ = decisions.BindDecisions_20Decisions(), warmups: 3, iters: 11);
            Measure("decisions.review_cold", "Decisions", () => _ = decisions.CompareReviews_Cold(), warmups: 2, iters: 9);
            Measure("decisions.review_warm", "Decisions", () => _ = decisions.CompareReviews_WarmMatch(), warmups: 2, iters: 9);
            Measure("lsp.extract_type", "LSP", () => _ = decisions.Lsp_ExtractType(), warmups: 5, iters: 21);
            Measure("lsp.extract_function", "LSP", () => _ = decisions.Lsp_ExtractFunction(), warmups: 5, iters: 21);
            Measure("lsp.extract_decision", "LSP", () => _ = decisions.Lsp_ExtractDecision(), warmups: 5, iters: 21);
        }
        finally
        {
            decisions.Cleanup();
        }

        // 7. Focused Check (`trulic check`)
        var check = new FocusedCheckBenchmarks();
        check.Setup();
        try
        {
            MeasureMultiThread("check.small_cold", "Check", () => _ = check.Small_Cold(), warmups: 2, iters: 7);
            MeasureMultiThread("check.multi_warm", "Check", () => _ = check.Multi_Warm_Unchanged(), warmups: 3, iters: 11);
            MeasureMultiThread("check.multi_edit_fail", "Check", () => _ = check.Multi_Warm_ThresholdEdit(), warmups: 2, iters: 7);
        }
        finally
        {
            check.Cleanup();
        }

        // 8. Exploration
        var explore = new ExplorationBenchmarks();
        explore.Setup();
        try
        {
            Measure("explore.guided_10000", "Verification", () => _ = explore.Guided_10000(), warmups: 2, iters: 7);
        }
        finally
        {
            explore.Cleanup();
        }

        var projExplore = new ProjectExplorationBenchmarks();
        projExplore.Setup();
        MeasureMultiThread("explore.examples_1000", "Verification", () => _ = projExplore.Explore_Examples_Default1000(), warmups: 1, iters: 3);

        // 9. LSP Refactoring (200-module workspace)
        var refactor = new LspRefactoringBenchmarks();
        refactor.Setup();
        try
        {
            Measure("lsp.completion_200", "LSP", () => _ = refactor.CompletionAtCall(), warmups: 5, iters: 21);
            Measure("lsp.sighelp_200", "LSP", () => _ = refactor.SignatureAtCall(), warmups: 5, iters: 21);
            MeasureMultiThread("lsp.symbolgraph_cold_200", "LSP", () => _ = refactor.SymbolGraph_ColdRebuildAfterEdit(), warmups: 1, iters: 5);
            MeasureMultiThread("lsp.rename_200", "LSP", () => _ = refactor.Rename_WidelyUsedType(), warmups: 1, iters: 5);
            MeasureMultiThread("lsp.move_200", "LSP", () => _ = refactor.Move_ShapeAcrossModules(), warmups: 1, iters: 5);
        }
        finally
        {
            refactor.Cleanup();
        }

        // 10. Real Repo Editor Edits (8 projects, 54 docs)
        using var editor = new EditorEditingBenchmarks();
        await editor.SetupAsync().ConfigureAwait(false);
        MeasureMultiThread("editor.real_body_edit", "Editor", () => editor.RealWorkspace_EditPureLeafBody(), warmups: 3, iters: 11);
        MeasureMultiThread("editor.real_verify_edit", "Editor", () => editor.RealWorkspace_EditVerifyRow(), warmups: 3, iters: 11);
        MeasureMultiThread("editor.real_hover_cold", "Editor", () => _ = editor.RealWorkspace_HoverLocalAfterEdit(), warmups: 3, iters: 11);

        var snapshot = new BaselineFile(
            RecordedAtUtc: DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            CommitSha: ReadGitSha(),
            Machine: $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})",
            Runtime: RuntimeInformation.FrameworkDescription,
            CpuCount: Environment.ProcessorCount,
            Benchmarks: entries);

        Console.WriteLine("| Category | Benchmark | Median (ms) | P95 (ms) | Alloc (KB) |");
        Console.WriteLine("| --- | --- | ---: | ---: | ---: |");
        foreach (var e in entries)
        {
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "| {0} | `{1}` | {2:F3} | {3:F3} | {4:F1} |",
                e.Category, e.Id, e.MedianMs, e.P95Ms, e.AllocatedKb));
        }

        if (writePath is not null)
        {
            var fullPath = Path.GetFullPath(writePath);
            if (Path.GetDirectoryName(fullPath) is { Length: > 0 } dir)
                Directory.CreateDirectory(dir);
            File.WriteAllText(fullPath, JsonSerializer.Serialize(snapshot, JsonOptions) + "\n");
            Console.WriteLine($"\nBaseline written to {fullPath}");
        }

        if (comparePath is not null)
        {
            var baseline = JsonSerializer.Deserialize<BaselineFile>(File.ReadAllText(comparePath), JsonOptions)
                ?? throw new InvalidOperationException($"Cannot read baseline file {comparePath}.");
            var byId = baseline.Benchmarks.ToDictionary(b => b.Id, StringComparer.Ordinal);
            Console.WriteLine($"\n=== Comparison vs {comparePath} ({baseline.CommitSha}) ===");
            Console.WriteLine("| Benchmark | Baseline (ms) | Current (ms) | Speedup | Alloc Baseline (KB) | Alloc Current (KB) | Status |");
            Console.WriteLine("| --- | ---: | ---: | ---: | ---: | ---: | --- |");
            var regressions = 0;
            foreach (var cur in entries)
            {
                if (!byId.TryGetValue(cur.Id, out var prev))
                {
                    Console.WriteLine($"| `{cur.Id}` | — | {cur.MedianMs:F3} | new | — | {cur.AllocatedKb:F1} | NEW |");
                    continue;
                }
                var speedup = cur.MedianMs > 0 ? prev.MedianMs / cur.MedianMs : 1.0;
                var deltaPct = prev.MedianMs > 0 ? (cur.MedianMs - prev.MedianMs) / prev.MedianMs * 100.0 : 0.0;
                var status = deltaPct > regressionThresholdPct ? "REGRESSION"
                    : speedup >= 2.0 ? "2x+ FASTER"
                    : speedup >= 1.15 ? "FASTER"
                    : "OK";
                if (deltaPct > regressionThresholdPct) regressions++;
                Console.WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "| `{0}` | {1:F3} | {2:F3} | {3:F2}x | {4:F1} | {5:F1} | {6} |",
                    cur.Id, prev.MedianMs, cur.MedianMs, speedup, prev.AllocatedKb, cur.AllocatedKb, status));
            }
            return regressions > 0 ? 1 : 0;
        }

        return 0;
    }

    private static string ReadGitSha()
    {
        try
        {
            var psi = new ProcessStartInfo("git", "rev-parse --short HEAD")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            using var p = Process.Start(psi);
            var sha = p?.StandardOutput.ReadToEnd().Trim();
            p?.WaitForExit(2000);
            return string.IsNullOrEmpty(sha) ? "unknown" : sha;
        }
        catch
        {
            return "unknown";
        }
    }
}
