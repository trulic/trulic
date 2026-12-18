using System.Text;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using TrulicDiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Benchmarks;

/// <summary>
/// Measures <see cref="MutationOutcomeCache.Key"/> with variants and selected
/// rows prepared outside the timed methods. The <c>_Baseline</c> methods time
/// the production path (<see cref="LogicHasher.BaselineHashState"/>, used by
/// <see cref="MutationRunner"/>); the <c>_Full</c> methods time
/// <c>Key(IReadOnlyList&lt;ParsedModule&gt;, ...)</c> as a reference path (only
/// tests call it) and serve the full-vs-baseline
/// equality check in setup. Covers a small dependency set inside a multi-module
/// system, several row subjects sharing a large cross-module dependency graph,
/// and wide fan-in (64 row subjects over 600 reached declarations).
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class MutationOutcomeCacheKeyBenchmarks
{
    private string _root = null!;
    private MutationOutcomeCache _cache = null!;

    private IReadOnlyList<ParsedModule> _smallSubstituted = null!;
    private LogicHasher.BaselineHashState _smallBaseline = null!;
    private ParsedModule _smallReplacement = null!;
    private string _smallTargetFqn = null!;
    private (string TargetFunction, string EntryName)[] _smallSelected = null!;

    private IReadOnlyList<ParsedModule> _sharedSubstituted = null!;
    private LogicHasher.BaselineHashState _sharedBaseline = null!;
    private ParsedModule _sharedReplacement = null!;
    private string _sharedTargetFqn = null!;
    private (string TargetFunction, string EntryName)[] _sharedSelected = null!;

    private IReadOnlyList<ParsedModule> _wideSubstituted = null!;
    private LogicHasher.BaselineHashState _wideBaseline = null!;
    private ParsedModule _wideReplacement = null!;
    private string _wideTargetFqn = null!;
    private (string TargetFunction, string EntryName)[] _wideSelected = null!;

    [GlobalSetup]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "trulic-bench-mutation-key-" + Guid.NewGuid().ToString("N"));
        _cache = MutationOutcomeCache.ForRoot(_root, "bench");

        SetupSmallDependencySet();
        SetupSharedLargeDependencyGraph();
        SetupWideFanIn();
    }

    [GlobalCleanup]
    public void Cleanup() => BenchmarkHelpers.DeleteDirectoryBestEffort(_root);

    /// <summary>
    /// Full key path: one target and its own rows inside a 16-module system
    /// where 15 modules are unreached.
    /// </summary>
    [Benchmark(Description = "Key(substituted): small dependency set")]
    public string? SmallDependencySet_Full() =>
        _cache.Key(_smallSubstituted, _smallTargetFqn, _smallSelected);

    /// <summary>
    /// BaselineHashState key path on the 16-module small dependency set.
    /// </summary>
    [Benchmark(Description = "Key(baseline): small dependency set")]
    public string? SmallDependencySet_Baseline() =>
        _cache.Key(_smallBaseline, 0, _smallReplacement, _smallTargetFqn, _smallSelected);

    /// <summary>
    /// Full key path: one target and nine row subjects whose closures overlap
    /// across a 10-module shared dependency graph.
    /// </summary>
    [Benchmark(Description = "Key(substituted): shared large graph")]
    public string? SharedLargeDependencyGraph_Full() =>
        _cache.Key(_sharedSubstituted, _sharedTargetFqn, _sharedSelected);

    /// <summary>
    /// BaselineHashState key path on the 10-module shared dependency graph.
    /// </summary>
    [Benchmark(Description = "Key(baseline): shared large graph")]
    public string? SharedLargeDependencyGraph_Baseline() =>
        _cache.Key(_sharedBaseline, 0, _sharedReplacement, _sharedTargetFqn, _sharedSelected);

    /// <summary>
    /// Full key path: wide fan-in with 64 caller row subjects sharing a
    /// 20-module, 600-declaration dependency graph.
    /// </summary>
    [Benchmark(Description = "Key(substituted): wide fan-in (64 subjects / 600 decls)")]
    public string? WideFanIn_Full() =>
        _cache.Key(_wideSubstituted, _wideTargetFqn, _wideSelected);

    /// <summary>
    /// BaselineHashState key path on the 64-subject, 600-declaration wide fan-in fixture.
    /// </summary>
    [Benchmark(Description = "Key(baseline): wide fan-in (64 subjects / 600 decls)")]
    public string? WideFanIn_Baseline() =>
        _cache.Key(_wideBaseline, 0, _wideReplacement, _wideTargetFqn, _wideSelected);

    private void SetupSmallDependencySet()
    {
        const int moduleCount = 16;
        const int funcsPerModule = 8;
        var sources = new List<string>(moduleCount);

        var m0 = new StringBuilder();
        m0.AppendLine("module Bench.KeySmall.M0");
        m0.AppendLine();
        m0.AppendLine("private pure Helper(n: Integer): Integer {");
        m0.AppendLine("  return n + 1;");
        m0.AppendLine("}");
        m0.AppendLine();
        m0.AppendLine("pure Target(n: Integer): Integer {");
        m0.AppendLine("  if (n > 0) {");
        m0.AppendLine("    return Helper(n) + 1;");
        m0.AppendLine("  }");
        m0.AppendLine("  return Helper(n);");
        m0.AppendLine();
        m0.AppendLine("  verify \"small\" {");
        m0.AppendLine("    (1) == 3");
        m0.AppendLine("    (0) == 1");
        m0.AppendLine("  }");
        m0.AppendLine("}");
        for (var k = 2; k < funcsPerModule; k++)
        {
            m0.AppendLine();
            m0.AppendLine($"private pure Extra{k}(n: Integer): Integer {{");
            m0.AppendLine($"  return n + {k};");
            m0.AppendLine("}");
        }
        sources.Add(m0.ToString());

        for (var m = 1; m < moduleCount; m++)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"module Bench.KeySmall.M{m}");
            sb.AppendLine();
            for (var k = 0; k < funcsPerModule; k++)
            {
                var body = k + 1 < funcsPerModule ? $"F{k + 1}(n) + 1" : $"n + {m}";
                var visibility = k == 0 ? "" : "private ";
                sb.AppendLine($"{visibility}pure F{k}(n: Integer): Integer {{");
                sb.AppendLine($"  return {body};");
                if (k == 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("  verify \"unused\" {");
                    sb.AppendLine($"    (0) == {m + funcsPerModule - 1}");
                    sb.AppendLine("  }");
                }
                sb.AppendLine("}");
                sb.AppendLine();
            }
            sources.Add(sb.ToString());
        }

        var (analyzed, parsedSmall) = AnalyzeClean(sources, "small");
        _smallTargetFqn = "Bench.KeySmall.M0.Target";
        _smallBaseline = LogicHasher.CreateBaselineHashState(analyzed);
        (_smallSubstituted, _smallReplacement) = FirstVariantSubstituted(analyzed, parsedSmall, 0, _smallTargetFqn);
        _smallSelected =
        [
            (_smallTargetFqn, "small:0"),
            (_smallTargetFqn, "small:1"),
        ];

        AssertKeyReady(_smallSubstituted, _smallBaseline, 0, _smallReplacement, _smallTargetFqn, _smallSelected, "small");
    }

    private void SetupSharedLargeDependencyGraph()
    {
        const int coreModules = 10;
        const int funcsPerCore = 8;
        const int callerModules = 2;
        const int callersPerModule = 4;

        var sources = new List<string>(coreModules + callerModules);

        // M0..M9 form a connected cross-module dependency DAG; M0.Target sits at
        // the top and transitively reaches every function across M0..M9.
        for (var m = 0; m < coreModules; m++)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"module Bench.KeyShared.M{m}");
            if (m + 1 < coreModules)
                sb.AppendLine($"import Bench.KeyShared.M{m + 1} as Next");
            sb.AppendLine();

            for (var k = 0; k < funcsPerCore; k++)
            {
                var name = m == 0 && k == 0 ? "Target" : $"M{m}F{k}";
                var visibility = k == 0 ? "" : "private ";
                sb.AppendLine($"{visibility}pure {name}(n: Integer): Integer {{");
                if (m == 0 && k == 0)
                {
                    sb.AppendLine("  if (n > 0) {");
                    sb.AppendLine("    return M0F1(n) + 2;");
                    sb.AppendLine("  }");
                    sb.AppendLine("  return M0F1(n) + 1;");
                }
                else if (k + 1 < funcsPerCore)
                {
                    sb.AppendLine($"  return M{m}F{k + 1}(n) + 1;");
                }
                else if (m + 1 < coreModules)
                {
                    sb.AppendLine($"  return Next.M{m + 1}F0(n) + 1;");
                }
                else
                {
                    sb.AppendLine("  return n + 1;");
                }
                if (m == 0 && k == 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("  verify \"target\" {");
                    sb.AppendLine("    (1) == 82");
                    sb.AppendLine("    (0) == 80");
                    sb.AppendLine("  }");
                }
                else if (k == 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("  verify \"entry\" {");
                    sb.AppendLine($"    (0) == {(coreModules - m) * funcsPerCore}");
                    sb.AppendLine("  }");
                }
                sb.AppendLine("}");
                sb.AppendLine();
            }
            sources.Add(sb.ToString());
        }

        var selected = new List<(string TargetFunction, string EntryName)>
        {
            ("Bench.KeyShared.M0.Target", "target:0"),
            ("Bench.KeyShared.M0.Target", "target:1"),
        };

        // Two caller modules with 8 subjects total, each calling M0.Target and
        // carrying two rows so all 9 subjects share the large M0..M9 closure.
        for (var cm = 0; cm < callerModules; cm++)
        {
            var modName = $"Bench.KeyShared.C{cm}";
            var sb = new StringBuilder();
            sb.AppendLine($"module {modName}");
            sb.AppendLine("import Bench.KeyShared.M0 as Core");
            sb.AppendLine();

            for (var c = 0; c < callersPerModule; c++)
            {
                var offset = cm * callersPerModule + c + 1;
                var fnName = $"Caller{c}";
                sb.AppendLine($"pure {fnName}(n: Integer): Integer {{");
                sb.AppendLine($"  return Core.Target(n) + {offset};");
                sb.AppendLine();
                sb.AppendLine($"  verify \"caller-{c}\" {{");
                sb.AppendLine($"    (1) == {82 + offset}");
                sb.AppendLine($"    (0) == {80 + offset}");
                sb.AppendLine("  }");
                sb.AppendLine("}");
                sb.AppendLine();

                var fqn = $"{modName}.{fnName}";
                selected.Add((fqn, $"caller-{c}:0"));
                selected.Add((fqn, $"caller-{c}:1"));
            }
            sources.Add(sb.ToString());
        }

        var (analyzed, parsedShared) = AnalyzeClean(sources, "shared");
        _sharedTargetFqn = "Bench.KeyShared.M0.Target";
        _sharedBaseline = LogicHasher.CreateBaselineHashState(analyzed);
        (_sharedSubstituted, _sharedReplacement) = FirstVariantSubstituted(analyzed, parsedShared, 0, _sharedTargetFqn);
        _sharedSelected = selected.ToArray();

        AssertKeyReady(_sharedSubstituted, _sharedBaseline, 0, _sharedReplacement, _sharedTargetFqn, _sharedSelected, "shared");
    }

    private void SetupWideFanIn()
    {
        const int coreModules = 20;
        const int funcsPerCore = 30;
        const int callerModules = 4;
        const int callersPerModule = 16;
        const int totalCoreDecls = coreModules * funcsPerCore; // 600 declarations

        var sources = new List<string>(coreModules + callerModules);

        for (var m = 0; m < coreModules; m++)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"module Bench.KeyWide.M{m}");
            if (m + 1 < coreModules)
                sb.AppendLine($"import Bench.KeyWide.M{m + 1} as Next");
            sb.AppendLine();

            for (var k = 0; k < funcsPerCore; k++)
            {
                var name = m == 0 && k == 0 ? "Target" : $"W{m}F{k}";
                var visibility = k == 0 ? "" : "private ";
                sb.AppendLine($"{visibility}pure {name}(n: Integer): Integer {{");
                if (m == 0 && k == 0)
                {
                    sb.AppendLine("  if (n > 0) {");
                    sb.AppendLine("    return W0F1(n) + 2;");
                    sb.AppendLine("  }");
                    sb.AppendLine("  return W0F1(n) + 1;");
                }
                else if (k + 1 < funcsPerCore)
                {
                    sb.AppendLine($"  return W{m}F{k + 1}(n) + 1;");
                }
                else if (m + 1 < coreModules)
                {
                    sb.AppendLine($"  return Next.W{m + 1}F0(n) + 1;");
                }
                else
                {
                    sb.AppendLine("  return n + 1;");
                }
                if (m == 0 && k == 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("  verify \"target\" {");
                    sb.AppendLine($"    (1) == {totalCoreDecls + 2}");
                    sb.AppendLine($"    (0) == {totalCoreDecls}");
                    sb.AppendLine("  }");
                }
                else if (k == 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("  verify \"entry\" {");
                    sb.AppendLine($"    (0) == {(coreModules - m) * funcsPerCore}");
                    sb.AppendLine("  }");
                }
                sb.AppendLine("}");
                sb.AppendLine();
            }
            sources.Add(sb.ToString());
        }

        var selected = new List<(string TargetFunction, string EntryName)>(callerModules * callersPerModule * 2);
        for (var cm = 0; cm < callerModules; cm++)
        {
            var modName = $"Bench.KeyWide.C{cm}";
            var sb = new StringBuilder();
            sb.AppendLine($"module {modName}");
            sb.AppendLine("import Bench.KeyWide.M0 as Core");
            sb.AppendLine();

            for (var c = 0; c < callersPerModule; c++)
            {
                var offset = cm * callersPerModule + c + 1;
                var fnName = $"Caller{c}";
                sb.AppendLine($"pure {fnName}(n: Integer): Integer {{");
                sb.AppendLine($"  return Core.Target(n) + {offset};");
                sb.AppendLine();
                sb.AppendLine($"  verify \"wide-{c}\" {{");
                sb.AppendLine($"    (1) == {totalCoreDecls + 2 + offset}");
                sb.AppendLine($"    (0) == {totalCoreDecls + offset}");
                sb.AppendLine("  }");
                sb.AppendLine("}");
                sb.AppendLine();

                var fqn = $"{modName}.{fnName}";
                selected.Add((fqn, $"wide-{c}:0"));
                selected.Add((fqn, $"wide-{c}:1"));
            }
            sources.Add(sb.ToString());
        }

        var (analyzed, parsedWide) = AnalyzeClean(sources, "wide");
        _wideTargetFqn = "Bench.KeyWide.M0.Target";
        _wideBaseline = LogicHasher.CreateBaselineHashState(analyzed);
        (_wideSubstituted, _wideReplacement) = FirstVariantSubstituted(analyzed, parsedWide, 0, _wideTargetFqn);
        _wideSelected = selected.ToArray();

        AssertKeyReady(_wideSubstituted, _wideBaseline, 0, _wideReplacement, _wideTargetFqn, _wideSelected, "wide");
    }

    private static (List<ParsedModule> Analyzed, List<SourceModule> Parsed) AnalyzeClean(IReadOnlyList<string> sources, string corpus)
    {
        var parsed = new List<SourceModule>(sources.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            var (module, diagnostics) = SourceModule.TryParse(sources[i]);
            if (module is null || diagnostics.Any(d => d.Severity == TrulicDiagnosticSeverity.Error))
                throw new InvalidOperationException($"Benchmark corpus '{corpus}' module {i} failed to parse.");
            parsed.Add(module);
        }

        var analysis = SemanticAnalyzer.Analyze(parsed.Select(source => source.Module).ToList());
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == TrulicDiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                $"Benchmark corpus '{corpus}' is not analysis-clean:\n" + string.Join("\n", errors));
        return (analysis.Modules.ToList(), parsed);
    }

    private static (List<ParsedModule> Substituted, ParsedModule Replacement) FirstVariantSubstituted(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<SourceModule> parsed, int moduleIndex, string targetFqn)
    {
        var variants = MutationVariantGenerator.Generate(modules[moduleIndex], modules, parsed[moduleIndex]);
        var variant = variants.FirstOrDefault(v => string.Equals(v.TargetFqn, targetFqn, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"No mutation variant generated for '{targetFqn}'.");

        var substituted = new List<ParsedModule>(modules.Count);
        for (var i = 0; i < modules.Count; i++)
            substituted.Add(i == moduleIndex ? variant.Module : modules[i]);
        return (substituted, variant.Module);
    }

    private void AssertKeyReady(
        IReadOnlyList<ParsedModule> substituted,
        LogicHasher.BaselineHashState baseline,
        int moduleIndex,
        ParsedModule replacement,
        string targetFqn,
        (string TargetFunction, string EntryName)[] selected,
        string corpus)
    {
        var fullKey = _cache.Key(substituted, targetFqn, selected);
        var baselineKey = _cache.Key(baseline, moduleIndex, replacement, targetFqn, selected);
        if (string.IsNullOrEmpty(fullKey) || fullKey.Length != 64)
            throw new InvalidOperationException(
                $"Benchmark corpus '{corpus}' produced an invalid cache key: '{fullKey ?? "<null>"}'.");
        if (!string.Equals(fullKey, baselineKey, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"Benchmark corpus '{corpus}' baseline key '{baselineKey ?? "<null>"}' diverged from full key '{fullKey}'.");
    }
}
