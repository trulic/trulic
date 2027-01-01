using BenchmarkDotNet.Attributes;
using Microsoft.Z3;
using Trulic.Cli;
using Trulic.Cli.CliPolicy;
using Trulic.Cli.ProofChecking;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Smt;

namespace Trulic.Benchmarks;

/// <summary>
/// Z3 proof-runner benchmarks (#207, #200) and decimal SMT encoding (#268).
///
/// <list type="bullet">
///   <item><c>Smt_*</c> — raw <see cref="ProofDischargeEngine"/> discharge per
///   encoding class: linear integer arithmetic, Decimal-as-Real (#268), and
///   a confirmed exact-conversion defect (#1261).</item>
///   <item><c>Dispatcher_*</c> — <see cref="ProofConjectureDispatcher"/> over a
///   proof + conjecture module with no cache, a cold cache (miss + write), and
///   a warm cache (#207 hit path, including the on-disk cache read).</item>
/// </list>
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class ProofDischargeBenchmarks : IDisposable
{
    private const string IncrementalSimplifierName = "propagate-ineqs";

    private ParsedModule _proofModule = null!;
    private BoundModule _proofHir = null!;
    private string[] _modulePaths = null!;
    private IReadOnlyDictionary<string, ulong> _targetHashes = null!;

    private (BoundForall Proof, BoundFunctionDecl Function) _integerProof;
    private (BoundForall Proof, BoundFunctionDecl Function) _decimalProof;
    private (BoundForall Proof, BoundFunctionDecl Function) _defectProof;
    private (BoundForall Proof, BoundFunctionDecl Function) _falseProof;

    private string _cacheParentDir = null!;
    private string _warmCacheDir = null!;
    private string _coldCacheDir = null!;
    private readonly Dictionary<string, string> _exportedQueries = new(StringComparer.Ordinal);
    private ProofLogGenerator _proofLogGenerator = null!;
    private string _queryCaptureDetails = null!;

    [GlobalSetup]
    public void Setup()
    {
        _cacheParentDir = Path.Combine(Path.GetTempPath(), "trulic-bench-proof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_cacheParentDir);

        var (module, diagnostics) = TrulicParser.TryParse(ProofModuleSource);
        if (module is null)
            throw new InvalidOperationException(
                $"Benchmark proof module failed to parse: {string.Join("; ", diagnostics.Select(d => d.Message))}");
        _proofModule = module;
        _proofHir = EngineModules.Bind(_proofModule);
        // Write the source the module path points at: the dispatcher only
        // reads ASTs today, but a path that resolves to a real file keeps the
        // benchmark environment consistent with an actual `trulic compile` run.
        var proofsPath = Path.Combine(_cacheParentDir, "proofs.trulic");
        File.WriteAllText(proofsPath, ProofModuleSource);
        _modulePaths = [proofsPath];
        _targetHashes = LogicHasher.ComputeTargetHashes([_proofModule]);

        var pipelineDirectory = Path.Combine(_cacheParentDir, "pipeline");
        Directory.CreateDirectory(pipelineDirectory);
        File.WriteAllText(Path.Combine(pipelineDirectory, "proofs.trulic"), ExportedProofModuleSource);
        var capturedQueries = new List<ProofExportClaim>();
        var captureRun = VerifyRunner.RunWithProofQueries(
            Directory.GetFiles(pipelineDirectory, "*.trulic"), config: null, configDirectory: null,
            capturedQueries.Add, CancellationToken.None);
        _queryCaptureDetails = "diagnostics="
            + string.Join(" | ", captureRun.Diagnostics.Select(diagnostic =>
                $"{diagnostic.Code}: {diagnostic.Message}"))
            + "; results="
            + string.Join(" | ", captureRun.Results.Select(result =>
                $"{result.EntryName}: {result.State}"));
        foreach (var captured in capturedQueries)
        {
            if (captured.Query is null) continue;
            var key = $"{captured.FunctionName}/{captured.ProofName}";
            var path = Path.Combine(_cacheParentDir, $"query-{captured.ClaimKey:x16}.smt2");
            File.WriteAllText(path, captured.Query.SmtQuery);
            _exportedQueries.Add(key, path);
        }
        _proofLogGenerator = new ProofLogGenerator(
            ProofWorkerProcessFactory.ForAssembly(typeof(CliApp).Assembly.Location));

        _integerProof = FindProof("Double");
        _decimalProof = FindProof("Sum");
        _defectProof = FindProof("SplitBill");
        _falseProof = FindProof("WrongDouble");

        RequireExportedQuery("Double/doubling equals self addition");
        RequireExportedQuery("Max/bounds both");
        RequireExportedQuery("MultirowIdentity/two goals");

        using var registryContext = new Context();
        if (!registryContext.SimplifierNames.Contains(IncrementalSimplifierName, StringComparer.Ordinal))
            throw new InvalidOperationException(
                $"Z3 does not register the '{IncrementalSimplifierName}' incremental simplifier.");

        AssertOutcome(Smt_IntegerLinearProof_Bare(), ProofDischargeEngine.Outcome.Verified);
        AssertOutcome(Smt_IntegerLinearProof_IncrementalSimplifier(), ProofDischargeEngine.Outcome.Verified);
        AssertOutcome(Smt_IntegerLinearProof_InitialValues(), ProofDischargeEngine.Outcome.Verified);
        AssertOutcome(Smt_DecimalRealProof_Bare(), ProofDischargeEngine.Outcome.Verified);
        AssertOutcome(Smt_DecimalRealProof_IncrementalSimplifier(), ProofDischargeEngine.Outcome.Verified);
        AssertOutcome(Smt_DecimalRealProof_InitialValues(), ProofDischargeEngine.Outcome.Verified);
        AssertOutcome(Smt_ExactConversionDefect(), ProofDischargeEngine.Outcome.Failed);

        AssertOutcome(DischargeBare(_falseProof), ProofDischargeEngine.Outcome.Failed);
        AssertOutcome(DischargeWithSimplifier(_falseProof), ProofDischargeEngine.Outcome.Failed);
        AssertOutcome(
            DischargeWithInitialValues(_falseProof, new SmtInitialValue("n", "0")),
            ProofDischargeEngine.Outcome.Failed);

        // Warm cache: discharge once through the dispatcher so every claim
        // key is stored; the warm benchmark then measures pure hits.
        _warmCacheDir = Path.Combine(_cacheParentDir, "warm");
        Directory.CreateDirectory(_warmCacheDir);
        var warmCache = ProofCache.ForRoot(_warmCacheDir);
        ProofConjectureDispatcher.Run([_proofModule], _modulePaths, warmCache, _targetHashes);
        warmCache.Flush();
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    /// <inheritdoc/>
    public void Dispose()
    {
        BenchmarkHelpers.DeleteDirectoryBestEffort(_cacheParentDir);
        GC.SuppressFinalize(this);
    }

    // ----- Raw SMT discharge per encoding class

    /// <summary>Linear integer arithmetic: the SMT tier's bread and butter.</summary>
    [Benchmark(Description = "Z3 discharge: integer proof, bare solver")]
    public ProofDischargeEngine.Result Smt_IntegerLinearProof_Bare() => DischargeBare(_integerProof);

    [Benchmark(Description = "Z3 discharge: integer proof, propagate-ineqs")]
    public ProofDischargeEngine.Result Smt_IntegerLinearProof_IncrementalSimplifier() =>
        DischargeWithSimplifier(_integerProof);

    [Benchmark(Description = "Z3 discharge: integer proof, initial n=0")]
    public ProofDischargeEngine.Result Smt_IntegerLinearProof_InitialValues() =>
        DischargeWithInitialValues(_integerProof, new SmtInitialValue("n", "0"));

    /// <summary>Decimal-as-Real encoding (#268): exact decimal arithmetic via Z3 Reals.</summary>
    [Benchmark(Description = "Z3 discharge: decimal proof, bare solver (#268)")]
    public ProofDischargeEngine.Result Smt_DecimalRealProof_Bare() => DischargeBare(_decimalProof);

    [Benchmark(Description = "Z3 discharge: decimal proof, propagate-ineqs (#268)")]
    public ProofDischargeEngine.Result Smt_DecimalRealProof_IncrementalSimplifier() =>
        DischargeWithSimplifier(_decimalProof);

    [Benchmark(Description = "Z3 discharge: decimal proof, initial a=0, b=0 (#268)")]
    public ProofDischargeEngine.Result Smt_DecimalRealProof_InitialValues() =>
        DischargeWithInitialValues(
            _decimalProof,
            new SmtInitialValue("a", "0"),
            new SmtInitialValue("b", "0"));

    /// <summary>
    /// Settlement cannot make every Decimal input exactly representable after division.
    /// Z3's model reaches the conversion defect, and the run confirms it.
    /// </summary>
    [Benchmark(Description = "Exact Decimal representation obligation")]
    public ProofDischargeEngine.Result Smt_ExactConversionDefect() =>
        ProofDischargeEngine.Discharge(_defectProof.Proof, _defectProof.Function, _proofHir);

    // ----- Checked proof artifacts over canonical queries exported by the runner

    [Benchmark(Description = "Proof artifact: integer query, bare solver")]
    public int ProofArtifact_Integer_Bare() =>
        RunBareExportedQuery("Double/doubling equals self addition");

    [Benchmark(Description = "Proof artifact: integer query, generate log")]
    public Task<long> ProofArtifact_Integer_GenerateAsync() =>
        GenerateExportedProofAsync("Double/doubling equals self addition", check: false);

    [Benchmark(Description = "Proof artifact: integer query, generate and check")]
    public Task<long> ProofArtifact_Integer_GenerateAndCheckAsync() =>
        GenerateExportedProofAsync("Double/doubling equals self addition", check: true);

    [Benchmark(Description = "Proof artifact: decimal query, bare solver")]
    public int ProofArtifact_Decimal_Bare() =>
        RunBareExportedQuery("Max/bounds both");

    [Benchmark(Description = "Proof artifact: decimal query, generate log")]
    public Task<long> ProofArtifact_Decimal_GenerateAsync() =>
        GenerateExportedProofAsync("Max/bounds both", check: false);

    [Benchmark(Description = "Proof artifact: decimal query, generate and check")]
    public Task<long> ProofArtifact_Decimal_GenerateAndCheckAsync() =>
        GenerateExportedProofAsync("Max/bounds both", check: true);

    [Benchmark(Description = "Proof artifact: multirow query, bare solver")]
    public int ProofArtifact_Multirow_Bare() =>
        RunBareExportedQuery("MultirowIdentity/two goals");

    [Benchmark(Description = "Proof artifact: multirow query, generate log")]
    public Task<long> ProofArtifact_Multirow_GenerateAsync() =>
        GenerateExportedProofAsync("MultirowIdentity/two goals", check: false);

    [Benchmark(Description = "Proof artifact: multirow query, generate and check")]
    public Task<long> ProofArtifact_Multirow_GenerateAndCheckAsync() =>
        GenerateExportedProofAsync("MultirowIdentity/two goals", check: true);

    // ----- Dispatcher with and without the proof cache (#207)

    /// <summary>Every claim discharged, nothing cached: the upper bound per run.</summary>
    [Benchmark(Baseline = true, Description = "Dispatcher: no cache")]
    public ProofConjectureDispatcher.Output Dispatcher_NoCache() =>
        ProofConjectureDispatcher.Run([_proofModule], _modulePaths, cache: null, _targetHashes);

    /// <summary>Cold cache: every claim misses, discharges, and is written + flushed to disk.</summary>
    [Benchmark(Description = "Dispatcher: cold cache (miss + write)")]
    public ProofConjectureDispatcher.Output Dispatcher_ColdCache()
    {
        var cache = ProofCache.ForRoot(_coldCacheDir);
        var output = ProofConjectureDispatcher.Run([_proofModule], _modulePaths, cache, _targetHashes);
        cache.Flush();
        return output;
    }

    /// <summary>
    /// Warm cache (#207 hit path): every claim key already stored. Includes
    /// constructing <see cref="ProofCache"/> from disk, as a fresh
    /// <c>trulic compile</c> run would.
    /// </summary>
    [Benchmark(Description = "Dispatcher: warm cache (hits only)")]
    public ProofConjectureDispatcher.Output Dispatcher_WarmCache()
    {
        var cache = ProofCache.ForRoot(_warmCacheDir);
        return ProofConjectureDispatcher.Run([_proofModule], _modulePaths, cache, _targetHashes);
    }

    [IterationSetup(Target = nameof(Dispatcher_ColdCache))]
    public void CreateColdCacheDir()
    {
        _coldCacheDir = Path.Combine(_cacheParentDir, "cold-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_coldCacheDir);
    }

    [IterationCleanup(Target = nameof(Dispatcher_ColdCache))]
    public void DeleteColdCacheDir() => BenchmarkHelpers.DeleteDirectoryBestEffort(_coldCacheDir);

    // ----- Helpers

    private (BoundForall Proof, BoundFunctionDecl Function) FindProof(string functionName)
    {
        var fn = _proofHir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Name == functionName);
        if (fn.Forall.Length == 0)
            throw new InvalidOperationException($"Benchmark function '{functionName}' has no forall blocks.");
        return (fn.Forall[0], fn);
    }

    private static void AssertOutcome(
        ProofDischargeEngine.Result result,
        ProofDischargeEngine.Outcome expected)
    {
        if (result.Outcome != expected)
            throw new InvalidOperationException(
                $"Benchmark proof discharged as {result.Outcome}, expected {expected} ({result.Detail}).");
    }

    private ProofDischargeEngine.Result DischargeBare(
        (BoundForall Proof, BoundFunctionDecl Function) claim) =>
        ProofDischargeEngine.Discharge(claim.Proof, claim.Function, _proofHir);

    private ProofDischargeEngine.Result DischargeWithSimplifier(
        (BoundForall Proof, BoundFunctionDecl Function) claim)
    {
        using var experiment = SolverBounds.UseSimplifierForExperiment(IncrementalSimplifierName);
        return DischargeBare(claim);
    }

    private ProofDischargeEngine.Result DischargeWithInitialValues(
        (BoundForall Proof, BoundFunctionDecl Function) claim,
        params SmtInitialValue[] initialValues)
    {
        using var experiment = SolverBounds.UseInitialValuesForExperiment(initialValues);
        return DischargeBare(claim);
    }

    private void RequireExportedQuery(string key)
    {
        if (!_exportedQueries.ContainsKey(key))
            throw new InvalidOperationException(
                $"Verification did not export benchmark query '{key}'. Available: "
                + string.Join(", ", _exportedQueries.Keys)
                + $". {_queryCaptureDetails}");
    }

    private int RunBareExportedQuery(string key)
    {
        using var context = new Context();
        using var solver = SolverBounds.NewSolver(context);
        var assertions = context.ParseSMTLIB2String(File.ReadAllText(_exportedQueries[key]));
        solver.Assert(assertions);
        var status = solver.Check();
        if (status != Status.UNSATISFIABLE)
            throw new InvalidOperationException($"Bare exported query '{key}' returned {status}.");
        return assertions.Length;
    }

    private async Task<long> GenerateExportedProofAsync(string key, bool check)
    {
        var proofPath = Path.Combine(_cacheParentDir, $"proof-{Guid.NewGuid():N}.smt2");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            var result = check
                ? await _proofLogGenerator.GenerateAndCheckAsync(
                    _exportedQueries[key], proofPath, deadline.Token, CancellationToken.None).ConfigureAwait(false)
                : await _proofLogGenerator.GenerateAsync(
                    _exportedQueries[key], proofPath, deadline.Token, CancellationToken.None).ConfigureAwait(false);
            var expected = check
                ? ProofArtifactStatus.GeneratedAndChecked
                : ProofArtifactStatus.Generated;
            if (result.Status != expected)
            {
                throw new InvalidOperationException(
                    $"Proof artifact query '{key}' returned {result.Status.GetType().Name}, expected {expected.GetType().Name}.");
            }
            return result.ProofLogBytes;
        }
        finally
        {
            if (File.Exists(proofPath)) File.Delete(proofPath);
        }
    }

    // ----- Source: one module covering all three encoding classes plus a
    // conjecture, so the dispatcher benchmarks exercise both claim kinds.
    //
    // Integer bounds discharge checked arithmetic; fractional computations stay Rational.
    // The bounded conversion fixture cannot represent every settled Decimal input.

    private const string ProofModuleSource = """
        module Bench.Proofs

        error MathError { DivideByZero }

        pure Double(n: Integer): Integer
        {
          return n * 2

          verify "doubling equals self addition" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
        }

        pure WrongDouble(n: Integer): Integer
        {
          return n * 2

          verify "doubling adds one" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n + 1
          }
        }

        pure MultirowIdentity(n: Integer): Integer
        {
          return n

          verify "two goals" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n
            (n + 1) == n + 1
          }
        }

        pure Sum(a: Integer, b: Integer): Rational
        {
          return a * 0.25 + b * 0.25

          verify "addition commutes" forall (a, b) where a >= -1000000 && a <= 1000000 && b >= -1000000 && b <= 1000000 {
            (a, b) == b * 0.25 + a * 0.25
          }
          verify "zero is the additive identity" forall (a) where a >= -1000000 && a <= 1000000 {
            (a, 0) == a * 0.25
          }
        }

        pure SplitBill(total: Decimal, parts: Integer): Decimal
          rejects MathError
          check parts != 0 rejects MathError.DivideByZero
        {
          return (total / parts rounded HalfUp to 2).toDecimalExact()

          verify "splitting never increases the total" forall (total) where total >= 0.0 {
            (total, 2) <= total
          }
        }

        pure ApplyDiscount(amount: Decimal, rate: Decimal): Rational
        {
          return amount * (1.0 - rate)

          verify "zero rate is the identity" forall (amount) {
            (amount, 0.0) == amount
          }
          verify "bounded rate never inflates the amount" forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && rate <= 1.0 {
            (amount, rate) <= amount
          }
        }
        """;

    private const string ExportedProofModuleSource = """
        module Bench.ExportedProofs

        pure Double(n: Integer): Integer
        {
          return n * 2

          verify "integer" { (3) == 6 }
          verify "doubling equals self addition" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
        }

        pure Max(a: Decimal, b: Decimal): Decimal
        {
          return a > b ? a : b

          verify "decimal" { (1.25, 2.50) == 2.50 }
          verify "bounds both" forall (a, b) {
            (a, b) >= a
            (a, b) >= b
          }
        }

        pure MultirowIdentity(n: Integer): Integer
        {
          return n

          verify "multirow" { (4) == 4 }
          verify "two goals" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n
            (n + 1) == n + 1
          }
        }
        """;
}
