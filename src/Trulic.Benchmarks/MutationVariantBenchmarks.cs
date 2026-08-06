using System.Reflection;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using TrulicDiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Benchmarks;

/// <summary>
/// Mutation-analysis pipeline benchmarks (#82, ADR-0019): the durable form of
/// the un-defer gate's per-variant cost measurement. The gate's finding —
/// warm per-variant cost (emit → Roslyn compile → collectible-ALC load →
/// execute verify rows) is dominated ~90% by the Roslyn compile — is what
/// these benchmarks keep re-measurable.
///
/// <list type="bullet">
///   <item><see cref="VariantGeneration"/> — the pure tier alone:
///   <c>MutationVariantGenerator</c> (through the production
///   <see cref="GeneratorVariantSource"/> seam) over the analyzed fixture
///   corpus. No emit, no Roslyn.</item>
///   <item><see cref="VariantExecution"/> — ONE variant's execution through
///   <see cref="ExecutionStage.Run"/>, the exact seam
///   <c>MutationRunner</c> drives per variant: the dominant per-variant
///   cost a mutation run pays K times.</item>
///   <item><see cref="BaselineRowExecution"/> — the same stage over the
///   unmutated corpus, the comparison floor: variant cost above baseline is
///   pure re-run cost, not mutation overhead.</item>
/// </list>
///
/// The corpus is self-contained (embedded sources, written to a temp dir at
/// setup) and spans the v1 edit catalog's site kinds: relational, arithmetic,
/// and boolean-connective operators, a shape check with a rejection payload
/// (rejection-kind swap site), and transition arrows. The variant corpus is
/// the baseline with one relational operator flipped (<c>&lt;</c> →
/// <c>&lt;=</c> in <c>Grade</c>), chosen so the boundary verify row fails —
/// setup asserts the oracle actually fires, so the benchmark measures the
/// distinguished-variant path, not a silently-green re-run.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class MutationVariantBenchmarks
{
    private string _tempDir = null!;
    private string[] _paths = null!;
    private IReadOnlyList<ModuleDecl> _baselineModules = null!;
    private IReadOnlyList<ModuleDecl> _variantModules = null!;
    private MetadataReference[] _references = null!;
    private GeneratorVariantSource _variantSource = null!;

    [GlobalSetup]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-bench-mutation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        _paths =
        [
            WriteSource("lib.trulic", LibSource),
            WriteSource("app.trulic", AppSource),
        ];
        var variantPaths = new[]
        {
            _paths[0],
            WriteSource("app-variant.trulic", AppVariantSource),
        };

        _baselineModules = AnalyzeClean(_paths, "baseline");
        _variantModules = AnalyzeClean(variantPaths, "variant");
        _references = VerificationPipeline.BuildReferences();
        _variantSource = new GeneratorVariantSource();

        // A generation benchmark over a corpus the type-aware generator
        // declines entirely would measure walking, not generating.
        if (CountVariants() == 0)
            throw new InvalidOperationException("Benchmark corpus yields no mutation variants.");

        // The baseline stage run must be green: a Failed/Refused baseline row
        // would make the comparison floor a failure-path measurement.
        var baseline = (ExecutionStage.RunFragment)BaselineRowExecution();
        AssertExecuted(baseline, "baseline");
        if (baseline.Results.Any(r => r.State != VerificationState.Verified))
            throw new InvalidOperationException(
                "Baseline corpus has non-Verified rows; the benchmark would measure failure paths.");

        // The variant run must execute AND be distinguished — at least one
        // row flips to Failed — so the benchmark measures the oracle firing,
        // not an indistinguishable (silently green) re-run.
        var variant = (ExecutionStage.RunFragment)VariantExecution();
        AssertExecuted(variant, "variant");
        if (!variant.Results.Any(r => r.State == VerificationState.Failed))
            throw new InvalidOperationException(
                "Variant corpus fails no verify row; the mutation is not distinguished by the oracle.");
    }

    [GlobalCleanup]
    public void Cleanup() => BenchmarkHelpers.DeleteDirectoryBestEffort(_tempDir);

    /// <summary>
    /// Pure variant generation over every module of the analyzed corpus —
    /// the tier a mutation run pays once, before any per-variant Roslyn cost.
    /// </summary>
    [Benchmark(Description = "MutationVariantGenerator: full corpus")]
    public int VariantGeneration() => CountVariants();

    /// <summary>
    /// One warm variant execution through <see cref="ExecutionStage.Run"/>:
    /// emit → Roslyn compile → ALC load → execute all verify rows over the
    /// mutated module set. The gate measured this at ~607 ms warm mean over
    /// <c>examples/</c>, ~90% of it the Roslyn compile.
    /// </summary>
    [Benchmark(Description = "ExecutionStage.Run: one mutation variant")]
    public object VariantExecution() =>
        ExecutionStage.Run(_variantModules, _paths, config: null, _references,
            entryFilter: null, CancellationToken.None);

    /// <summary>
    /// The same stage over the unmutated corpus — the baseline verify-row
    /// execution a variant run is compared against.
    /// </summary>
    [Benchmark(Baseline = true, Description = "ExecutionStage.Run: baseline rows")]
    public object BaselineRowExecution() =>
        ExecutionStage.Run(_baselineModules, _paths, config: null, _references,
            entryFilter: null, CancellationToken.None);

    // ----- Helpers

    /// <summary>
    /// The <see cref="IMutationVariantSource.VariantsOf"/> seam, bound by
    /// reflection: the generator's variant type (<c>MutationVariant</c>) is
    /// internal to <c>Trulic.Compiler</c>, which grants internals to
    /// <c>Trulic.Verification</c> and the test projects but not to this
    /// assembly, so the typed call does not compile here. The cached
    /// <see cref="MethodInfo"/> invoke costs well under a microsecond per
    /// module — noise against the binder walks it dispatches to.
    /// </summary>
    private static readonly MethodInfo VariantsOfMethod =
        typeof(IMutationVariantSource).GetMethod("VariantsOf")
        ?? throw new InvalidOperationException("IMutationVariantSource.VariantsOf not found.");

    private int CountVariants()
    {
        var total = 0;
        foreach (var module in _baselineModules)
        {
            var variants = (System.Collections.IEnumerable)VariantsOfMethod.Invoke(
                _variantSource, [module, _baselineModules])!;
            total += variants.Cast<object>().Count();
        }
        return total;
    }

    private string WriteSource(string fileName, string source)
    {
        var path = Path.Combine(_tempDir, fileName);
        File.WriteAllText(path, source);
        return path;
    }

    /// <summary>Parse + analyze once (the [GlobalSetup] contract: benchmarks
    /// measure their own stage, not the front end), failing loudly on any
    /// error — an analysis-rejected corpus is one production never executes.</summary>
    private static IReadOnlyList<ModuleDecl> AnalyzeClean(IReadOnlyList<string> paths, string corpus)
    {
        var parsed = new List<ModuleDecl>();
        foreach (var path in paths)
        {
            var (module, diagnostics) = TrulicParser.TryParse(File.ReadAllText(path));
            if (module is null || diagnostics.Any(d => d.Severity == TrulicDiagnosticSeverity.Error))
                throw new InvalidOperationException(
                    $"Benchmark corpus '{corpus}' failed to parse: {path}");
            parsed.Add(module);
        }

        var analysis = SemanticAnalyzer.Analyze(
            parsed, config: null, paths.Select(Path.GetFullPath).ToList(), configDirectory: null);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == TrulicDiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                $"Benchmark corpus '{corpus}' is not analysis-clean:\n" + string.Join("\n", errors));
        return analysis.Modules;
    }

    private static void AssertExecuted(ExecutionStage.RunFragment fragment, string corpus)
    {
        if (!fragment.Executed || fragment.Results.Count == 0)
            throw new InvalidOperationException(
                $"Benchmark corpus '{corpus}' did not execute; the stage stopped before running rows.");
        var errors = fragment.Diagnostics
            .Where(d => d.Severity == TrulicDiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                $"Benchmark corpus '{corpus}' produced stage errors:\n" + string.Join("\n", errors));
    }

    // ----- Sources

    private const string LibSource = """
        module Bench.MutationLib

        error TransferError {
          Empty
          Late
        }

        pure Take(amount: Decimal): Decimal
          rejects TransferError
          verify "take" {
            (5.0) == 5.0
            (0.0) rejects TransferError.Empty
          }
        {
          if (amount <= 0.0) {
            reject TransferError.Empty;
          }
          return amount;
        }
        """;

    private const string AppSource = """
        module Bench.MutationApp

        import Bench.MutationLib

        union LampState {
          On
          Off
        }

        error LampError {
          TooBright(Level: Integer)
          TooDim(Level: Integer)
        }

        shape Lamp {
          State: LampState
          Level: Integer
          check Level <= 100 rejects LampError.TooBright(Level)

          example Dim {
            State: LampState.Off
            Level: 10
          }

          transitions on State {
            TurnOn() {
              Off => On
            }

            verify "turns on" {
              TurnOn(Lamp.Dim) is { State: LampState.On }
            }
          }
        }

        pure Subtotal(a: Integer, b: Integer): Integer
          verify "adds" {
            (2, 3) == 5
            (10, 0) == 10
          }
        {
          return a + b;
        }

        pure Grade(n: Integer): Integer
          verify "graded" {
            (5) == 0
            (20) == 1
            (10) == 1
          }
        {
          if (n < 10) {
            return 0;
          }
          return 1;
        }
        """;

    /// <summary>
    /// <see cref="AppSource"/> with exactly one operator-swap edit applied —
    /// <c>n &lt; 10</c> → <c>n &lt;= 10</c> in <c>Grade</c> — the relational
    /// swap the generator itself produces at that site. The boundary row
    /// <c>(10) == 1</c> fails against it, so the variant is distinguished.
    /// </summary>
    private const string AppVariantSource = """
        module Bench.MutationApp

        import Bench.MutationLib

        union LampState {
          On
          Off
        }

        error LampError {
          TooBright(Level: Integer)
          TooDim(Level: Integer)
        }

        shape Lamp {
          State: LampState
          Level: Integer
          check Level <= 100 rejects LampError.TooBright(Level)

          example Dim {
            State: LampState.Off
            Level: 10
          }

          transitions on State {
            TurnOn() {
              Off => On
            }

            verify "turns on" {
              TurnOn(Lamp.Dim) is { State: LampState.On }
            }
          }
        }

        pure Subtotal(a: Integer, b: Integer): Integer
          verify "adds" {
            (2, 3) == 5
            (10, 0) == 10
          }
        {
          return a + b;
        }

        pure Grade(n: Integer): Integer
          verify "graded" {
            (5) == 0
            (20) == 1
            (10) == 1
          }
        {
          if (n <= 10) {
            return 0;
          }
          return 1;
        }
        """;
}
