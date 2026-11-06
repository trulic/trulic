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

