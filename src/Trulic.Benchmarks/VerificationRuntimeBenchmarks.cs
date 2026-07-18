using System.Runtime.Loader;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using Trulic.Verification;
using Trulic.Verification.Internal;
using TrulicDiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Benchmarks;

/// <summary>
/// In-process verification runtime benchmarks (#264, ADR-0002): the full
/// <c>compile verify</c> pipeline (parse → analyze → emit → Roslyn compile →
/// manifest load → execute → trace check → proof discharge → module VCs)
/// per verification surface, plus per-phase isolation.
///
/// <list type="bullet">
///   <item>Function verifies at two scales — the marginal cost between them
///   isolates per-entry execution cost from the fixed Roslyn-compile floor.</item>
///   <item>Transition verifies (#261) and projection verifies (#262) — the
///   surfaces v0.2 added on top of function verifies.</item>
///   <item>The shipped <c>examples/</c> corpus — the realistic mixed case
///   (cross-module imports, traits, transitions, projections, proofs,
///   conjectures).</item>
///   <item><c>Phase_*</c> — direct stage measurements through the pipeline
///   internals (InternalsVisibleTo): C# emission, Roslyn compilation, and
///   pure entry execution on an already-loaded manifest.</item>
/// </list>
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class VerificationRuntimeBenchmarks
{
    private string _tempDir = null!;
    private string[] _singleVerifyFiles = null!;
    private string[] _fiftyVerifyFiles = null!;
    private string[] _transitionFiles = null!;
    private string[] _projectionFiles = null!;
    private string[] _exampleFiles = null!;

    // Phase-isolation state: the fifty-verify corpus parsed, emitted, and
    // loaded once so each phase benchmark measures only its own stage.
    private IReadOnlyList<ModuleDecl> _fiftyModules = null!;
    private List<(string HintName, string SourceText)> _fiftySources = null!;
    private MetadataReference[] _references = null!;
    private IReadOnlyList<VerifyEntry> _loadedEntries = null!;
    private AssemblyLoadContext? _loadedContext;

    [GlobalSetup]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-bench-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        _singleVerifyFiles = [WriteSource("single.trulic", SingleVerifySource)];
        // 25 functions × 2 rows = 50 verify entries.
        _fiftyVerifyFiles = [WriteSource("fifty.trulic",
            BenchmarkHelpers.GenerateModule("Bench.Fifty", functions: 25, withVerify: true))];
        _transitionFiles = [WriteSource("transitions.trulic", TransitionVerifySource)];
        _projectionFiles = [WriteSource("projections.trulic", ProjectionVerifySource)];

        _exampleFiles = Directory.GetFiles(
            Path.Combine(AppContext.BaseDirectory, "examples"), "*.trulic", SearchOption.AllDirectories);

        // A benchmark over a failing or erroring run measures an early-exit
        // path, not the runtime — fail loudly at setup so the CI smoke gate
        // turns a broken corpus into a build failure.
        AssertVerified(VerifyRunner.RunFiles(_singleVerifyFiles), nameof(_singleVerifyFiles));
        AssertVerified(VerifyRunner.RunFiles(_fiftyVerifyFiles), nameof(_fiftyVerifyFiles));
        AssertVerified(VerifyRunner.RunFiles(_transitionFiles), nameof(_transitionFiles));
        AssertVerified(VerifyRunner.RunFiles(_projectionFiles), nameof(_projectionFiles));
        AssertNoErrors(VerifyRunner.RunFiles(_exampleFiles), nameof(_exampleFiles));

        // Phase-isolation setup: parse → emit → compile → discover once; the
        // Phase_* benchmarks then measure single stages against this state.
        var (fiftyModule, _) = TrulicParser.TryParse(File.ReadAllText(_fiftyVerifyFiles[0]));
        _fiftyModules = [fiftyModule!];
        _fiftySources = VerificationPipeline.EmitAll(_fiftyModules, _fiftyVerifyFiles);
        _references = VerificationPipeline.BuildReferences();

        var (assembly, loadContext, compileDiagnostics) =
            VerificationPipeline.CompileInMemory(_fiftySources, _references, CancellationToken.None);
        if (assembly is null || VerificationPipeline.HasErrors(compileDiagnostics))
            throw new InvalidOperationException("Phase-isolation corpus failed to compile.");
        _loadedContext = loadContext;
        _loadedEntries = ManifestLoader.DiscoverEntries(assembly);
        if (_loadedEntries.Count == 0)
            throw new InvalidOperationException("Phase-isolation corpus produced no manifest entries.");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _loadedContext?.Unload();
        _loadedContext = null;
        BenchmarkHelpers.DeleteDirectoryBestEffort(_tempDir);
    }

    // ----- Full pipeline per verification surface

    /// <summary>Pipeline floor: one function, one verify row.</summary>
    [Benchmark(Baseline = true, Description = "VerifyRunner: 1 function verify")]
    public VerifyRun FunctionVerify_Single() => VerifyRunner.RunFiles(_singleVerifyFiles);

    /// <summary>
    /// Execution scaling: 25 functions × 2 verify rows. The delta against the
    /// single-verify baseline is the marginal per-entry executor cost.
    /// </summary>
    [Benchmark(Description = "VerifyRunner: 50 function verifies")]
    public VerifyRun FunctionVerify_Fifty() => VerifyRunner.RunFiles(_fiftyVerifyFiles);

    /// <summary>Transition verify execution (#261).</summary>
    [Benchmark(Description = "VerifyRunner: transition verifies")]
    public VerifyRun TransitionVerifies() => VerifyRunner.RunFiles(_transitionFiles);

    /// <summary>Projection verify execution (#262).</summary>
    [Benchmark(Description = "VerifyRunner: projection verifies")]
    public VerifyRun ProjectionVerifies() => VerifyRunner.RunFiles(_projectionFiles);

    /// <summary>The shipped examples corpus: the realistic mixed case.</summary>
    [Benchmark(Description = "VerifyRunner: examples/ corpus")]
    public VerifyRun ExamplesCorpus() => VerifyRunner.RunFiles(_exampleFiles);

    // ----- Phase isolation on the fifty-verify corpus

    /// <summary>C# emission only (domain code + manifests).</summary>
    [Benchmark(Description = "Phase: EmitAll (C# emission)")]
    public object Phase_EmitAll() => VerificationPipeline.EmitAll(_fiftyModules, _fiftyVerifyFiles);

    /// <summary>
    /// Roslyn compilation + collectible ALC load only, from pre-emitted
    /// sources. The dominant cold-run cost; the unload is initiated inside
    /// the measured region (it is asynchronous and cheap relative to compile).
    /// </summary>
    [Benchmark(Description = "Phase: Roslyn compile + ALC load")]
    public object Phase_RoslynCompile()
    {
        var (assembly, loadContext, _) =
            VerificationPipeline.CompileInMemory(_fiftySources, _references, CancellationToken.None);
        loadContext?.Unload();
        return assembly!;
    }

    /// <summary>
    /// Pure entry execution (#264's executor proper): run all 50 loaded
    /// manifest entries with no parse / emit / compile in the measured region.
    /// </summary>
    [Benchmark(Description = "Phase: Execute 50 loaded entries")]
    public object Phase_ExecuteEntries() => VerificationExecutor.Run(_loadedEntries);

    // ----- Helpers

    private string WriteSource(string fileName, string source)
    {
        var path = Path.Combine(_tempDir, fileName);
        File.WriteAllText(path, source);
        return path;
    }

    private static void AssertVerified(VerifyRun run, string corpus)
    {
        AssertNoErrors(run, corpus);
        if (run.Results.Count == 0)
            throw new InvalidOperationException($"Benchmark corpus '{corpus}' produced no verification results.");
        var (_, failed, unverified, _) = run.Counts();
        if (failed > 0 || unverified > 0)
            throw new InvalidOperationException(
                $"Benchmark corpus '{corpus}' has {failed} failed / {unverified} unverified results; " +
                "the benchmark would measure failure paths instead of the runtime.");
    }

    private static void AssertNoErrors(VerifyRun run, string corpus)
    {
        var errors = run.Diagnostics.Where(d => d.Severity == TrulicDiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                $"Benchmark corpus '{corpus}' has {errors.Count} compiler error(s); first: {errors[0].Code} {errors[0].Message}");
    }

    // ----- Sources

    private const string SingleVerifySource = """
        module Bench.Single

        pure Double(n: Integer): Integer
          verify "doubles" {
            (2) == 4
          }
        {
          return n * 2;
        }
        """;

    private const string TransitionVerifySource = """
        module Bench.Transitions

        error VaultError {
          WrongCode(Expected: Integer, Received: Integer)
        }

        union VaultState {
          Locked
          Unlocked
          Sealed
        }

        shape Vault {
          State: VaultState
          Code: Integer

          example Locked {
            State: VaultState.Locked
            Code: 1234
          }

          example Unlocked {
            State: VaultState.Unlocked
            Code: 1234
          }

          transitions on State {
            Open(attempt: Integer) {
              Locked => Unlocked
                check attempt == Code rejects VaultError.WrongCode { Expected: Code, Received: attempt }
                  because "the attempt must match the configured code"
            }

            Close() {
              Unlocked => Locked
            }

            Seal() {
              [Locked, Unlocked] => Sealed
            }

            forbidden {
              Sealed => Unlocked because "sealed vaults can never be reopened"
            }

            verify "vault lifecycle" {
              Open(Vault.Locked, 1234) is { State: VaultState.Unlocked }
              Open(Vault.Locked, 1) rejects VaultError.WrongCode
              Close(Vault.Unlocked) is { State: VaultState.Locked }
              Seal(Vault.Locked) is { State: VaultState.Sealed }
            }
          }
        }
        """;

    private const string ProjectionVerifySource = """
        module Bench.Projections

        union AccountEvent {
          Deposited(Amount: Decimal, At: DateTime)
          Withdrawn(Amount: Decimal, At: DateTime)
          Frozen(Reason: String)
        }

        shape AccountSummary {
          Balance: Decimal
          Deposits: Integer
          Withdrawals: Integer
          LastActivityAt: Option<DateTime>
        }

        projection AccountSummary handles AccountEvent {
          init {
            Balance: 0.00,
            Deposits: 0,
            Withdrawals: 0,
            LastActivityAt: None,
          }

          when Deposited(evt) {
            return state with {
              Balance: state.Balance + evt.Amount,
              Deposits: state.Deposits + 1,
              LastActivityAt: Some(evt.At),
            };
          }

          when Withdrawn(evt) {
            return state with {
              Balance: state.Balance - evt.Amount,
              Withdrawals: state.Withdrawals + 1,
              LastActivityAt: Some(evt.At),
            };
          }

          when Frozen(evt) {
            return state;
          }

          verify "accumulates deposits and withdrawals" {
            [
              AccountEvent.Deposited { Amount: 100.00, At: "2026-01-01T00:00:00Z" },
              AccountEvent.Deposited { Amount: 50.00, At: "2026-01-02T00:00:00Z" },
              AccountEvent.Withdrawn { Amount: 30.00, At: "2026-01-03T00:00:00Z" },
            ] is { Balance: 120.00, Deposits: 2, Withdrawals: 1 }
          }

          verify "freeze leaves the balance untouched" {
            [
              AccountEvent.Deposited { Amount: 10.00, At: "2026-01-01T00:00:00Z" },
              AccountEvent.Frozen { Reason: "fraud review" },
            ] is { Balance: 10.00, Deposits: 1 }
          }
        }
        """;
}
