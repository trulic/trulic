using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Time.Testing;
using Spectre.Console.Testing;
using Trulic.Cli.Build;
using Trulic.Cli.Output;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Verification.Mutation;
using Xunit;
using ProgressStyle = Trulic.Cli.CliPolicy.ProgressStyle;

namespace Trulic.Cli.Tests;

/// <summary>
/// What a build prints while its mutation step runs, driven through
/// <see cref="MutationProgressTally"/> with a fake clock, so each line and
/// the moment it appears are pinned.
/// </summary>
public sealed class MutationProgressDisplayTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-display-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));
    private readonly TestConsole _console = new();
    private readonly MutationProgressTally _tally;

    public MutationProgressDisplayTests()
    {
        Directory.CreateDirectory(_root);
        _console.Profile.Width = 200;
        _tally = new MutationProgressTally(_time);
    }

    public void Dispose()
    {
        _console.Dispose();
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static MutationVariant Variant(string target, int line) =>
        new(null!, target, MutationOp.RelationalSwap, new SourceLocation(line, 10), null, "<", "<=");

    private static MutationVariantResult Result(MutationVariant variant, MutationVariantOutcome outcome) =>
        new(variant, outcome, 2, 0, 2, SiteReached: true, CountsInDenominator: true, EquivalenceAssessment: null);

    private MutationProgressDisplay Display(
        ProgressStyle style, bool verbose = false, GitHubActions? github = null, string? root = null) =>
        new(_console, _tally, _time, style, verbose, github, root, new MutationReuse(5, 2),
            survivor => $"  survived {survivor.Variant.TargetFqn} at line {survivor.Variant.Location.Line}");

    private string[] Lines() => _console.Output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    private void Advance(MutationPhase phase, int times)
    {
        for (var i = 0; i < times; i++) _tally.Advanced(phase);
    }

    private List<MutationVariant> Plan()
    {
        var variants = Enumerable.Range(1, 8).Select(i => Variant(i <= 6 ? "M.Slow" : "M.Fast", i)).ToList();
        _tally.Planned(variants);
        return variants;
    }

    [Fact]
    public void ALog_GetsThePlan_ThenAHeartbeatAtEachTenthAndAfter30Seconds_ButNoneInTheFirst5Seconds()
    {
        var display = Display(CliPolicy.ProgressStyle.Lines);
        var variants = Plan();
        _tally.PhaseStarted(MutationPhase.Prepare, 8, cached: 0);
        display.Tick();
        Advance(MutationPhase.Prepare, 8);
        _time.Advance(TimeSpan.FromSeconds(4));
        display.Tick();
        Assert.Equal(["Mutation: measuring 8 variant(s) in 2 declaration(s), reusing 5 from 2 unchanged declaration(s)."], Lines());

        _time.Advance(TimeSpan.FromSeconds(1));
        display.Tick();
        _tally.PhaseStarted(MutationPhase.Compile, 1, cached: 0);
        _tally.Advanced(MutationPhase.Compile);
        _tally.PhaseStarted(MutationPhase.Execute, 6, cached: 2);
        display.Tick();
        Advance(MutationPhase.Execute, 2);
        _time.Advance(TimeSpan.FromSeconds(6));
        display.Tick();
        display.Tick();
        _time.Advance(TimeSpan.FromSeconds(29));
        display.Tick();
        _time.Advance(TimeSpan.FromSeconds(1));
        display.Tick();
        _tally.PhaseStarted(MutationPhase.Assess, 8, cached: 0);
        _tally.Advanced(MutationPhase.Assess);
        _tally.Assessed(Result(variants[0], MutationVariantOutcome.DistinguishedByRowFailure), TimeSpan.FromSeconds(3));
        _tally.Advanced(MutationPhase.Assess);
        _tally.Assessed(Result(variants[1], MutationVariantOutcome.Indistinguishable), TimeSpan.FromSeconds(2));
        _tally.Advanced(MutationPhase.Assess);
        _tally.Assessed(Result(variants[7], MutationVariantOutcome.EquivalentProved), TimeSpan.FromSeconds(1));
        _time.Advance(TimeSpan.FromSeconds(1));
        display.Tick();

        Assert.Equal(
        [
            "Mutation: measuring 8 variant(s) in 2 declaration(s), reusing 5 from 2 unchanged declaration(s).",
            "Mutation: preparing 8/8 variant(s) (100%); 5s elapsed.",
            // Compile started and ended between two refreshes; it still gets its line.
            "Mutation: compiling 1/1 batch(es) (100%); 5s elapsed.",
            "Mutation: running 2/6 variant(s) (33%), 2 cached; 11s elapsed, about 12s left in this phase.",
            "Mutation: running 2/6 variant(s) (33%), 2 cached; 41s elapsed, about 1m12s left in this phase.",
            "Mutation: assessing 3/8 variant(s) (37%); 1 killed, 1 survived, 1 equivalent; 42s elapsed.",
        ], Lines());
    }

    [Fact]
    public void APhaseThatEndsInTheQuietStart_GetsItsLineWhenTheQuietStartEnds()
    {
        var display = Display(CliPolicy.ProgressStyle.Lines);
        Plan();
        _tally.PhaseStarted(MutationPhase.Prepare, 8, cached: 0);
        Advance(MutationPhase.Prepare, 8);
        _tally.PhaseStarted(MutationPhase.Lookup, 8, cached: 0);
        _time.Advance(TimeSpan.FromSeconds(1));
        display.Tick();
        _time.Advance(TimeSpan.FromSeconds(4));
        display.Tick();

        Assert.Equal(
        [
            "Mutation: measuring 8 variant(s) in 2 declaration(s), reusing 5 from 2 unchanged declaration(s).",
            "Mutation: preparing 8/8 variant(s) (100%); 5s elapsed.",
        ], Lines());
    }

    [Fact]
    public void Verbose_PrintsEachSurvivorAsItArrives_ThenThePhaseTimesAndTheSlowestDeclarations()
    {
        var display = Display(CliPolicy.ProgressStyle.Lines, verbose: true);
        var variants = Plan();
        _tally.PhaseStarted(MutationPhase.Prepare, 8, cached: 0);
        _time.Advance(TimeSpan.FromSeconds(2));
        _tally.PhaseStarted(MutationPhase.Assess, 8, cached: 0);
        _tally.Assessed(Result(variants[2], MutationVariantOutcome.Indistinguishable), TimeSpan.FromSeconds(70));
        display.Tick();
        _tally.Assessed(Result(variants[6], MutationVariantOutcome.Indistinguishable), TimeSpan.FromSeconds(4));
        _tally.Assessed(Result(variants[7], MutationVariantOutcome.Unassessed), TimeSpan.FromSeconds(1));
        _time.Advance(TimeSpan.FromSeconds(1));
        _tally.Finish();
        display.Tick();
        display.End(cancelled: false);

        Assert.Equal(
        [
            "Mutation: measuring 8 variant(s) in 2 declaration(s), reusing 5 from 2 unchanged declaration(s).",
            "  survived M.Slow at line 3",
            "  survived M.Fast at line 7",
            "Mutation phases: preparing 2s, assessing 1s.",
            "Slowest declarations:",
            "    1m10s  M.Slow, 1 variant(s)",
            "       5s  M.Fast, 2 variant(s)",
        ], Lines());
    }

    [Fact]
    public void WithoutVerbose_NoSurvivorOrTimingIsPrinted_AndNothingToMeasurePrintsNoPlan()
    {
        var display = Display(CliPolicy.ProgressStyle.Lines);
        _tally.Planned([]);
        _tally.PhaseStarted(MutationPhase.Prepare, 0, cached: 0);
        _time.Advance(TimeSpan.FromSeconds(60));
        _tally.Finish();
        display.Tick();
        display.End(cancelled: false);

        Assert.Equal("", _console.Output);
    }

    [Fact]
    public void ACancelledRun_PrintsWhatItAssessed_WritesItToTheJobSummary_AndDeletesTheSnapshot()
    {
        var summary = Path.Combine(_root, "summary.md");
        using var workflow = GitHubActions.Simulate(summary);
        var display = Display(CliPolicy.ProgressStyle.Lines, github: GitHubActions.Current, root: _root);
        List<MutationVariant>? variants = null;

        var thrown = Assert.Throws<OperationCanceledException>(() => display.Run<int>(() =>
        {
            variants = Plan();
            _tally.PhaseStarted(MutationPhase.Prepare, 8, cached: 0);
            Advance(MutationPhase.Prepare, 8);
            _tally.Assessed(Result(variants[7], MutationVariantOutcome.Indistinguishable), TimeSpan.Zero);
            _tally.PhaseStarted(MutationPhase.Execute, 7, cached: 0);
            Advance(MutationPhase.Execute, 3);
            throw new OperationCanceledException();
        }));

        Assert.NotNull(thrown);
        var cancelled = "Mutation cancelled while running 3/7 variant(s); 1 of 8 variant(s) assessed "
            + "(0 killed, 1 survived, 0 equivalent). The outcome cache keeps the finished runs it can key for the next build.";
        Assert.Equal(
        [
            "::group::Mutation analysis",
            "Mutation: measuring 8 variant(s) in 2 declaration(s), reusing 5 from 2 unchanged declaration(s).",
            cancelled,
            "::endgroup::",
        ], Lines());
        Assert.Equal("### Mutation analysis\n\n" + cancelled + "\n\n", File.ReadAllText(summary));
        Assert.False(File.Exists(Path.Combine(_root, MutationProgressFile.RelativePath)));
    }

    [Fact]
    public void ARunThatFails_ReachesTheCaller_AndStillDeletesTheSnapshotAndClosesTheGroup()
    {
        using var workflow = GitHubActions.Simulate();
        var display = Display(CliPolicy.ProgressStyle.Lines, github: GitHubActions.Current, root: _root);

        var thrown = Assert.Throws<InvalidOperationException>(() => display.Run<int>(() =>
        {
            Plan();
            _tally.PhaseStarted(MutationPhase.Prepare, 8, cached: 0);
            display.Tick();
            Assert.True(File.Exists(Path.Combine(_root, MutationProgressFile.RelativePath)));
            throw new InvalidOperationException("boom");
        }));

        Assert.Equal("boom", thrown.Message);
        Assert.Equal("::endgroup::", Lines()[^1]);
        Assert.False(File.Exists(Path.Combine(_root, MutationProgressFile.RelativePath)));
    }

    [Fact]
    public void TheSnapshot_NamesThePhaseAndTheMeasuredDeclarations_AndIsRewrittenAtMostOnceASecond_AndEvery5Seconds()
    {
        var display = Display(CliPolicy.ProgressStyle.Lines, root: _root);
        var path = Path.Combine(_root, MutationProgressFile.RelativePath);
        Plan();
        _tally.PhaseStarted(MutationPhase.Execute, 6, cached: 2);
        display.Tick();
        var first = File.ReadAllText(path);
        Advance(MutationPhase.Execute, 1);
        _time.Advance(TimeSpan.FromMilliseconds(999));
        display.Tick();
        var withinASecond = File.ReadAllText(path);
        _time.Advance(TimeSpan.FromMilliseconds(1));
        display.Tick();
        var advanced = File.ReadAllText(path);
        _time.Advance(TimeSpan.FromSeconds(4));
        display.Tick();
        var unchanged = File.ReadAllText(path);
        _time.Advance(TimeSpan.FromSeconds(1));
        display.Tick();
        var heartbeat = MutationProgressFile.Read(_root)!;

        var firstSnapshot = System.Text.Json.JsonSerializer.Deserialize<MutationProgressFile>(first)!;
        Assert.Equal(("running", 0, 6, 0), (firstSnapshot.Phase, firstSnapshot.Done, firstSnapshot.Items, firstSnapshot.Survived));
        Assert.Equal(["M.Slow", "M.Fast"], firstSnapshot.Targets);
        Assert.Equal(Environment.ProcessId, firstSnapshot.ProcessId);
        Assert.True(firstSnapshot.ProcessRunning());
        Assert.Equal(first, withinASecond);
        Assert.NotEqual(first, advanced);
        Assert.Equal(advanced, unchanged);
        var advancedSnapshot = System.Text.Json.JsonSerializer.Deserialize<MutationProgressFile>(advanced)!;
        Assert.Equal(1, advancedSnapshot.Done);
        Assert.Equal(_time.GetUtcNow() - TimeSpan.FromSeconds(5), advancedSnapshot.Updated);
        Assert.Equal(_time.GetUtcNow(), heartbeat.Updated);
        Assert.Equal((1, 6), (heartbeat.Done, heartbeat.Items));
    }

    [Fact]
    public void ALiveDisplay_ShowsAPhaseRowEach_WithTheTallyOnTheAssessRow()
    {
        _console.Profile.Capabilities.Interactive = true;
        var display = Display(CliPolicy.ProgressStyle.Live);

        var result = display.Run(() =>
        {
            var variants = Plan();
            _tally.PhaseStarted(MutationPhase.Prepare, 8, cached: 0);
            Advance(MutationPhase.Prepare, 8);
            _tally.PhaseStarted(MutationPhase.Execute, 6, cached: 2);
            Advance(MutationPhase.Execute, 6);
            _tally.PhaseStarted(MutationPhase.Assess, 8, cached: 0);
            Advance(MutationPhase.Assess, 8);
            foreach (var variant in variants)
                _tally.Assessed(Result(variant, MutationVariantOutcome.DistinguishedByRowFailure), TimeSpan.Zero);
            return 7;
        });

        Assert.Equal(7, result);
        var output = _console.Output;
        Assert.Contains("Mutation: measuring 8 variant(s) in 2 declaration(s), reusing 5 from 2 unchanged declaration(s).", output, StringComparison.Ordinal);
        Assert.Contains("Preparing variant(s)", output, StringComparison.Ordinal);
        Assert.Contains("0s · 2 cached", output, StringComparison.Ordinal);
        Assert.Contains("0s · 0 survived, 8 killed, 0 equivalent", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Mutation: preparing", output, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryPhase_HasItsOwnVerb()
    {
        var verbs = Enum.GetValues<MutationPhase>().Select(MutationProgressDisplay.Verb).ToList();

        Assert.Equal(["preparing", "looking up", "compiling", "running", "assessing"], verbs);
    }

    [Fact]
    public void ALiveRow_ReadsItsTimeFromTheTally_SoAFinishedPhaseStopsAtItsLength()
    {
        Plan();
        _tally.PhaseStarted(MutationPhase.Prepare, 8, cached: 0);
        Advance(MutationPhase.Prepare, 8);
        _time.Advance(TimeSpan.FromSeconds(3));
        _tally.PhaseStarted(MutationPhase.Execute, 6, cached: 2);
        Advance(MutationPhase.Execute, 2);
        _time.Advance(TimeSpan.FromSeconds(8));
        var first = _tally.Snapshot();
        _time.Advance(TimeSpan.FromMinutes(5));
        var later = _tally.Snapshot();

        Assert.Equal(
            ["Preparing variant(s)", "Running variant(s)"],
            first.Phases.Select(phase => MutationProgressDisplay.LiveDescription(phase, first)));
        Assert.Equal(
            ["3s", "8s, about 16s left · 2 cached"],
            first.Phases.Select(phase => MutationProgressDisplay.LiveDetail(phase, first)));
        Assert.Equal("3s", MutationProgressDisplay.LiveDetail(later.Phases[0], later));
    }

    /// <summary>The test clock, counting the reads of its timestamp: the
    /// display reads it once per frame, when it takes the tally's snapshot.</summary>
    private sealed class CountingTime(FakeTimeProvider inner) : TimeProvider
    {
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override long GetTimestamp()
        {
            Interlocked.Increment(ref _reads);
            return inner.GetTimestamp();
        }
    }

    private static void WaitForReads(CountingTime time, int more)
    {
        var target = time.Reads + more;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (time.Reads < target && DateTime.UtcNow < deadline) Thread.Sleep(5);
    }

    [Fact]
    public void ALiveDisplay_KeepsItsBarPercentAndTimes_OnAn80ColumnTerminal_WhileAPhaseRunsAndAfter()
    {
        _console.Profile.Capabilities.Interactive = true;
        _console.Profile.Width = 80;
        var time = new CountingTime(_time);
        var tally = new MutationProgressTally(time);
        var display = new MutationProgressDisplay(_console, tally, time, CliPolicy.ProgressStyle.Live, false, null, null,
            new MutationReuse(0, 0), survivor => "");

        display.Run(() =>
        {
            var variants = Enumerable.Range(1, 8).Select(i => Variant("M.F", i)).ToList();
            tally.Planned(variants);
            // The display reads twice before the live display starts, then once per frame.
            WaitForReads(time, 3);
            tally.PhaseStarted(MutationPhase.Prepare, 8, cached: 0);
            for (var i = 0; i < 8; i++) tally.Advanced(MutationPhase.Prepare);
            tally.PhaseStarted(MutationPhase.Execute, 6, cached: 2);
            for (var i = 0; i < 6; i++) tally.Advanced(MutationPhase.Execute);
            tally.PhaseStarted(MutationPhase.Assess, 8, cached: 0);
            for (var i = 0; i < 4; i++)
            {
                tally.Advanced(MutationPhase.Assess);
                tally.Assessed(Result(variants[i], i == 0 ? MutationVariantOutcome.Indistinguishable : MutationVariantOutcome.DistinguishedByRowFailure), TimeSpan.Zero);
            }
            _time.Advance(TimeSpan.FromSeconds(8));
            // Two more frames start after the clock moved, so one whole frame shows the phase in flight.
            WaitForReads(time, 2);
            return 0;
        });

        var lines = _console.Output.ReplaceLineEndings("\n").Split('\n');
        var rows = lines.Where(line => line.StartsWith("Assessing", StringComparison.Ordinal)).Distinct().ToList();
        // In flight the spinner turns and the estimate shows.
        Assert.Contains(rows, row => System.Text.RegularExpressions.Regex.IsMatch(
            row.TrimEnd(), @"^Assessing variant\(s\) ━{12}  50% . 8s, about 8s left · 1 survived, 3 ki…$"));
        // The final frame, whole and in order: every row keeps its bar and percent.
        var frame = Array.LastIndexOf(lines, lines.Last(line => line.StartsWith("Preparing", StringComparison.Ordinal)));
        Assert.Equal(
        [
            "Preparing variant(s) ━━━━━━━━━━━━ 100%   0s",
            "Running variant(s)   ━━━━━━━━━━━━ 100%   0s · 2 cached",
            "Assessing variant(s) ━━━━━━━━━━━━  50%   8s · 1 survived, 3 killed, 0 equival…",
        ], lines.Skip(frame).Take(3).Select(line => line.TrimEnd()));
        Assert.All(lines, line => Assert.True(line.TrimEnd().Length <= 80, line));
        // A row that wraps leaves a continuation line that starts with spaces.
        Assert.DoesNotContain(lines, line => line.StartsWith(' ') && line.Trim().Length > 0);
    }

    [Fact]
    public void ALiveDisplay_ShowsNothing_WhenTheStepMeasuresNoVariant()
    {
        _console.Profile.Capabilities.Interactive = true;
        var display = Display(CliPolicy.ProgressStyle.Live);

        display.Run(() =>
        {
            _tally.Planned([]);
            foreach (var phase in Enum.GetValues<MutationPhase>())
                _tally.PhaseStarted(phase, 0, cached: 0);
            return 0;
        });

        Assert.Equal("", _console.Output);
    }

    [Fact]
    public void ABuildThatEnds_LeavesTheSnapshotOfAnotherBuildInTheSameRoot()
    {
        var other = MutationProgressFile.ForCurrentProcess(_time.GetUtcNow(), "running", 1, 2, 0, ["M.Other"]) with { ProcessId = -1 };
        MutationProgressFile.Write(_root, other);
        var display = Display(CliPolicy.ProgressStyle.Lines, root: _root);

        display.Run(() =>
        {
            _tally.Planned([]);
            return 0;
        });
        MutationProgressFile.DeleteOwn(_root);

        Assert.Equal(-1, MutationProgressFile.Read(_root)!.ProcessId);
    }

    [Fact]
    public void AWriteThatCannotReplaceTheSnapshot_LeavesNoTemporaryFile()
    {
        var path = Path.Combine(_root, MutationProgressFile.RelativePath);
        // A directory where the snapshot goes makes the replace fail on every platform.
        Directory.CreateDirectory(path);

        MutationProgressFile.Write(_root, MutationProgressFile.ForCurrentProcess(_time.GetUtcNow(), "running", 1, 2, 0, []));

        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!));
        Assert.True(Directory.Exists(path));
    }

    [Theory]
    [InlineData(59, "59s")]
    [InlineData(60, "1m00s")]
    [InlineData(3599, "59m59s")]
    [InlineData(3600, "1h00m")]
    [InlineData(7322, "2h02m")]
    public void Durations_ReadAsSecondsMinutesOrHours(int seconds, string expected) =>
        Assert.Equal(expected, MutationProgressDisplay.Duration(TimeSpan.FromSeconds(seconds)));
}
