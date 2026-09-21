using BenchmarkDotNet.Attributes;
using Microsoft.Z3;
using Trulic.Cli;
using Trulic.Cli.ProofChecking;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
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
///   the refusal predicate (#268's "honest no" — must never reach Z3).</item>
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

    private ModuleDecl _proofModule = null!;
    private string[] _modulePaths = null!;
    private IReadOnlyDictionary<string, ulong> _targetHashes = null!;

    private (ProofBlock Proof, FunctionDecl Function) _integerProof;
    private (ProofBlock Proof, FunctionDecl Function) _decimalProof;
    private (ProofBlock Proof, FunctionDecl Function) _refusedProof;
    private (ProofBlock Proof, FunctionDecl Function) _falseProof;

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
        // Write the source the module path points at: the dispatcher only
        // reads ASTs today, but a path that resolves to a real file keeps the
        // benchmark environment consistent with an actual `compile verify` run.
        var proofsPath = Path.Combine(_cacheParentDir, "proofs.trulic");
        File.WriteAllText(proofsPath, ProofModuleSource);
        _modulePaths = [proofsPath];
        _targetHashes = LogicHasher.ComputeTargetHashes([_proofModule]);

        var pipelineDirectory = Path.Combine(_cacheParentDir, "pipeline");
        Directory.CreateDirectory(pipelineDirectory);
        File.WriteAllText(Path.Combine(pipelineDirectory, "proofs.trulic"), ExportedProofModuleSource);
        var capturedQueries = new List<VerifiedProofQuery>();
        var captureRun = VerifyRunner.RunWithProofQueries(
            pipelineDirectory, config: null, capturedQueries.Add, CancellationToken.None);
        _queryCaptureDetails = "diagnostics="
            + string.Join(" | ", captureRun.Diagnostics.Select(diagnostic =>
                $"{diagnostic.Code}: {diagnostic.Message}"))
            + "; results="
            + string.Join(" | ", captureRun.Results.Select(result =>
                $"{result.EntryName}: {result.State}"));
        foreach (var captured in capturedQueries)
        {
            var key = $"{captured.FunctionName}/{captured.ProofName}";
            var path = Path.Combine(_cacheParentDir, $"query-{captured.ClaimKey:x16}.smt2");
            File.WriteAllText(path, captured.SmtQuery);
            _exportedQueries.Add(key, path);
        }
        _proofLogGenerator = new ProofLogGenerator(
            ProofWorkerProcessFactory.ForAssembly(typeof(CliApp).Assembly.Location));

        _integerProof = FindProof("Double");
        _decimalProof = FindProof("Sum");
        _refusedProof = FindProof("SplitBill");
        _falseProof = FindProof("WrongDouble");

        RequireExportedQuery("Double/doubling equals self addition");
        RequireExportedQuery("Sum/addition commutes");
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
        AssertOutcome(Smt_DecimalRefusal(), ProofDischargeEngine.Outcome.Refused);

        AssertOutcome(DischargeBare(_falseProof), ProofDischargeEngine.Outcome.Failed);
        AssertOutcome(DischargeWithSimplifier(_falseProof), ProofDischargeEngine.Outcome.Failed);
        AssertOutcome(
            DischargeWithInitialValues(_falseProof, (solver, ctx) =>
                SetInitialValue(solver, ctx.MkIntConst("n"), ctx.MkInt(0))),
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
        DischargeWithInitialValues(_integerProof, (solver, ctx) =>
            SetInitialValue(solver, ctx.MkIntConst("n"), ctx.MkInt(0)));

    /// <summary>Decimal-as-Real encoding (#268): exact decimal arithmetic via Z3 Reals.</summary>
    [Benchmark(Description = "Z3 discharge: decimal proof, bare solver (#268)")]
    public ProofDischargeEngine.Result Smt_DecimalRealProof_Bare() => DischargeBare(_decimalProof);

    [Benchmark(Description = "Z3 discharge: decimal proof, propagate-ineqs (#268)")]
    public ProofDischargeEngine.Result Smt_DecimalRealProof_IncrementalSimplifier() =>
        DischargeWithSimplifier(_decimalProof);

    [Benchmark(Description = "Z3 discharge: decimal proof, initial a=0, b=0 (#268)")]
    public ProofDischargeEngine.Result Smt_DecimalRealProof_InitialValues() =>
        DischargeWithInitialValues(_decimalProof, (solver, ctx) =>
        {
            SetInitialValue(solver, ctx.MkRealConst("a"), ctx.MkReal(0));
            SetInitialValue(solver, ctx.MkRealConst("b"), ctx.MkReal(0));
        });

    /// <summary>
    /// The #268 refusal predicate: a proof over <c>rounded</c> division must be
    /// refused before Z3 is ever invoked, so this measures the predicate walk only.
    /// </summary>
    [Benchmark(Description = "Refusal predicate: rounded division (#268)")]
    public ProofDischargeEngine.Result Smt_DecimalRefusal() =>
        ProofDischargeEngine.Discharge(_refusedProof.Proof, _refusedProof.Function, _proofModule);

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
        RunBareExportedQuery("Sum/addition commutes");

    [Benchmark(Description = "Proof artifact: decimal query, generate log")]
    public Task<long> ProofArtifact_Decimal_GenerateAsync() =>
        GenerateExportedProofAsync("Sum/addition commutes", check: false);

    [Benchmark(Description = "Proof artifact: decimal query, generate and check")]
    public Task<long> ProofArtifact_Decimal_GenerateAndCheckAsync() =>
        GenerateExportedProofAsync("Sum/addition commutes", check: true);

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
    /// <c>compile verify</c> run would.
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

    private (ProofBlock Proof, FunctionDecl Function) FindProof(string functionName)
    {
        var fn = _proofModule.Declarations.OfType<FunctionDecl>().Single(f => f.Name == functionName);
        if (fn.ProofBlocks.Count == 0)
            throw new InvalidOperationException($"Benchmark function '{functionName}' has no proof blocks.");
        return (fn.ProofBlocks[0], fn);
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
        (ProofBlock Proof, FunctionDecl Function) claim) =>
        ProofDischargeEngine.Discharge(claim.Proof, claim.Function, _proofModule);

    private ProofDischargeEngine.Result DischargeWithSimplifier(
        (ProofBlock Proof, FunctionDecl Function) claim)
    {
        using var experiment = SolverBounds.UseSolverSetupForExperiment((ctx, target) =>
        {
            using var simplifier = ctx.MkSimplifier(IncrementalSimplifierName);
            target.Replace(ctx.MkSolver(target.Solver, simplifier));
        });
        return DischargeBare(claim);
    }

    private ProofDischargeEngine.Result DischargeWithInitialValues(
        (ProofBlock Proof, FunctionDecl Function) claim,
        Action<Solver, Context> setValues)
    {
        using var experiment = SolverBounds.UseSolverSetupForExperiment((ctx, target) =>
            setValues(target.Solver, ctx));
        return DischargeBare(claim);
    }

    private static void SetInitialValue(Solver solver, Expr variable, Expr value)
    {
        using (variable)
        using (value)
            solver.SetInitialValue(variable, value);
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
                ? ProofLogGenerationStatus.GeneratedAndChecked
                : ProofLogGenerationStatus.Generated;
            if (result.Status != expected)
            {
                throw new InvalidOperationException(
                    $"Proof artifact query '{key}' returned {result.Status}, expected {expected}.");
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
    // `Sum`'s commutativity proof carries a `where` bound for the same reason
    // `Double`'s does: `a + b` over the whole Decimal range can overflow, and
    // a claim whose defect-freedom side cannot be discharged is `Refused`
    // without reaching the encoding this benchmark exists to measure
    // (ADR-0009). The bound states the domain; it does not weaken what the
    // Decimal-as-Real path costs, which is what `Smt_Decimal` times.

    private const string ProofModuleSource = """
        module Bench.Proofs

        error MathError { DivideByZero }

        pure Double(n: Integer): Integer
          proof "doubling equals self addition" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
        {
          return n * 2;
        }

        pure WrongDouble(n: Integer): Integer
          proof "doubling adds one" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n + 1
          }
        {
          return n * 2;
        }

        pure MultirowIdentity(n: Integer): Integer
          proof "two goals" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n
            (n + 1) == n + 1
          }
        {
          return n;
        }

        pure Sum(a: Decimal, b: Decimal): Decimal
          proof "addition commutes" forall (a, b) where a >= -1000000.0 && a <= 1000000.0 && b >= -1000000.0 && b <= 1000000.0 {
            (a, b) == b + a
          }
          proof "zero is the additive identity" forall (a) {
            (a, 0.0) == a
          }
        {
          return a + b;
        }

        pure SplitBill(total: Decimal, parts: Integer): Decimal
          rejects MathError
          check parts != 0 rejects MathError.DivideByZero
          proof "splitting never increases the total" forall (total) where total >= 0.0 {
            (total, 2) <= total
          }
        {
          return total / parts rounded HalfUp to 2;
        }

        pure ApplyDiscount(amount: Decimal, rate: Decimal): Decimal
          proof "zero rate is the identity" forall (amount) {
            (amount, 0.0) == amount
          }
          conjecture "bounded rate never inflates the amount" forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && rate <= 1.0 {
            (amount, rate) <= amount
          }
        {
          return amount * (1.0 - rate);
        }
        """;

    private const string ExportedProofModuleSource = """
        module Bench.ExportedProofs

        pure Double(n: Integer): Integer
          verify "integer" { (3) == 6 }
          proof "doubling equals self addition" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
        {
          return n * 2;
        }

        pure Sum(a: Decimal, b: Decimal): Decimal
          verify "decimal" { (1.25, 2.50) == 3.75 }
          proof "addition commutes" forall (a, b) where a >= -1000000.0 && a <= 1000000.0 && b >= -1000000.0 && b <= 1000000.0 {
            (a, b) == b + a
          }
        {
          return a + b;
        }

        pure MultirowIdentity(n: Integer): Integer
          verify "multirow" { (4) == 4 }
          proof "two goals" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n
            (n + 1) == n + 1
          }
        {
          return n;
        }
        """;
}
