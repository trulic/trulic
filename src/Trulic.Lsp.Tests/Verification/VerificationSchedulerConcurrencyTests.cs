using Trulic.Compiler.Ast;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Trulic.Testing;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// Deterministic tests for the <see cref="VerificationScheduler"/> concurrency
/// contract (ADR-0004 §cancellation / latency), driven through a controllable
/// <see cref="IIncrementalDriver"/> fake whose <c>ExecuteEntries</c> blocks on a
/// gate until released or cancelled. The real driver runs SMT/Roslyn, so a
/// suite over it can only poll happy-path timing; these gate-based tests
/// assert the actual contract — a superseding edit preempts the in-flight
/// discharge without stalling, dispose drains, and remove cancels — with no
/// flakiness and no real solver time.
/// </summary>
public class VerificationSchedulerConcurrencyTests
{
    [Fact]
    public async Task WorkIdle_WaitsForAnAdmittedBackgroundRun()
    {
        var fake = new GatedFakeDriver();
        fake.SetEntries(Entry("A_smoke", "a.trulic", "M.A", VcTier.Fast));
        fake.SetAffected("M.A");
        using var scheduler = VerificationScheduler.Create(fake);
        await scheduler.ApplyEditAsync("a.trulic", Module("M.A"));
        Assert.True(await fake.WaitForExecuteEnteredAsync());
        var idle = scheduler.WorkIdle;
        Assert.False(idle.IsCompleted);
        fake.ReleaseGate();
        await idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(scheduler.WorkIdle.IsCompleted);
        Assert.Single(fake.AsyncBatches);
    }

    [Fact]
    public async Task ReEditingSameTarget_PreemptsInFlightDischarge_WithoutStalling()
    {
        // A Fast-tier discharge for M.A is held open at the gate (it holds the
        // driver lock). Re-editing the same file must cancel that cycle BEFORE
        // awaiting the lock, so the gated discharge unwinds, releases the lock,
        // and the second edit completes promptly — cancel-on-edit + no-stall.
        var fake = new GatedFakeDriver();
        fake.SetEntries(Entry("A_smoke", "a.trulic", "M.A", VcTier.Fast));
        fake.SetAffected("M.A");

        using var scheduler = VerificationScheduler.Create(fake);

        var firstEdit = scheduler.ApplyEditAsync("a.trulic", Module("M.A"));
        await fake.WaitForExecuteEnteredAsync();

        fake.SetAffected("M.A");
        var secondEdit = scheduler.ApplyEditAsync("a.trulic", Module("M.A"));
        var completed = await Task.WhenAny(secondEdit, Task.Delay(HangGuard.Bound));

        Assert.True(completed == secondEdit,
            "Re-edit stalled behind the in-flight discharge it was supposed to preempt.");
        await secondEdit;
        Assert.True(fake.LastExecuteWasCancelled,
            "Superseding edit did not cancel the in-flight discharge's token.");

        await firstEdit;
    }

    [Fact]
    public async Task Dispose_DrainsInFlightDischarge_WithoutThrowing()
    {
        var fake = new GatedFakeDriver();
        fake.SetEntries(Entry("A_smoke", "a.trulic", "M.A", VcTier.Fast));
        fake.SetAffected("M.A");

        var scheduler = VerificationScheduler.Create(fake);
        var edit = scheduler.ApplyEditAsync("a.trulic", Module("M.A"));
        await fake.WaitForExecuteEnteredAsync();

        // Dispose cancels then drains; the gated discharge unwinds on
        // cancellation. Must not throw and must not deadlock.
        var dispose = Task.Run(scheduler.Dispose);
        var completed = await Task.WhenAny(dispose, Task.Delay(HangGuard.Bound));
        Assert.True(completed == dispose, "Dispose did not drain in bounded time.");
        await dispose; // surfaces any exception thrown during drain
        // Dispose returns after its own drain bound whether or not it cancelled.
        Assert.True(await Task.Run(() => SpinWait.SpinUntil(() => fake.LastExecuteWasCancelled, HangGuard.Bound)),
            "Dispose did not cancel the in-flight discharge.");

        await edit;
    }

    [Fact]
    public async Task RemoveModule_CancelsTheFilesInFlightDischarge_WithoutStalling()
    {
        var fake = new GatedFakeDriver();
        fake.SetEntries(Entry("A_smoke", "a.trulic", "M.A", VcTier.Fast));
        fake.SetAffected("M.A");

        using var scheduler = VerificationScheduler.Create(fake);
        var edit = scheduler.ApplyEditAsync("a.trulic", Module("M.A"));
        await fake.WaitForExecuteEnteredAsync();

        // Removing the file must cancel its in-flight cycle before awaiting the
        // lock, so the discharge can't republish for the removed file and the
        // close path doesn't stall.
        var remove = scheduler.RemoveModuleAsync("a.trulic");
        var completed = await Task.WhenAny(remove, Task.Delay(HangGuard.Bound));
        Assert.True(completed == remove, "RemoveModuleAsync stalled behind the in-flight discharge.");
        await remove;

        Assert.True(fake.LastExecuteWasCancelled,
            "RemoveModuleAsync did not cancel the file's in-flight discharge.");
        await edit;
    }

    [Fact]
    public async Task SpecBlockEdit_WhileDischargeInFlight_DispatchesTheEntryExactlyOnce()
    {
        // A Fast-tier proof discharge is in flight (gated). The user then edits
        // only that proof's claim: the target function's hash is unchanged
        // (spec blocks are excluded from function hashes by design) but the
        // entry's own descriptor hash changes. The edit must (a) preempt the
        // now-stale in-flight discharge and (b) dispatch the re-hashed entry
        // exactly once — the per-entry dirty diff and the preempted-salvage
        // path must not both add it to the new cycle.
        var fake = new GatedFakeDriver();
        var entryV1 = Entry("F_proof_doubles", "a.trulic", "M.F", VcTier.Fast) with { LogicHash = 1UL };
        fake.SetEntries(entryV1);
        fake.SetAffected("M.F");

        using var scheduler = VerificationScheduler.Create(fake);

        var firstEdit = scheduler.ApplyEditAsync("a.trulic", Module("M.F"));
        Assert.True(await fake.WaitForExecuteEnteredAsync(), "First discharge never started.");

        // Spec-block-only edit: same entry name, new content hash, no
        // target-level change.
        fake.SetEntries(entryV1 with { LogicHash = 2UL });
        fake.SetAffected();
        var secondEdit = scheduler.ApplyEditAsync("a.trulic", Module("M.F"));

        // Let the preempted first cycle unwind and the second cycle run.
        fake.ReleaseGate();
        await secondEdit;
        await firstEdit;
        fake.ReleaseGate();

        await WaitUntilAsync(() => fake.AsyncBatches.Count >= 2);

        // The second edit's cycle carries the entry exactly once. Without the
        // salvage exclusion it appears twice (once from the per-entry diff,
        // once re-salvaged from the preempted first cycle).
        var redispatch = fake.AsyncBatches[^1];
        Assert.Equal(1, redispatch.Count(e => e.Name == "F_proof_doubles"));
    }

    [Fact]
    public async Task RenamedEntry_WhileDischargeInFlight_IsNotSalvagedIntoTheNextCycle()
    {
        // A Fast-tier discharge for "F_proof_old" is in flight (gated). The
        // user renames the forall block: the target function's hash is
        // unchanged, but the entry list now carries "F_proof_new" instead.
        // The preempted "F_proof_old" descriptor must NOT be salvaged into the
        // next cycle — its entry no longer exists and re-executing it wastes a
        // discharge (#326). The renamed entry itself is dispatched once via
        // the per-entry dirty diff (a new key is dirty by definition).
        var fake = new GatedFakeDriver();
        fake.SetEntries(Entry("F_proof_old", "a.trulic", "M.F", VcTier.Fast) with { LogicHash = 1UL });
        fake.SetAffected("M.F");

        using var scheduler = VerificationScheduler.Create(fake);

        var firstEdit = scheduler.ApplyEditAsync("a.trulic", Module("M.F"));
        Assert.True(await fake.WaitForExecuteEnteredAsync(), "First discharge never started.");

        // Rename: same target, same content hash, different entry name; no
        // target-level change.
        fake.SetEntries(Entry("F_proof_new", "a.trulic", "M.F", VcTier.Fast) with { LogicHash = 1UL });
        fake.SetAffected();
        var secondEdit = scheduler.ApplyEditAsync("a.trulic", Module("M.F"));

        fake.ReleaseGate();
        await secondEdit;
        await firstEdit;
        fake.ReleaseGate();

        await WaitUntilAsync(() => fake.AsyncBatches.Count >= 2);

        // The next cycle carries the renamed entry exactly once and the
        // orphaned old descriptor never; across the whole test the old key is
        // dispatched only once (its original, preempted cycle).
        var redispatch = fake.AsyncBatches[^1];
        Assert.Equal(1, redispatch.Count(e => e.Name == "F_proof_new"));
        Assert.Equal(0, redispatch.Count(e => e.Name == "F_proof_old"));
        Assert.Equal(1, fake.AsyncBatches.Sum(b => b.Count(e => e.Name == "F_proof_old")));
    }

    [Fact]
    public async Task DeletedEntry_WhileDischargeInFlight_IsNotSalvagedIntoTheNextCycle()
    {
        // A Fast-tier discharge for "F_proof_doomed" is in flight (gated). The
        // user deletes the forall block: the entry list is now empty, no
        // target-level change. The edit must not dispatch any new cycle — the
        // preempted descriptor's entry no longer exists (#326).
        var fake = new GatedFakeDriver();
        fake.SetEntries(Entry("F_proof_doomed", "a.trulic", "M.F", VcTier.Fast) with { LogicHash = 1UL });
        fake.SetAffected("M.F");

        using var scheduler = VerificationScheduler.Create(fake);

        var firstEdit = scheduler.ApplyEditAsync("a.trulic", Module("M.F"));
        Assert.True(await fake.WaitForExecuteEnteredAsync(), "First discharge never started.");

        // The edit deletes the forall block.
        fake.SetEntries();
        fake.SetAffected();
        var secondEdit = scheduler.ApplyEditAsync("a.trulic", Module("M.F"));

        fake.ReleaseGate();
        await secondEdit;
        await firstEdit;

        // A buggy salvage would dispatch a new cycle whose ExecuteEntries
        // signals within this window; a correct scheduler dispatches nothing.
        var salvageDispatched = await fake.WaitForExecuteEnteredAsync(TimeSpan.FromMilliseconds(750));
        Assert.False(salvageDispatched,
            "Deleted entry's preempted descriptor was salvaged into a new discharge cycle.");
        Assert.Equal(1, fake.AsyncBatches.Sum(b => b.Count(e => e.Name == "F_proof_doomed")));
    }

    [Fact]
    public async Task PreemptedEntryUntouchedByEdit_IsSalvagedExactlyOnce()
    {
        // Two Fast-tier entries share one in-flight cycle. The edit then
        // changes only A's claim. B was cancelled solely to free the driver
        // lock: it must be salvaged into the next cycle exactly once,
        // alongside the re-hashed A — preemption must not lose valid
        // in-flight work, and the orphan-drop fix (#326) must not drop
        // entries that still exist.
        var fake = new GatedFakeDriver();
        var entryA = Entry("A_proof", "a.trulic", "M.A", VcTier.Fast) with { LogicHash = 1UL };
        var entryB = Entry("B_proof", "a.trulic", "M.B", VcTier.Fast) with { LogicHash = 1UL };
        fake.SetEntries(entryA, entryB);
        fake.SetAffected("M.A", "M.B");

        using var scheduler = VerificationScheduler.Create(fake);

        var firstEdit = scheduler.ApplyEditAsync("a.trulic", Module("M"));
        Assert.True(await fake.WaitForExecuteEnteredAsync(), "First discharge never started.");

        // Spec-block edit on A only; B's entry and target are untouched.
        fake.SetEntries(entryA with { LogicHash = 2UL }, entryB);
        fake.SetAffected();
        var secondEdit = scheduler.ApplyEditAsync("a.trulic", Module("M"));

        fake.ReleaseGate();
        await secondEdit;
        await firstEdit;
        fake.ReleaseGate();

        await WaitUntilAsync(() => fake.AsyncBatches.Count >= 2);

        var redispatch = fake.AsyncBatches[^1];
        Assert.Equal(1, redispatch.Count(e => e.Name == "A_proof"));
        Assert.Equal(1, redispatch.Count(e => e.Name == "B_proof"));
    }

    [Fact]
    public async Task EditingModule_DoesNotRedischargeItsUnaffectedModuleVcs()
    {
        // #311 regression: two module VCs live in the same module A, on
        // different targets. Editing one target must re-dispatch only that
        // target's VC — NOT the module's other VC. Before per-descriptor
        // enumeration, phase E ran per-module, so any edit to A re-discharged
        // every VC in A.
        var fake = new GatedFakeDriver();
        var vcAffected = ModuleVc("vc.reject.T1.X", "a.trulic", "M.A.T1") with { LogicHash = 1UL };
        var vcUnaffected = ModuleVc("vc.reject.T2.Y", "a.trulic", "M.A.T2") with { LogicHash = 2UL };
        fake.SetEntries(vcAffected, vcUnaffected);

        var published = new List<VerificationResult>();
        var publishLock = new object();
        using var scheduler = VerificationScheduler.Create(
            fake, publishResult: r => { lock (publishLock) published.Add(r); });

        // First edit is the baseline: both VCs are new, so both dispatch. Let
        // the cycle run to completion so nothing is left in flight to salvage.
        fake.SetAffected("M.A.T1", "M.A.T2");
        var firstEdit = scheduler.ApplyEditAsync("a.trulic", Module("M.A"));
        Assert.True(await fake.WaitForExecuteEnteredAsync(), "Baseline discharge never started.");
        fake.ReleaseGate();
        await firstEdit;
        await WaitUntilAsync(() => { lock (publishLock) return published.Count >= 2; });
        // The publish loop precedes the cycle's finally-removal, so wait for the
        // removal: the second edit must find no in-flight cycle to salvage from.
        await WaitUntilAsync(() => InFlightCycles(scheduler) == 0);

        // Second edit changes only T1's logic.
        fake.SetAffected("M.A.T1");
        var secondEdit = scheduler.ApplyEditAsync("a.trulic", Module("M.A"));
        Assert.True(await fake.WaitForExecuteEnteredAsync(), "Targeted re-discharge never started.");
        fake.ReleaseGate();
        await secondEdit;
        await WaitUntilAsync(() => fake.AsyncBatches.Count >= 2);

        var redispatch = fake.AsyncBatches[^1];
        Assert.Equal(1, redispatch.Count(e => e.Name == "vc.reject.T1.X"));
        Assert.Equal(0, redispatch.Count(e => e.Name == "vc.reject.T2.Y"));
    }

    private static EntryDescriptor ModuleVc(string name, string file, string target) =>
        new(name, file, Line: 1, Column: 1, TargetFunction: target,
            Kind: EntryKind.ModuleVc, Tier: VcTier.Fast, LogicHash: 0,
            Claim: ModuleVcClaim.RejectionCompleteness);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = System.DateTime.UtcNow + HangGuard.Bound;
        while (!condition() && System.DateTime.UtcNow < deadline)
            await Task.Delay(25);
        Assert.True(condition(), "condition not met before timeout");
    }

    private static int InFlightCycles(VerificationScheduler scheduler)
    {
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var gate = typeof(VerificationScheduler).GetField("_cyclesLock", flags)!.GetValue(scheduler)!;
        lock (gate)
            return ((System.Collections.ICollection)typeof(VerificationScheduler).GetField("_cycles", flags)!.GetValue(scheduler)!).Count;
    }

    [Fact]
    public async Task SharedWorkerPool_CapsConcurrentDischarges_AcrossSchedulers()
    {
        // Two schedulers (as DriverPool builds one per import closure) share a
        // single-permit worker pool. The first scheduler's background discharge
        // takes the only permit and parks at the gate; the second's discharge
        // must NOT enter ExecuteEntries until the first releases it — i.e.
        // maxParallelSmt caps SMT concurrency across schedulers, not per shard.
        using var sharedPool = new SemaphoreSlim(1, 1);

        var driverA = new GatedFakeDriver();
        driverA.SetEntries(Entry("A_smoke", "a.trulic", "M.A", VcTier.Fast));
        driverA.SetAffected("M.A");
        var driverB = new GatedFakeDriver();
        driverB.SetEntries(Entry("B_smoke", "b.trulic", "M.B", VcTier.Fast));
        driverB.SetAffected("M.B");

        using var schedulerA = VerificationScheduler.Create(driverA, sharedWorkerPool: sharedPool);
        using var schedulerB = VerificationScheduler.Create(driverB, sharedWorkerPool: sharedPool);

        await schedulerA.ApplyEditAsync("a.trulic", Module("M.A"));
        Assert.True(await driverA.WaitForExecuteEnteredAsync(),
            "First scheduler's discharge never started.");

        await schedulerB.ApplyEditAsync("b.trulic", Module("M.B"));
        // Give B's background cycle time to (try to) acquire the shared permit.
        await Task.Delay(500);
        Assert.False(driverB.ExecuteEntered,
            "Second scheduler ran a discharge while the shared worker-pool permit was held — the cap is per-scheduler, not global.");

        // Release the first; the freed permit lets the second proceed.
        driverA.ReleaseGate();
        Assert.True(await driverB.WaitForExecuteEnteredAsync(),
            "Second scheduler's discharge did not start after the shared permit was released.");
        driverB.ReleaseGate();
    }

    // ----- helpers --------------------------------------------------------

    private static EntryDescriptor Entry(string name, string file, string target, VcTier tier) =>
        new(name, file, Line: 1, Column: 1, TargetFunction: target,
            Kind: EntryKind.Verify, Tier: tier, LogicHash: 0);

    private static ModuleDecl Module(string name) =>
        new(name, Array.Empty<ImportDecl>(), Array.Empty<AstNode>(), null,
            new SourceLocation(1, 1));

    /// <summary>
    /// An <see cref="IIncrementalDriver"/> whose Fast/Background
    /// <see cref="ExecuteEntries"/> blocks until either the test releases the
    /// gate or the cancellation token fires, letting a test hold a discharge
    /// "in flight" and assert scheduler behaviour around it. Instant requests
    /// return immediately. The scheduler serialises driver access, so a single
    /// latch is sufficient.
    /// </summary>
    private sealed class GatedFakeDriver : IIncrementalDriver
    {
        private readonly SemaphoreSlim _executeEntered = new(0);
        private readonly SemaphoreSlim _gate = new(0);
        private List<EntryDescriptor> _entries = new();
        private HashSet<string> _affected = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ulong> _hashes = new(StringComparer.Ordinal);
        private ulong _bump;

        public volatile bool LastExecuteWasCancelled;
        // Set true once a Fast/Background ExecuteEntries has entered (and is
        // sitting at the gate). Lets a test assert a discharge has NOT started
        // because it's blocked acquiring a shared worker-pool slot.
        public volatile bool ExecuteEntered;
        // Every Fast/Background batch handed to ExecuteEntries, in dispatch
        // order. Lets tests assert what a cycle contained (e.g. no duplicate
        // dispatch of the same entry).
        //
        // Written on the driver thread and read on the test thread, so the
        // property hands back a SNAPSHOT taken under the same lock as the add
        // (#635). Exposing the live list raced twice over: an unlocked reader
        // could observe the incremented count before the element write was
        // published — `AsyncBatches[^1]` then returned null and the assertion
        // threw ArgumentNullException instead of failing on its subject — and a
        // `Count >= 2` wait followed by an indexed read could observe two
        // different states of a still-mutating list.
        private readonly List<IReadOnlyList<EntryDescriptor>> _asyncBatches = new();

        public List<IReadOnlyList<EntryDescriptor>> AsyncBatches
        {
            get { lock (_asyncBatches) return _asyncBatches.ToList(); }
        }

        public void SetEntries(params EntryDescriptor[] entries) => _entries = entries.ToList();
        public void SetAffected(params string[] targets) =>
            _affected = new HashSet<string>(targets, StringComparer.Ordinal);

        public Task<bool> WaitForExecuteEnteredAsync() => _executeEntered.WaitAsync(HangGuard.Bound);
        public Task<bool> WaitForExecuteEnteredAsync(TimeSpan timeout) => _executeEntered.WaitAsync(timeout);
        public void ReleaseGate() => _gate.Release();

        public void ApplyEdit(string filePath, ModuleDecl newModule)
        {
            // Bump the hash of every currently-affected target so the
            // scheduler's DiffAffectedTargets marks them dirty this cycle.
            _bump++;
            foreach (var t in _affected)
                _hashes[t] = _bump;
        }

        public void RemoveModule(string filePath)
        {
            foreach (var e in _entries.Where(e =>
                         string.Equals(e.SourceFile, filePath, StringComparison.Ordinal)).ToList())
                _hashes.Remove(e.TargetFunction);
            _entries = _entries.Where(e =>
                !string.Equals(e.SourceFile, filePath, StringComparison.Ordinal)).ToList();
        }

        public IReadOnlyList<EntryDescriptor> ListEntries() => _entries;

        public IReadOnlyDictionary<string, ulong> CurrentTargetHashes() =>
            new Dictionary<string, ulong>(_hashes, StringComparer.Ordinal);

        public DriverRun ExecuteEntries(
            IEnumerable<EntryDescriptor> requested, CancellationToken cancellationToken = default)
        {
            var list = requested.ToList();
            if (list.All(d => d.Tier == VcTier.Instant))
                return new DriverRun(System.Array.Empty<Trulic.Compiler.Diagnostics.Diagnostic>(), Results(list));

            lock (_asyncBatches) _asyncBatches.Add(list);
            ExecuteEntered = true;
            _executeEntered.Release();
            // Wait for the test to release the gate OR for cancellation.
            var index = WaitHandle.WaitAny(
                new[] { _gate.AvailableWaitHandle, cancellationToken.WaitHandle },
                HangGuard.GateBound);
            if (index == WaitHandle.WaitTimeout)
                throw new TimeoutException("the test never released the gate");
            if (index == 1 || cancellationToken.IsCancellationRequested)
            {
                LastExecuteWasCancelled = true;
                cancellationToken.ThrowIfCancellationRequested();
            }
            return new DriverRun(System.Array.Empty<Trulic.Compiler.Diagnostics.Diagnostic>(), Results(list));
        }

        private static List<VerificationResult> Results(IReadOnlyList<EntryDescriptor> batch) =>
            batch.Select(e => new VerificationResult(
                e.Name, e.SourceFile, e.Line, e.Column,
                VerificationState.Verified, TargetFunction: e.TargetFunction)).ToList();

        public void Dispose() { }
    }
}
