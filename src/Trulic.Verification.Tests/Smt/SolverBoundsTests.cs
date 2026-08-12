using System;
using System.Diagnostics;
using System.Linq;
using Microsoft.Z3;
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

    // A query heavier than anything the corpus discharges: an unsatisfiable
    // pigeonhole instance, whose cost grows superexponentially in the number of
    // pigeons. Sized so it decides comfortably inside the bound.
    private static void AssertPigeonhole(Solver solver, Context ctx, int pigeons)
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
            solver.Assert(ctx.MkOr(row));
        }

        for (var j = 0; j < holes; j++)
            for (var a = 0; a < pigeons; a++)
                for (var b = a + 1; b < pigeons; b++)
                    solver.Assert(ctx.MkNot(ctx.MkAnd(x[a, j], x[b, j])));
    }

    [Fact]
    public void ATightBound_NamesTheResourceLimit_ProvingRlimitIsWhatIsApplied()
    {
        // That `Apply` really installs rlimit, and not just a shorter wall clock:
        // at a tight bound Z3 names the limit it hit, and only a resource abort
        // reads as a resource limit. The reason WORD is evidence here and nowhere
        // else — see the production-bound test below, which is why nothing
        // downstream may key on it.
        using var ctx = new Context();
        using var solver = ctx.MkSolver();
        SolverBounds.Apply(ctx, solver, rlimitOverride: 1);
        AssertPigeonhole(solver, ctx, pigeons: 11);
        solver.Check();

        Assert.Contains("resource", solver.ReasonUnknown, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AtTheProductionBound_TheReasonIsUnnamed_SoClassificationCarriesIt()
    {
        // Re-takes what the tight-bound test cannot say. At DefaultRlimit Z3
        // reports an unnamed abort — the same word a wall-clock abort gets — so
        // the two are indistinguishable by reason at the bound that actually
        // ships. What has to hold there is the CLASSIFICATION, asserted here
        // against the real constant rather than a test-only override.
        using var ctx = new Context();
        using var solver = ctx.MkSolver();
        SolverBounds.Apply(ctx, solver);
        AssertPigeonhole(solver, ctx, pigeons: 13);

        Assert.Equal(Status.UNKNOWN, solver.Check());
        Assert.True(SolverUnknown.IsTransient(solver.ReasonUnknown),
            $"Z3 reported '{solver.ReasonUnknown}' at the production bound; "
            + "SolverUnknown.IsTransient must recognise it.");
    }

    [Fact]
    public void TheBackstop_StaysClearOfWhatAFullRlimitCosts()
    {
        // The backstop must never be the bound that decides: a verdict the wall
        // clock settles is load-dependent, which is the whole of #649. A query
        // that consumes the entire DefaultRlimit is timed, and the backstop must
        // stand ContentionMargin times above it — that factor is the machine
        // contention this separation survives. This test measures under whatever
        // load the runner has, so it goes red exactly when the wall clock is
        // about to start deciding.
        using var ctx = new Context();
        using var solver = ctx.MkSolver();
        SolverBounds.Apply(ctx, solver);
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
        using var solver = ctx.MkSolver();
        SolverBounds.Apply(ctx, solver, SolverBounds.DefaultRlimit / 4);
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
        using var solver = ctx.MkSolver();
        SolverBounds.Apply(ctx, solver, rlimitOverride: 1);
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
        using var solver = ctx.MkSolver();
        SolverBounds.Apply(ctx, solver, rlimitOverride: 1);
        AssertPigeonhole(solver, ctx, pigeons: 11);
        solver.Check();

        Assert.True(SolverUnknown.IsTransient(solver.ReasonUnknown),
            $"Z3 reported '{solver.ReasonUnknown}' on a resource-bounded abort; "
            + "SolverUnknown.IsTransient must recognise it, or a bounded-out query "
            + "is recorded as SolverIncomplete and never retried.");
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
