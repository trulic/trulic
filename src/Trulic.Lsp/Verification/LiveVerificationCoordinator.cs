using Trulic.Compiler.Ast;
using Trulic.Verification;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Workspace-scoped wiring for live verification (ADR-0004). Holds the
/// <see cref="IncrementalDriver"/> + <see cref="VerificationScheduler"/>
/// + <see cref="VerificationStateStore"/> as a single unit, exposes a
/// document-event surface the LSP's text-sync handler drives, and emits
/// a batched <c>trulic/liveDecorations</c> notification per
/// document-change cycle.
///
/// <para>One coordinator instance per workspace; the LSP server owns
/// its lifecycle. Disposing the coordinator disposes the underlying
/// scheduler and driver.</para>
/// </summary>
public sealed class LiveVerificationCoordinator : IDisposable
{
    private readonly ILiveDecorationPublisher _publisher;
    private readonly int? _maxParallelSmt;
    private readonly VerificationStateStore _store = new();
    private readonly object _gate = new();
    private VerificationScheduler? _scheduler;
    private IncrementalDriver? _driver;
    private readonly Dictionary<string, ModuleDecl> _modules = new(StringComparer.Ordinal);
    private int _disposed;

    /// <summary>
    /// Construct a coordinator. <paramref name="maxParallelSmt"/> is the
    /// scheduler's worker-pool ceiling; when null the scheduler picks
    /// <see cref="VerificationScheduler.DefaultWorkerCount"/>.
    /// </summary>
    public LiveVerificationCoordinator(
        ILiveDecorationPublisher publisher,
        int? maxParallelSmt = null)
    {
        _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        _maxParallelSmt = maxParallelSmt;
    }

    /// <summary>
    /// Read-only access to the latest result store. The CodeLens and
    /// diagnostics handlers query this on demand.
    /// </summary>
    public VerificationStateStore States => _store;

    /// <summary>
    /// Initial workspace seed: every open document's parsed module gets
    /// fed in here on LSP startup so the driver opens with the right
    /// warm state.
    /// </summary>
    public void Initialize(IReadOnlyList<(string FilePath, ModuleDecl Module)> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        lock (_gate)
        {
            foreach (var (filePath, module) in modules)
                _modules[filePath] = module;
            RebuildSchedulerLocked();
        }
    }

    /// <summary>
    /// Called on every <c>didChange</c> after the workspace's parser
    /// produced a new AST. The coordinator applies the edit through the
    /// scheduler (which handles cancel-by-Logic-Hash-diff and tier
    /// dispatch), then publishes the resulting per-file decoration set.
    /// </summary>
    public Task OnDocumentChangedAsync(
        string filePath, ModuleDecl module, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(module);

        VerificationScheduler scheduler;
        lock (_gate)
        {
            _modules[filePath] = module;
            scheduler = EnsureSchedulerLocked();
        }

        return RunAndPublishAsync(scheduler, filePath, module, cancellationToken);
    }

    /// <summary>
    /// Called on <c>didClose</c> when the user closes a file. The
    /// module is dropped from the workspace mirror so its entries no
    /// longer participate in subsequent discharges.
    /// </summary>
    public void OnDocumentClosed(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        lock (_gate)
        {
            if (!_modules.Remove(filePath)) return;
            _driver?.RemoveModule(filePath);
            // The store keeps prior results for the closed file so a
            // re-open within the session sees them; they'll be replaced
            // by a fresh discharge on the next edit.
        }
    }

    private async Task RunAndPublishAsync(
        VerificationScheduler scheduler,
        string filePath,
        ModuleDecl module,
        CancellationToken cancellationToken)
    {
        await scheduler.ApplyEditAsync(filePath, module, cancellationToken).ConfigureAwait(false);

        var perFile = _store.SnapshotForFile(filePath);
        var decorations = perFile
            .Select(LiveDecoration.FromResult)
            .ToList();
        _publisher.Publish(new LiveDecorationsParams(filePath, decorations));
    }

    private VerificationScheduler EnsureSchedulerLocked()
    {
        if (_scheduler is null) RebuildSchedulerLocked();
        return _scheduler!;
    }

    private void RebuildSchedulerLocked()
    {
        _scheduler?.Dispose();
        _driver = IncrementalDriver.Create(
            _modules.Select(kv => (kv.Key, kv.Value)).ToList());
        _scheduler = VerificationScheduler.Create(
            _driver,
            maxParallelSmt: _maxParallelSmt,
            publishDecoration: _ => { /* per-decoration churn folded into the per-file flush */ },
            publishResult: r => _store.Update(r));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        lock (_gate)
        {
            _scheduler?.Dispose();
            _driver?.Dispose();
            _scheduler = null;
            _driver = null;
        }
    }
}
