using Trulic.Compiler.Ast;
using Trulic.Verification;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Owns one <see cref="IncrementalDriver"/> + <see cref="VerificationScheduler"/>
/// per connected component of the workspace's import graph (ADR-0004
/// §multi-driver). Each component has its own driver lock, so an edit in one
/// import-closure never waits behind a long SMT/proof discharge running in a
/// disjoint one — the cross-file stall of the single-driver model.
///
/// <para>Soundness: the single driver compiled every module together because
/// cross-module imports make one module's verification depend on the others.
/// <see cref="ImportGraphPartitioner"/> only splits modules that are mutually
/// unreachable through imports, so each per-component driver still compiles a
/// self-contained module set — same results, just parallelised across
/// components.</para>
///
/// <para>Warm state is preserved across edits that don't change topology: a
/// component whose exact membership is unchanged keeps its existing driver
/// (and its loaded assembly / proof cache). Only components whose membership
/// changed — because an edit added/removed an import that merged or split
/// closures — are rebuilt. Rebuilt schedulers are disposed (which cancels and
/// bounded-drains their in-flight work) so a superseded discharge can't
/// publish stale rows.</para>
///
/// <para>Not thread-safe; the coordinator serialises calls into the pool under
/// its own gate. The per-component schedulers are themselves thread-safe, so
/// discharges already dispatched keep running concurrently across components.</para>
/// </summary>
internal sealed class DriverPool : IDisposable
{
    private readonly int? _maxParallelSmt;
    private readonly string? _cacheRoot;
    private readonly Action<LiveDecoration> _publishDecoration;
    private readonly Action<VerificationResult> _publishResult;
    private readonly Action<string, IReadOnlyList<CompilerDiagnostic>> _publishRunDiagnostics;

    // One shard per import-closure component, keyed by the component's stable
    // identity (the ordinal-min file path of its members).
    private readonly Dictionary<string, Shard> _shards = new(StringComparer.Ordinal);
    // File path -> owning shard key, for O(1) routing of edits/removals.
    private readonly Dictionary<string, string> _fileToShard = new(StringComparer.Ordinal);

    public DriverPool(
        int? maxParallelSmt,
        string? cacheRoot,
        Action<LiveDecoration> publishDecoration,
        Action<VerificationResult> publishResult,
        Action<string, IReadOnlyList<CompilerDiagnostic>> publishRunDiagnostics)
    {
        _maxParallelSmt = maxParallelSmt;
        _cacheRoot = cacheRoot;
        _publishDecoration = publishDecoration;
        _publishResult = publishResult;
        _publishRunDiagnostics = publishRunDiagnostics;
    }

    /// <summary>
    /// Entry descriptors across every shard, as of each shard's most recent
    /// edit. Lock-free per shard (the scheduler exposes a volatile snapshot),
    /// so this never blocks on a running discharge.
    /// </summary>
    public IReadOnlyList<EntryDescriptor> CurrentEntries =>
        _shards.Values.SelectMany(s => s.Scheduler.CurrentEntries).ToList();

    /// <summary>
    /// (Re)build the pool from the full module set, reusing shards whose
    /// membership is unchanged and rebuilding only those whose import closure
    /// changed. Routes the edited file to its (possibly new) shard and applies
    /// the edit there.
    /// </summary>
    public Task<IReadOnlyList<VerificationResult>> ApplyEditAsync(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> allModules,
        string editedFile,
        ModuleDecl editedModule,
        CancellationToken cancellationToken)
    {
        Reconcile(allModules);
        var shardKey = _fileToShard[editedFile];
        return _shards[shardKey].Scheduler.ApplyEditAsync(editedFile, editedModule, cancellationToken);
    }

    /// <summary>
    /// Drop a file from the pool. Reconciles against the remaining module set
    /// (which may split the file's old component) after removing it from the
    /// owning shard so its obligations stop participating in discharges.
    /// </summary>
    public async Task RemoveModuleAsync(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> remainingModules,
        string removedFile)
    {
        if (_fileToShard.TryGetValue(removedFile, out var shardKey)
            && _shards.TryGetValue(shardKey, out var shard))
        {
            await shard.Scheduler.RemoveModuleAsync(removedFile).ConfigureAwait(false);
            _fileToShard.Remove(removedFile);
        }
        // The removal can split or empty a component; reconcile so the shard map
        // matches the new topology (drops the emptied shard, etc.).
        Reconcile(remainingModules);
    }

    /// <summary>
    /// Bring <see cref="_shards"/> in line with the import-closure partition of
    /// <paramref name="allModules"/>. A component is reused iff a shard exists
    /// whose member-file set is exactly equal; otherwise the overlapping old
    /// shards are disposed and a fresh shard is built for the component.
    /// </summary>
    private void Reconcile(IReadOnlyList<(string FilePath, ModuleDecl Module)> allModules)
    {
        var components = ImportGraphPartitioner.Partition(allModules);
        var desired = new Dictionary<string, ImportGraphPartitioner.Component>(StringComparer.Ordinal);
        foreach (var component in components)
            desired[ComponentKey(component)] = component;

        // Dispose shards that no longer correspond to any desired component
        // (their closure merged into / split out of another component).
        foreach (var key in _shards.Keys.Where(k => !desired.ContainsKey(k)).ToList())
        {
            _shards[key].Scheduler.Dispose();
            _shards.Remove(key);
        }

        _fileToShard.Clear();
        foreach (var (key, component) in desired)
        {
            if (!_shards.TryGetValue(key, out var shard)
                || !shard.MemberFiles.SetEquals(component.Members.Select(m => m.FilePath)))
            {
                // New or membership-changed component: rebuild the shard so the
                // driver compiles exactly this component's modules.
                shard?.Scheduler.Dispose();
                shard = BuildShard(component);
                _shards[key] = shard;
            }
            foreach (var file in shard.MemberFiles)
                _fileToShard[file] = key;
        }
    }

    private Shard BuildShard(ImportGraphPartitioner.Component component)
    {
        var driver = IncrementalDriver.Create(
            component.Members.Select(m => (m.FilePath, m.Module)).ToList(),
            cacheRoot: _cacheRoot);
        var scheduler = VerificationScheduler.Create(
            driver,
            maxParallelSmt: _maxParallelSmt,
            publishDecoration: _publishDecoration,
            publishResult: _publishResult,
            publishRunDiagnostics: (file, diags) => _publishRunDiagnostics(file, diags));
        var memberFiles = new HashSet<string>(
            component.Members.Select(m => m.FilePath), StringComparer.Ordinal);
        return new Shard(scheduler, memberFiles);
    }

    private static string ComponentKey(ImportGraphPartitioner.Component component) =>
        component.Members[0].FilePath;

    public void Dispose()
    {
        foreach (var shard in _shards.Values)
            shard.Scheduler.Dispose();
        _shards.Clear();
        _fileToShard.Clear();
    }

    private sealed record Shard(VerificationScheduler Scheduler, HashSet<string> MemberFiles);
}
