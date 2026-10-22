using System.Text;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Trulic.Verification.Smt;
using TrulicDiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Benchmarks;

/// <summary>
/// CLI <c>trulic compile</c> discharge benchmark (#1014): proofs, conjectures,
/// and module VCs as <see cref="VerifyRunner"/> runs them, sequential versus
/// the CLI SMT pool (<see cref="SmtParallelism.DefaultWorkerCount"/>).
/// Isolated dispatcher / module-VC loops keep the compile floor out of the
/// number; the examples corpus is the full CLI path.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class CompileVerifyDischargeBenchmarks
{
    private const int ProofCount = 16;

    private string _tempDir = null!;
    private ModuleDecl _proofModule = null!;
    private string[] _proofPaths = null!;
    private IReadOnlyDictionary<string, ulong> _targetHashes = null!;
    private IReadOnlyList<ModuleDecl> _vcModules = null!;
    private string[] _vcPaths = null!;
    private IReadOnlyList<ModuleVcSubject> _vcSubjects = null!;
    private string[] _exampleFiles = null!;
    private TrulicProjectConfig _sequentialConfig = null!;
    private TrulicProjectConfig _defaultPoolConfig = null!;
    private int _defaultPool;

    [GlobalSetup]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-bench-cli-discharge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _defaultPool = SmtParallelism.DefaultWorkerCount;
        _sequentialConfig = new TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, ConfigSeverityOverride>(),
            Verify: new VerifyConfig(MaxParallelSmt: 1));
        _defaultPoolConfig = new TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, ConfigSeverityOverride>(),
            Verify: new VerifyConfig(MaxParallelSmt: _defaultPool));

        var proofsPath = Path.Combine(_tempDir, "proofs.trulic");
        File.WriteAllText(proofsPath, ManyProofsSource(ProofCount));
        var (proofModule, proofDiags) = TrulicParser.TryParse(File.ReadAllText(proofsPath));
        if (proofModule is null || proofDiags.Any(d => d.Severity == TrulicDiagnosticSeverity.Error))
            throw new InvalidOperationException("Many-proofs corpus failed to parse.");
        _proofModule = proofModule;
        _proofPaths = [proofsPath];
        _targetHashes = LogicHasher.ComputeTargetHashes([_proofModule]);

        var vcPath = Path.Combine(_tempDir, "vcs.trulic");
        File.WriteAllText(vcPath, VcSource);
        var (vcModule, vcDiags) = TrulicParser.TryParse(File.ReadAllText(vcPath));
        if (vcModule is null || vcDiags.Any(d => d.Severity == TrulicDiagnosticSeverity.Error))
            throw new InvalidOperationException("VC corpus failed to parse.");
        _vcModules = [vcModule];
        _vcPaths = [vcPath];
        _vcSubjects = ModuleVcGenerator.CollectSubjects(_vcModules, _vcPaths);
        if (_vcSubjects.Count < 2)
            throw new InvalidOperationException("VC corpus yielded too few subjects for a discharge loop.");

        _exampleFiles = Directory.GetFiles(
            Path.Combine(AppContext.BaseDirectory, "examples"), "*.trulic", SearchOption.AllDirectories);
        if (_exampleFiles.Length == 0)
            throw new InvalidOperationException("examples/ corpus is missing from the benchmark output directory.");

        var sequentialProofs = Dispatcher_Sequential();
        var parallelProofs = Dispatcher_DefaultPool();
        if (sequentialProofs.Results.Count != ProofCount)
            throw new InvalidOperationException($"Expected {ProofCount} proof rows, got {sequentialProofs.Results.Count}.");
        if (Render(sequentialProofs) != Render(parallelProofs))
            throw new InvalidOperationException("Parallel dispatcher disagreed with sequential on the many-proofs corpus.");

        var sequentialVc = ModuleVc_Sequential();
        var parallelVc = ModuleVc_DefaultPool();
        if (RenderVc(sequentialVc) != RenderVc(parallelVc))
            throw new InvalidOperationException("Parallel module-VC discharge disagreed with sequential.");

        AssertNoErrors(VerifyRunner.RunFiles(_exampleFiles, config: _sequentialConfig), "examples sequential");
        AssertNoErrors(VerifyRunner.RunFiles(_exampleFiles, config: _defaultPoolConfig), "examples default pool");
    }

    [GlobalCleanup]
    public void Cleanup() => BenchmarkHelpers.DeleteDirectoryBestEffort(_tempDir);

    [Benchmark(Baseline = true, Description = "Dispatcher: 16 proofs, degree 1")]
    public ProofConjectureDispatcher.Output Dispatcher_Sequential() =>
        ProofConjectureDispatcher.Run(
            [_proofModule], _proofPaths, cache: null, _targetHashes, maxParallelSmt: 1);

    [Benchmark(Description = "Dispatcher: 16 proofs, default SMT pool")]
    public ProofConjectureDispatcher.Output Dispatcher_DefaultPool() =>
        ProofConjectureDispatcher.Run(
            [_proofModule], _proofPaths, cache: null, _targetHashes, maxParallelSmt: _defaultPool);

    [Benchmark(Description = "Dispatcher: 16 proofs, editor SMT pool")]
    public ProofConjectureDispatcher.Output Dispatcher_EditorPool() =>
        ProofConjectureDispatcher.Run(
            [_proofModule], _proofPaths, cache: null, _targetHashes,
            maxParallelSmt: VerificationScheduler.DefaultWorkerCount);

    [Benchmark(Description = "Module VCs: degree 1")]
    public ModuleVcGenerator.Output ModuleVc_Sequential() =>
        ModuleVcGenerator.Discharge(_vcSubjects, maxParallelSmt: 1);

    [Benchmark(Description = "Module VCs: default SMT pool")]
    public ModuleVcGenerator.Output ModuleVc_DefaultPool() =>
        ModuleVcGenerator.Discharge(_vcSubjects, maxParallelSmt: _defaultPool);

    [Benchmark(Description = "trulic compile examples/: degree 1")]
    public VerifyRun Examples_Sequential() =>
        VerifyRunner.RunFiles(_exampleFiles, config: _sequentialConfig);

    [Benchmark(Description = "trulic compile examples/: default SMT pool")]
    public VerifyRun Examples_DefaultPool() =>
        VerifyRunner.RunFiles(_exampleFiles, config: _defaultPoolConfig);

    private static string Render(ProofConjectureDispatcher.Output output) =>
        string.Join('\n', output.Results.Select(r => $"{r.EntryName}|{r.State}|{r.Reason}"));

    private static string RenderVc(ModuleVcGenerator.Output output) =>
        string.Join('\n', output.Results.Select(r => $"{r.EntryName}|{r.State}|{r.Reason}"));

    private static void AssertNoErrors(VerifyRun run, string label)
    {
        var errors = run.Diagnostics
            .Where(d => d.Severity == TrulicDiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException($"{label} produced errors:\n{string.Join('\n', errors)}");
        var bad = run.Results
            .Where(r => r.State is VerificationState.Failed or VerificationState.Unverified)
            .Select(r => $"{r.EntryName} [{r.State}]")
            .ToList();
        if (bad.Count > 0)
            throw new InvalidOperationException($"{label} produced failed/unverified rows:\n{string.Join('\n', bad)}");
    }

    private static string ManyProofsSource(int count)
    {
        var sb = new StringBuilder();
        sb.AppendLine("module Bench.ManyProofs");
        sb.AppendLine();
        for (var i = 0; i < count; i++)
        {
            sb.AppendLine($$"""
                pure F{{i}}(n: Integer): Integer
                  verify "id{{i}}" forall (n) where n >= -1000000000 && n <= 1000000000 {
                    (n) == n
                  }
                {
                  return n;
                }
                """);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private const string VcSource = """
        module Bench.ManyVcs

        type PositiveInt: Integer check value > 0 rejects InvalidValue("must be positive")

        type NonEmpty: String check value.length > 0 rejects InvalidSku("empty")

        error E {
          Bad
          Dead
        }

        pure SafeGuard(n: Integer): Integer
          rejects E
          check n >= 0 rejects E.Bad
        {
          return n;
        }

        pure Sign(n: Integer): Integer {
          return match n {
            _ when n > 0 => 1,
            _ when n < 0 => -1,
          };
        }

        pure Tier(x: Integer): String {
          return table (x) {
            (>= 100) => "hi"
            (< 100) => "lo"
          };
        }
        """;
}
