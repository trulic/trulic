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

        string? initialConfigUri = null;
        IReadOnlyList<CompilerDiagnostic> initialConfigDiagnostics =
            Array.Empty<CompilerDiagnostic>();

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
                    var projectConfig = TryLoadProjectConfig(rootPath, out initialConfigUri, out initialConfigDiagnostics);
                    workspace.ProjectConfig = projectConfig;

                    if (!string.IsNullOrEmpty(rootPath))
                    {
                        var scanDiagnostics = workspace.InitializeRoot(
                            rootPath,
                            projectConfig?.Exclude,
                            TrulicWorkspace.UriToPath(initialConfigUri ?? ""));
                        initialConfigDiagnostics = [.. initialConfigDiagnostics, .. scanDiagnostics];
                    }

                    var maxParallelSmt = projectConfig?.Verify?.MaxParallelSmt;
                    LiveVerificationCoordinator created = null!;
                    created = new LiveVerificationCoordinator(
                        new LanguageServerLiveDecorationPublisher(server),
                        maxParallelSmt: maxParallelSmt,
                        onResultsChanged: uri =>
                            PublishMergedDiagnostics(server, workspace, created, uri, capabilities.CodeLensRefreshSupported),
                        cacheRoot: string.IsNullOrEmpty(rootPath) ? null : rootPath,
                        collectProofEvidence: projectConfig?.Verify?.CollectProofEvidence ?? false,
                        configuredSeverities: () => workspace.ProjectConfig);
                    coordinator = created;

                    created.Initialize(CollectWorkspaceModules(workspace));

                    var createdMutation = new LiveMutationCoordinator(new LiveMutationExecutor(created));
                    createdMutation.Initialize(workspace);
                    liveMutation = createdMutation;

                    server.Window.LogInfo("Trulic Language Server initialized");
                    return Task.CompletedTask;
                })
                .OnStarted((languageServer, token) =>
                {
                    if (initialConfigUri is not null)
                        PublishConfigDiagnostics(languageServer, initialConfigUri, initialConfigDiagnostics);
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
                .WithHandler<TrulicSemanticTokensHandler>()
                .WithHandler<TrulicCodeLensHandler>()
                .WithHandler<TrulicReferencesHandler>()
                .WithHandler<TrulicCustomReferencesHandler>()
                .WithHandler<TrulicRenameHandler>()
                .WithHandler<TrulicPrepareRenameHandler>()
                .WithHandler<TrulicRefactorCommandHandler>()
                .WithHandler<TrulicCodeActionHandler>()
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

    private static TrulicProjectConfig? TryLoadProjectConfig(
        string? rootPath,
        out string? configUri,
        out IReadOnlyList<CompilerDiagnostic> diagnostics)
    {
        configUri = null;
        diagnostics = Array.Empty<CompilerDiagnostic>();
        if (string.IsNullOrEmpty(rootPath)) return null;
        try
        {
            var configPath = TrulicProjectConfigLoader.FindConfigFile(rootPath);
            if (configPath is null) return null;

            var (config, diags) = TrulicProjectConfigLoader.Load(configPath);
            configUri = TrulicWorkspace.PathToUri(configPath);
            diagnostics = diags;
            return config;
        }
        catch (Exception ex) when (
            ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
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

    internal static IReadOnlyList<(string FilePath, ModuleDecl Module)>
        CollectWorkspaceModules(TrulicWorkspace workspace)
    {
        var modules = new List<(string, ModuleDecl)>();
        foreach (var uri in workspace.GetAllDocumentUris())
        {
            var module = workspace.GetDocumentModule(uri);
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
                var module = workspace.GetDocumentModule(canonicalUri);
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

        var configPath = TrulicProjectConfigLoader.FindConfigFile(workspaceFolder);
        if (configPath is null)
        {
            workspace.ProjectConfig = null;
            workspace.InitializeRoot(workspaceFolder);
            return null;
        }

        var (config, diagnostics) = TrulicProjectConfigLoader.Load(configPath);
        workspace.ProjectConfig = config;
        // A new exclude list or root changes which files are sources.
        var scanDiagnostics = workspace.InitializeRoot(
            Path.GetDirectoryName(configPath)!, config.Exclude, configPath);
        publishConfigDiagnostics(TrulicWorkspace.PathToUri(configPath), [.. diagnostics, .. scanDiagnostics]);
        return configPath;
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

    internal static List<LspDiagnostic> BuildMergedDiagnostics(
        TrulicWorkspace workspace,
        LiveVerificationCoordinator? coordinator,
        string uri)
    {
        var config = workspace.ProjectConfig;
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

    public LanguageServerLiveDecorationPublisher(ILanguageServerFacade server) => _server = server;

    public void Publish(LiveDecorationsParams payload) =>
        _server.SendNotification(LiveDecorationsMethod.Name, payload);
}
