using System.Collections.Concurrent;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Verification;

namespace Trulic.Benchmarks;

/// <summary>
/// The per-publish cost of the editor's diagnostics path, and the
/// whole-project emit inference behind it (#602).
///
/// <para>Both are paid on the editor's hot path and both scale with the
/// WORKSPACE rather than with the edited file, which is what makes them worth
/// a standing measurement: <c>textDocument/publishDiagnostics</c> runs once per
/// file per settle, so a whole-project step inside it is multiplied by the
/// module count a second time.</para>
///
/// <para>The module count is a parameter rather than a fixed corpus so the
/// SHAPE of the curve is visible — a step that is linear in the workspace and
/// one that is quadratic in it look identical at a single size.</para>
/// </summary>
[MemoryDiagnoser]
public class DiagnosticsPublishBenchmarks : IDisposable
{
    /// <summary>Workspace sizes, spanning the range where a super-linear term
    /// separates from a linear one.</summary>
    [Params(8, 32)]
    public int ModuleCount { get; set; }

    private List<SourceModule> _sources = null!;
    private List<ParsedModule> _modules = null!;
    private IReadOnlyDictionary<string, ParsedModule> _lookup = null!;
    private LiveVerificationCoordinator _coordinator = null!;
    private RecordingPublisher _publisher = null!;
    private string _editedFile = null!;

    // One module per file, each importing the one before it, so the import
    // closure deepens with the workspace instead of staying a flat set of
    // independent modules. Every module carries a function whose two verify
    // rows share a trace, so the trace-coverage check has something to report
    // and the publish path runs end to end rather than returning early.
    private static string ModuleSource(int index) =>
        $"module Bench.M{index}\n\n"
        + (index == 0 ? "" : $"import Bench.M{index - 1} {{ Flag{index - 1} }}\n\n")
        + $"type Flag{index}: Boolean\n\n"
        + $"union Event{index} {{\n  Raised\n}}\n\n"
        + $"pure Classify{index}(n: Flag{index}, k: Integer): Integer\n"
        + "{\n"
        + "  if (k > 100) { return 4; }\n"
        + "  if (k > 50)  { return 3; }\n"
        + "  if (k > 25)  { return 2; }\n"
        + "  return match n {\n    true => 1\n    false => 0\n  };\n"
        + "\n"
        + "  verify \"row 1\" {\n    (true, 10) == 1\n  }\n"
        + "\n"
        + "  verify \"row 2\" {\n    (true, 10) == 1\n  }\n"
        + "}\n";

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _sources = Enumerable.Range(0, ModuleCount)
            .Select(i => SourceModule.Parse(ModuleSource(i)))
            .ToList();
        _modules = _sources.Select(s => s.Module).ToList();
        // First-wins by module name, matching the lookup the emitters hand in.
        var lookup = new Dictionary<string, ParsedModule>(StringComparer.Ordinal);
        foreach (var m in _modules)
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = m;
        _lookup = lookup;

        _publisher = new RecordingPublisher();
        _coordinator = new LiveVerificationCoordinator(_publisher, configuredSeverities: null);
        for (var i = 0; i < ModuleCount; i++)
            await _coordinator.OnDocumentChangedAsync($"bench-{i}.trulic", _sources[i]);
        _editedFile = $"bench-{ModuleCount - 1}.trulic";
    }

    /// <summary>
    /// One publish for one file, with the whole workspace as the resolution
    /// closure — the shape <c>BuildMergedDiagnostics</c> drives. Scales with the
    /// workspace, not with the edited file.
    /// </summary>
    [Benchmark(Description = "ExtraDiagnosticsForFile (one publish, whole-workspace closure)")]
    public int PublishOneFile() =>
        _coordinator.ExtraDiagnosticsForFile(_editedFile, () => _sources).Count;

    /// <summary>
    /// The publish path for a file the coordinator holds no results for — the
    /// common case, and the one that must not pay for the closure at all.
    /// </summary>
    [Benchmark(Description = "ExtraDiagnosticsForFile (no results: early return)")]
    public int PublishUntrackedFile() =>
        _coordinator.ExtraDiagnosticsForFile("bench-absent.trulic", () => _sources).Count;

    /// <summary>
    /// The whole-project emit inference, run once per module the way the
    /// emitters run it. This is the loop whose per-function binder walk was
    /// quadratic in the module's function count.
    /// </summary>
    [Benchmark(Description = "InferEmits over the whole project")]
    public int InferEmitsWholeProject()
    {
        var total = 0;
        foreach (var module in _modules)
            total += IntentInferrer.InferEmits(module, _modules, _lookup).Count;
        return total;
    }

    public void Dispose()
    {
        _coordinator?.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class RecordingPublisher : ILiveDecorationPublisher
    {
        private readonly ConcurrentQueue<LiveDecorationsParams> _notifications = new();
        public void Publish(LiveDecorationsParams payload) => _notifications.Enqueue(payload);
    }
}
