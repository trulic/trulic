using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Coverage;

namespace Trulic.Benchmarks;

/// <summary>
/// The outcome obligation (#302): the post-execution pass that computes
/// source coverage of a run and names each outcome no row, proof or sample
/// takes (TRULIC3005, <see cref="OutcomeObligationRule"/>). It runs after
/// every <c>trulic compile</c> and on every live verification cycle.
/// <para>The corpus is the deep-branching module, whose two rows per function
/// leave three then branches untaken, so the pass words findings as well as
/// computing coverage. Setup runs the real pipeline once per corpus; the
/// benchmarks measure the pass itself.</para>
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class OutcomeObligationBenchmarks
{
    private string _tempDir = null!;
    private VerifyRun _small = null!;
    private VerifyRun _large = null!;

    [GlobalSetup]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-bench-obligation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _small = ExecuteCorpus("small.trulic",
            BenchmarkHelpers.GenerateModule("Bench.ObligationSmall", functions: 10, withVerify: true, deepBranching: true));
        _large = ExecuteCorpus("large.trulic",
            BenchmarkHelpers.GenerateModule("Bench.ObligationLarge", functions: 100, withVerify: true, deepBranching: true));
    }

    [GlobalCleanup]
    public void Cleanup() => BenchmarkHelpers.DeleteDirectoryBestEffort(_tempDir);

    /// <summary>10 deep-branching functions × 2 executed rows.</summary>
    [Benchmark(Baseline = true, Description = "Outcome obligation: 10 functions")]
    public object Check_10Functions() => OutcomeObligationRule.Check(_small.Modules, TrulicCoverage.Compute(_small));

    /// <summary>100 deep-branching functions × 2 executed rows.</summary>
    [Benchmark(Description = "Outcome obligation: 100 functions")]
    public object Check_100Functions() => OutcomeObligationRule.Check(_large.Modules, TrulicCoverage.Compute(_large));

    /// <summary>
    /// Runs the corpus through the full runtime once. The only errors it may
    /// carry are the obligation's own findings, three per function; anything
    /// else means the measured pass would read a run that did not execute.
    /// </summary>
    private VerifyRun ExecuteCorpus(string fileName, string source)
    {
        var path = Path.Combine(_tempDir, fileName);
        File.WriteAllText(path, source);
        var run = VerifyRunner.RunFiles([path]);
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        var other = errors.Where(d => d.Code != DiagnosticCodes.UntakenOutcome).ToList();
        if (other.Count > 0)
            throw new InvalidOperationException(
                $"Obligation benchmark corpus '{fileName}' has {other.Count} other error(s); first: {other[0].Code} {other[0].Message}");
        var functions = run.Modules.Sum(m => Trulic.Compiler.Syntax.Views.ModuleSyntax.Of(m.SyntaxTree!)!
            .Declarations.Count(d => d is Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax));
        if (errors.Count != 3 * functions)
            throw new InvalidOperationException(
                $"Obligation benchmark corpus '{fileName}' names {errors.Count} untaken outcome(s), not 3 per function; "
                + "the measured pass would not word the findings it is meant to.");
        return run;
    }
}
