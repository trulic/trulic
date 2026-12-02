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

/// <summary>
/// Bootstraps the Trulic LSP server with all handlers and capabilities.
/// </summary>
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

        // The loader diagnostics for the workspace's trulic.json, captured at
        // initialize and surfaced once the client is ready (#479). Publishing
        // diagnostics from OnInitialize races the initialize response, so it's
        // deferred to OnStarted.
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
                    // workspace/codeLens/refresh is a server-initiated request the
                    // LSP spec gates on the optional client capability. Sending it
                    // to a client that didn't advertise refreshSupport can surface
                    // as a MethodNotFound error rather than being ignored, so record
                    // support here and only send when present.
                    var codeLens = request.Capabilities?.Workspace?.CodeLens;
                    capabilities.CodeLensRefreshSupported =
                        codeLens is { IsSupported: true } cl && cl.Value?.RefreshSupport == true;

                    // workspaceEdit.resourceOperations gates file renames: a module
                    // rename only includes the .trulic file rename when the client
                    // can apply resource operations.
                    var workspaceEditCapability = request.Capabilities?.Workspace?.WorkspaceEdit;
                    var resourceOperations =
                        workspaceEditCapability is { IsSupported: true } we ? we.Value?.ResourceOperations : null;
                    capabilities.FileRenameSupported =
                        resourceOperations?.Contains(ResourceOperationKind.Rename) == true;
                    capabilities.FileCreateSupported =
                        resourceOperations?.Contains(ResourceOperationKind.Create) == true;

                    // Modern clients may send only rootUri / workspaceFolders and
                    // leave the deprecated rootPath unset; resolve from all three
                    // so VS Code still picks up verify.maxParallelSmt and shares
                    // the proof cache under <root>/.trulic/proof-cache.
                    // The system is the root trulic.json's folder, found by the
                    // CLI's walk up from the open folder (#922); with none, the
                    // open folder and the default settings.
                    var workspaceFolder = ResolveWorkspaceRoot(request);
                    var rootPath = ResolveSystemRoot(workspaceFolder);
                    workspace.WorkspaceFolder = workspaceFolder;
                    // Feed trulic.json into workspace analysis (#306) so
                    // config-dependent diagnostics (namespace_prefix collisions,
                    // TRULIC2045) appear in the editor, not just in CI. Set
                    // before InitializeRoot so the disk documents loaded below
                    // are analyzed with the config in a single pass. Reuse the
                    // CLI's loader (#520) and keep its diagnostics to surface once
                    // the client is ready (#479).
                    var projectConfig = TryLoadProjectConfig(rootPath, out initialConfigUri, out initialConfigDiagnostics);
                    workspace.ProjectConfig = projectConfig;

                    // Load every source of the system as a disk document so
                    // workspace-wide operations (references, rename, move) see files
                    // the user never opened in the editor. The scan's own errors
                    // join the loader's on the config file.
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
                        // When verification results for a file change, re-publish
                        // the file's diagnostics merging the parse diagnostics with
                        // the verification failures so they reach the Problems panel.
                        onResultsChanged: uri =>
                            PublishMergedDiagnostics(server, workspace, created, uri, capabilities.CodeLensRefreshSupported),
                        // Share the CLI's proof cache (ADR-0002, Cache) under
                        // <root>/.trulic/proof-cache of the system root, where the
                        // CLI keeps it, so live discharges hit it.
                        cacheRoot: string.IsNullOrEmpty(rootPath) ? null : rootPath,
                        collectProofEvidence: projectConfig?.Verify?.CollectProofEvidence ?? false,
                        // The workspace's current trulic.json, so a reload's
                        // overrides reach the next run (#1276).
                        configuredSeverities: () => workspace.ProjectConfig);
                    coordinator = created;

                    // Seed the coordinator with every parsed module the workspace
                    // loaded above — not just editor-opened files (#506). Without
                    // this, live discharges for a file that imports an unopened
                    // module run against a module set missing the import, so
                    // cross-module verify/proof entries get wrong live states
                    // while the same source passes `trulic compile`.
                    created.Initialize(CollectWorkspaceModules(workspace));

                    var createdMutation = new LiveMutationCoordinator(new LiveMutationExecutor(created));
                    createdMutation.Initialize(workspace);
                    liveMutation = createdMutation;

                    server.Window.LogInfo("Trulic Language Server initialized");
                    return Task.CompletedTask;
                })
                .OnStarted((languageServer, token) =>
                {
                    // Surface the initial trulic.json loader diagnostics now that
                    // the client is ready to receive publishDiagnostics (#479).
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

        // The server normally runs until the client sends shutdown/exit over
        // stdio; WaitAsync also lets a host cancellation (e.g. Ctrl-C) unblock
        // it. WaitAsync abandons the underlying task on cancel, which is fine —
        // the process is exiting.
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

    /// <summary>
    /// Best-effort discovery of <c>trulic.json</c> from the LSP root. The
    /// config feeds both the live-verification scheduler
    /// (<c>verify.maxParallelSmt</c>) and workspace semantic analysis
    /// (<c>namespace_prefix</c>, #306). Failures are swallowed — everything
    /// falls back to defaults when the file is missing or malformed.
    /// </summary>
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
            // Missing or malformed trulic.json — fall back to defaults.
            // Anything else is an unexpected defect and propagates.
            return null;
        }
    }

    /// <summary>
    /// Publish the <c>trulic.json</c> loader's own diagnostics on the config
    /// file's URI (#479), so a malformed config shows in the editor's Problems
    /// panel exactly as the CLI reports it. An empty list clears the file's
    /// previously-published diagnostics.
    /// </summary>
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

    /// <summary>
    /// Every parsed module currently tracked by the workspace, paired with its
    /// URI — the seed the live-verification coordinator opens with (#506). Disk
    /// documents loaded by <see cref="TrulicWorkspace.InitializeRoot"/> are
    /// included, so a module imported by an open file but never opened itself
    /// still reaches the driver. Unparsable documents are skipped.
    /// </summary>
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

    /// <summary>
    /// Keeps the live-verification coordinator's module mirror in step with an
    /// out-of-editor <c>.trulic</c> change the workspace already applied (#506).
    /// Editor-open files are driven by didOpen/didChange, so those are left
    /// alone; only disk-backed changes are mirrored here.
    /// </summary>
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
                    // The changed file no longer parses: drop its stale module
                    // from the mirror so discharges stop running against it.
                    await coordinator.InvalidateFileAsync(canonicalUri).ConfigureAwait(false);
                break;

            case FileChangeType.Deleted:
                await coordinator.InvalidateFileAsync(canonicalUri).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>
    /// (Re)load <c>trulic.json</c> for the open folder and apply it, surfacing
    /// the loader's own diagnostics through <paramref name="publishConfigDiagnostics"/>
    /// (#479). The LSP loaded config once at initialize and never reloaded, and
    /// discarded loader diagnostics, so a malformed <c>trulic.json</c> produced
    /// zero editor feedback while the CLI errored. This walks up from
    /// <paramref name="workspaceFolder"/> again (reusing the CLI's loader), sets
    /// <see cref="TrulicWorkspace.ProjectConfig"/> — which re-analyzes loaded
    /// documents — rescans the system's sources (#922), and publishes the
    /// loader and scan diagnostics on the config file's URI. Returns the config
    /// file path, or null when none is found.
    /// </summary>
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
            // No file: fall back to the open folder and the defaults. Any config
            // file that used to exist was cleared by the caller publishing an
            // empty set on its URI.
            workspace.ProjectConfig = null;
            workspace.InitializeRoot(workspaceFolder);
            return null;
        }

        var (config, diagnostics) = TrulicProjectConfigLoader.Load(configPath);
        // Even a malformed file yields TrulicProjectConfig.Empty (never null), so
        // the workspace analyzes with defaults while the loader errors surface.
        workspace.ProjectConfig = config;
        // A new exclude list or root changes which files are sources.
        var scanDiagnostics = workspace.InitializeRoot(
            Path.GetDirectoryName(configPath)!, config.Exclude, configPath);
        publishConfigDiagnostics(TrulicWorkspace.PathToUri(configPath), [.. diagnostics, .. scanDiagnostics]);
        return configPath;
    }

    /// <summary>
    /// The system root for an open folder: the folder of the first
    /// <c>trulic.json</c> at or above it (the CLI's walk, stopping at a
    /// <c>.git</c> directory), or the folder itself when there is none.
    /// </summary>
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

    /// <summary>
    /// Resolve the workspace root, preferring the deprecated <c>rootPath</c>
    /// when present, then <c>rootUri</c>, then the first file-scheme workspace
    /// folder. rootUri-only clients (e.g. VS Code) would otherwise lose
    /// <c>verify.maxParallelSmt</c> and proof-cache sharing. Returns null only
    /// when none resolves to a local filesystem path.
    /// </summary>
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

    /// <summary>
    /// Publish the diagnostics for one document, merging the workspace's
    /// parse / semantic diagnostics with the verification failures the
    /// coordinator has resolved for that file (projected via
    /// <see cref="VerifyDiagnosticsConverter"/>). This is the single path
    /// that reaches <c>textDocument/publishDiagnostics</c>, so a failing
    /// verify row or forall claim surfaces in the Problems panel with the
    /// same TRULIC3xxx codes <c>trulic compile</c> emits.
    /// </summary>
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

        // CodeLens values are client-pulled, so a verify/proof transition from
        // running… to verified/failed won't update the lens title on its own.
        // Ask the client to re-request CodeLens (LSP 3.17 workspace/codeLens/refresh)
        // whenever results land — but only when the client advertised
        // codeLens.refreshSupport, since the spec gates this server-initiated
        // request on that capability (clients without it may answer MethodNotFound).
        if (codeLensRefreshSupported)
            server.Workspace.SendCodeLensRefresh(new CodeLensRefreshParams());
    }

    /// <summary>
    /// Build the merged, de-duped diagnostic set for one document: the
    /// workspace's parse / semantic diagnostics plus everything the live
    /// verification coordinator owns — verify-result projections
    /// (<see cref="VerifyDiagnosticsConverter"/>), the post-execution
    /// TRULIC3005 outcome obligation, and tool-internal discharge failures
    /// (TRULIC0001 / TRULIC8xxx). Pure (no LSP facade) so the edit→publish wire
    /// can be asserted directly in a test rather than only the converter in
    /// isolation.
    /// <para>Every channel's diagnostics pass the project's <c>trulic.json</c>
    /// <c>diagnostics</c> overrides before conversion, through the loader
    /// <c>trulic compile</c> applies them with: a silenced code is not
    /// published and a lowered one is published at its configured severity.</para>
    /// </summary>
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
            // Post-execution diagnostics (TRULIC3005, the untaken outcomes)
            // that the workspace's static analysis doesn't produce. The
            // resolution closure is the WORKSPACE's parsed file set, not the
            // coordinator's open-document mirror: the mirror drops a file on
            // didClose, so closing the tab of an imported file would silently
            // clear this file's TRULIC3005 while `trulic compile` still
            // reports it — the workspace keeps the disk-backed parse and is
            // the truth about what the import closure contains.
            // Passed as a factory: this is the per-publish path, and the
            // coordinator returns without a closure for any file it does not
            // track or has no results for, which is most of them.
            lspDiags.AddRange(DiagnosticsPublisher.ConvertDiagnostics(Configured(
                coordinator.ExtraDiagnosticsForFile(
                    uri,
                    () => CollectWorkspaceModules(workspace).Select(m => m.Module).ToList()))));
            // Tool-internal diagnostics from the discharge (generated-C#
            // compile failures TRULIC0001, encoder failures TRULIC8xxx) that
            // no other channel publishes.
            lspDiags.AddRange(DiagnosticsPublisher.ConvertDiagnostics(Configured(
                coordinator.RunDiagnosticsForFile(uri))));
            // Dead outcomes (TRULIC3022, #1276), as the file's DeadOutcomes
            // entries last found them on the proof lane, greyed over the
            // whole dead code at the configured severity. A code set to
            // "none" is silenced here as everywhere: nothing is published.
            var deadOutcomes = new List<(CompilerDiagnostic, Trulic.Compiler.Ast.SourceLocation?)>();
            foreach (var finding in coordinator.DeadOutcomeFindingsForFile(uri))
                if (Configured([finding.Diagnostic]) is [var configured])
                    deadOutcomes.Add((configured, finding.End));
            lspDiags.AddRange(DiagnosticsPublisher.ConvertDeadOutcomes(deadOutcomes));
        }

        // A written type the compiler would infer is greyed, with no code:
        // the annotation stays legal (#1241, D10). Open documents only, since
        // each annotation costs one more typing of its module.
        if (workspace.IsOpenDocument(uri))
            lspDiags.AddRange(DiagnosticsPublisher.ConvertRedundantAnnotations(
                InferredTypeProvider.RedundantAnnotations(workspace, uri)));

        // The survivors the last `trulic compile` reported (#922): live editor
        // mutation never emits TRULIC3017, so Problems shows only the build's
        // own survivors.
        lspDiags.AddRange(DiagnosticsPublisher.ConvertDiagnostics(Configured(
            [.. MutationStatus.Survivors(workspace, uri).Select(p => p.Diagnostic)])));

        // De-dupe: the same code/range/message can arrive from more than one
        // channel (e.g. a parse error the workspace and a driver run both saw).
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

/// <summary>
/// Mutable holder for client capabilities the server needs after the
/// initialize handshake. Populated once in <c>OnInitialize</c> and read by
/// the diagnostics-publish path; registered as a DI singleton so handlers
/// share the same instance.
/// </summary>
internal sealed class LspCapabilityState
{
    /// <summary>
    /// Whether the client advertised <c>workspace.codeLens.refreshSupport</c>,
    /// gating server-initiated <c>workspace/codeLens/refresh</c> requests.
    /// </summary>
    public bool CodeLensRefreshSupported { get; set; }

    /// <summary>
    /// Whether the client advertised <c>workspaceEdit.resourceOperations</c>
    /// with rename support, so module renames can also rename the .trulic file.
    /// </summary>
    public bool FileRenameSupported { get; set; }

    /// <summary>
    /// Whether the client advertised <c>workspaceEdit.resourceOperations</c>
    /// with create support, so moves can create new module files.
    /// </summary>
    public bool FileCreateSupported { get; set; }
}

/// <summary>
/// Adapter that turns <see cref="ILiveDecorationPublisher.Publish"/>
/// into an OmniSharp <c>SendNotification</c> for the
/// <c>trulic/liveDecorations</c> method.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "LSP framework glue exercised via the VS Code extension smoke test.")]
internal sealed class LanguageServerLiveDecorationPublisher : ILiveDecorationPublisher
{
    private readonly ILanguageServerFacade _server;

    public LanguageServerLiveDecorationPublisher(ILanguageServerFacade server) => _server = server;

    public void Publish(LiveDecorationsParams payload) =>
        _server.SendNotification(LiveDecorationsMethod.Name, payload);
}

// -----------------------------------------------------------------------
// LSP handler wrappers that delegate to the pure logic classes
// -----------------------------------------------------------------------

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
                // Initial verification runs fire-and-forget; log faults instead
                // of discarding the task so an unexpected failure is traceable.
                LogFaults(coordinator.OnDocumentChangedAsync(uri, module, token), "initial verification");
            else
                // Opened text that doesn't parse: invalidate any stale results
                // kept from a prior session/close so they don't linger in the
                // Problems panel for obligations that no longer exist. Mirrors
                // the didChange invalid-parse path.
                LogFaults(coordinator.InvalidateFileAsync(uri), "invalidate-on-open");
        }
        return Unit.Task;
    }

    // Observe a fire-and-forget coordinator task: a faulted initial verification
    // would otherwise be swallowed by the discard, leaving no trace to debug.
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
            // Defend against a Schedule→Cancel→fire race where the callback
            // enters after the CTS was cancelled but before the dictionary
            // swap observed it.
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
                // Edit no longer parses: drop stale verify state/decorations and
                // the last-valid module so they don't linger on (or keep
                // influencing live results from) the now-invalid document.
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
        // After a save the on-disk content matches the editor content, so
        // refresh the disk snapshot (used when the document is later closed).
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
                    // Pass the module-qualified FQN so the client matches
                    // obligations to this exact target, not by bare-name prefix.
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
            // Refusals never partial-apply: surface the TRULIC code + message as
            // a request error so the client shows why nothing changed.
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
                        // Stale-document safety: the client refuses to apply edits
                        // against a version it no longer has
                        Version = outcome.DocumentVersions.TryGetValue(group.Key, out var version) ? version : null,
                    },
                    Edits = new TextEditContainer(edits),
                });
            })
            .ToList();

        // Module renames also rename the .trulic file to the new last segment,
        // but only when the client can apply resource operations. Without the
        // capability the text edits still apply and the user is told why the
        // file kept its old name.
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

        // Record the applied rename in the cumulative manifest so external
        // tooling (cross-language migration) can replay it.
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

/// <summary>
/// workspace/executeCommand handler for the refactoring suite:
/// <list type="bullet">
/// <item><c>trulic.move</c> [sourceUri, line, character, targetModuleName, newModuleUri?]</item>
/// <item><c>trulic.extractType</c> [uri, line, character, newTypeName]</item>
/// <item><c>trulic.extractFunction</c> [uri, startLine, startCharacter, endLine, endCharacter, newFunctionName]</item>
/// </list>
/// Positions use LSP convention (0-based). Resulting edits are applied via
/// workspace/applyEdit; refusals surface as window log errors with their
/// TRULIC code.
/// </summary>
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

    /// <summary>
    /// Applies the <c>if</c>-reject → <c>check</c> rewrite (#209) for the single
    /// guard on the given line. Args: <c>[uri, lspGuardLine]</c>. The rewriter
    /// emits scoped edits (#335) — a deletion over the guard span and an insertion
    /// of the <c>check</c> at the header — so untouched code keeps its formatting;
    /// only an irregular layout falls back to a whole-document replacement. A
    /// comment-drop refusal or parse error is logged and nothing applied.
    /// </summary>
    private async Task HandleConvertToPreconditionAsync(ExecuteCommandParams request, CancellationToken cancellationToken)
    {
        var args = request.Arguments;
        if (args is null || args.Count < 2)
            return;

        var uri = args[0]?.ToString() ?? "";
        var (guardLine, _) = LspPositionConverter.ToTrulic(args[1]?.ToObject<int>() ?? 0, 0);

        var source = _workspace.GetDocumentContent(uri);
        if (source is null)
            return;

        var options = _workspace.ProjectConfig?.Formatting ?? Trulic.Compiler.Formatting.FormattingOptions.Default;
        var plan = Trulic.Compiler.Analysis.IfRejectRewriter.PlanEdits(source, options, onlyGuardLine: guardLine,
            scopeModules: TrulicLanguageServer.CollectWorkspaceModules(_workspace).Select(m => m.Module).ToList());

        if (plan.Edits is null)
        {
            var reason = plan.Diagnostics.Count > 0 ? plan.Diagnostics[0].Message : "rewrite failed";
            _server.Window.LogError($"Convert to precondition check: {reason}");
            return;
        }

        if (!plan.Changed)
            return;

        // A guard-span deletion ends one line past the guard; if that guard were the
        // last line, the end would point past the document. Clamp every minimal-path
        // position to the real document bounds so no client rejects the edit.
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

    /// <summary>Converts a 1-based Trulic (line, column) to a 0-based LSP position.</summary>
    private static Position ToLspPosition(int line, int column)
    {
        var (lspLine, lspChar) = LspPositionConverter.ToLsp(line, column);
        return new Position(lspLine, lspChar);
    }

    /// <summary>
    /// Converts a 1-based Trulic (line, column) to an LSP position, clamping past
    /// the document end to the very end (a guard-span deletion ends one line past
    /// the guard, which would be out of bounds for a last-line guard).
    /// </summary>
    private static Position ClampToDocument(int line, int column, string[] docLines, int lineCount)
    {
        if (line > lineCount)
            return new Position(lineCount - 1, docLines[lineCount - 1].Length);
        return ToLspPosition(line, column);
    }

    /// <summary>An LSP range spanning the entire document text.</summary>
    internal static OmniSharp.Extensions.LanguageServer.Protocol.Models.Range WholeDocumentRange(string source)
    {
        // Normalize line endings before splitting so a CRLF (or lone-CR) document
        // doesn't leave a stray '\r' on the final line — that would inflate the end
        // character and push the Position out of bounds, failing ApplyWorkspaceEdit.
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

        // Creating a new module file needs client-side create-file support
        // (distinct from rename support: a client may advertise one but not the other)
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

/// <summary>
/// textDocument/codeAction handler: offers the Extract Type, Extract Function,
/// and Move refactors. Each action invokes a client-side command
/// (trulic.*.prompt) that asks for the new name / target module and then calls
/// the corresponding server executeCommand.
/// </summary>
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

        // Convert to precondition check: the range starts on an auto-applicable
        // `if`-reject guard (#209). One quick-fix per matching guard line.
        var convertibleGuard = Trulic.Compiler.Analysis.IfRejectPreconditionAnalyzer.Collect(module, TrulicLanguageServer.CollectWorkspaceModules(_workspace).Select(m => m.Module).ToList())
            .FirstOrDefault(f => f.Rewrite is not null && f.Rewrite.Guard.Location.Line == startLine);
        if (convertibleGuard is not null)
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

    /// <summary>
    /// "Add import": the quick fix on an undefined name that one other module
    /// declares (#1365), whose data carries the module. It makes the edit
    /// <c>trulic compile fix</c> makes, by the same
    /// <see cref="MissingImportRewriter.Plan"/>: the name joins a selective
    /// import of that module, or a new import line follows the module's
    /// imports. One action per name covers every use the request carries.
    /// </summary>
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
    /// <summary>
    /// The quick fix on TRULIC2029 (#744): a fact group that leaves a variant
    /// untaken in some state gets <c>Variant: _ =&gt; unchanged</c> as its last
    /// member, which takes the fact in every state its arrows leave open and
    /// changes nothing there. It never writes code the next analysis
    /// refuses: it is not offered where the variant is named like a command
    /// of the block (TRULIC2003), nor where the group's closing brace shares a
    /// line with a fact. It is a quick fix only, not a <c>compile fix</c>
    /// rewrite: whether a fact changes nothing in a state is the author's
    /// decision, and <c>compile fix</c> applies its rewrites without asking.
    /// </summary>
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
            // A type case (#1241, D8) is a member named by its type, no
            // variant the union's name qualifies.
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

    /// <summary>
    /// The two quick fixes on an unproven landing, TRULIC3020 (#751): declare
    /// the rejection with a witness row from Z3's counterexample, and handle
    /// it with <c>match Alias(value)</c> (<see cref="LandingQuickFixes"/>).
    /// The rejection is declared on the function whose body holds the
    /// landing, and only where the gate lists that remedy: a landing in a
    /// lambda, which does not raise through the clause, gets none.
    /// </summary>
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

    /// <summary>Whether a node of <paramref name="root"/>'s tree starts at
    /// (<paramref name="line"/>, <paramref name="column"/>): the landing the
    /// diagnostic names lies inside that root.</summary>
    private static bool HoldsNodeAt(AstNode root, int line, int column)
    {
        if (root.Location.Line == line && root.Location.Column == column)
            return true;
        foreach (var child in Trulic.Compiler.Analysis.AstWalk.Children(root))
            if (HoldsNodeAt(child, line, column))
                return true;
        return false;
    }

    /// <summary>
    /// The DeadOutcomes entry hashes over the import-closure component of
    /// <paramref name="uri"/> as the workspace holds it now
    /// (<see cref="Trulic.Verification.IncrementalDriver.DeadOutcomeEntryHashes"/>),
    /// the component a live shard verifies it in, by target. The partition
    /// and the hash map are computed once, on the first target asked, so one
    /// code-action request pays them once whatever its findings (pass-9
    /// review N26).
    /// </summary>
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

    /// <summary>
    /// "Remove …": the quick fix on a dead outcome, TRULIC3022 (#1276). It
    /// removes what <c>trulic compile fix</c> removes, by the same
    /// <see cref="Trulic.Verification.DeadOutcomeRemoval.Plan"/>, from the
    /// finding the live run stored for the diagnostic. It is offered only while
    /// that finding is current and the document's function is the one Z3
    /// answered for, and only where the result analyses as cleanly as the
    /// document does, so a removal never breaks the system.
    /// </summary>
    private IEnumerable<CommandOrCodeAction> DeadOutcomeActions(
        string uri, ModuleDecl module, Container<LspDiagnostic>? diagnostics)
    {
        // A project that lowers TRULIC3022 keeps its dead outcomes, as
        // `trulic compile fix` does.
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
            // By name, as the rule names its function: a name declared twice
            // is neither one, as the rule leaves both out.
            var named = module.Declarations.OfType<FunctionDecl>()
                .Where(f => string.Equals(f.Name, finding.Function.Name, StringComparison.Ordinal))
                .Take(2)
                .ToList();
            var function = named.Count == 1 ? named[0] : null;
            if (function is null || Trulic.Verification.DeadOutcomeRule.Fingerprint(function) != report.FunctionFingerprint)
                continue;
            // The finding rests on more than the function: an alias check or a
            // callee in another file of its import closure may have changed in
            // the workspace since Z3 answered (Copilot r4439292398). The entry
            // hash over the closure as the workspace holds it now must be the
            // one the finding was asked with.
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

    /// <summary>
    /// "Rename to the value spelling": the quick fix on TRULIC2165 (#1241,
    /// D16). The edits are a rename of the local (<see cref="Refactoring.ValueNameFix"/>),
    /// so a name already in scope declines the fix rather than capturing it.
    /// </summary>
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

    /// <summary>
    /// "Add verify row": the quick fix on an untaken outcome, TRULIC3005,
    /// whose data carries a suggested row (#1276 Q2, review N7). It inserts what
    /// <c>trulic compile fix</c> inserts, by the same
    /// <see cref="Trulic.Verification.RowSuggestion.Plan"/>: Z3's inputs and
    /// <c>___</c>, the expected value the author states. It is offered only
    /// while the workspace's text has the hash the row was named under (the
    /// function's dead-outcome entry hash, which the diagnostic's data
    /// carries), as the dead-outcome fix checks its finding's: a request can
    /// carry a diagnostic published for older text (Copilot r4441051896). A block whose closing
    /// brace shares a line is planned on the formatted text, which
    /// <c>compile fix</c> writes too (review N16), so the edit replaces the
    /// lines from the first that formatting and the row change to the last
    /// (review N23). The edit is a document change at the version it was
    /// planned for, so a client refuses it after a keystroke, and a response
    /// offers one such fix: a second, planned on the same text, would not
    /// compose with the first. A project that lowers TRULIC3005 gets no row,
    /// as <c>trulic compile fix</c> adds none.
    /// </summary>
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

    /// <summary>
    /// "Add verify row": the quick fix on a survivor's TRULIC3017 that the
    /// last build reported with a row Z3 found (#922). The diagnostic is the
    /// one <see cref="MutationStatus.Survivors"/> publishes, so the fix is
    /// offered only while the function and its rows are as the build
    /// measured them, since a row read from older text can be wrong.
    /// </summary>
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

/// <summary>
/// workspace/didChangeWatchedFiles handler: keeps disk-loaded documents in sync
/// with external changes — files written by applied refactor edits (move into
/// unopened or new files), git operations, or any other out-of-editor change.
/// Without this, the symbol graph goes stale until the user opens the changed
/// files or restarts the server.
/// </summary>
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
                // Watch bound host C# impl files so live verification and live
                // mutation invalidate when a host implementation changes (#1463).
                new OmniSharp.Extensions.LanguageServer.Protocol.Models.FileSystemWatcher
                {
                    GlobPattern = new GlobPattern("**/*.cs"),
                    Kind = WatchKind.Create | WatchKind.Change | WatchKind.Delete,
                },
                // Watch trulic.json too, so the LSP reloads the project config on
                // change instead of only reading it once at initialize (#479).
                new OmniSharp.Extensions.LanguageServer.Protocol.Models.FileSystemWatcher
                {
                    GlobPattern = new GlobPattern("**/" + TrulicProjectConfigLoader.FileName),
                    Kind = WatchKind.Create | WatchKind.Change | WatchKind.Delete,
                },
                // A build that rewrites its mutation results changes the
                // TRULIC3017 survivors the open documents show (#922).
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

            // Normalize to the workspace's canonical URI form so watcher events
            // update the existing entry instead of adding a duplicate
            var canonicalUri = TrulicWorkspace.PathToUri(path);

            // trulic.json changes reload the project config rather than being
            // tracked as a document (#479).
            if (string.Equals(Path.GetFileName(path), TrulicProjectConfigLoader.FileName, StringComparison.Ordinal))
            {
                // Clear any diagnostics previously published for this exact file
                // (e.g. it was deleted, or its errors were just fixed); the reload
                // below re-publishes on the now-effective config's URI.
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
                    // A file the root excludes, or one in bin/ or obj/, is not
                    // part of the system (#922).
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

            // Keep the live-verification mirror in step with the disk change so
            // cross-module results stay correct without reopening files (#506).
            if (coordinator is not null)
                await TrulicLanguageServer.SyncCoordinatorWithDiskChangeAsync(
                    _workspace, coordinator, canonicalUri, change.Type).ConfigureAwait(false);
        }

        if (configChanged)
        {
            // Re-discover the effective config, apply it (re-analyzing loaded
            // documents), and surface the loader's diagnostics; then refresh
            // every open document so config-dependent diagnostics update without
            // a manual edit.
            var before = _workspace.GetAllDocumentUris();
            TrulicLanguageServer.ReloadProjectConfig(
                _workspace, _workspace.WorkspaceFolder ?? _workspace.RootPath,
                (uri, diags) => TrulicLanguageServer.PublishConfigDiagnostics(_server, uri, diags));

            // The reload rescans the root, so the live-verification mirror
            // follows the sources it added and dropped.
            if (coordinator is not null)
            {
                var after = _workspace.GetAllDocumentUris();
                foreach (var uri in before.Except(after, StringComparer.Ordinal))
                    await coordinator.InvalidateFileAsync(uri).ConfigureAwait(false);
                foreach (var uri in after.Except(before, StringComparer.Ordinal))
                    await TrulicLanguageServer.SyncCoordinatorWithDiskChangeAsync(
                        _workspace, coordinator, uri, FileChangeType.Created).ConfigureAwait(false);
                // The new overrides decide which errors stop a run (#1276),
                // so every entry runs again under them.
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
