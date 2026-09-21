using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Trulic.Verification.Smt;

internal interface ISmtWorkerSession : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    void Send(string requestPath, string responsePath);
    Task<string?> ReadCompletionAsync();
    void KillAndDrain();
}

internal sealed class SmtWorkerPool : IDisposable
{
    private readonly Func<ISmtWorkerSession> _factory;
    private readonly SemaphoreSlim _slots;
    private readonly CancellationTokenSource _disposeCancellation = new();
    private readonly ConcurrentBag<ISmtWorkerSession> _idle = new();
    private readonly ConcurrentDictionary<int, ISmtWorkerSession> _all = new();
    private readonly Action? _waitingForSlot;
    private int _disposed;

    public SmtWorkerPool(
        int capacity,
        Func<ISmtWorkerSession> factory,
        Action? waitingForSlot = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _waitingForSlot = waitingForSlot;
        _slots = new SemaphoreSlim(capacity, capacity);
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The returned lease owns the slot and session until disposal.")]
    public Lease Rent(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, _disposeCancellation.Token);
        _waitingForSlot?.Invoke();
        _slots.Wait(linked.Token);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            while (_idle.TryTake(out var existing))
            {
                if (!existing.HasExited) return new Lease(this, existing);
                Remove(existing);
            }
            var created = _factory();
            _all[created.Id] = created;
            return new Lease(this, created);
        }
        catch
        {
            _slots.Release();
            throw;
        }
    }

    private void Return(ISmtWorkerSession worker)
    {
        if (Volatile.Read(ref _disposed) == 0 && !worker.HasExited)
            _idle.Add(worker);
        else
            Remove(worker);
        _slots.Release();
    }

    private void Remove(ISmtWorkerSession worker)
    {
        if (_all.TryRemove(worker.Id, out _))
        {
            worker.KillAndDrain();
            worker.Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _disposeCancellation.Cancel();
        foreach (var worker in _all.Values)
            Remove(worker);
        while (_idle.TryTake(out _)) { }
        _disposeCancellation.Dispose();
    }

    internal sealed class Lease : IDisposable
    {
        private readonly SmtWorkerPool _owner;
        private bool _reusable = true;
        private int _disposed;

        internal Lease(SmtWorkerPool owner, ISmtWorkerSession worker)
        {
            _owner = owner;
            Worker = worker;
        }

        public ISmtWorkerSession Worker { get; }

        public void Invalidate()
        {
            if (!_reusable) return;
            _reusable = false;
            _owner.Remove(Worker);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (_reusable) _owner.Return(Worker);
            else _owner._slots.Release();
        }
    }
}
