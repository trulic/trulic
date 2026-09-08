using BenchmarkDotNet.Attributes;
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
    private ModuleDecl _proofModule = null!;
    private string[] _modulePaths = null!;
    private IReadOnlyDictionary<string, ulong> _targetHashes = null!;

    private (ProofBlock Proof, FunctionDecl Function) _integerProof;
    private (ProofBlock Proof, FunctionDecl Function) _decimalProof;
    private (ProofBlock Proof, FunctionDecl Function) _refusedProof;

    private string _cacheParentDir = null!;
    private string _warmCacheDir = null!;
    private string _coldCacheDir = null!;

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

        _integerProof = FindProof("Double");
        _decimalProof = FindProof("Sum");
        _refusedProof = FindProof("SplitBill");

        // Sanity: each engine benchmark must measure the path its name claims.
        AssertOutcome(_integerProof, ProofDischargeEngine.Outcome.Verified);
        AssertOutcome(_decimalProof, ProofDischargeEngine.Outcome.Verified);
        AssertOutcome(_refusedProof, ProofDischargeEngine.Outcome.Refused);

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
    [Benchmark(Description = "Z3 discharge: integer linear proof")]
    public ProofDischargeEngine.Result Smt_IntegerLinearProof() =>
        ProofDischargeEngine.Discharge(_integerProof.Proof, _integerProof.Function, _proofModule);

    /// <summary>Decimal-as-Real encoding (#268): exact decimal arithmetic via Z3 Reals.</summary>
    [Benchmark(Description = "Z3 discharge: decimal Real proof (#268)")]
    public ProofDischargeEngine.Result Smt_DecimalRealProof() =>
        ProofDischargeEngine.Discharge(_decimalProof.Proof, _decimalProof.Function, _proofModule);

    /// <summary>
    /// The #268 refusal predicate: a proof over <c>rounded</c> division must be
    /// refused before Z3 is ever invoked, so this measures the predicate walk only.
    /// </summary>
    [Benchmark(Description = "Refusal predicate: rounded division (#268)")]
    public ProofDischargeEngine.Result Smt_DecimalRefusal() =>
        ProofDischargeEngine.Discharge(_refusedProof.Proof, _refusedProof.Function, _proofModule);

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

    private void AssertOutcome((ProofBlock Proof, FunctionDecl Function) claim, ProofDischargeEngine.Outcome expected)
    {
        var result = ProofDischargeEngine.Discharge(claim.Proof, claim.Function, _proofModule);
        if (result.Outcome != expected)
            throw new InvalidOperationException(
                $"Proof '{claim.Proof.Name}' on '{claim.Function.Name}' discharged as {result.Outcome}, " +
                $"expected {expected} ({result.Detail}); the benchmark would measure the wrong path.");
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
}
