using System.Reflection;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Xunit;
namespace Trulic.Lsp.Tests.Verification;

public sealed class ClosedRerunTests
{
    private static ModuleDecl Module(int n) => TrulicParser.TryParse($"module M\npure F(): Integer {{ return {n}; }}").Module!;
    private static DeadOutcomeReport Report(ModuleDecl m) => new("dead", "M.F", "closed", IncrementalDriver.DeadOutcomeHashes([m])["M.F"], 0, []);
    private static void Ask(LiveVerificationCoordinator c, ModuleDecl m) => typeof(LiveVerificationCoordinator).GetMethod("RunClosedAgain", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(c, [new List<ModuleDecl> { m }, new List<DeadOutcomeReport> { Report(m) }, IncrementalDriver.DeadOutcomeHashes([m])]);
    private static DeadOutcomeReport? Stored(LiveVerificationCoordinator c)
    {
        var map = (Dictionary<string, Dictionary<string, DeadOutcomeReport>>)typeof(LiveVerificationCoordinator).GetField("_deadOutcomesByFile", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(c)!;
        return map.GetValueOrDefault("closed")?.GetValueOrDefault("M.F");
    }
    private sealed class Publisher : ILiveDecorationPublisher { public void Publish(LiveDecorationsParams p) { } }
    private sealed class Fake(DeadOutcomeReport report, int failure = 0) : IIncrementalDriver
    {
        public DeadOutcomeReport Answer => report;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public CancellationToken Token;
        public void ApplyEdit(string p, ModuleDecl m) { }
        public void RemoveModule(string p) { }
        public IReadOnlyDictionary<string, ulong> CurrentTargetHashes() => new Dictionary<string, ulong>();
        public IReadOnlyList<EntryDescriptor> ListEntries() => [new("dead", "closed", 1, 1, "M.F", EntryKind.DeadOutcomes, VcTier.Fast, report.LogicHash)];
        public DriverRun ExecuteEntries(IEnumerable<EntryDescriptor> entries, CancellationToken token = default)
        {
            Token = token; Entered.SetResult(); Release.Wait(TimeSpan.FromSeconds(15), CancellationToken.None);
            if (failure == 1) throw new InvalidOperationException("test failure");
            if (failure == 2) throw new OperationCanceledException(token);
            if (failure == 3) return new([], []);
            if (failure == 4) return new([], []) { DeadOutcomes = [report with { LogicHash = report.LogicHash + 1 }] };
            return new([], []) { DeadOutcomes = [report] };
        }
        public void Dispose() { Finished.TrySetResult(); }
    }
    [Fact]
    public async Task OlderFinishesLast_CannotOverwriteNewer_AndIsCancelled()
    {
        var a = Module(1); var b = Module(2); var first = new Fake(Report(a)); var second = new Fake(Report(b));
        using var c = new LiveVerificationCoordinator(new Publisher(), configuredSeverities: null);
        var queue = new Queue<Fake>([first, second]); c.ClosedDriverFactory = _ => queue.Dequeue();
        try
        {
            Ask(c, a); await first.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Ask(c, b); await second.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            second.Release.Set(); await second.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            first.Release.Set(); await first.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            c.Dispose();
            Assert.Equal(Report(b).LogicHash, Stored(c)!.LogicHash);
            Assert.True(first.Token.IsCancellationRequested);
        }
        finally { first.Release.Set(); second.Release.Set(); }
    }
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task UnansweredRun_RetriesTheSameHash(int failure)
    {
        var m = Module(1); var first = new Fake(Report(m), failure); var second = new Fake(Report(m));
        using var c = new LiveVerificationCoordinator(new Publisher(), configuredSeverities: null);
        var queue = new Queue<Fake>([first, second]); c.ClosedDriverFactory = _ => queue.Dequeue();
        Ask(c, m); await first.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var idle = c.ClosedRunsIdle; first.Release.Set(); await idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(Stored(c));
        Ask(c, m); await second.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        idle = c.ClosedRunsIdle; second.Release.Set(); await idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(second.Answer, Stored(c));
        Assert.Equal(0, Retained(c));
    }

    private static int Retained(LiveVerificationCoordinator c) =>
        ((System.Collections.IDictionary)typeof(LiveVerificationCoordinator).GetField("_closedRuns", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(c)!).Count;

    [Fact]
    public async Task SameTargetAndHash_Deduplicates_AndCompletionReleasesKeys()
    {
        using var c = new LiveVerificationCoordinator(new Publisher(), configuredSeverities: null);
        var calls = 0;
        for (var i = 0; i < 12; i++)
        {
            var m = Module(i); var fake = new Fake(Report(m));
            c.ClosedDriverFactory = _ => { Interlocked.Increment(ref calls); return fake; };
            Ask(c, m); await fake.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Ask(c, m); Assert.Equal(1, Retained(c));
            var idle = c.ClosedRunsIdle; fake.Release.Set(); await idle.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(i + 1, calls); Assert.Equal(0, Retained(c));
            Assert.Same(fake.Answer, Stored(c));
        }
    }

    [Fact]
    public async Task Edit_CancelsWithoutWaiting_AndLateReportIsRejected()
    {
        var m = Module(1); var fake = new Fake(Report(m));
        using var c = new LiveVerificationCoordinator(new Publisher(), configuredSeverities: null) { ClosedDriverFactory = _ => fake };
        Ask(c, m); await fake.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await c.InvalidateFileAsync("edited").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(fake.Token.IsCancellationRequested);
            Assert.False(fake.Finished.Task.IsCompleted);
        }
        finally { fake.Release.Set(); await c.ClosedRunsIdle.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.Null(Stored(c));
    }

    [Fact]
    public async Task Publication_RechecksTheSemanticHash_IndependentlyOfTheRequestedHash()
    {
        var m = Module(1); var fake = new Fake(Report(m));
        using var c = new LiveVerificationCoordinator(new Publisher(), configuredSeverities: null) { ClosedDriverFactory = _ => fake };
        typeof(LiveVerificationCoordinator).GetMethod("RunClosedAgain", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(c, [new List<ModuleDecl> { Module(2) }, new List<DeadOutcomeReport> { Report(m) }, IncrementalDriver.DeadOutcomeHashes([m])]);
        await fake.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var idle = c.ClosedRunsIdle; fake.Release.Set(); await idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(fake.Token.IsCancellationRequested);
        Assert.Null(Stored(c));
        Assert.Equal(0, Retained(c));
    }

    [Fact]
    public async Task Dispose_CancelsAndDrains()
    {
        var m = Module(1); var fake = new Fake(Report(m));
        var c = new LiveVerificationCoordinator(new Publisher(), configuredSeverities: null) { ClosedDriverFactory = _ => fake };
        Ask(c, m); await fake.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var dispose = Task.Run(c.Dispose);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => fake.Token.IsCancellationRequested, TimeSpan.FromSeconds(2)));
            Assert.False(dispose.IsCompleted);
        }
        finally { fake.Release.Set(); await dispose.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.True(fake.Finished.Task.IsCompleted);
    }
}
