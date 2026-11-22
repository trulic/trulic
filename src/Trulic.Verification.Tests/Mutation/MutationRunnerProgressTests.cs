using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// What <see cref="MutationRunOptions.Progress"/> receives: the plan before
/// any work, each phase with its item count, one advance per item inside its
/// phase, and one result per variant that is the result the report holds.
/// </summary>
public sealed class MutationRunnerProgressTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "trulic-mutprogress-" + Guid.NewGuid().ToString("N"));

    public MutationRunnerProgressTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>TRULIC3005 off, so the branch that no row reaches derives
    /// variants. Those get their result while the run prepares them; the
    /// other variants run.</summary>
    private static readonly Trulic.Compiler.Config.TrulicProjectConfig UntakenOutcomesOff = new(
        new Dictionary<string, string>(),
        new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
        {
            ["TRULIC3005"] = Trulic.Compiler.Config.ConfigSeverityOverride.None,
        });

    private MutationBaseline Baseline()
    {
        var path = Path.Combine(_tempDir, "grade.trulic");
        File.WriteAllText(path, """
            module Probe.MutationProgress

            pure Grade(n: Integer): Integer
              verify "graded" {
                (5) == 0
                (20) == 1
              }
            {
              if (n > 100) {
                return n - 100;
              }
              return if (n < 10) { 0 } else { 1 };
            }
            """);
        var result = MutationBaseline.Run(new[] { path }, UntakenOutcomesOff);
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        return result.Value;
    }

    private sealed record Event(string Kind, MutationPhase? Phase = null, int Items = 0, int Cached = 0,
        MutationVariantResult? Result = null, IReadOnlyList<MutationVariant>? Variants = null);

    private sealed class Recorder : IMutationProgress
    {
        public ConcurrentQueue<Event> Events { get; } = new();

        public void Planned(IReadOnlyList<MutationVariant> variants) => Events.Enqueue(new Event("planned", Variants: variants));

        public void PhaseStarted(MutationPhase phase, int items, int cached) =>
            Events.Enqueue(new Event("phase", phase, items, cached));

        public void Advanced(MutationPhase phase) => Events.Enqueue(new Event("advanced", phase));

        public void Assessed(MutationVariantResult result, TimeSpan spent)
        {
            Assert.True(spent >= TimeSpan.Zero);
            Events.Enqueue(new Event("assessed", Result: result));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void TheRunReportsItsPlanPhasesAndEveryResult_InPhaseOrder(int degree)
    {
        var baseline = Baseline();
        var recorder = new Recorder();
        using var runner = new MutationRunner();

        var report = runner.Run(baseline, new MutationRunOptions { MaxDegreeOfParallelism = degree, Progress = recorder });

        var events = recorder.Events.ToList();
        Assert.Equal("planned", events[0].Kind);
        Assert.Equal(report.Variants.Select(v => v.Variant), events[0].Variants!);
        Assert.Equal(1, events.Count(e => e.Kind == "planned"));

        var phases = events.Where(e => e.Kind == "phase").ToList();
        Assert.Equal([MutationPhase.Prepare, MutationPhase.Lookup, MutationPhase.Compile, MutationPhase.Execute, MutationPhase.Assess],
            phases.Select(p => p.Phase!.Value));
        var prepare = phases[0];
        var lookup = phases[1];
        var compile = phases[2];
        var execute = phases[3];
        var assess = phases[4];
        Assert.Equal(assess.Items, lookup.Items);
        Assert.Equal(report.Variants.Count, prepare.Items);
        Assert.Equal(1, compile.Items);
        Assert.Equal(0, execute.Cached);
        Assert.Equal(assess.Items, execute.Items + execute.Cached);

        // Every advance falls inside its own phase, and each phase advances once per item.
        MutationPhase? current = null;
        var advanced = new Dictionary<MutationPhase, int>();
        var assessedIn = new Dictionary<MutationPhase, int>();
        foreach (var e in events.Skip(1))
        {
            switch (e.Kind)
            {
                case "phase": current = e.Phase; break;
                case "advanced":
                    Assert.Equal(current, e.Phase);
                    advanced[e.Phase!.Value] = advanced.GetValueOrDefault(e.Phase!.Value) + 1;
                    break;
                case "assessed":
                    assessedIn[current!.Value] = assessedIn.GetValueOrDefault(current!.Value) + 1;
                    break;
                default: throw new InvalidOperationException(e.Kind);
            }
        }
        Assert.Equal(prepare.Items, advanced[MutationPhase.Prepare]);
        Assert.Equal(lookup.Items, advanced[MutationPhase.Lookup]);
        Assert.Equal(compile.Items, advanced[MutationPhase.Compile]);
        Assert.Equal(execute.Items, advanced[MutationPhase.Execute]);
        Assert.Equal(assess.Items, advanced[MutationPhase.Assess]);
        Assert.Equal(2, assessedIn.Count);
        Assert.Equal(prepare.Items - assess.Items, assessedIn[MutationPhase.Prepare]);
        Assert.Equal(assess.Items, assessedIn[MutationPhase.Assess]);
        Assert.True(assessedIn[MutationPhase.Prepare] > 0, "the fixture needs a variant that no row reaches");
        Assert.True(assess.Items > 0, "the fixture needs a variant that runs");

        // One result per variant, and it is the result the report holds.
        var assessed = events.Where(e => e.Kind == "assessed").Select(e => e.Result!).ToList();
        Assert.Equal(report.Variants.Count, assessed.Count);
        Assert.All(report.Variants, v => Assert.Contains(assessed, a => ReferenceEquals(a, v)));
    }

    /// <summary>A recorder that cancels the run at the first advance of
    /// <paramref name="phase"/>, as Ctrl+C does.</summary>
    private sealed class CancelAt(MutationPhase phase, CancellationTokenSource cancellation) : IMutationProgress
    {
        public List<MutationPhase> Started { get; } = [];

        public void Planned(IReadOnlyList<MutationVariant> variants) { }

        public void PhaseStarted(MutationPhase started, int items, int cached)
        {
            lock (Started) Started.Add(started);
        }

        public void Advanced(MutationPhase advanced)
        {
            if (advanced == phase) cancellation.Cancel();
        }

        public void Assessed(MutationVariantResult result, TimeSpan spent) { }
    }

    [Fact]
    public void Cancelling_WhileTheCacheIsLookedUp_StopsBeforeTheNextVariantIsHashed()
    {
        var baseline = Baseline();
        using var runner = new MutationRunner();
        using var cancellation = new CancellationTokenSource();
        var recorder = new CancelAt(MutationPhase.Lookup, cancellation);

        Assert.ThrowsAny<OperationCanceledException>(() => runner.Run(
            baseline, new MutationRunOptions { CacheRoot = _tempDir, Progress = recorder }, cancellation.Token));

        Assert.Equal([MutationPhase.Prepare, MutationPhase.Lookup], recorder.Started);
    }

    [Fact]
    public void ARunCancelledWhileItExecutes_LeavesItsFinishedVariantsInTheCache_ForTheNextRun()
    {
        var baseline = Baseline();
        using var runner = new MutationRunner();
        using var cancellation = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() => runner.Run(
            baseline,
            new MutationRunOptions { CacheRoot = _tempDir, MaxDegreeOfParallelism = 1, Progress = new CancelAt(MutationPhase.Execute, cancellation) },
            cancellation.Token));
        var recorder = new Recorder();
        runner.Run(baseline, new MutationRunOptions { CacheRoot = _tempDir, Progress = recorder });

        var execute = Assert.Single(recorder.Events, e => e.Kind == "phase" && e.Phase == MutationPhase.Execute);
        Assert.Equal(1, execute.Cached);
        Assert.True(execute.Items > 0, "the fixture needs a second variant that runs");
    }

    /// <summary>A clock that moves only while the run looks the cache up,
    /// by <see cref="Step"/> on each read.</summary>
    private sealed class LookupClock : IMutationProgress
    {
        public const long Step = 1_000_000_000;

        private volatile int _phase = -1;
        private long _now;

        public ConcurrentQueue<(MutationPhase Phase, TimeSpan Spent)> Assessed { get; } = new();

        public int LookedUp { get; private set; }

        public long Read() => _phase == (int)MutationPhase.Lookup ? Interlocked.Add(ref _now, Step) : Interlocked.Read(ref _now);

        public void Planned(IReadOnlyList<MutationVariant> variants) { }

        public void PhaseStarted(MutationPhase phase, int items, int cached)
        {
            _phase = (int)phase;
            if (phase == MutationPhase.Lookup) LookedUp = items;
        }

        public void Advanced(MutationPhase phase) { }

        void IMutationProgress.Assessed(MutationVariantResult result, TimeSpan spent) => Assessed.Enqueue(((MutationPhase)_phase, spent));
    }

    [Fact]
    public void AVariantsTime_CountsItsCacheLookup()
    {
        var baseline = Baseline();
        var clock = new LookupClock();
        using var runner = new MutationRunner(timestamp: clock.Read);

        var report = runner.Run(baseline, new MutationRunOptions { CacheRoot = _tempDir, MaxDegreeOfParallelism = 1, Progress = clock });

        // Every variant assessed after the lookup read the clock twice there,
        // one step apart; a variant decided while preparing never reached it.
        var assessed = clock.Assessed.Where(a => a.Phase == MutationPhase.Assess).ToList();
        var prepared = clock.Assessed.Where(a => a.Phase == MutationPhase.Prepare).ToList();
        Assert.True(clock.LookedUp > 0, "the fixture needs a variant that is looked up");
        Assert.Equal(clock.LookedUp, assessed.Count);
        Assert.All(assessed, a => Assert.Equal(Stopwatch.GetElapsedTime(0, LookupClock.Step), a.Spent));
        Assert.NotEmpty(prepared);
        Assert.All(prepared, a => Assert.Equal(TimeSpan.Zero, a.Spent));
        Assert.Equal(report.Variants.Count, assessed.Count + prepared.Count);
    }

    [Fact]
    public void ACachedVariant_CountsAsCached_AndTheExecutePhaseDoesNotRunIt()
    {
        var baseline = Baseline();
        using var runner = new MutationRunner();
        runner.Run(baseline, new MutationRunOptions { CacheRoot = _tempDir });
        var recorder = new Recorder();

        runner.Run(baseline, new MutationRunOptions { CacheRoot = _tempDir, Progress = recorder });

        var phases = recorder.Events.Where(e => e.Kind == "phase").ToList();
        var execute = Assert.Single(phases, p => p.Phase == MutationPhase.Execute);
        var assess = Assert.Single(phases, p => p.Phase == MutationPhase.Assess);
        Assert.Equal(0, execute.Items);
        Assert.Equal(assess.Items, execute.Cached);
        Assert.True(execute.Cached > 0);
        Assert.Equal(0, recorder.Events.Count(e => e.Kind == "advanced" && e.Phase == MutationPhase.Execute));
        Assert.Equal(0, Assert.Single(phases, p => p.Phase == MutationPhase.Compile).Items);
    }
}
