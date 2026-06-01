using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;

namespace Trulic.Benchmarks;

/// <summary>
/// In-process verification runtime benchmarks (#264, ADR-0002): the full
/// <c>compile verify</c> pipeline (parse → analyze → emit → Roslyn compile →
/// manifest load → execute → trace check → proof discharge → module VCs)
/// per verification surface.
///
/// <list type="bullet">
///   <item>Function verifies at two scales — the marginal cost between them
///   isolates per-entry execution cost from the fixed Roslyn-compile floor.</item>
///   <item>Transition verifies (#261) and projection verifies (#262) — the
///   surfaces v0.2 added on top of function verifies.</item>
///   <item>The shipped <c>examples/</c> corpus — the realistic mixed case
///   (cross-module imports, transitions, projections, proofs, conjectures).</item>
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

    [GlobalSetup]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-bench-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        _singleVerifyFiles = [WriteSource("single.trulic", SingleVerifySource)];
        _fiftyVerifyFiles = [WriteSource("fifty.trulic", BuildFiftyVerifySource())];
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
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>Pipeline floor: one function, one verify row.</summary>
    [Benchmark(Baseline = true, Description = "VerifyRunner: 1 function verify")]
    public VerifyRun FunctionVerify_Single() => VerifyRunner.RunFiles(_singleVerifyFiles);

    /// <summary>
    /// Execution scaling: 10 functions × 5 verify rows. The delta against the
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
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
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

    /// <summary>10 functions × 5 rows; each function branches so the rows
    /// also exercise distinct traces (#42) like real-world verifies do.</summary>
    private static string BuildFiftyVerifySource()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("module Bench.Fifty");
        sb.AppendLine();
        for (int i = 0; i < 10; i++)
        {
            sb.AppendLine($"pure Compute{i}(a: Integer, b: Integer): Integer");
            sb.AppendLine("  verify \"both branches\" {");
            sb.AppendLine("    (1, 2) == 2");
            sb.AppendLine("    (2, 3) == 6");
            sb.AppendLine("    (3, 1) == 4");
            sb.AppendLine("    (5, 5) == 25");
            sb.AppendLine("    (0, 9) == 0");
            sb.AppendLine("  }");
            sb.AppendLine("{");
            sb.AppendLine("  if (a > b) {");
            sb.AppendLine("    return a + b;");
            sb.AppendLine("  } else {");
            sb.AppendLine("    return a * b;");
            sb.AppendLine("  }");
            sb.AppendLine("}");
            sb.AppendLine();
        }
        return sb.ToString();
    }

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
                check attempt == Code rejects VaultError.WrongCode(Code, attempt)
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
