using System.Diagnostics.CodeAnalysis;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Window;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;
using OmniSharp.Extensions.LanguageServer.Server;
using Trulic.Compiler.Config;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Verification;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace Trulic.Lsp;

[ExcludeFromCodeCoverage(Justification = "DI/bootstrap wiring; behavior exercised via the VS Code extension smoke test.")]
public static class TrulicLanguageServer
{
    public static async Task StartAsync(Stream input, Stream output, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var workspace = new TrulicWorkspace();
        LiveVerificationCoordinator? coordinator = null;
        LiveMutationCoordinator? liveMutation = null;
        MutationProgressMonitor? progressMonitor = null;
        var capabilities = new LspCapabilityState();

        IReadOnlyList<(string ConfigUri, IReadOnlyList<CompilerDiagnostic> Diagnostics)> initialConfigDiagnostics = [];

        var server = await LanguageServer.From(options =>
        {
            options
                .WithInput(input)
                .WithOutput(output)
                .WithServices(services =>
                {
                    services.AddSingleton(workspace);
                    services.AddSingleton(capabilities);
                    services.AddSingleton<Func<LiveVerificationCoordinator?>>(_ => () => coordinator);
                    services.AddSingleton<Func<LiveMutationCoordinator?>>(_ => () => liveMutation);
                    services.AddSingleton<Func<MutationProgressMonitor?>>(_ => () => progressMonitor);
                })
                .OnInitialize((server, request, token) =>
                {
                    var codeLens = request.Capabilities?.Workspace?.CodeLens;
                    capabilities.CodeLensRefreshSupported =
                        codeLens is { IsSupported: true } cl && cl.Value?.RefreshSupport == true;

                    var workspaceEditCapability = request.Capabilities?.Workspace?.WorkspaceEdit;
                    var resourceOperations =
                        workspaceEditCapability is { IsSupported: true } we ? we.Value?.ResourceOperations : null;
                    capabilities.FileRenameSupported =
                        resourceOperations?.Contains(ResourceOperationKind.Rename) == true;
                    capabilities.FileCreateSupported =
                        resourceOperations?.Contains(ResourceOperationKind.Create) == true;

                    var workspaceFolder = ResolveWorkspaceRoot(request);
                    var rootPath = ResolveSystemRoot(workspaceFolder);
                    workspace.WorkspaceFolder = workspaceFolder;
                    initialConfigDiagnostics = OpenFolder(workspace, workspaceFolder);
                    var projectConfig = workspace.ProjectConfig;

                    var maxParallelSmt = projectConfig?.Verify?.MaxParallelSmt;
                    LiveVerificationCoordinator created = null!;
                    created = new LiveVerificationCoordinator(
                        new LanguageServerLiveDecorationPublisher(server, workspace),
                        maxParallelSmt: maxParallelSmt,
                        onResultsChanged: uri =>
                            PublishMergedDiagnostics(server, workspace, created, uri, capabilities.CodeLensRefreshSupported),
                        cacheRoot: string.IsNullOrEmpty(rootPath) ? null : rootPath,
                        collectProofEvidence: projectConfig?.Verify?.CollectProofEvidence ?? false,
                        configuredSeverities: () => workspace.ProjectConfig,
                        projectRules: ProjectRules(workspace));
                    coordinator = created;

                    created.Initialize(CollectWorkspaceModules(workspace));

                    var createdMutation = new LiveMutationCoordinator(
                        new LiveMutationExecutor(),
                        onBatchCompleted: record =>
                        {
                            if (record.Published && capabilities.CodeLensRefreshSupported)
                                server.Workspace.SendCodeLensRefresh(new CodeLensRefreshParams());
                        },
                        progressSink: new WorkDoneProgressSink(server, "Trulic live mutation"));
                    createdMutation.Initialize(workspace);
                    liveMutation = createdMutation;

                    server.Window.LogInfo("Trulic Language Server initialized");
                    return Task.CompletedTask;
                })
                .OnStarted((languageServer, token) =>
                {
                    foreach (var (configUri, diagnostics) in initialConfigDiagnostics)
                        PublishConfigDiagnostics(languageServer, configUri, diagnostics);
                    // A build may already be measuring when the editor starts.
                    progressMonitor = new MutationProgressMonitor(
                        () => workspace.RootPath, new WorkDoneProgressSink(languageServer), TimeProvider.System);
                    progressMonitor.Refresh();
                    return Task.CompletedTask;
                })
                .WithHandler<TextDocumentSyncHandler>()
                .WithHandler<TrulicDefinitionHandler>()
                .WithHandler<TrulicHoverHandler>()
                .WithHandler<TrulicInlayHintsHandler>()
                .WithHandler<TrulicDocumentSymbolHandler>()
                .WithHandler<TrulicCompletionHandler>()
                .WithHandler<TrulicSignatureHelpHandler>()
                .WithHandler<TrulicSemanticTokensHandler>()
                .WithHandler<TrulicCodeLensHandler>()
                .WithHandler<TrulicReferencesHandler>()
                .WithHandler<TrulicCustomReferencesHandler>()
                .WithHandler<TrulicExploreHandler>()
                .WithHandler<TrulicRenameHandler>()
                .WithHandler<TrulicPrepareRenameHandler>()
                .WithHandler<TrulicRefactorCommandHandler>()
                .WithHandler<TrulicCodeActionHandler>()
                .WithHandler<TrulicDocumentFormattingHandler>()
                .WithHandler<TrulicWatchedFilesHandler>();
        }, cancellationToken).ConfigureAwait(false);

        try
        {
            await server.WaitForExit.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            liveMutation?.Dispose();
            coordinator?.Dispose();
            progressMonitor?.Dispose();
        }
    }

    internal static void PublishConfigDiagnostics(
        ILanguageServerFacade server,
        string configUri,
        IReadOnlyList<CompilerDiagnostic> diagnostics)
    {
        server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = DocumentUri.From(configUri),
            Diagnostics = new Container<LspDiagnostic>(
                DiagnosticsPublisher.ConvertDiagnostics(diagnostics)),
        });
    }

    internal static IReadOnlyList<(string FilePath, SourceModule Module)>
        CollectWorkspaceModules(TrulicWorkspace workspace)
    {
        var modules = new List<(string, SourceModule)>();
        foreach (var uri in workspace.GetAllDocumentUris())
        {
            var module = workspace.GetDocumentSource(uri);
            if (module is not null)
                modules.Add((uri, module));
        }
        return modules;
    }

    internal static async Task SyncCoordinatorWithDiskChangeAsync(
        TrulicWorkspace workspace,
        LiveVerificationCoordinator coordinator,
        string canonicalUri,
        FileChangeType changeType)
    {
        if (workspace.IsOpenDocument(canonicalUri))
            return;

        switch (changeType)
        {
            case FileChangeType.Created:
            case FileChangeType.Changed:
                var module = workspace.GetDocumentSource(canonicalUri);
                if (module is not null)
                    await coordinator.OnDocumentChangedAsync(canonicalUri, module).ConfigureAwait(false);
                else
                    await coordinator.InvalidateFileAsync(canonicalUri).ConfigureAwait(false);
                break;

            case FileChangeType.Deleted:
                await coordinator.InvalidateFileAsync(canonicalUri).ConfigureAwait(false);
                break;
        }
    }

    internal static string? ReloadProjectConfig(
        TrulicWorkspace workspace,
        string? workspaceFolder,
        Action<string, IReadOnlyList<CompilerDiagnostic>> publishConfigDiagnostics)
    {
        if (string.IsNullOrEmpty(workspaceFolder))
        {
            workspace.ProjectConfig = null;
            return null;
        }

        var previous = workspace.PublishedConfigUris;
        var published = OpenFolder(workspace, workspaceFolder);
        foreach (var (configUri, diagnostics) in published)
            publishConfigDiagnostics(configUri, diagnostics);
        // A trulic.json that left the projects keeps no finding.
        foreach (var gone in previous.Except(published.Select(p => p.ConfigUri), StringComparer.Ordinal))
            publishConfigDiagnostics(gone, []);
        return published.Count == 0 ? null : TrulicWorkspace.UriToPath(published[0].ConfigUri);
    }

    /// <summary>Opens the <c>trulic.json</c> at or above <paramref name="workspaceFolder"/> as <c>trulic compile</c>
    /// does (ADR-0050) and returns the diagnostics of each <c>trulic.json</c> it reads, the opened one first. A
    /// workspace, a member of one or a project with references holds each project with the projects it references;
    /// any other project holds the files under its folder.</summary>
    internal static IReadOnlyList<(string ConfigUri, IReadOnlyList<CompilerDiagnostic> Diagnostics)> OpenFolder(
        TrulicWorkspace workspace, string? workspaceFolder)
    {
        var published = OpenFolderCore(workspace, workspaceFolder);
        workspace.PublishedConfigUris = [.. published.Select(p => p.ConfigUri)];
        return published;
    }

    private static IReadOnlyList<(string ConfigUri, IReadOnlyList<CompilerDiagnostic> Diagnostics)> OpenFolderCore(
        TrulicWorkspace workspace, string? workspaceFolder)
    {
        if (string.IsNullOrEmpty(workspaceFolder))
            return [];
        try
        {
            var configPath = TrulicProjectConfigLoader.FindConfigFile(workspaceFolder);
            if (configPath is null)
            {
                workspace.ProjectConfig = null;
                workspace.InitializeRoot(workspaceFolder);
                return [];
            }

            var (config, diagnostics, workspaceConfig) = TrulicRoot.SettingsOf(configPath);
            // A workspace member opens as the CLI opens it: the folders of members inside it belong to them.
            if ((config.IsWorkspace || config.References.Count > 0 || workspaceConfig is not null
                    || config.ModuleNames?.Mode == ModuleNamesMode.Folders)
                && !diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error))
            {
                return [.. workspace.InitializeProjects(TrulicRoot.Open(configPath))
                    .Select(c => (TrulicWorkspace.PathToUri(c.ConfigPath), c.Diagnostics))];
            }

            workspace.ProjectConfig = config;
            // A new exclude list or root changes which files are sources.
            var scanDiagnostics = workspace.InitializeRoot(Path.GetDirectoryName(configPath)!, config.Exclude, configPath);
            return [(TrulicWorkspace.PathToUri(configPath), [.. diagnostics, .. scanDiagnostics])];
        }
        catch (Exception ex) when (
            ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static string? ResolveSystemRoot(string? workspaceFolder)
    {
        if (string.IsNullOrEmpty(workspaceFolder))
            return workspaceFolder;
        var configPath = TrulicProjectConfigLoader.FindConfigFile(workspaceFolder);
        return configPath is null ? workspaceFolder : Path.GetDirectoryName(configPath);
    }

    private static string? ResolveWorkspaceRoot(InitializeParams request) =>
        ResolveWorkspaceRoot(
            request.RootPath, request.RootUri, request.WorkspaceFolders?.Select(f => f.Uri));

    internal static string? ResolveWorkspaceRoot(
        string? rootPath, DocumentUri? rootUri, IEnumerable<DocumentUri>? workspaceFolderUris)
    {
        if (!string.IsNullOrEmpty(rootPath)) return rootPath;

        var fromUri = rootUri?.GetFileSystemPath();
        if (!string.IsNullOrEmpty(fromUri)) return fromUri;

        if (workspaceFolderUris is not null)
        {
            foreach (var uri in workspaceFolderUris)
            {
                var path = uri?.GetFileSystemPath();
                if (!string.IsNullOrEmpty(path)) return path;
            }
        }
        return null;
    }

    internal static void PublishMergedDiagnostics(
        ILanguageServerFacade server,
        TrulicWorkspace workspace,
        LiveVerificationCoordinator? coordinator,
        string uri,
        bool codeLensRefreshSupported)
    {
        var merged = BuildMergedDiagnostics(workspace, coordinator, uri);

        server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = DocumentUri.From(uri),
            Diagnostics = new Container<LspDiagnostic>(merged),
        });

        if (codeLensRefreshSupported)
            server.Workspace.SendCodeLensRefresh(new CodeLensRefreshParams());
    }

    /// <summary>The live driver's view of the projects: it measures only the owned projects' sources, and a
    /// project's error stops a run of its rows.</summary>
    internal static Trulic.Verification.DriverProjectRules ProjectRules(TrulicWorkspace workspace) =>
        new(workspace.IsMeasured, workspace.ProjectBlocker);

    /// <summary>Publishes each open document, other than <paramref name="except"/>, whose analysis findings changed
    /// since the last publish.</summary>
    internal static void PublishChangedDiagnostics(
        ILanguageServerFacade server,
        TrulicWorkspace workspace,
        LiveVerificationCoordinator? coordinator,
        string? except,
        bool codeLensRefreshSupported)
    {
        foreach (var uri in workspace.TakeChangedDiagnostics())
            if (uri != except && workspace.IsOpenDocument(uri))
                PublishMergedDiagnostics(server, workspace, coordinator, uri, codeLensRefreshSupported);
    }

    internal static List<LspDiagnostic> BuildMergedDiagnostics(
        TrulicWorkspace workspace,
        LiveVerificationCoordinator? coordinator,
        string uri)
    {
        // A referenced project's module is read to resolve names; the server reports none of it.
        if (workspace.IsReadOnly(uri))
            return [];
        var config = workspace.ConfigFor(uri);
        IReadOnlyList<CompilerDiagnostic> Configured(IReadOnlyList<CompilerDiagnostic> diagnostics) =>
            config is null ? diagnostics : TrulicProjectConfigLoader.ApplyOverrides(diagnostics, config);

        var parseDiags = workspace.GetDiagnostics(uri);
        var lspDiags = DiagnosticsPublisher.ConvertDiagnostics(Configured(parseDiags)).ToList();

        if (coordinator is not null)
        {
            var verifyDiags = VerifyDiagnosticsConverter.Convert(
                coordinator.States.SnapshotForFile(uri));
            lspDiags.AddRange(DiagnosticsPublisher.ConvertDiagnostics(Configured(verifyDiags)));
            lspDiags.AddRange(DiagnosticsPublisher.ConvertDiagnostics(Configured(
                coordinator.ExtraDiagnosticsForFile(
                    uri,
                    () => CollectWorkspaceModules(workspace).Select(m => m.Module).ToList()))));
            lspDiags.AddRange(DiagnosticsPublisher.ConvertDiagnostics(Configured(
                coordinator.RunDiagnosticsForFile(uri))));
            var deadOutcomes = new List<(CompilerDiagnostic, SourceLocation?)>();
            foreach (var finding in coordinator.DeadOutcomeFindingsForFile(uri))
                if (Configured([finding.Diagnostic]) is [var configured])
                    deadOutcomes.Add((configured, finding.End));
            lspDiags.AddRange(DiagnosticsPublisher.ConvertDeadOutcomes(deadOutcomes));
        }

        if (workspace.IsOpenDocument(uri))
            lspDiags.AddRange(DiagnosticsPublisher.ConvertRedundantAnnotations(
                InferredTypeProvider.RedundantAnnotations(workspace, uri)));

        lspDiags.AddRange(DiagnosticsPublisher.ConvertDiagnostics(Configured(
            [.. MutationStatus.Survivors(workspace, uri).Select(p => p.Diagnostic)])));

        lspDiags.AddRange(DiagnosticsPublisher.ConvertDiagnostics(Configured(
            ExplorationStatus.Diagnostics(workspace, uri))));

        return DedupeDiagnostics(lspDiags);
    }

    private static List<LspDiagnostic> DedupeDiagnostics(List<LspDiagnostic> diagnostics)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<LspDiagnostic>(diagnostics.Count);
        foreach (var d in diagnostics)
        {
            var key = string.Join(
                " ",
                d.Code?.ToString() ?? string.Empty,
                d.Range.Start.Line, d.Range.Start.Character,
                d.Range.End.Line, d.Range.End.Character,
                d.Message ?? string.Empty);
            if (seen.Add(key)) result.Add(d);
        }
        return result;
    }
}

internal sealed class LspCapabilityState
{
    public bool CodeLensRefreshSupported { get; set; }

    public bool FileRenameSupported { get; set; }

    public bool FileCreateSupported { get; set; }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue exercised via the VS Code extension smoke test.")]
internal sealed class LanguageServerLiveDecorationPublisher : ILiveDecorationPublisher
{
    private readonly ILanguageServerFacade _server;
    private readonly TrulicWorkspace _workspace;

    public LanguageServerLiveDecorationPublisher(ILanguageServerFacade server, TrulicWorkspace workspace)
    {
        _server = server;
        _workspace = workspace;
    }

    // A referenced project's module is read to resolve names; the editor shows no verdict on it.
    public void Publish(LiveDecorationsParams payload) =>
        _server.SendNotification(
            LiveDecorationsMethod.Name,
            _workspace.IsReadOnly(payload.Uri) ? payload with { Decorations = [] } : payload);
}
