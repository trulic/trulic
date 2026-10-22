using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Runtime.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// The runner's concurrency/lifecycle contract, pinned deterministically
/// against a gated fake stage (the <c>IIncrementalDriver</c> seam rule):
/// cancel-mid-variant propagates and discards the partial run, dispose
/// drains the in-flight variant before returning, and a disposed runner
/// refuses new work loudly instead of stalling.
/// </summary>
public sealed class MutationRunnerLifecycleTests : IDisposable
{
    private static readonly TimeSpan WaitBudget = TimeSpan.FromSeconds(30);

    private readonly string _tempDir;

    public MutationRunnerLifecycleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-mutlife-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private MutationBaseline Baseline()
    {
        var path = Path.Combine(_tempDir, "weak.trulic");
        File.WriteAllText(path, """
            module Probe.MutationLifecycle

            pure Grade(n: Integer): Integer
              verify "graded" {
                (5) == 0
                (20) == 1
              }
            {
              if (n < 10) {
                return 0;
              }
              return 1;
            }
            """);
        var result = MutationBaseline.Run(new[] { path });
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        return result.Value;
    }

    /// <summary>
    /// A stage the test holds mid-flight: signals entry, blocks on the gate,
    /// then observes cancellation before answering with a canned all-agree
    /// fragment — no Roslyn anywhere near the contract under test.
    /// </summary>
    private sealed class GatedStage : IVariantExecutionStage
    {
        public ManualResetEventSlim Entered { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            Entered.Set();
            Release.Wait(cancellationToken: CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
            return new ExecutionStage.RunFragment(
                Array.Empty<Trulic.Compiler.Diagnostics.Diagnostic>(),
                new[]
                {
                    new VerificationResult("Grade_graded_Case1", "weak.trulic", 5, 5,
                        VerificationState.Verified, TargetFunction: "Probe.MutationLifecycle.Grade"),
                },
                new Dictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>>(),
                Executed: true);
        }
    }

    [Fact]
    public async Task CancelMidVariant_PropagatesCancellation_AndDiscardsThePartialRun()
    {
        var baseline = Baseline();
        var stage = new GatedStage();
        using var runner = new MutationRunner(stage);
        using var cts = new CancellationTokenSource();

        var run = Task.Run(() => runner.Run(baseline, cancellationToken: cts.Token));
        Assert.True(stage.Entered.Wait(WaitBudget), "stage was never entered");

        cts.Cancel();
        stage.Release.Set();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    [Fact]
    public async Task Dispose_DrainsTheInFlightVariant_ThenReturns()
    {
        var baseline = Baseline();
        var stage = new GatedStage();
        var runner = new MutationRunner(stage);

        var run = Task.Run(() => runner.Run(baseline));
        Assert.True(stage.Entered.Wait(WaitBudget), "stage was never entered");

        var dispose = Task.Run(runner.Dispose);
        // Dispose must WAIT for the held variant — not return mid-flight.
        var winner = await Task.WhenAny(dispose, Task.Delay(TimeSpan.FromMilliseconds(200)));
        Assert.False(ReferenceEquals(winner, dispose),
            "Dispose returned while a variant run was still in flight");

        stage.Release.Set();
        await dispose.WaitAsync(WaitBudget);

        // The drained run was cancelled by dispose, never reported.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    [Fact]
    public async Task NonReturningStage_CostsTheVariantItsAssessment_NotTheRun()
    {
        // Trulic functions are total (recursion ban), but a verify row can
        // enter an extern HOST implementation, which the purity gate
        // constrains and does not termination-check — so a variant can drive
        // a stage call that never returns. ADR-0019's defensive wall clock:
        // the variant classifies Unassessed (infrastructure loss) and the
        // run completes; it must never hang the CI gate (PR #665 P1).
        var baseline = Baseline();
        var stage = new GatedStage();
        using var runner = new MutationRunner(stage);

        var run = Task.Run(() => runner.Run(
            baseline,
            new MutationRunOptions { VariantWallClock = TimeSpan.FromMilliseconds(200) }));
        Assert.True(stage.Entered.Wait(WaitBudget), "stage was never entered");
        try
        {
            var winner = await Task.WhenAny(run, Task.Delay(WaitBudget));
            Assert.True(ReferenceEquals(winner, run),
                "runner hung on a non-returning stage call instead of enforcing the wall clock");

            var report = await run;
            var variant = Assert.Single(report.Variants);
            Assert.Equal(MutationVariantOutcome.Unassessed, variant.Outcome);
        }
        finally
        {
            // Release the abandoned stage call so the test leaks nothing;
            // in production the abandoned thread is the documented cost of
            // the pathological path.
            stage.Release.Set();
        }
    }

    private sealed class CancellingProver(CancellationTokenSource cancellation) : IEquivalenceProver
    {
        public EquivalenceAssessment Check(
            ModuleDecl originalModule,
            IReadOnlyList<ModuleDecl> allModules,
            MutationVariant variant,
            CancellationToken cancellationToken)
        {
            // As the SMT prover does: the solver watches a token linked to
            // the run's, so the exception carries that other token.
            cancellation.Cancel();
            using var solver = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            solver.Token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("the run's token did not cancel");
        }
    }

    [Fact]
    public void CancelDuringTheEquivalenceCheck_ThrowsOperationCanceled()
    {
        // The equivalence check runs inside a parallel loop, which wraps what
        // its body throws. A cancellation the check observes is still a
        // cancellation to the caller, not an AggregateException.
        var baseline = Baseline();
        var stage = new GatedStage();
        stage.Release.Set();
        using var cancellation = new CancellationTokenSource();
        using var runner = new MutationRunner(stage, equivalenceProver: new CancellingProver(cancellation));

        Assert.ThrowsAny<OperationCanceledException>(() => runner.Run(baseline, cancellationToken: cancellation.Token));
    }

    [Fact]
    public void DisposedRunner_RefusesNewRuns_InsteadOfStalling()
    {
        var baseline = Baseline();
        var runner = new MutationRunner(new GatedStage());
        runner.Dispose();

        Assert.Throws<ObjectDisposedException>(() => runner.Run(baseline));
        // Idempotent dispose does not stall either.
        runner.Dispose();
    }

    [Fact]
    public async Task GatedRun_ReleasedWithoutCancellation_CompletesNormally()
    {
        // The no-stall control: the same gated stage, released cleanly,
        // produces a normal report — the gate itself isn't what ends runs.
        var baseline = Baseline();
        var stage = new GatedStage();
        using var runner = new MutationRunner(stage);

        var run = Task.Run(() => runner.Run(baseline));
        Assert.True(stage.Entered.Wait(WaitBudget), "stage was never entered");
        stage.Release.Set();

        var report = await run;
        var variant = Assert.Single(report.Variants);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, variant.Outcome);
        Assert.Equal(1, variant.ExecutedRowCount);
    }
}
