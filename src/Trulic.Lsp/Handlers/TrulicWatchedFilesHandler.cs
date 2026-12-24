using System.Diagnostics.CodeAnalysis;
using System.IO;
using MediatR;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;
using Trulic.Compiler.Config;
using Trulic.Lsp.Refactoring;
using Trulic.Lsp.Verification;
using Trulic.Verification.Mutation;

namespace Trulic.Lsp;

internal sealed class TrulicWatchedFilesHandler : DidChangeWatchedFilesHandlerBase
{
    private readonly TrulicWorkspace _workspace;
    private readonly Func<LiveVerificationCoordinator?> _coordinator;
    private readonly Func<LiveMutationCoordinator?> _liveMutation;
    private readonly Func<MutationProgressMonitor?> _progressMonitor;
    private readonly ILanguageServerFacade _server;
    private readonly LspCapabilityState _capabilities;

    public TrulicWatchedFilesHandler(
        TrulicWorkspace workspace,
        Func<LiveVerificationCoordinator?> coordinator,
        Func<LiveMutationCoordinator?> liveMutation,
        Func<MutationProgressMonitor?> progressMonitor,
        ILanguageServerFacade server,
        LspCapabilityState capabilities)
    {
        _workspace = workspace;
        _coordinator = coordinator;
        _liveMutation = liveMutation;
        _progressMonitor = progressMonitor;
        _server = server;
        _capabilities = capabilities;
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override DidChangeWatchedFilesRegistrationOptions CreateRegistrationOptions(
        DidChangeWatchedFilesCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            Watchers = new Container<OmniSharp.Extensions.LanguageServer.Protocol.Models.FileSystemWatcher>(
                new OmniSharp.Extensions.LanguageServer.Protocol.Models.FileSystemWatcher
                {
                    GlobPattern = new GlobPattern("**/*.trulic"),
                    Kind = WatchKind.Create | WatchKind.Change | WatchKind.Delete,
                },
                new OmniSharp.Extensions.LanguageServer.Protocol.Models.FileSystemWatcher
                {
                    GlobPattern = new GlobPattern("**/*.cs"),
                    Kind = WatchKind.Create | WatchKind.Change | WatchKind.Delete,
                },
                new OmniSharp.Extensions.LanguageServer.Protocol.Models.FileSystemWatcher
                {
                    GlobPattern = new GlobPattern("**/" + TrulicProjectConfigLoader.FileName),
                    Kind = WatchKind.Create | WatchKind.Change | WatchKind.Delete,
                },
                new OmniSharp.Extensions.LanguageServer.Protocol.Models.FileSystemWatcher
                {
                    GlobPattern = new GlobPattern("**/.trulic/mutation-results.json"),
                    Kind = WatchKind.Create | WatchKind.Change | WatchKind.Delete,
                },
                // A running build's mutation progress, which the editor shows.
                new OmniSharp.Extensions.LanguageServer.Protocol.Models.FileSystemWatcher
                {
                    GlobPattern = new GlobPattern("**/.trulic/mutation-progress.json"),
                    Kind = WatchKind.Create | WatchKind.Change | WatchKind.Delete,
                },
                new OmniSharp.Extensions.LanguageServer.Protocol.Models.FileSystemWatcher
                {
                    GlobPattern = new GlobPattern("**/.trulic/exploration.json"),
                    Kind = WatchKind.Create | WatchKind.Change | WatchKind.Delete,
                }),
        };

    internal static bool IsConfigFilePath(string path) =>
        string.Equals(Path.GetFileName(path), TrulicProjectConfigLoader.FileName, PathComparison.ForPaths);

    internal static bool IsMutationResultsPath(string path, string? workspaceRoot) =>
        workspaceRoot is { } root
        && string.Equals(
            Path.GetFullPath(path),
            Path.GetFullPath(Path.Combine(root, MutationResults.RelativePath)),
            PathComparison.ForPaths);

    internal static bool IsMutationProgressPath(string path, string? workspaceRoot) =>
        workspaceRoot is { } root
        && string.Equals(
            Path.GetFullPath(path),
            Path.GetFullPath(Path.Combine(root, MutationProgressFile.RelativePath)),
            PathComparison.ForPaths);

    internal static bool IsExplorationPath(string path) =>
        string.Equals(Path.GetFileName(path), "exploration.json", PathComparison.ForPaths)
        && string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), ".trulic", PathComparison.ForPaths);

    public override async Task<Unit> Handle(DidChangeWatchedFilesParams request, CancellationToken cancellationToken)
    {
        var coordinator = _coordinator();
        var configChanged = false;
        var resultsChanged = false;
        var trulicChangedCount = 0;
        string? lastChangedTrulicUri = null;
        var changedHostFiles = new HashSet<string>(PathComparison.Comparer);

        foreach (var change in request.Changes)
        {
            var path = TrulicWorkspace.UriToPath(change.Uri.ToString());
            if (path is null)
                continue;

            var canonicalUri = TrulicWorkspace.PathToUri(path);

            if (IsConfigFilePath(path))
            {
                TrulicLanguageServer.PublishConfigDiagnostics(
                    _server, canonicalUri, Array.Empty<Trulic.Compiler.Diagnostics.Diagnostic>());
                configChanged = true;
                continue;
            }

            if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                changedHostFiles.Add(Path.GetFullPath(path));
                continue;
            }

            if (IsMutationResultsPath(path, _workspace.RootPath))
            {
                resultsChanged = true;
                continue;
            }

            if (IsMutationProgressPath(path, _workspace.RootPath))
            {
                _progressMonitor()?.Refresh();
                continue;
            }

            if (IsExplorationPath(path))
            {
                resultsChanged = true;
                continue;
            }

            // A new or deleted module can change which projects hold sources and what their trulic.json reports
            // (TRULIC4019, TRULIC4014, TRULIC4015), so the projects open again.
            if (_workspace.HoldsProjects && change.Type is FileChangeType.Created or FileChangeType.Deleted)
            {
                // An open buffer of a deleted file stays until it closes, without its disk text.
                if (change.Type == FileChangeType.Deleted)
                    _workspace.DeleteDocument(canonicalUri);
                configChanged = true;
                continue;
            }

            switch (change.Type)
            {
                case FileChangeType.Created:
                case FileChangeType.Changed:
                    if (!_workspace.IsSourcePath(path))
                        continue;
                    try
                    {
                        if (File.Exists(path))
                        {
                            _workspace.LoadDiskDocument(canonicalUri, File.ReadAllText(path));
                            trulicChangedCount++;
                            lastChangedTrulicUri = canonicalUri;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Unreadable file: keep the previous state
                    }
                    break;

                case FileChangeType.Deleted:
                    _workspace.DeleteDocument(canonicalUri);
                    trulicChangedCount++;
                    lastChangedTrulicUri = canonicalUri;
                    break;
            }

            if (coordinator is not null)
                await TrulicLanguageServer.SyncCoordinatorWithDiskChangeAsync(
                    _workspace, coordinator, canonicalUri, change.Type).ConfigureAwait(false);
        }

        if (configChanged)
        {
            var before = _workspace.GetAllDocumentUris();
            var heldProjects = _workspace.HoldsProjects;
            TrulicLanguageServer.ReloadProjectConfig(
                _workspace, _workspace.WorkspaceFolder ?? _workspace.RootPath,
                (uri, diags) => TrulicLanguageServer.PublishConfigDiagnostics(_server, uri, diags));

            if (coordinator is not null)
            {
                var after = _workspace.GetAllDocumentUris();
                if (heldProjects || _workspace.HoldsProjects)
                {
                    // Which projects the server owns can change with no file added or removed, and a driver lists
                    // its entries when it is built: every module leaves the verifier and enters it again.
                    foreach (var uri in before.Union(after, StringComparer.Ordinal))
                        await coordinator.InvalidateFileAsync(uri).ConfigureAwait(false);
                    foreach (var uri in after)
                        if (_workspace.GetDocumentSource(uri) is { } module)
                            await coordinator.OnDocumentChangedAsync(uri, module, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    foreach (var uri in before.Except(after, StringComparer.Ordinal))
                        await coordinator.InvalidateFileAsync(uri).ConfigureAwait(false);
                    foreach (var uri in after.Except(before, StringComparer.Ordinal))
                        await TrulicLanguageServer.SyncCoordinatorWithDiskChangeAsync(
                            _workspace, coordinator, uri, FileChangeType.Created).ConfigureAwait(false);
                }
                await coordinator.ReverifyAllAsync(cancellationToken).ConfigureAwait(false);
            }
            // The reload can move the root, and with it the progress snapshot.
            _progressMonitor()?.Refresh();
            _liveMutation()?.OnWorkspaceChanged(_workspace, checkHostStamps: true);
        }
        else
        {
            if (changedHostFiles.Count > 0)
                _workspace.InvalidateReferenceChecks();
            var affectedExternUris = ResolveAffectedExternUris(changedHostFiles);
            if (coordinator is not null && affectedExternUris.Count > 0)
                await coordinator.ReverifyHostFilesAsync(affectedExternUris, cancellationToken).ConfigureAwait(false);

            if (trulicChangedCount > 0 || affectedExternUris.Count > 0)
            {
                _liveMutation()?.OnWorkspaceChanged(
                    _workspace,
                    editedUri: trulicChangedCount == 1 ? lastChangedTrulicUri : null,
                    checkHostStamps: affectedExternUris.Count > 0);
            }
        }

        TrulicLanguageServer.PublishChangedDiagnostics(
            _server, _workspace, coordinator, except: null, _capabilities.CodeLensRefreshSupported);

        if (configChanged || resultsChanged)
        {
            foreach (var uri in _workspace.GetAllDocumentUris())
            {
                if (_workspace.IsOpenDocument(uri))
                    TrulicLanguageServer.PublishMergedDiagnostics(
                        _server, _workspace, coordinator, uri, _capabilities.CodeLensRefreshSupported);
            }
        }

        return Unit.Value;
    }

    private List<string> ResolveAffectedExternUris(HashSet<string> changedHostFiles)
    {
        if (changedHostFiles.Count == 0) return [];

        var snapshot = _workspace.CaptureAnalysisSnapshot();
        var affected = new List<string>();
        for (var i = 0; i < snapshot.AnalyzedModules.Count; i++)
        {
            var module = snapshot.AnalyzedModules[i];
            var uri = snapshot.ModuleUris[i];
            if (module.ImplPaths.Count > 0
                && LiveMutationPlanner.BoundImplFilesOf([module], [uri]).Any(changedHostFiles.Contains))
                affected.Add(uri);
        }
        return affected;
    }
}
