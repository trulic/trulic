using Trulic.Compiler.Ast;
using Trulic.Lsp.Verification;
using Trulic.Verification;

namespace Trulic.Lsp.Tests.Verification;

public sealed class SchedulerCancelledDrainTests
{
    [Fact]
    public async Task RemovalCancellation_DoesNotEndExecutionOwnership()
    {
        var driver = new HeldDriver();
        var scheduler = VerificationScheduler.Create(driver);
        Task? dispose = null;
        try
        {
            await scheduler.ExecuteAllAsync();
            await driver.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var remove = scheduler.RemoveModuleAsync("a.trulic");
            await driver.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            dispose = Task.Run(scheduler.Dispose);
            await Task.WhenAny(driver.Disposed.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            driver.Release.Set();
            var removalError = await Record.ExceptionAsync(() => remove.WaitAsync(TimeSpan.FromSeconds(5)));
            await dispose.WaitAsync(TimeSpan.FromSeconds(5));
            await driver.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal((false, true, 1, (string?)null),
                (driver.DisposedWhileExecuting, driver.Removed, driver.DisposeCount, removalError?.GetType().Name));
        }
        finally
        {
            driver.Release.Set();
            if (dispose is not null) await dispose.WaitAsync(TimeSpan.FromSeconds(5));
            else scheduler.Dispose();
        }
    }

    public enum CancellationRoute { File, Target, All }
    public enum WaitingOperation { Remove, Edit, Refresh }
    public static IEnumerable<object[]> Cells =>
        from route in Enum.GetValues<CancellationRoute>()
        from shared in new[] { false, true }
        from operation in Enum.GetValues<WaitingOperation>()
        select new object[] { route, shared, operation };

    [Theory]
    [MemberData(nameof(Cells))]
    public async Task PriorCancellation_KeepsAllResourceUsersDrainable(CancellationRoute route, bool shared, WaitingOperation operation)
    {
        Assert.Equal(18, Cells.Count());
        Assert.Equal(new[] { "File", "Target", "All" }, Enum.GetNames<CancellationRoute>());
        Assert.Equal(new[] { "Remove", "Edit", "Refresh" }, Enum.GetNames<WaitingOperation>());
        using var pool = new SemaphoreSlim(1, 1);
        var driver = new HeldDriver();
        var scheduler = VerificationScheduler.Create(driver, sharedWorkerPool: shared ? pool : null);
        Task? dispose = null;
        try
        {
            await scheduler.ExecuteAllAsync();
            await driver.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var method = route switch { CancellationRoute.File => "CancelCyclesTouchingFile", CancellationRoute.Target => "CancelIntersectingCycles", _ => "CancelAllCycles" };
            object[]? args = route switch { CancellationRoute.File => ["a.trulic"], CancellationRoute.Target => [new HashSet<string> { "M.F" }], _ => null };
            typeof(VerificationScheduler).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(scheduler, args);
            await driver.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task waiter = operation switch
            {
                WaitingOperation.Remove => scheduler.RemoveModuleAsync("a.trulic"),
                WaitingOperation.Edit => scheduler.ApplyEditAsync("a.trulic", new ModuleDecl("M", [], [], null, new SourceLocation(1, 1))),
                _ => scheduler.ExecuteAllAsync(),
            };
            dispose = Task.Run(scheduler.Dispose);
            await Task.WhenAny(driver.Disposed.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            driver.Release.Set();
            var error = await Record.ExceptionAsync(() => waiter.WaitAsync(TimeSpan.FromSeconds(5)));
            await dispose.WaitAsync(TimeSpan.FromSeconds(5));
            await driver.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal((false, 1, (string?)null), (driver.DisposedWhileExecuting, driver.DisposeCount, error?.GetType().Name));
            var pending = typeof(VerificationScheduler).GetField("_unfinished", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scheduler)!;
            Assert.Equal(0, (int)pending.GetType().GetProperty("Count")!.GetValue(pending)!);
            if (shared) Assert.Equal(1, pool.CurrentCount);
            scheduler.Dispose();
            Assert.Equal(1, driver.DisposeCount);
        }
        finally
        {
            driver.Release.Set();
            if (dispose is not null) await dispose.WaitAsync(TimeSpan.FromSeconds(5));
            else scheduler.Dispose();
        }
    }

    [Fact]
    public async Task PoolDisposal_KeepsTheCancelledShardAndRemovalAlive()
    {
        var driver = new HeldDriver();
        var pool = new DriverPool(1, null, _ => { }, _ => { }, (_, _) => { }, null, _ => driver);
        Task? dispose = null;
        try
        {
            var module = new ModuleDecl("M", [], [], null, new SourceLocation(1, 1));
            await pool.ApplyEditAsync([("a.trulic", module)], "a.trulic", module, CancellationToken.None);
            await driver.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var remove = pool.RemoveModuleAsync([], "a.trulic");
            await driver.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            dispose = Task.Run(pool.Dispose);
            await Task.WhenAny(driver.Disposed.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            driver.Release.Set();
            var error = await Record.ExceptionAsync(() => remove.WaitAsync(TimeSpan.FromSeconds(5)));
            await dispose.WaitAsync(TimeSpan.FromSeconds(5));
            await driver.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal((false, true, 1, (string?)null),
                (driver.DisposedWhileExecuting, driver.Removed, driver.DisposeCount, error?.GetType().Name));
            pool.Dispose();
            Assert.Equal(1, driver.DisposeCount);
        }
        finally
        {
            driver.Release.Set();
            if (dispose is not null) await dispose.WaitAsync(TimeSpan.FromSeconds(5));
            else pool.Dispose();
        }
    }

    [Theory]
    [InlineData(CancellationRoute.File)]
    [InlineData(CancellationRoute.Target)]
    [InlineData(CancellationRoute.All)]
    public async Task CancelledWorkerWait_DrainsWithoutEnteringTheDriver(CancellationRoute route)
    {
        using var worker = new SemaphoreSlim(0, 1);
        var driver = new HeldDriver();
        var scheduler = VerificationScheduler.Create(driver, sharedWorkerPool: worker);
        await scheduler.ExecuteAllAsync();
        var method = route switch { CancellationRoute.File => "CancelCyclesTouchingFile", CancellationRoute.Target => "CancelIntersectingCycles", _ => "CancelAllCycles" };
        object[]? args = route switch { CancellationRoute.File => ["a.trulic"], CancellationRoute.Target => [new HashSet<string> { "M.F" }], _ => null };
        typeof(VerificationScheduler).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(scheduler, args);
        await Task.Run(scheduler.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
        await driver.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(driver.Entered.Task.IsCompleted);
        Assert.Equal(1, driver.DisposeCount);
        Assert.Equal(0, worker.CurrentCount);
        worker.Release();
        Assert.Equal(1, worker.CurrentCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyShutdown_RejectsNewResourceUsers_AndDisposesOnce(bool shared)
    {
        using var worker = new SemaphoreSlim(1, 1);
        var driver = new HeldDriver();
        var scheduler = VerificationScheduler.Create(driver, sharedWorkerPool: shared ? worker : null);
        scheduler.Dispose(); scheduler.Dispose();
        Assert.Equal(1, driver.DisposeCount);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => scheduler.ExecuteAllAsync());
        if (shared) Assert.Equal(1, worker.CurrentCount);
    }

    private sealed class HeldDriver : IIncrementalDriver
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        private int _active;
        private int _disposed;
        public int DisposeCount => Volatile.Read(ref _disposed);
        public bool DisposedWhileExecuting { get; private set; }
        public bool Removed { get; private set; }
        public void ApplyEdit(string path, ModuleDecl module) { }
        public void RemoveModule(string path) { Removed = true; }
        public IReadOnlyList<EntryDescriptor> ListEntries() => Removed ? [] :
            [new("row", "a.trulic", 1, 1, "M.F", EntryKind.Verify, VcTier.Fast, 1)];
        public IReadOnlyDictionary<string, ulong> CurrentTargetHashes() => new Dictionary<string, ulong>();
        public DriverRun ExecuteEntries(IEnumerable<EntryDescriptor> entries, CancellationToken token = default)
        {
            Interlocked.Exchange(ref _active, 1);
            using var registration = token.Register(() => Cancelled.TrySetResult());
            Entered.TrySetResult();
            try { Release.Wait(CancellationToken.None); token.ThrowIfCancellationRequested(); return new([], []); }
            finally { Interlocked.Exchange(ref _active, 0); }
        }
        public void Dispose()
        {
            DisposedWhileExecuting = Volatile.Read(ref _active) != 0;
            Interlocked.Increment(ref _disposed);
            Disposed.TrySetResult();
        }
    }
}

