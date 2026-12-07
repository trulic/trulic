using System.Diagnostics.CodeAnalysis;
using System.IO;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Server.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Window;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;
using OmniSharp.Extensions.LanguageServer.Server;
using Trulic.Compiler.Config;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Formatting;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;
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
        IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> initialConfigDiagnostics =
            Array.Empty<Trulic.Compiler.Diagnostics.Diagnostic>();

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

    private static Trulic.Compiler.Config.TrulicProjectConfig? TryLoadProjectConfig(
        string? rootPath,
        out string? configUri,
        out IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> diagnostics)
    {
        configUri = null;
        diagnostics = Array.Empty<Trulic.Compiler.Diagnostics.Diagnostic>();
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
        IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> diagnostics)
    {
        server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = DocumentUri.From(configUri),
            Diagnostics = new Container<LspDiagnostic>(
                Handlers.DiagnosticsPublisher.ConvertDiagnostics(diagnostics)),
        });
    }

    internal static IReadOnlyList<(string FilePath, Trulic.Compiler.Ast.ModuleDecl Module)>
        CollectWorkspaceModules(TrulicWorkspace workspace)
    {
        var modules = new List<(string, Trulic.Compiler.Ast.ModuleDecl)>();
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
        Action<string, IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic>> publishConfigDiagnostics)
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
            var deadOutcomes = new List<(CompilerDiagnostic, Trulic.Compiler.Ast.SourceLocation?)>();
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
                "",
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

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; pure logic in DefinitionResolver / HoverProvider / etc. is tested directly, the wrappers are exercised by the VS Code extension smoke test.")]
internal sealed class TextDocumentSyncHandler : TextDocumentSyncHandlerBase, IDisposable
{
    private const int DebounceDelayMs = 150;

    private readonly TrulicWorkspace _workspace;
    private readonly ILanguageServerFacade _server;
    private readonly DebouncedPerKeyScheduler _scheduler;
    private readonly Func<LiveVerificationCoordinator?> _coordinator;
    private readonly Func<LiveMutationCoordinator?> _liveMutation;
    private readonly LspCapabilityState _capabilities;

    public TextDocumentSyncHandler(
        TrulicWorkspace workspace,
        ILanguageServerFacade server,
        Func<LiveVerificationCoordinator?> coordinator,
        Func<LiveMutationCoordinator?> liveMutation,
        LspCapabilityState capabilities)
    {
        _workspace = workspace;
        _server = server;
        _coordinator = coordinator;
        _liveMutation = liveMutation;
        _capabilities = capabilities;
        _scheduler = new DebouncedPerKeyScheduler(
            DebounceDelayMs,
            ex => _server.Window.LogError($"Trulic LSP debounced update failed: {ex}"));
    }

    public void Dispose() => _scheduler.Dispose();

    public override TextDocumentAttributes GetTextDocumentAttributes(DocumentUri uri) =>
        new(uri, "trulic");

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override TextDocumentSyncRegistrationOptions CreateRegistrationOptions(
        TextSynchronizationCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            Change = TextDocumentSyncKind.Full,
        };

    public override Task<Unit> Handle(DidOpenTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        _workspace.OpenDocument(uri, request.TextDocument.Text, request.TextDocument.Version);
        _liveMutation()?.OnWorkspaceChanged(_workspace, uri);
        PublishDiagnostics(uri);
        var module = _workspace.GetDocumentModule(uri);
        var coordinator = _coordinator();
        if (coordinator is not null)
        {
            if (module is not null)
                LogFaults(coordinator.OnDocumentChangedAsync(uri, module, token), "initial verification");
            else
                LogFaults(coordinator.InvalidateFileAsync(uri), "invalidate-on-open");
        }
        return Unit.Task;
    }

    private void LogFaults(Task task, string what) =>
        _ = task.ContinueWith(
            t => _server.Window.LogError(
                $"Trulic LSP {what} failed: {t.Exception!.InnerException ?? t.Exception}"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    public override Task<Unit> Handle(DidChangeTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var changes = request.ContentChanges.ToList();
        if (changes.Count == 0)
            return Unit.Task;
        var text = changes[^1].Text;
        var version = request.TextDocument.Version;

        _scheduler.Schedule(uri, async scheduledToken =>
        {
            if (scheduledToken.IsCancellationRequested)
                return;
            _workspace.UpdateDocument(uri, text, version);
            _liveMutation()?.OnWorkspaceChanged(_workspace, uri);
            PublishDiagnostics(uri);
            var module = _workspace.GetDocumentModule(uri);
            var coordinator = _coordinator();
            if (coordinator is null)
                return;
            if (module is not null)
                await coordinator.OnDocumentChangedAsync(uri, module, scheduledToken).ConfigureAwait(false);
            else
                await coordinator.InvalidateFileAsync(uri).ConfigureAwait(false);
        });

        return Unit.Task;
    }

    public override async Task<Unit> Handle(DidCloseTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        _scheduler.Cancel(uri);
        _workspace.CloseDocument(uri);
        _liveMutation()?.OnWorkspaceChanged(_workspace, uri);
        var coordinator = _coordinator();
        if (coordinator is not null)
            await coordinator.OnDocumentClosedAsync(uri).ConfigureAwait(false);
        _server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = request.TextDocument.Uri,
            Diagnostics = new Container<LspDiagnostic>(),
        });
        return Unit.Value;
    }

    public override Task<Unit> Handle(DidSaveTextDocumentParams request, CancellationToken token)
    {
        _workspace.MarkDocumentSaved(request.TextDocument.Uri.ToString());
        return Unit.Task;
    }

    private void PublishDiagnostics(string uri) =>
        TrulicLanguageServer.PublishMergedDiagnostics(
            _server, _workspace, _coordinator(), uri, _capabilities.CodeLensRefreshSupported);
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; DefinitionResolver is tested directly.")]
internal sealed class TrulicDefinitionHandler : DefinitionHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicDefinitionHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override DefinitionRegistrationOptions CreateRegistrationOptions(
        DefinitionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    public override Task<LocationOrLocationLinks?> Handle(
        DefinitionParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var result = DefinitionResolver.Resolve(_workspace, uri, line, col);
        if (result is null)
            return Task.FromResult<LocationOrLocationLinks?>(new LocationOrLocationLinks());

        var (lspLine, lspChar) = LspPositionConverter.ToLsp(result.Line, result.Column);
        var location = new Location
        {
            Uri = DocumentUri.From(result.Uri),
            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                new Position(lspLine, lspChar),
                new Position(lspLine, lspChar)),
        };

        return Task.FromResult<LocationOrLocationLinks?>(new LocationOrLocationLinks(location));
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; HoverProvider is tested directly.")]
internal sealed class TrulicHoverHandler : HoverHandlerBase
{
    private readonly TrulicWorkspace _workspace;
    private readonly Func<LiveVerificationCoordinator?> _coordinator;
    private readonly Func<LiveMutationCoordinator?> _liveMutation;

    public TrulicHoverHandler(
        TrulicWorkspace workspace,
        Func<LiveVerificationCoordinator?> coordinator,
        Func<LiveMutationCoordinator?> liveMutation)
    {
        _workspace = workspace;
        _coordinator = coordinator;
        _liveMutation = liveMutation;
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override HoverRegistrationOptions CreateRegistrationOptions(
        HoverCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    public override Task<Hover?> Handle(HoverParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var result = Handlers.HoverProvider.GetHover(
            _workspace, uri, line, col, _coordinator()?.States, _liveMutation());
        if (result is null)
            return Task.FromResult<Hover?>(null);

        return Task.FromResult<Hover?>(new Hover
        {
            Contents = new MarkedStringsOrMarkupContent(
                new MarkupContent { Kind = MarkupKind.Markdown, Value = result.Markdown }),
        });
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; InferredTypeProvider is tested directly.")]
internal sealed class TrulicInlayHintsHandler : InlayHintsHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicInlayHintsHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override InlayHintRegistrationOptions CreateRegistrationOptions(
        InlayHintClientCapabilities capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic"), ResolveProvider = false };

    public override Task<InlayHintContainer?> Handle(InlayHintParams request, CancellationToken token) =>
        Task.FromResult<InlayHintContainer?>(new InlayHintContainer(
            InferredTypeProvider.LetHints(_workspace, request.TextDocument.Uri.ToString())
                .Select(hint => new InlayHint
                {
                    Position = new Position(hint.Line - 1, hint.Column - 1),
                    Label = new StringOrInlayHintLabelParts(hint.Label),
                    Kind = InlayHintKind.Type,
                })));

    public override Task<InlayHint> Handle(InlayHint request, CancellationToken token) => Task.FromResult(request);
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; DocumentSymbolExtractor is tested directly.")]
internal sealed class TrulicDocumentSymbolHandler : DocumentSymbolHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicDocumentSymbolHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override DocumentSymbolRegistrationOptions CreateRegistrationOptions(
        DocumentSymbolCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    public override Task<SymbolInformationOrDocumentSymbolContainer?> Handle(
        DocumentSymbolParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var module = _workspace.GetDocumentModule(uri);

        if (module is null)
            return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(new SymbolInformationOrDocumentSymbolContainer());

        var symbols = DocumentSymbolExtractor.Extract(module);

        return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(new SymbolInformationOrDocumentSymbolContainer(
            symbols.Select(s => new SymbolInformationOrDocumentSymbol(s))));
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; CompletionProvider is tested directly.")]
internal sealed class TrulicCompletionHandler : CompletionHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicCompletionHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override CompletionRegistrationOptions CreateRegistrationOptions(
        CompletionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            TriggerCharacters = new Container<string>(":", "."),
        };

    public override Task<CompletionList> Handle(
        CompletionParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var items = Handlers.CompletionProvider.GetCompletions(_workspace, uri, line, col);

        var lspItems = items.Select(i => new OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItem
        {
            Label = i.Label,
            Kind = CompletionItemKindMapper.Map(i.Kind),
            Detail = i.Detail,
        }).ToList();

        return Task.FromResult(new CompletionList(lspItems));
    }

    public override Task<OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItem> Handle(
        OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItem request, CancellationToken cancellationToken) =>
        Task.FromResult(request);
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; SemanticTokensEncoder is tested directly.")]
internal sealed class TrulicSemanticTokensHandler : SemanticTokensHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicSemanticTokensHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override SemanticTokensRegistrationOptions CreateRegistrationOptions(
        SemanticTokensCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            Full = new SemanticTokensCapabilityRequestFull { Delta = false },
            Legend = new SemanticTokensLegend
            {
                TokenTypes = new Container<SemanticTokenType>(
                    TrulicSemanticTokenTypes.Legend.Select(t => new SemanticTokenType(t))),
                TokenModifiers = new Container<SemanticTokenModifier>(),
            },
        };

    protected override Task Tokenize(
        SemanticTokensBuilder builder,
        ITextDocumentIdentifierParams identifier,
        CancellationToken cancellationToken)
    {
        var uri = identifier.TextDocument.Uri.ToString();
        var tokens = _workspace.GetTokens(uri);
        var symbolTable = _workspace.GetSymbolTable(uri);
        var module = _workspace.GetDocumentModule(uri);
        var encoded = SemanticTokensEncoder.Encode(tokens, symbolTable, module);

        // Push raw encoded data into the builder
        for (var i = 0; i + 4 < encoded.Count; i += 5)
        {
            builder.Push(
                encoded[i],     // deltaLine
                encoded[i + 1], // deltaStartChar
                encoded[i + 2], // length
                encoded[i + 3], // tokenType
                encoded[i + 4]  // tokenModifiers
            );
        }

        return Task.CompletedTask;
    }

    [ExcludeFromCodeCoverage(Justification = "LSP handler boilerplate; legend is static data.")]
    protected override Task<SemanticTokensDocument> GetSemanticTokensDocument(
        ITextDocumentIdentifierParams @params, CancellationToken cancellationToken) =>
        Task.FromResult(new SemanticTokensDocument(
            new SemanticTokensLegend
            {
                TokenTypes = new Container<SemanticTokenType>(
                    TrulicSemanticTokenTypes.Legend.Select(t => new SemanticTokenType(t))),
                TokenModifiers = new Container<SemanticTokenModifier>(),
            }));
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; VerifyCodeLensProvider is tested directly.")]
internal sealed class TrulicCodeLensHandler : CodeLensHandlerBase
{
    private readonly TrulicWorkspace _workspace;
    private readonly Func<LiveVerificationCoordinator?> _coordinator;

    public TrulicCodeLensHandler(
        TrulicWorkspace workspace,
        Func<LiveVerificationCoordinator?> coordinator)
    {
        _workspace = workspace;
        _coordinator = coordinator;
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override CodeLensRegistrationOptions CreateRegistrationOptions(
        CodeLensCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            ResolveProvider = false,
        };

    public override Task<CodeLensContainer?> Handle(
        CodeLensParams request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var uri = request.TextDocument.Uri.ToString();
        var module = _workspace.GetDocumentModule(uri);
        if (module is null)
            return Task.FromResult<CodeLensContainer?>(new CodeLensContainer());

        static OmniSharp.Extensions.LanguageServer.Protocol.Models.Range At(int line, int column)
        {
            var (lspLine, lspChar) = LspPositionConverter.ToLsp(line, column);
            return new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                new Position(lspLine, lspChar),
                new Position(lspLine, lspChar));
        }

        var lspLenses = new List<CodeLens>();
        var coordinator = _coordinator();
        if (coordinator is not null)
        {
            lspLenses.AddRange(VerifyCodeLensProvider.GetCodeLenses(module, uri, coordinator.States).Select(l => new CodeLens
            {
                Range = At(l.Line, l.Column),
                Command = new Command
                {
                    Title = l.Title,
                    Name = "trulic.showObligationDetails",
                    Arguments = new Newtonsoft.Json.Linq.JArray { l.TargetFunction },
                },
            }));
        }

        // #204: static obligations until current measured reports arrive.
        if (_workspace.GetDocumentContent(uri) is { } source)
        {
            lspLenses.AddRange(ObligationCodeLensProvider.GetCodeLenses(
                module, _workspace.GetAllModules(), source, _workspace.GetTokens(uri),
                coordinator?.MeasuredObligationsForFile(uri, module, _workspace.GetAllModules)).Select(l => new CodeLens
            {
                Range = At(l.Line, l.Column),
                Command = new Command
                {
                    Title = l.Title,
                    Name = ObligationCodeLensProvider.GoToCommand,
                    Arguments = new Newtonsoft.Json.Linq.JArray { uri, l.TargetLine, l.TargetCharacter },
                },
            }));
        }

        return Task.FromResult<CodeLensContainer?>(new CodeLensContainer(lspLenses));
    }

    public override Task<CodeLens> Handle(CodeLens request, CancellationToken cancellationToken) =>
        Task.FromResult(request);
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; ReferencesResolver is tested directly.")]
internal sealed class TrulicReferencesHandler : ReferencesHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicReferencesHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override ReferenceRegistrationOptions CreateRegistrationOptions(
        ReferenceCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSelector.ForLanguage("trulic") };

    public override Task<LocationContainer?> Handle(
        ReferenceParams request, CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var results = ReferencesResolver.Resolve(
            _workspace, uri, line, col, request.Context?.IncludeDeclaration ?? false);

        var locations = results.Select(r =>
        {
            var (lspLine, lspChar) = LspPositionConverter.ToLsp(r.Line, r.Column);
            return new Location
            {
                Uri = DocumentUri.From(r.Uri),
                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                    new Position(lspLine, lspChar),
                    new Position(lspLine, lspChar + r.Length)),
            };
        }).ToList();

        return Task.FromResult<LocationContainer?>(new LocationContainer(locations));
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; ReferencesResolver is tested directly.")]
internal sealed class TrulicCustomReferencesHandler
    : OmniSharp.Extensions.JsonRpc.IJsonRpcRequestHandler<Refactoring.TrulicReferencesRequest, Refactoring.TrulicReferencesResponse?>
{
    private readonly TrulicWorkspace _workspace;

    public TrulicCustomReferencesHandler(TrulicWorkspace workspace) => _workspace = workspace;

    public Task<Refactoring.TrulicReferencesResponse?> Handle(
        Refactoring.TrulicReferencesRequest request, CancellationToken cancellationToken)
    {
        var (line, col) = LspPositionConverter.ToTrulic(request.Line, request.Character);

        var result = ReferencesResolver.ResolveWithKinds(_workspace, request.Uri, line, col);
        if (result is null)
            return Task.FromResult<Refactoring.TrulicReferencesResponse?>(null);

        var response = new Refactoring.TrulicReferencesResponse(
            result.Name,
            result.Kind.ToString(),
            result.Module,
            result.Container,
            result.Definition is null ? null : ToDto(result.Definition),
            result.References.Select(ToDto).ToList());

        return Task.FromResult<Refactoring.TrulicReferencesResponse?>(response);
    }

    private static Refactoring.TrulicReferenceDto ToDto(ReferenceLocation location)
    {
        var (lspLine, lspChar) = LspPositionConverter.ToLsp(location.Line, location.Column);
        return new Refactoring.TrulicReferenceDto(
            location.Uri, lspLine, lspChar, location.Length, location.Usage.ToString());
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; RenameEngine is tested directly.")]
internal sealed class TrulicRenameHandler : RenameHandlerBase
{
    private readonly TrulicWorkspace _workspace;
    private readonly LspCapabilityState _capabilities;
    private readonly ILanguageServerFacade _server;

    public TrulicRenameHandler(
        TrulicWorkspace workspace, LspCapabilityState capabilities, ILanguageServerFacade server)
    {
        _workspace = workspace;
        _capabilities = capabilities;
        _server = server;
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override RenameRegistrationOptions CreateRegistrationOptions(
        RenameCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            PrepareProvider = true,
        };

    public override Task<WorkspaceEdit?> Handle(RenameParams request, CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var outcome = Refactoring.RenameEngine.Rename(_workspace, uri, line, col, request.NewName);

        if (outcome.Refusal is { } refusal)
            throw new InvalidOperationException($"[{refusal.Code}] {refusal.Message}");

        if (outcome.Edits is null || outcome.Edits.Count == 0)
            return Task.FromResult<WorkspaceEdit?>(new WorkspaceEdit());

        var documentChanges = outcome.Edits
            .GroupBy(e => e.Uri)
            .Select(group =>
            {
                var edits = group.Select(e =>
                {
                    var (startLine, startChar) = LspPositionConverter.ToLsp(e.Line, e.Column);
                    return new TextEdit
                    {
                        Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                            new Position(startLine, startChar),
                            new Position(startLine, startChar + e.Length)),
                        NewText = e.NewText,
                    };
                }).ToList();

                return new WorkspaceEditDocumentChange(new TextDocumentEdit
                {
                    TextDocument = new OptionalVersionedTextDocumentIdentifier
                    {
                        Uri = DocumentUri.From(group.Key),
                        Version = outcome.DocumentVersions.TryGetValue(group.Key, out var version) ? version : null,
                    },
                    Edits = new TextEditContainer(edits),
                });
            })
            .ToList();

        if (outcome.FileRenames.Count > 0)
        {
            if (_capabilities.FileRenameSupported)
            {
                foreach (var fileRename in outcome.FileRenames)
                {
                    documentChanges.Add(new WorkspaceEditDocumentChange(new RenameFile
                    {
                        OldUri = DocumentUri.From(fileRename.OldUri),
                        NewUri = DocumentUri.From(fileRename.NewUri),
                    }));
                }
            }
            else
            {
                _server.Window.LogWarning(
                    $"[{Trulic.Compiler.Diagnostics.DiagnosticCodes.RefactorRequiresFileOperations}] " +
                    "File not renamed: the client does not support workspace file operations. " +
                    $"Rename the file manually to match the new module name: {outcome.FileRenames[0].NewUri}");
            }
        }

        Refactoring.RenameManifestWriter.Append(_workspace.RootPath, outcome);

        return Task.FromResult<WorkspaceEdit?>(new WorkspaceEdit
        {
            DocumentChanges = new Container<WorkspaceEditDocumentChange>(documentChanges),
        });
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; RenameEngine is tested directly.")]
internal sealed class TrulicPrepareRenameHandler : PrepareRenameHandlerBase
{
    private readonly TrulicWorkspace _workspace;

    public TrulicPrepareRenameHandler(TrulicWorkspace workspace) => _workspace = workspace;

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override RenameRegistrationOptions CreateRegistrationOptions(
        RenameCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            PrepareProvider = true,
        };

    public override Task<RangeOrPlaceholderRange?> Handle(
        PrepareRenameParams request, CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri.ToString();
        var (line, col) = LspPositionConverter.ToTrulic((int)request.Position.Line, (int)request.Position.Character);

        var outcome = Refactoring.RenameEngine.PrepareRename(_workspace, uri, line, col);

        if (outcome.Refusal is { } refusal)
            throw new InvalidOperationException($"[{refusal.Code}] {refusal.Message}");

        if (outcome.Range is null)
            return Task.FromResult<RangeOrPlaceholderRange?>(null);

        var (startLine, startChar) = LspPositionConverter.ToLsp(outcome.Range.Line, outcome.Range.Column);
        return Task.FromResult<RangeOrPlaceholderRange?>(new RangeOrPlaceholderRange(
            new PlaceholderRange
            {
                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                    new Position(startLine, startChar),
                    new Position(startLine, startChar + outcome.Range.Length)),
                Placeholder = outcome.Range.Placeholder,
            }));
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; the engines are tested directly.")]
internal sealed class TrulicRefactorCommandHandler : ExecuteCommandHandlerBase
{
    public const string MoveCommand = "trulic.move";
    public const string ExtractTypeCommand = "trulic.extractType";
    public const string ExtractFunctionCommand = "trulic.extractFunction";
    public const string ConvertToPreconditionCommand = "trulic.convertToPrecondition";

    private readonly TrulicWorkspace _workspace;
    private readonly LspCapabilityState _capabilities;
    private readonly ILanguageServerFacade _server;

    public TrulicRefactorCommandHandler(
        TrulicWorkspace workspace, LspCapabilityState capabilities, ILanguageServerFacade server)
    {
        _workspace = workspace;
        _capabilities = capabilities;
        _server = server;
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override ExecuteCommandRegistrationOptions CreateRegistrationOptions(
        ExecuteCommandCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { Commands = new Container<string>(MoveCommand, ExtractTypeCommand, ExtractFunctionCommand, ConvertToPreconditionCommand) };

    public override async Task<MediatR.Unit> Handle(
        ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        switch (request.Command)
        {
            case MoveCommand:
                await HandleMoveAsync(request, cancellationToken).ConfigureAwait(false);
                break;
            case ExtractTypeCommand:
                await HandleExtractTypeAsync(request, cancellationToken).ConfigureAwait(false);
                break;
            case ExtractFunctionCommand:
                await HandleExtractFunctionAsync(request, cancellationToken).ConfigureAwait(false);
                break;
            case ConvertToPreconditionCommand:
                await HandleConvertToPreconditionAsync(request, cancellationToken).ConfigureAwait(false);
                break;
        }
        return MediatR.Unit.Value;
    }

    private async Task HandleConvertToPreconditionAsync(ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        var args = request.Arguments;
        if (args is null || args.Count < 2)
            return;

        var uri = args[0]?.ToString() ?? "";
        var (guardLine, _) = LspPositionConverter.ToTrulic(args[1]?.ToObject<int>() ?? 0, 0);

        if (_workspace.PreconditionsOf(uri) is not { } analyzed)
            return;

        var source = analyzed.Source;
        var options = _workspace.ProjectConfig?.Formatting ?? Trulic.Compiler.Formatting.FormattingOptions.Default;
        var rewrites = analyzed.Rewrites.Where(rewrite => rewrite.Guard.Location.Line == guardLine).ToList();
        var plan = Trulic.Compiler.Analysis.IfRejectRewriter.PlanEdits(source, analyzed.Module, rewrites, options);

        if (plan.Edits is null)
        {
            var reason = plan.Diagnostics.Count > 0 ? plan.Diagnostics[0].Message : "rewrite failed";
            _server.Window.LogError($"Convert to precondition check: {reason}");
            return;
        }

        if (!plan.Changed)
            return;

        var docLines = source.ReplaceLineEndings("\n").Split('\n');
        var lineCount = docLines.Length;

        var textEdits = plan.Edits.Select(e =>
        {
            var range = plan.WholeDocument
                ? WholeDocumentRange(source)
                : new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                    ClampToDocument(e.StartLine, e.StartColumn, docLines, lineCount),
                    ClampToDocument(e.EndLine, e.EndColumn, docLines, lineCount));
            return new TextEdit { Range = range, NewText = e.NewText };
        }).ToArray();

        await _server.Workspace.ApplyWorkspaceEdit(new ApplyWorkspaceEditParams
        {
            Label = "Convert to precondition check",
            Edit = new WorkspaceEdit
            {
                DocumentChanges = new Container<WorkspaceEditDocumentChange>(new WorkspaceEditDocumentChange(new TextDocumentEdit
                {
                    TextDocument = new OptionalVersionedTextDocumentIdentifier
                    {
                        Uri = DocumentUri.From(uri),
                        Version = _workspace.GetDocumentVersion(uri),
                    },
                    Edits = new TextEditContainer(textEdits),
                })),
            },
        }, cancellationToken).ConfigureAwait(false);
    }

    private static Position ToLspPosition(int line, int column)
    {
        var (lspLine, lspChar) = LspPositionConverter.ToLsp(line, column);
        return new Position(lspLine, lspChar);
    }

    private static Position ClampToDocument(int line, int column, string[] docLines, int lineCount)
    {
        if (line > lineCount)
            return new Position(lineCount - 1, docLines[lineCount - 1].Length);
        return ToLspPosition(line, column);
    }

    internal static OmniSharp.Extensions.LanguageServer.Protocol.Models.Range WholeDocumentRange(string source)
    {
        var normalized = source.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var lastLine = lines.Length - 1;
        return new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
            new Position(0, 0),
            new Position(lastLine, lines[lastLine].Length));
    }

    private async Task HandleExtractTypeAsync(ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        var args = request.Arguments;
        if (args is null || args.Count < 4)
            return;

        var uri = args[0]?.ToString() ?? "";
        var (line, col) = LspPositionConverter.ToTrulic(
            args[1]?.ToObject<int>() ?? 0, args[2]?.ToObject<int>() ?? 0);
        var newName = args[3]?.ToString() ?? "";

        var outcome = Refactoring.ExtractEngine.ExtractType(_workspace, uri, line, col, newName);
        await ApplyExtractOutcomeAsync(outcome, $"Extract type {newName}", cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleExtractFunctionAsync(ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        var args = request.Arguments;
        if (args is null || args.Count < 6)
            return;

        var uri = args[0]?.ToString() ?? "";
        var (startLine, startCol) = LspPositionConverter.ToTrulic(
            args[1]?.ToObject<int>() ?? 0, args[2]?.ToObject<int>() ?? 0);
        var (endLine, endCol) = LspPositionConverter.ToTrulic(
            args[3]?.ToObject<int>() ?? 0, args[4]?.ToObject<int>() ?? 0);
        var newName = args[5]?.ToString() ?? "";

        var outcome = Refactoring.ExtractEngine.ExtractFunction(
            _workspace, uri, startLine, startCol, endLine, endCol, newName);
        await ApplyExtractOutcomeAsync(outcome, $"Extract function {newName}", cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyExtractOutcomeAsync(
        Refactoring.ExtractOutcome outcome, string label, CancellationToken cancellationToken)
    {
        if (outcome.Refusal is { } refusal)
        {
            _server.Window.LogError($"[{refusal.Code}] {refusal.Message}");
            return;
        }

        if (outcome.Edits is null || outcome.Edits.Count == 0)
            return;

        var documentChanges = BuildDocumentChanges(outcome.Edits);
        await _server.Workspace.ApplyWorkspaceEdit(new ApplyWorkspaceEditParams
        {
            Label = label,
            Edit = new WorkspaceEdit
            {
                DocumentChanges = new Container<WorkspaceEditDocumentChange>(documentChanges),
            },
        }, cancellationToken).ConfigureAwait(false);
    }

    private List<WorkspaceEditDocumentChange> BuildDocumentChanges(
        IReadOnlyList<Refactoring.RangeEdit> rangeEdits)
    {
        var documentChanges = new List<WorkspaceEditDocumentChange>();
        foreach (var uriGroup in rangeEdits.GroupBy(e => e.Uri))
        {
            var edits = uriGroup.Select(e =>
            {
                var (startLine, startChar) = LspPositionConverter.ToLsp(e.StartLine, e.StartColumn);
                var (endLine, endChar) = LspPositionConverter.ToLsp(e.EndLine, e.EndColumn);
                return new TextEdit
                {
                    Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                        new Position(startLine, startChar),
                        new Position(endLine, endChar)),
                    NewText = e.NewText,
                };
            }).ToList();

            documentChanges.Add(new WorkspaceEditDocumentChange(new TextDocumentEdit
            {
                TextDocument = new OptionalVersionedTextDocumentIdentifier
                {
                    Uri = DocumentUri.From(uriGroup.Key),
                    Version = _workspace.GetDocumentVersion(uriGroup.Key),
                },
                Edits = new TextEditContainer(edits),
            }));
        }
        return documentChanges;
    }

    private async Task HandleMoveAsync(ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        var args = request.Arguments;
        if (args is null || args.Count < 4)
            return;

        var sourceUri = args[0]?.ToString() ?? "";
        var lspLine = args[1]?.ToObject<int>() ?? 0;
        var lspCharacter = args[2]?.ToObject<int>() ?? 0;
        var targetModule = args[3]?.ToString() ?? "";
        var newModuleUri = args.Count > 4 ? args[4]?.ToString() : null;

        if (newModuleUri is not null && !_capabilities.FileCreateSupported)
        {
            _server.Window.LogError(
                $"[{Trulic.Compiler.Diagnostics.DiagnosticCodes.RefactorRequiresFileOperations}] " +
                "Cannot move to a new module: the client does not support workspace file operations.");
            return;
        }

        var (line, col) = LspPositionConverter.ToTrulic(lspLine, lspCharacter);
        var outcome = Refactoring.MoveEngine.Move(
            _workspace, sourceUri, line, col, targetModule, newModuleUri);

        if (outcome.Refusal is { } refusal)
        {
            _server.Window.LogError($"[{refusal.Code}] {refusal.Message}");
            return;
        }

        if (outcome.Edits is null || outcome.Edits.Count == 0)
            return;

        var documentChanges = new List<WorkspaceEditDocumentChange>();

        // New module file first so subsequent text edits land in an existing file
        if (outcome.NewFile is { } newFile)
        {
            documentChanges.Add(new WorkspaceEditDocumentChange(new CreateFile
            {
                Uri = DocumentUri.From(newFile.Uri),
            }));
            documentChanges.Add(new WorkspaceEditDocumentChange(new TextDocumentEdit
            {
                TextDocument = new OptionalVersionedTextDocumentIdentifier
                {
                    Uri = DocumentUri.From(newFile.Uri),
                    Version = null,
                },
                Edits = new TextEditContainer(new TextEdit
                {
                    Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                        new Position(0, 0), new Position(0, 0)),
                    NewText = newFile.Content,
                }),
            }));
        }

        foreach (var uriGroup in outcome.Edits.GroupBy(e => e.Uri))
        {
            var edits = uriGroup.Select(e =>
            {
                var (startLine, startChar) = LspPositionConverter.ToLsp(e.StartLine, e.StartColumn);
                var (endLine, endChar) = LspPositionConverter.ToLsp(e.EndLine, e.EndColumn);
                return new TextEdit
                {
                    Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                        new Position(startLine, startChar),
                        new Position(endLine, endChar)),
                    NewText = e.NewText,
                };
            }).ToList();

            documentChanges.Add(new WorkspaceEditDocumentChange(new TextDocumentEdit
            {
                TextDocument = new OptionalVersionedTextDocumentIdentifier
                {
                    Uri = DocumentUri.From(uriGroup.Key),
                    Version = _workspace.GetDocumentVersion(uriGroup.Key),
                },
                Edits = new TextEditContainer(edits),
            }));
        }

        await _server.Workspace.ApplyWorkspaceEdit(new ApplyWorkspaceEditParams
        {
            Label = $"Move to {targetModule}",
            Edit = new WorkspaceEdit
            {
                DocumentChanges = new Container<WorkspaceEditDocumentChange>(documentChanges),
            },
        }, cancellationToken).ConfigureAwait(false);
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; the engines are tested directly.")]
internal sealed class TrulicCodeActionHandler : CodeActionHandlerBase
{
    private readonly TrulicWorkspace _workspace;
    private readonly Func<LiveVerificationCoordinator?> _coordinator;

    public TrulicCodeActionHandler(TrulicWorkspace workspace, Func<LiveVerificationCoordinator?>? coordinator = null)
    {
        _workspace = workspace;
        _coordinator = coordinator ?? (static () => null);
    }

    [ExcludeFromCodeCoverage(Justification = "LSP registration options; static configuration.")]
    protected override CodeActionRegistrationOptions CreateRegistrationOptions(
        CodeActionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("trulic"),
            CodeActionKinds = new Container<CodeActionKind>(
                CodeActionKind.RefactorExtract, CodeActionKind.Refactor, CodeActionKind.QuickFix),
            ResolveProvider = false,
        };

    public override Task<CommandOrCodeActionContainer?> Handle(
        CodeActionParams request, CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri.ToString();
        var module = _workspace.GetDocumentModule(uri);
        if (module is null)
            return Task.FromResult<CommandOrCodeActionContainer?>(new CommandOrCodeActionContainer());

        var actions = new List<CommandOrCodeAction>();

        var (startLine, _) = LspPositionConverter.ToTrulic(
            (int)request.Range.Start.Line, (int)request.Range.Start.Character);

        // Extract Type: the range starts on a function check clause
        var hasCheckHere = module.Declarations.OfType<FunctionDecl>()
            .Any(f => f.Checks.Any(c => c.Location.Line == startLine));
        if (hasCheckHere)
        {
            actions.Add(new CommandOrCodeAction(new CodeAction
            {
                Title = "Extract type alias from check",
                Kind = CodeActionKind.RefactorExtract,
                Command = new Command
                {
                    Title = "Extract type alias from check",
                    Name = "trulic.extractType.prompt",
                    Arguments = new Newtonsoft.Json.Linq.JArray
                    {
                        uri, (int)request.Range.Start.Line, (int)request.Range.Start.Character,
                    },
                },
            }));
        }

        // Extract Function: a non-empty selection inside a function body
        var hasSelection = request.Range.Start != request.Range.End;
        var insideFunctionBody = module.Declarations.OfType<FunctionDecl>()
            .Any(f => f.Body is not null && startLine >= f.Body.Location.Line);
        if (hasSelection && insideFunctionBody)
        {
            actions.Add(new CommandOrCodeAction(new CodeAction
            {
                Title = "Extract function from selection",
                Kind = CodeActionKind.RefactorExtract,
                Command = new Command
                {
                    Title = "Extract function from selection",
                    Name = "trulic.extractFunction.prompt",
                    Arguments = new Newtonsoft.Json.Linq.JArray
                    {
                        uri,
                        (int)request.Range.Start.Line, (int)request.Range.Start.Character,
                        (int)request.Range.End.Line, (int)request.Range.End.Character,
                    },
                },
            }));
        }

        if (_workspace.PreconditionsOf(uri) is { } analyzed
            && analyzed.Rewrites.Any(rewrite => rewrite.Guard.Location.Line == startLine))
        {
            actions.Add(new CommandOrCodeAction(new CodeAction
            {
                Title = "Convert to precondition check",
                Kind = CodeActionKind.QuickFix,
                Diagnostics = new Container<OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic>(),
                Command = new Command
                {
                    Title = "Convert to precondition check",
                    Name = TrulicRefactorCommandHandler.ConvertToPreconditionCommand,
                    Arguments = new Newtonsoft.Json.Linq.JArray
                    {
                        uri, (int)request.Range.Start.Line,
                    },
                },
            }));
        }

        actions.AddRange(AddVerifyRowActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(TakeFactActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(LandingActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(ForallBindingActions(uri, request.Context?.Diagnostics));
        actions.AddRange(MissingImportActions(uri, request.Context?.Diagnostics));
        actions.AddRange(RejectionActions(uri, request.Context?.Diagnostics));
        actions.AddRange(ValueNameActions(uri, request.Context?.Diagnostics));
        actions.AddRange(RowLabelActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(DeadOutcomeActions(uri, module, request.Context?.Diagnostics));
        actions.AddRange(SuggestedRowActions(uri, module, request.Context?.Diagnostics));

        // Move: the range starts on a top-level declaration
        var onDeclaration = module.Declarations.Any(d => d.Location.Line == startLine);
        if (onDeclaration)
        {
            actions.Add(new CommandOrCodeAction(new CodeAction
            {
                Title = "Move declaration to another module",
                Kind = CodeActionKind.Refactor,
                Command = new Command
                {
                    Title = "Move declaration to another module",
                    Name = "trulic.move.prompt",
                    Arguments = new Newtonsoft.Json.Linq.JArray
                    {
                        uri, (int)request.Range.Start.Line, (int)request.Range.Start.Character,
                    },
                },
            }));
        }

        return Task.FromResult<CommandOrCodeActionContainer?>(new CommandOrCodeActionContainer(actions));
    }

    public override Task<CodeAction> Handle(CodeAction request, CancellationToken cancellationToken) =>
        Task.FromResult(request);

    private IEnumerable<CommandOrCodeAction> RowLabelActions(
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
            yield break;
        foreach (var diagnostic in diagnostics)
        {
            var code = diagnostic.Code?.String;
            if (code is not (DiagnosticCodes.CapabilityLabelCaseMismatch
                or DiagnosticCodes.SameTypedRowInputsShouldBeLabelled))
                continue;
            var line = (int)diagnostic.Range.Start.Line + 1;
            var column = (int)diagnostic.Range.Start.Character + 1;
            if (code == DiagnosticCodes.CapabilityLabelCaseMismatch)
            {
                foreach (var (named, capabilities) in CapabilityInputs(module))
                {
                    if (named.Location.Line != line || named.Location.Column != column
                        || named.Path is not [var label])
                        continue;
                    var spelling = capabilities.FirstOrDefault(
                        candidate => string.Equals(candidate, label, StringComparison.OrdinalIgnoreCase));
                    if (spelling is null)
                        continue;
                    yield return ReplaceLabel(uri, diagnostic, named.Location, label.Length, spelling,
                        $"Use capability label `{spelling}`");
                    yield break;
                }
                continue;
            }

            var typedActions = _workspace.ReadTyped(uri, (typedModule, analysis) =>
            {
                var result = new List<CommandOrCodeAction>();
                foreach (var function in typedModule.Declarations.OfType<FunctionDecl>())
                {
                    var rows = function.VerifyBlocks.SelectMany(block => block.Assertions)
                        .Concat(function.ForallBlocks.SelectMany(block => block.Assertions));
                    foreach (var row in rows)
                    {
                        var first = row.Inputs.FirstOrDefault(input =>
                            input is not FieldAssignment
                            && input.Location.Line == line
                            && input.Location.Column == column);
                        if (first is null)
                            continue;
                        var edits = VerifyRowLabelFixPlan.Suffix(row, first, analysis.Typed)
                            .Select(edit => new TextEdit
                            {
                                Range = At(edit.Location),
                                NewText = edit.Label + ": ",
                            }).ToList();
                        if (edits.Count == 0)
                            continue;
                        result.Add(new CommandOrCodeAction(new CodeAction
                        {
                            Title = "Label this verify-row input and its suffix",
                            Kind = CodeActionKind.QuickFix,
                            IsPreferred = true,
                            Diagnostics = new Container<LspDiagnostic>(diagnostic),
                            Edit = new WorkspaceEdit
                            {
                                Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                                {
                                    [DocumentUri.From(uri)] = edits,
                                },
                            },
                        }));
                        return result;
                    }
                }
                return result;
            });
            if (typedActions is null)
                continue;
            foreach (var action in typedActions)
                yield return action;
            if (typedActions.Count > 0)
                yield break;
        }
    }

    private static IEnumerable<(FieldAssignment Input, IReadOnlyList<string> Capabilities)> CapabilityInputs(
        ModuleDecl module)
    {
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            foreach (var row in function.VerifyBlocks.SelectMany(block => block.Assertions)
                .Concat(function.ForallBlocks.SelectMany(block => block.Assertions)))
                foreach (var input in row.Inputs.OfType<FieldAssignment>())
                    yield return (input, function.Capabilities);
        }
        foreach (var transitions in module.Declarations.Select(declaration => declaration switch
        {
            ShapeDecl shape => shape.Transitions,
            EntityDecl entity => entity.Transitions,
            UnionDecl union => union.Transitions,
            _ => null,
        }).Where(block => block is not null))
        {
            foreach (var row in transitions!.VerifyBlocks.SelectMany(block => block.Assertions)
                .Concat(transitions.ForallBlocks.SelectMany(block => block.Assertions)))
                foreach (var input in row.TransitionHead()?.Arguments.OfType<FieldAssignment>() ?? [])
                    yield return (input, transitions.Capabilities);
        }
    }

    private static CommandOrCodeAction ReplaceLabel(
        string uri, LspDiagnostic diagnostic, SourceLocation location, int length, string text, string title)
    {
        var start = new Position(location.Line - 1, location.Column - 1);
        return new CommandOrCodeAction(new CodeAction
        {
            Title = title,
            Kind = CodeActionKind.QuickFix,
            IsPreferred = true,
            Diagnostics = new Container<LspDiagnostic>(diagnostic),
            Edit = new WorkspaceEdit
            {
                Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                {
                    [DocumentUri.From(uri)] =
                    [
                        new TextEdit
                        {
                            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                                start, new Position(start.Line, start.Character + length)),
                            NewText = text,
                        },
                    ],
                },
            },
        });
    }

    private static OmniSharp.Extensions.LanguageServer.Protocol.Models.Range At(SourceLocation location) =>
        new(location.Line - 1, location.Column - 1, location.Line - 1, location.Column - 1);

    private IEnumerable<CommandOrCodeAction> MissingImportActions(
        string uri, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var wanted = diagnostics
            .Select(d => (Diagnostic: d, Import: Handlers.DiagnosticsPublisher.MissingImportOf(d)))
            .Where(d => d.Import is not null)
            .GroupBy(d => d.Import!)
            .ToList();
        if (wanted.Count == 0) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        foreach (var group in wanted)
        {
            var import = group.Key;
            var insertions = MissingImportRewriter.Plan(source, [import]);
            if (insertions.Count == 0) continue;
            var joinsAList = !insertions[0].Text.Contains("import ", StringComparison.Ordinal);
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = joinsAList
                    ? $"Add `{import.Name}` to the import of `{import.Module}`"
                    : $"Add `import {import.Module} {{ {import.Name} }}`",
                Kind = CodeActionKind.QuickFix,
                IsPreferred = true,
                Diagnostics = new Container<LspDiagnostic>(group.Select(d => d.Diagnostic)),
                Edit = new WorkspaceEdit
                {
                    Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                    {
                        [DocumentUri.From(uri)] = [.. insertions.Select(insertion =>
                        {
                            var (line, character) = LspPositionConverter.ToLsp(insertion.Line, insertion.Column);
                            return new TextEdit
                            {
                                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                                    line, character, line, character),
                                NewText = insertion.Text,
                            };
                        })],
                    },
                },
            });
        }
    }

    private IEnumerable<CommandOrCodeAction> ForallBindingActions(
        string uri, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        if (!diagnostics.Any(d => d.Code?.String == DiagnosticCodes.ForallParameterNotBound)) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var plans = ForallBindingRewriter.Plans(source, _workspace.GetAllModules()).Plans;
        foreach (var plan in plans)
        {
            var matching = diagnostics.Where(d =>
            {
                if (d.Code?.String != DiagnosticCodes.ForallParameterNotBound) return false;
                var at = LspPositionConverter.ToTrulic(
                    (int)d.Range.Start.Line, (int)d.Range.Start.Character);
                return plan.ReadLocations.Contains(new SourceLocation(at.Line, at.Column));
            }).ToList();
            if (matching.Count == 0) continue;
            var (line, character) = LspPositionConverter.ToLsp(plan.InsertAt.Line, plan.InsertAt.Column);
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = plan.Names.Count == 1
                    ? $"Add '{plan.Names[0]}' to the forall bindings"
                    : "Add missing parameters to the forall bindings",
                Kind = CodeActionKind.QuickFix,
                IsPreferred = true,
                Diagnostics = new Container<LspDiagnostic>(matching),
                Edit = new WorkspaceEdit
                {
                    Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                    {
                        [DocumentUri.From(uri)] =
                        [
                            new TextEdit
                            {
                                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                                    line, character, line, character),
                                NewText = plan.Text,
                            },
                        ],
                    },
                },
            });
        }
    }
    private IEnumerable<CommandOrCodeAction> TakeFactActions(
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var lines = source.Split('\n');
        var blocks = module.Declarations
            .Select(d => d switch { UnionDecl u => u.Transitions, ShapeDecl sh => sh.Transitions, EntityDecl e => e.Transitions, _ => null })
            .OfType<TransitionsBlock>()
            .ToList();
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.NonExhaustiveProjection) continue;
            if (System.Text.RegularExpressions.Regex.Match(diagnostic.Message, @"does not handle fact '([^']+)' of '") is not { Success: true } named)
                continue;
            var variant = named.Groups[1].Value;
            var found = blocks
                .SelectMany(block => block.Handles.Select(group => (Block: block, Group: group)))
                .FirstOrDefault(x => x.Group.Union.Location.Line - 1 == diagnostic.Range.Start.Line
                    && x.Group.Union.Location.Column - 1 == diagnostic.Range.Start.Character);
            if (found.Group is not { End: { } end } group || found.Block.Entries.Any(e => e.Name == variant))
                continue;
            var closingLine = end.Line - 1;
            if (closingLine < 0 || closingLine >= lines.Length || lines[closingLine].Trim().TrimEnd('\r') != "}")
                continue;
            var indent = group.Facts.Count > 0
                ? new string(' ', group.Facts[^1].Location.Column - 1)
                : lines[closingLine][..(lines[closingLine].Length - lines[closingLine].TrimStart().Length)] + "  ";
            var text = $"{variant}: _ => unchanged";
            var typeCase = _workspace.GetSymbolTable(uri)?.ResolveType(group.Union.Name)?.Declaration is UnionDecl union
                && !union.Variants.Any(v => v.Name == variant)
                && TransitionFacts.MembersOf(union).Contains(variant);
            var member = typeCase ? $"`{variant}` of `{group.Union.Name}`" : $"`{group.Union.Name}.{variant}`";
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = $"Take {member} in every state it is not taken: `{text}`",
                Kind = CodeActionKind.QuickFix,
                Diagnostics = new Container<LspDiagnostic>(diagnostic),
                Edit = new WorkspaceEdit
                {
                    Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                    {
                        [DocumentUri.From(uri)] =
                        [
                            new TextEdit
                            {
                                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(closingLine, 0, closingLine, 0),
                                NewText = indent + text + Formatter.DetectNewline(source),
                            },
                        ],
                    },
                },
            });
        }
    }

    private IEnumerable<CommandOrCodeAction> LandingActions(
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UnprovenLanding) continue;
            if (LandingQuickFixes.Read(diagnostic.Message) is not { } reading) continue;
            var line = diagnostic.Range.Start.Line + 1;
            var column = diagnostic.Range.Start.Character + 1;
            var function = module.Declarations.OfType<FunctionDecl>()
                .FirstOrDefault(f => f.Body is not null && HoldsNodeAt(f.Body, line, column));
            var declarable = diagnostic.Message.Contains("declare the rejection", StringComparison.Ordinal);
            var fixes = new List<LandingQuickFixes.Fix>();
            if (function is not null && declarable
                && LandingQuickFixes.DeclareRejection(source, _workspace.GetTokens(uri), function, reading) is { } declared)
                fixes.Add(declared);
            if (LandingQuickFixes.WrapInMatch(source, module, line, column, reading) is { } wrapped)
                fixes.Add(wrapped);
            foreach (var fix in fixes)
            {
                yield return new CommandOrCodeAction(new CodeAction
                {
                    Title = fix.Title,
                    Kind = CodeActionKind.QuickFix,
                    Diagnostics = new Container<LspDiagnostic>(diagnostic),
                    Edit = new WorkspaceEdit
                    {
                        Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                        {
                            [DocumentUri.From(uri)] = fix.Edits.Select(edit => new TextEdit
                            {
                                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                                    edit.StartLine, edit.StartCharacter, edit.EndLine, edit.EndCharacter),
                                NewText = edit.Text,
                            }).ToList(),
                        },
                    },
                });
            }
        }
    }

    internal IEnumerable<CommandOrCodeAction> RejectionActions(string uri, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || _workspace.GetDocumentVersion(uri) is not { } version) yield break;
        var candidates = diagnostics.Where(d => d.Code?.String is DiagnosticCodes.DeadContractMember
            or DiagnosticCodes.UnknownVariantPattern).ToList();
        if (candidates.Count == 0 || _workspace.GetDocumentContent(uri) is not { } source) yield break;
        var lexed = Lexer.Tokenize(source);
        var offered = new HashSet<SourceFix>();
        foreach (var diagnostic in _workspace.GetDiagnostics(uri))
        {
            if (diagnostic.Fix is not { } fix || offered.Contains(fix)) continue;
            var current = candidates.FirstOrDefault(d => d.Code?.String == diagnostic.Code
                && d.Message == diagnostic.Message && d.Range.Start.Line == diagnostic.Location.Line - 1
                && d.Range.Start.Character == diagnostic.Location.Column - 1);
            if (current is null) continue;

            if (_workspace.GetDocumentVersion(uri) != version) yield break;
            offered.Add(fix);
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = fix.Title,
                Kind = CodeActionKind.QuickFix,
                Diagnostics = new Container<LspDiagnostic>(current),
                Edit = new WorkspaceEdit
                {
                    DocumentChanges = new Container<WorkspaceEditDocumentChange>(new WorkspaceEditDocumentChange(new TextDocumentEdit
                    {
                        TextDocument = new OptionalVersionedTextDocumentIdentifier { Uri = DocumentUri.From(uri), Version = version },
                        Edits = new TextEditContainer(RejectionEdits(fix, lexed, Formatter.DetectNewline(source))),
                    })),
                },
            });
        }
    }

    private static IEnumerable<TextEdit> RejectionEdits(SourceFix fix, LexResult lexed, string newline)
    {
        foreach (var change in fix.RemoveTrailingComma ? fix.Changes : KeepRejectsWithItsFirstKind(fix.Changes, lexed, newline))
        {
            if (!fix.RemoveTrailingComma)
            {
                foreach (var edit in PreserveClauseComments(change, lexed))
                    yield return AsTextEdit(edit);
                continue;
            }

            yield return AsTextEdit(change);
            if (lexed.Tokens.FirstOrDefault(token => token.Kind != TokenKind.Newline
                && (token.Line, token.Column).CompareTo((change.End.Line, change.End.Column)) >= 0)
                is { Kind: TokenKind.Comma } comma)
                yield return AsTextEdit(new SourceChange(new SourceLocation(comma.Line, comma.Column),
                    new SourceLocation(comma.EndLine, comma.EndColumn), ""));
        }
    }

    private static IReadOnlyList<SourceChange> KeepRejectsWithItsFirstKind(
        IReadOnlyList<SourceChange> changes, LexResult lexed, string newline)
    {
        if (changes is not [var leading, ..] || leading.Replacement.Length != 0 || leading.Start.Line == leading.End.Line)
            return changes;
        var start = (leading.Start.Line, leading.Start.Column);
        var end = (leading.End.Line, leading.End.Column);
        if (lexed.Tokens.TakeWhile(token => (token.Line, token.Column).CompareTo(start) < 0)
            .LastOrDefault(token => token.Kind != TokenKind.Newline) is not { Kind: TokenKind.Rejects } keyword
            || !lexed.Trivia.Any(trivia => trivia.Kind != TriviaKind.BlankLine
                && (trivia.Line, trivia.Column).CompareTo(start) >= 0 && (trivia.Line, trivia.Column).CompareTo(end) < 0))
            return changes;

        // A line break after `rejects` cannot precede its first kind.
        var updated = changes.ToList();
        var inlineWithSignature = lexed.Tokens.Any(token => token.Line == keyword.Line && token.Column < keyword.Column);
        updated[0] = leading with
        {
            Start = new SourceLocation(keyword.Line, keyword.Column),
            Replacement = inlineWithSignature ? newline + new string(' ', leading.End.Column - 1) : "",
        };
        if (updated.Count > 1 && updated[1].Start == leading.End)
            updated[1] = updated[1] with { Replacement = "rejects " + updated[1].Replacement };
        else
            updated.Insert(1, new SourceChange(leading.End, leading.End, "rejects "));
        return updated;
    }

    private static IEnumerable<SourceChange> PreserveClauseComments(SourceChange change, LexResult lexed)
    {
        var start = (change.Start.Line, change.Start.Column);
        var end = (change.End.Line, change.End.Column);
        var comments = lexed.Trivia.Where(trivia => trivia.Kind != TriviaKind.BlankLine
                && (trivia.Line, trivia.Column).CompareTo(start) >= 0
                && (trivia.Line, trivia.Column).CompareTo(end) < 0)
            .Select(trivia => (trivia.Line, trivia.Column)).ToList();
        if (comments.Count == 0)
        {
            yield return change;
            yield break;
        }

        var runs = lexed.Tokens.Where(token => token.Kind != TokenKind.Newline
                && (token.Line, token.Column).CompareTo(start) >= 0 && (token.EndLine, token.EndColumn).CompareTo(end) <= 0)
            .GroupBy(token => comments.Count(comment => comment.CompareTo((token.Line, token.Column)) < 0));
        var replacement = change.Replacement;
        foreach (var run in runs)
        {
            var first = run.First();
            var last = run.Last();
            var cut = (last.EndLine, last.EndColumn);
            var beforeComment = run.Key < comments.Count && comments[run.Key].Line == cut.EndLine;
            if (beforeComment)
                cut = comments[run.Key];
            else if (run.Key == comments.Count && change.End.Line == cut.EndLine)
                cut = end;
            yield return new SourceChange(new SourceLocation(first.Line, first.Column),
                new SourceLocation(cut.Item1, cut.Item2),
                beforeComment && replacement.Length > 0 && !char.IsWhiteSpace(replacement[^1]) ? replacement + " " : replacement);
            replacement = "";
        }
    }

    private static TextEdit AsTextEdit(SourceChange change) => new()
    {
        Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
            change.Start.Line - 1, change.Start.Column - 1, change.End.Line - 1, change.End.Column - 1),
        NewText = change.Replacement,
    };

    private static bool HoldsNodeAt(AstNode root, int line, int column)
    {
        if (root.Location.Line == line && root.Location.Column == column)
            return true;
        foreach (var child in Trulic.Compiler.Analysis.AstWalk.Children(root))
            if (HoldsNodeAt(child, line, column))
                return true;
        return false;
    }

    private Func<string, ulong?> CurrentDeadOutcomeHashes(string uri)
    {
        var hashes = new Lazy<Func<string, ulong?>>(() =>
        {
            var component = ImportGraphPartitioner.Partition(TrulicLanguageServer.CollectWorkspaceModules(_workspace))
                .FirstOrDefault(c => c.Members.Any(m => string.Equals(m.FilePath, uri, StringComparison.Ordinal)));
            return component is null
                ? static _ => null
                : Trulic.Verification.IncrementalDriver.DeadOutcomeEntryHashes([.. component.Members.Select(m => m.Module)]);
        });
        return target => hashes.Value(target);
    }

    private IEnumerable<CommandOrCodeAction> DeadOutcomeActions(
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || _coordinator() is not { } coordinator
            || !Trulic.Verification.DeadOutcomeRemoval.Removes(_workspace.ProjectConfig))
            yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var currentHash = CurrentDeadOutcomeHashes(uri);
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UnreachableOutcome) continue;
            var (line, column) = LspPositionConverter.ToTrulic(
                (int)diagnostic.Range.Start.Line, (int)diagnostic.Range.Start.Character);
            if (coordinator.DeadOutcomeFindingAt(uri, line, column, diagnostic.Message) is not var (report, finding))
                continue;
            var named = module.Declarations.OfType<FunctionDecl>()
                .Where(f => string.Equals(f.Name, finding.Function.Name, StringComparison.Ordinal))
                .Take(2)
                .ToList();
            var function = named.Count == 1 ? named[0] : null;
            if (function is null || Trulic.Verification.DeadOutcomeRule.Fingerprint(function) != report.FunctionFingerprint)
                continue;
            if (currentHash(report.TargetFunction) != report.LogicHash)
                continue;
            var current = finding with { Function = function };
            if (Trulic.Verification.DeadOutcomeRemoval.Plan(source, current) is not { } removal) continue;
            var output = Trulic.Verification.DeadOutcomeRemoval.Apply(source, removal);
            var others = TrulicLanguageServer.CollectWorkspaceModules(_workspace)
                .Select(m => m.Module)
                .Where(m => !ReferenceEquals(m, module))
                .ToList();
            if (!Trulic.Verification.DeadOutcomeRemoval.KeepsAnalysis(source, output, others, _workspace.ProjectConfig))
                continue;
            var (startLine, startCharacter) = LspPositionConverter.ToLsp(removal.Start.Line, removal.Start.Column);
            var (endLine, endCharacter) = LspPositionConverter.ToLsp(removal.End.Line, removal.End.Column);
            var what = System.Text.RegularExpressions.Regex.Match(diagnostic.Message, @"^[^:]+: (.+?) is unreachable");
            var title = what.Success ? $"Remove {what.Groups[1].Value}" : "Remove the dead outcome";
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = title,
                Kind = CodeActionKind.QuickFix,
                IsPreferred = true,
                Diagnostics = new Container<LspDiagnostic>(diagnostic),
                Edit = new WorkspaceEdit
                {
                    Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                    {
                        [DocumentUri.From(uri)] =
                        [
                            new TextEdit
                            {
                                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                                    startLine, startCharacter, endLine, endCharacter),
                                NewText = removal.Text,
                            },
                        ],
                    },
                },
            });
        }
    }

    private IEnumerable<CommandOrCodeAction> ValueNameActions(
        string uri, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.PascalCaseValueName) continue;
            var (line, column) = LspPositionConverter.ToTrulic(
                (int)diagnostic.Range.Start.Line, (int)diagnostic.Range.Start.Character);
            if (Refactoring.ValueNameFix.At(_workspace, uri, line, column) is not { } fix) continue;
            var changes = fix.Outcome.Edits!
                .GroupBy(e => e.Uri)
                .ToDictionary(
                    group => DocumentUri.From(group.Key),
                    group => (IEnumerable<TextEdit>)group.Select(e =>
                    {
                        var (startLine, startChar) = LspPositionConverter.ToLsp(e.Line, e.Column);
                        return new TextEdit
                        {
                            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                                startLine, startChar, startLine, startChar + e.Length),
                            NewText = e.NewText,
                        };
                    }).ToList());
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = fix.Title,
                Kind = CodeActionKind.QuickFix,
                IsPreferred = true,
                Diagnostics = new Container<LspDiagnostic>(diagnostic),
                Edit = new WorkspaceEdit { Changes = changes },
            });
        }
    }

    private IEnumerable<CommandOrCodeAction> SuggestedRowActions(
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null || !Trulic.Verification.RowSuggestion.Inserts(_workspace.ProjectConfig))
            yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var version = _workspace.GetDocumentVersion(uri);
        // Hashed once per request, as the dead-outcome fix does (N26).
        var currentHash = CurrentDeadOutcomeHashes(uri);
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.UntakenOutcome) continue;
            if (Handlers.DiagnosticsPublisher.SuggestedRowOf(diagnostic) is not var (name, row, hash)
                || hash is null
                || currentHash(name.StartsWith("check:", StringComparison.Ordinal)
                    ? Trulic.Compiler.Analysis.CheckOwners.CheckTarget(module.Name, name[6..])
                    : $"{module.Name}.{name}") != hash)
                continue;
            if (PlanSuggestedRowEdit(source, module, name, row, _workspace.ProjectConfig?.Formatting) is not { } textEdit)
                continue;
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = $"Add verify row `{row}` to {Trulic.Compiler.Analysis.CheckOwners.DeclarationTarget(name)}",
                Kind = CodeActionKind.QuickFix,
                IsPreferred = true,
                Diagnostics = new Container<LspDiagnostic>(diagnostic),
                Edit = new WorkspaceEdit
                {
                    DocumentChanges = new Container<WorkspaceEditDocumentChange>(new WorkspaceEditDocumentChange(new TextDocumentEdit
                    {
                        TextDocument = new OptionalVersionedTextDocumentIdentifier
                        {
                            Uri = DocumentUri.From(uri),
                            Version = version,
                        },
                        Edits = new TextEditContainer(textEdit),
                    })),
                },
            });
            // One per response (review N23): each is planned on this text.
            yield break;
        }
    }

    private static TextEdit? PlanSuggestedRowEdit(string source, ModuleDecl module, string name, string row,
        Trulic.Compiler.Formatting.FormattingOptions? formatting)
    {
        if (Trulic.Verification.RowSuggestion.PlanOne(source, module, name, [row], formatting)
            is not var (planned, insertion, formatted))
            return null;
        if (!formatted)
        {
            var (line, character) = LspPositionConverter.ToLsp(insertion.At.Line, insertion.At.Column);
            return new TextEdit
            {
                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(line, character, line, character),
                NewText = insertion.Text.ReplaceLineEndings(Formatter.DetectNewline(source)),
            };
        }

        static AstNode Owner(ModuleDecl m, string n) => m.Declarations.Single(declaration => declaration switch {
            FunctionDecl function => function.Name == n,
            TypeAliasDecl alias => "check:" + alias.Name == n,
            _ => false,
        });
        static IReadOnlyList<VerifyBlock> Blocks(AstNode owner) => owner switch {
            FunctionDecl function => function.VerifyBlocks,
            TypeAliasDecl alias => alias.VerifyBlocks,
            _ => [],
        };
        var originalOwner = Owner(module, name);
        var originalBlock = Blocks(originalOwner) is { Count: > 0 } blocks ? blocks[0] : null;
        var updated = Trulic.Verification.RowSuggestion.Apply(planned, insertion);
        var parsed = Trulic.Compiler.Syntax.TrulicParser.TryParse(updated).Module!;
        var updatedBlock = Blocks(Owner(parsed, name))[0];
        var lines = updated.Split('\n').Skip(updatedBlock.Location.Line - 1)
            .Take(updatedBlock.End!.Line - updatedBlock.Location.Line + 1).ToArray();
        lines[^1] = lines[^1][..(updatedBlock.End.Column - 1)];
        lines[0] = lines[0][(updatedBlock.Location.Column - 1)..];
        var start = originalBlock?.Location
            ?? (originalOwner is FunctionDecl function ? function.Body!.Location : ((TypeAliasDecl)originalOwner).Checks[^1].End!);
        var end = originalBlock?.End ?? start;
        return new TextEdit
        {
            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                start.Line - 1, start.Column - 1, end.Line - 1, end.Column - 1),
            NewText = ((originalBlock is null && originalOwner is TypeAliasDecl ? "\n" : "")
                + string.Join("\n", lines) + (originalBlock is null ? "\n" : ""))
                .ReplaceLineEndings(Formatter.DetectNewline(source)),
        };
    }

    private IEnumerable<CommandOrCodeAction> AddVerifyRowActions(
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        if (diagnostics is null) yield break;
        var source = _workspace.GetDocumentContent(uri);
        if (source is null) yield break;
        var placed = MutationStatus.Survivors(_workspace, uri);
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code?.String != DiagnosticCodes.IndistinguishableMutationVariant) continue;
            var match = placed.FirstOrDefault(p =>
                p.Survivor.Row is not null
                && p.Diagnostic.Location.Line - 1 == diagnostic.Range.Start.Line
                && p.Diagnostic.Location.Column - 1 == diagnostic.Range.Start.Character
                && string.Equals(p.Diagnostic.Message, diagnostic.Message, StringComparison.Ordinal));
            if (match is null) continue;
            var row = match.Survivor.Row!;
            var function = match.SubjectKind == MutationSubjectKind.Function
                ? module.Declarations.OfType<FunctionDecl>()
                    .FirstOrDefault(f => string.Equals(module.Name + "." + f.Name, match.Target, StringComparison.Ordinal))
                : null;
            var alias = match.SubjectKind == MutationSubjectKind.TypeAlias
                ? module.Declarations.OfType<TypeAliasDecl>()
                    .FirstOrDefault(a => string.Equals(module.Name + "." + a.Name, match.Target, StringComparison.Ordinal))
                : null;
            if (function is null && alias is null) continue;
            TextEdit textEdit;
            string ownerName;
            if (function is not null)
            {
                if (VerifyRowInsertion.For(source, _workspace.GetTokens(uri), function, row) is not { } edit) continue;
                textEdit = new TextEdit
                {
                    Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                        edit.StartLine, edit.StartCharacter, edit.EndLine, edit.EndCharacter),
                    NewText = edit.Text,
                };
                ownerName = function.Name;
            }
            else
            {
                ownerName = alias!.Name;
                if (PlanSuggestedRowEdit(source, module, "check:" + ownerName, row,
                    _workspace.ProjectConfig?.Formatting) is not { } aliasEdit) continue;
                textEdit = aliasEdit;
            }
            yield return new CommandOrCodeAction(new CodeAction
            {
                Title = $"Add verify row `{row}` to {ownerName}",
                Kind = CodeActionKind.QuickFix,
                Diagnostics = new Container<LspDiagnostic>(diagnostic),
                Edit = new WorkspaceEdit
                {
                    Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                    {
                        [DocumentUri.From(uri)] =
                        [
                            textEdit,
                        ],
                    },
                },
            });
        }
    }
}

[ExcludeFromCodeCoverage(Justification = "LSP framework glue; the workspace reload behavior is tested directly.")]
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
                }),
        };

    public override async Task<Unit> Handle(DidChangeWatchedFilesParams request, CancellationToken cancellationToken)
    {
        var coordinator = _coordinator();
        var configChanged = false;
        var resultsChanged = false;
        var trulicChangedCount = 0;
        var hostChanged = false;
        string? lastChangedTrulicUri = null;
        HashSet<string>? boundImplFiles = null;
        var pathComparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        foreach (var change in request.Changes)
        {
            var path = TrulicWorkspace.UriToPath(change.Uri.ToString());
            if (path is null)
                continue;

            var canonicalUri = TrulicWorkspace.PathToUri(path);

            if (string.Equals(Path.GetFileName(path), TrulicProjectConfigLoader.FileName, StringComparison.Ordinal))
            {
                TrulicLanguageServer.PublishConfigDiagnostics(
                    _server, canonicalUri, Array.Empty<Trulic.Compiler.Diagnostics.Diagnostic>());
                configChanged = true;
                continue;
            }

            if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                boundImplFiles ??= ResolveBoundHostImplFiles(_workspace, pathComparison);
                if (boundImplFiles.Contains(Path.GetFullPath(path)))
                    hostChanged = true;
                continue;
            }

            if (_workspace.RootPath is { } root
                && string.Equals(
                    Path.GetFullPath(path),
                    Path.GetFullPath(Path.Combine(root, Trulic.Verification.Mutation.MutationResults.RelativePath)),
                    StringComparison.Ordinal))
            {
                resultsChanged = true;
                continue;
            }

            if (_workspace.RootPath is { } progressRoot
                && string.Equals(
                    Path.GetFullPath(path),
                    Path.GetFullPath(Path.Combine(progressRoot, Trulic.Verification.Mutation.MutationProgressFile.RelativePath)),
                    StringComparison.Ordinal))
            {
                _progressMonitor()?.Refresh();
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
            TrulicLanguageServer.ReloadProjectConfig(
                _workspace, _workspace.WorkspaceFolder ?? _workspace.RootPath,
                (uri, diags) => TrulicLanguageServer.PublishConfigDiagnostics(_server, uri, diags));

            if (coordinator is not null)
            {
                var after = _workspace.GetAllDocumentUris();
                foreach (var uri in before.Except(after, StringComparer.Ordinal))
                    await coordinator.InvalidateFileAsync(uri).ConfigureAwait(false);
                foreach (var uri in after.Except(before, StringComparer.Ordinal))
                    await TrulicLanguageServer.SyncCoordinatorWithDiskChangeAsync(
                        _workspace, coordinator, uri, FileChangeType.Created).ConfigureAwait(false);
                await coordinator.ReverifyAllAsync(cancellationToken).ConfigureAwait(false);
            }
            // The reload can move the root, and with it the progress snapshot.
            _progressMonitor()?.Refresh();
            _liveMutation()?.OnWorkspaceChanged(_workspace, checkHostStamps: true);
        }
        else if (trulicChangedCount > 0 || hostChanged)
        {
            _liveMutation()?.OnWorkspaceChanged(
                _workspace,
                editedUri: trulicChangedCount == 1 ? lastChangedTrulicUri : null,
                checkHostStamps: hostChanged);
        }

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

    private static HashSet<string> ResolveBoundHostImplFiles(TrulicWorkspace workspace, StringComparison comparison)
    {
        var comparer = comparison == StringComparison.OrdinalIgnoreCase
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var snapshot = workspace.CaptureAnalysisSnapshot();
        var bound = Trulic.Verification.Mutation.LiveMutationPlanner.BoundImplFilesOf(
            snapshot.AnalyzedModules, snapshot.ModuleUris);
        return new HashSet<string>(bound, comparer);
    }
}
