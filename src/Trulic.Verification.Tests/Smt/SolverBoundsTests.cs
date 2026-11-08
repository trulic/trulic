using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Z3;
using Trulic.Testing;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The discharge cluster's bound (#649). A wall-clock cap made a verdict a
/// function of how much CPU the machine gave the process; <see cref="SolverBounds"/>
/// bounds by solver work instead, so the same query decides the same way on a
/// contended runner and an idle laptop.
/// </summary>
public class SolverBoundsTests
{
    // The machine contention the resource bound must survive before the
    // wall-clock backstop starts deciding verdicts.
    private const int ContentionMargin = 10;

    [Fact]
    public void AnExperimentSetup_ReachesTheWorker_OnlyInsideItsScope()
    {
        using var ctx = new Context();

        using (SolverBounds.UseSimplifierForExperiment("not-a-z3-simplifier"))
        {
            using var experimental = SolverBounds.NewSolver(ctx);
            Assert.Throws<InvalidOperationException>(() => experimental.Check());
        }

        using var ordinary = SolverBounds.NewSolver(ctx);
        Assert.Equal(Status.SATISFIABLE, ordinary.Check());
    }

    // A query heavier than anything the corpus discharges: an unsatisfiable
    // pigeonhole instance, whose cost grows superexponentially in the number of
    // pigeons. Sized so it decides comfortably inside the bound.
    private static void AssertPigeonhole(BoundedSolver solver, Context ctx, int pigeons) =>
        AssertPigeonhole(solver.Assert, ctx, pigeons);

    private static void AssertPigeonhole(BoundedOptimize optimize, Context ctx, int pigeons) =>
        AssertPigeonhole(optimize.Assert, ctx, pigeons);

    private static void AssertPigeonhole(Action<BoolExpr[]> assert, Context ctx, int pigeons)
    {
        var holes = pigeons - 1;
        var x = new BoolExpr[pigeons, holes];
        for (var i = 0; i < pigeons; i++)
            for (var j = 0; j < holes; j++)
                x[i, j] = ctx.MkBoolConst($"x_{i}_{j}");

        for (var i = 0; i < pigeons; i++)
        {
            var row = new BoolExpr[holes];
            for (var j = 0; j < holes; j++) row[j] = x[i, j];
            assert([ctx.MkOr(row)]);
        }

        for (var j = 0; j < holes; j++)
            for (var a = 0; a < pigeons; a++)
                for (var b = a + 1; b < pigeons; b++)
                    assert([ctx.MkNot(ctx.MkAnd(x[a, j], x[b, j]))]);
    }

    [Fact]
    public void ATightBound_NamesTheResourceLimit_ProvingRlimitIsWhatIsApplied()
    {
        // That the factory really installs rlimit, and not just a shorter clock:
        // at a tight bound Z3 names the limit it hit, and only a resource abort
        // reads as a resource limit. The reason WORD is evidence here and nowhere
        // else — see the production-bound test below, which is why nothing
        // downstream may key on it.
        using var ctx = new Context();
        using var solver = SolverBounds.NewSolver(ctx, rlimitOverride: 1);
        AssertPigeonhole(solver, ctx, pigeons: 11);
        solver.Check();

        Assert.Contains("resource", solver.ReasonUnknown, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AtTheProductionBound_TheReasonDropsTheResourceWord_SoClassificationCarriesIt()
    {
        // Re-takes what the tight-bound test cannot say. At a tight bound Z3
        // names the resource limit; at DefaultRlimit it does not, so nothing
        // downstream may key on that word. What has to hold at the bound that
        // ships is the CLASSIFICATION, asserted here against the real constant
        // rather than a test-only override.
        using var ctx = new Context();
        using var solver = SolverBounds.NewSolver(ctx);
        AssertPigeonhole(solver, ctx, pigeons: 13);

        Assert.Equal(Status.UNKNOWN, solver.Check());
        Assert.DoesNotContain("resource", solver.ReasonUnknown, StringComparison.OrdinalIgnoreCase);
        Assert.True(SolverUnknown.IsTransient(solver.ReasonUnknown),
            $"Z3 reported '{solver.ReasonUnknown}' at the production bound; "
            + "SolverUnknown.IsTransient must recognise it.");
    }

    [Fact]
    public void BothBounds_RideOnOneParameterSet_SoNeitherCanBeDroppedAlone()
    {
        // The backstop was a second `p.Add` in each of two near-identical
        // methods, and nothing read the solver's parameters back, so deleting it
        // from one or both left the suite green. There is one parameter set now,
        // and this pins the WHOLE of it: an added, removed or renamed parameter
        // fails. The rlimit side is derived from the argument, not from the same
        // accessor the production code reads.
        using var ctx = new Context();
        using var overridden = SolverBounds.Bounds(ctx, rlimitOverride: 4242);
        using var shipped = SolverBounds.Bounds(ctx);

        Assert.Equal(
            $"(params rlimit 4242 timeout {SolverBounds.BackstopTimeoutMs})",
            overridden.ToString());
        Assert.Equal(
            $"(params rlimit {SolverBounds.DefaultRlimit} timeout {SolverBounds.BackstopTimeoutMs})",
            shipped.ToString());
    }

    [Fact]
    public void NewOptimize_InstallsTheParameterSet_NotOnlyNewSolver()
    {
        // The two factories are separate methods, so the Optimize one needs its
        // own evidence that it assigns what `Bounds` builds. The instance is
        // smaller than the Solver tests use, because the Optimize engine spends
        // far more rlimit on the same query.
        using var ctx = new Context();
        using var bounded = SolverBounds.NewOptimize(ctx, rlimitOverride: 1);
        AssertPigeonhole(bounded, ctx, pigeons: 8);
        using var roomy = SolverBounds.NewOptimize(ctx);
        AssertPigeonhole(roomy, ctx, pigeons: 8);

        // The second half is what makes the first non-vacuous: the same query
        // decides inside the shipped bound, so the UNKNOWN comes from the
        // parameters the factory installed.
        Assert.Equal(Status.UNKNOWN, bounded.Check());
        Assert.Equal(Status.UNSATISFIABLE, roomy.Check());
    }

    [Fact]
    public void TheBackstop_StaysClearOfWhatAFullRlimitCosts()
    {
        // The backstop must never be the bound that decides: a verdict the wall
        // clock settles is load-dependent, which is the whole of #649. A query
        // that consumes the entire DefaultRlimit is timed, and the backstop must
        // stand ContentionMargin times above it — that factor is the machine
        // contention this separation survives.
        //
        // ONE shape, and the margin is a property of it. A full rlimit costs far
        // more seconds on a non-linear arithmetic query than on this pigeonhole
        // instance, and a query that reaches no checkpoint outruns the backstop
        // entirely (#716). This test says the separation holds here, not that
        // the wall clock can never decide.
        using var ctx = new Context();
        using var solver = SolverBounds.NewSolver(ctx);
        AssertPigeonhole(solver, ctx, pigeons: 13);

        var clock = Stopwatch.StartNew();
        var status = solver.Check();
        clock.Stop();

        Assert.Equal(Status.UNKNOWN, status);
        Assert.True(
            clock.ElapsedMilliseconds * ContentionMargin < SolverBounds.BackstopTimeoutMs,
            $"A query consuming the full rlimit took {clock.ElapsedMilliseconds} ms, "
            + $"and the backstop is {SolverBounds.BackstopTimeoutMs} ms — under "
            + $"{ContentionMargin}x contention the wall clock would decide instead "
            + "of the resource bound. Raise the backstop or lower DefaultRlimit.");
    }

    [Fact]
    public void TheDefaultBound_HasHeadroomOverTheHeaviestQueryShape()
    {
        // Re-takes the calibration. A query heavier than the corpus's must decide
        // in a fraction of the bound; when this fails the constant is no longer
        // generous and needs re-deriving, rather than the suite going red in
        // scattered places with UNKNOWN verdicts.
        using var ctx = new Context();
        using var solver = SolverBounds.NewSolver(ctx, SolverBounds.DefaultRlimit / 4);
        AssertPigeonhole(solver, ctx, pigeons: 9);

        Assert.Equal(Status.UNSATISFIABLE, solver.Check());
    }

    [Fact]
    public void ATightBound_DegradesToUnknown_RatherThanAWrongVerdict()
    {
        // The bound must bite, and biting must be indistinguishable from "I do
        // not know" — never a false UNSAT, which callers read as a discharged
        // claim. Pairs with the headroom test above: without this one, a bound
        // so large it never fires would pass that test vacuously.
        using var ctx = new Context();
        using var solver = SolverBounds.NewSolver(ctx, rlimitOverride: 1);
        AssertPigeonhole(solver, ctx, pigeons: 11);

        Assert.Equal(Status.UNKNOWN, solver.Check());
    }

    [Fact]
    public void ABoundedOutQuery_ClassifiesAsTransient_NotAsIncompleteness()
    {
        // A resource-bounded UNKNOWN is retriable; solver incompleteness is not.
        // Misclassifying the first as the second would freeze a transient miss
        // into the proof cache.
        using var ctx = new Context();
        using var solver = SolverBounds.NewSolver(ctx, rlimitOverride: 1);
        AssertPigeonhole(solver, ctx, pigeons: 11);
        solver.Check();

        Assert.True(SolverUnknown.IsTransient(solver.ReasonUnknown),
            $"Z3 reported '{solver.ReasonUnknown}' on a resource-bounded abort; "
            + "SolverUnknown.IsTransient must recognise it, or a bounded-out query "
            + "is recorded as SolverIncomplete and never retried.");
    }

    [Fact]
    public void NewOptimize_ReportsAnUnboundedObjective()
    {
        using var context = new Context();
        var value = context.MkIntConst("value");
        using var optimize = SolverBounds.NewOptimize(context);
        optimize.Assert(context.MkGt(value, context.MkInt(0)));
        var objective = optimize.MkMaximize(value);

        Assert.Equal(Status.SATISFIABLE, optimize.Check());
        Assert.Contains("oo", objective.Upper, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExternalWatchdogExpiry_IsTransient_AndTheNextQueryStillRuns()
    {
        // The worker delay outlasts any delay of the watchdog's timer on a loaded host.
        using var delay = SolverBounds.UseWorkerDelayForTests(HangGuard.GateBound);
        using var deadline = SolverBounds.UseWatchdogTimeoutForTests(TimeSpan.FromMilliseconds(25));
        using var context = new Context();
        using var expired = SolverBounds.NewSolver(context);

        Assert.Equal(Status.UNKNOWN, expired.Check());
        Assert.Equal(SmtWorkerProtocol.TimeoutReason, expired.ReasonUnknown);
        Assert.Equal(
            VerificationFailureReason.TimeoutInDischarge,
            SolverUnknown.Classify(expired.ReasonUnknown));

        delay.Dispose();
        deadline.Dispose();
        using var recovered = SolverBounds.NewSolver(context);
        Assert.Equal(Status.SATISFIABLE, recovered.Check());
    }

    [Fact]
    public async Task TheWorkerStartObserver_SeesOnlyItsOwnFlow()
    {
        using var context = new Context();
        var seen = 0;
        using (SolverBounds.ObserveWorkerStartsForTests(() => Interlocked.Increment(ref seen)))
        {
            // A check in another flow, as a parallel test collection makes.
            Task<Status> other;
            using (ExecutionContext.SuppressFlow())
                other = Task.Run(() =>
                {
                    using var solver = SolverBounds.NewSolver(context);
                    return solver.Check();
                });
            Assert.Equal(Status.SATISFIABLE, await other);
            Assert.Equal(0, seen);

            using var own = SolverBounds.NewSolver(context);
            Assert.Equal(Status.SATISFIABLE, own.Check());
            Assert.Equal(1, seen);
        }
    }

    /// <summary>Waits for the worker-start signal. A check that fails before
    /// it rents a worker reports its own exception at once.</summary>
    private static async Task AwaitWorkerStartAsync(Task check, ManualResetEventSlim started)
    {
        var signal = Task.Factory.StartNew(() => started.Wait(HangGuard.Bound),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (await Task.WhenAny(check, signal) == check) await check;
        Assert.True(await signal, "the check never started a worker");
    }

    [Fact]
    public async Task Cancellation_KillsTheActiveWorker_AndTheNextQueryStillRuns()
    {
        // A worker that is not killed outlives the test, so its check never returns.
        using var delay = SolverBounds.UseWorkerDelayForTests(HangGuard.GateBound);
        using var cancellation = new CancellationTokenSource();
        using var execution = SolverBounds.UseExecutionCancellation(cancellation.Token);
        using var context = new Context();
        using var solver = SolverBounds.NewSolver(context);
        var starts = 0;
        using var started = new ManualResetEventSlim();
        using var observer = SolverBounds.ObserveWorkerStartsForTests(() =>
        {
            Interlocked.Increment(ref starts);
            cancellation.Cancel();
            started.Set();
        });

        var check = Task.Run(() => Assert.ThrowsAny<OperationCanceledException>(() => solver.Check()));
        await AwaitWorkerStartAsync(check, started);
        Assert.True(await Task.WhenAny(check, Task.Delay(HangGuard.Bound)) == check,
            "the cancelled check did not kill its worker");
        await check;
        Assert.Equal(1, starts);

        delay.Dispose();
        execution.Dispose();
        using var recovered = SolverBounds.NewSolver(context);
        Assert.Equal(Status.SATISFIABLE, recovered.Check());
    }

    [Fact]
    public async Task Dispose_KillsTheActiveWorker_AndAnotherSolverStillRuns()
    {
        // A worker that is not killed outlives the test, so its check never returns.
        using var delay = SolverBounds.UseWorkerDelayForTests(HangGuard.GateBound);
        using var context = new Context();
        var solver = SolverBounds.NewSolver(context);
        var starts = 0;
        using var started = new ManualResetEventSlim();
        using var observer = SolverBounds.ObserveWorkerStartsForTests(() =>
        {
            Interlocked.Increment(ref starts);
            solver.Dispose();
            started.Set();
        });
        try
        {
            var check = Task.Run(() => Assert.ThrowsAny<OperationCanceledException>(() => solver.Check()));
            await AwaitWorkerStartAsync(check, started);
            Assert.True(await Task.WhenAny(check, Task.Delay(HangGuard.Bound)) == check,
                "the disposed check did not kill its worker");
            await check;
            Assert.Equal(1, starts);
        }
        finally
        {
            solver.Dispose();
        }

        delay.Dispose();
        using var recovered = SolverBounds.NewSolver(context);
        Assert.Equal(Status.SATISFIABLE, recovered.Check());
    }

    [Theory]
    [InlineData(null, SolverBounds.DefaultRlimit)]
    [InlineData("", SolverBounds.DefaultRlimit)]
    [InlineData("   ", SolverBounds.DefaultRlimit)]
    [InlineData("not-a-number", SolverBounds.DefaultRlimit)]
    [InlineData("-5", SolverBounds.DefaultRlimit)]
    [InlineData("0", SolverBounds.DefaultRlimit)]
    [InlineData("12345", 12345u)]
    public void AMalformedEnvironmentOverride_FallsBackToTheDefault_NeverToNoBound(
        string? configured, uint expected)
    {
        Assert.Equal(expected, SolverBounds.ResolveRlimit(rlimitOverride: 0, configured));
    }

    [Fact]
    public void AnExplicitOverride_OutranksTheEnvironment()
    {
        // Tests force UNKNOWN reproducibly with a tiny explicit bound; an
        // environment value set for tuning must not silently defeat that.
        Assert.Equal(7u, SolverBounds.ResolveRlimit(rlimitOverride: 7, configured: "999999"));
    }
}
