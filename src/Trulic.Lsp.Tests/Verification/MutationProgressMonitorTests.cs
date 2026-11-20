using Microsoft.Extensions.Time.Testing;
using Trulic.Lsp.Verification;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// The editor's progress for a running build: it begins when a live snapshot
/// appears, reports when its message changes, and ends when the build deletes
/// the snapshot, or when the snapshot outlives its build.
/// </summary>
public sealed class MutationProgressMonitorTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-progress-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(Start);
    private readonly List<string> _sent = [];
    private bool _running = true;

    public MutationProgressMonitorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private sealed class Recorder(List<string> sent) : IMutationProgressSink
    {
        public void Begin(string message) => sent.Add("begin " + message);

        public void Report(string message) => sent.Add("report " + message);

        public void End() => sent.Add("end");
    }

    private string? _currentRoot;

    private MutationProgressMonitor Monitor()
    {
        _currentRoot = _root;
        return new(() => _currentRoot, new Recorder(_sent), _time, _ => _running);
    }

    private void Write(string phase, int done, int items, int survived, DateTimeOffset? updated = null) =>
        MutationProgressFile.Write(_root, new MutationProgressFile(
            4242, Start, updated ?? _time.GetUtcNow(), phase, done, items, survived, ["M.F"]));

    [Fact]
    public void ABuildThatRunsAndEnds_BeginsReportsAndEndsTheProgress()
    {
        using var monitor = Monitor();

        monitor.Refresh();
        Write("running", 3, 10, 0);
        monitor.Refresh();
        monitor.Refresh();
        Write("running", 4, 10, 1);
        monitor.Refresh();
        File.Delete(Path.Combine(_root, MutationProgressFile.RelativePath));
        monitor.Refresh();

        Assert.Equal(["begin running 3/10", "report running 4/10, 1 survived", "end"], _sent);
    }

    [Fact]
    public void ASnapshotWhoseBuildIsGone_EndsTheProgress_AtTheNextRecheck()
    {
        using var monitor = Monitor();
        Write("assessing", 1, 2, 0);
        monitor.Refresh();

        _running = false;
        _time.Advance(MutationProgressMonitor.Recheck - TimeSpan.FromTicks(1));
        Assert.Equal(["begin assessing 1/2"], _sent);
        _time.Advance(TimeSpan.FromTicks(1));

        Assert.Equal(["begin assessing 1/2", "end"], _sent);
    }

    [Fact]
    public void ASnapshotNotRewrittenFor30Seconds_EndsTheProgress()
    {
        using var monitor = Monitor();
        Write("running", 1, 2, 0);
        monitor.Refresh();

        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(["begin running 1/2"], _sent);
        _time.Advance(MutationProgressMonitor.Recheck);

        Assert.Equal(["begin running 1/2", "end"], _sent);
    }

    [Fact]
    public void ARootThatMoves_EndsTheOldRootsProgress_AndShowsTheNewRootsBuild()
    {
        using var monitor = Monitor();
        Write("running", 1, 4, 0);
        monitor.Refresh();
        var moved = Path.Combine(_root, "sub");
        Directory.CreateDirectory(moved);

        _currentRoot = moved;
        monitor.Refresh();
        MutationProgressFile.Write(moved, new MutationProgressFile(4242, Start, _time.GetUtcNow(), "assessing", 2, 4, 0, ["M.F"]));
        monitor.Refresh();
        _currentRoot = null;
        monitor.Refresh();

        Assert.Equal(["begin running 1/4", "end", "begin assessing 2/4", "end"], _sent);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void ASnapshotPastTheCutoff_IsStale_EvenByAMillisecond(int extraMilliseconds, bool live)
    {
        using var monitor = Monitor();
        Write("running", 1, 2, 0, updated: Start - TimeSpan.FromSeconds(30) - TimeSpan.FromMilliseconds(extraMilliseconds));

        monitor.Refresh();

        Assert.Equal(live ? ["begin running 1/2"] : [], _sent);
    }

    [Fact]
    public void AStaleSnapshot_BeginsNoProgress()
    {
        using var monitor = Monitor();
        Write("running", 1, 2, 0, updated: Start - TimeSpan.FromSeconds(31));

        monitor.Refresh();

        Assert.Empty(_sent);
    }

    [Fact]
    public void Dispose_EndsAShownProgress_AndLaterRefreshesSendNothing()
    {
        var monitor = Monitor();
        Write("compiling", 0, 1, 0);
        monitor.Refresh();

        monitor.Dispose();
        Write("compiling", 1, 1, 0);
        monitor.Refresh();
        _time.Advance(MutationProgressMonitor.Recheck);

        Assert.Equal(["begin compiling 0/1", "end"], _sent);
    }

    [Fact]
    public void TheSnapshotsOwnProcess_CountsAsRunning_AndAnotherProcessStartDoesNot()
    {
        var current = MutationProgressFile.ForCurrentProcess(Start, "running", 0, 1, 0, []);

        Assert.True(current.ProcessRunning());
        Assert.False((current with { ProcessStarted = current.ProcessStarted.AddSeconds(-1) }).ProcessRunning());
        Assert.False((current with { ProcessId = -1 }).ProcessRunning());
    }
}
