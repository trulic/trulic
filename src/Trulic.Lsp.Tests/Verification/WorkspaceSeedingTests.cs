using System.Collections.Concurrent;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Verification;
using Trulic.Verification;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// Tests for the workspace → live-verification seam (#506): the coordinator's
/// module mirror must be seeded from every parsed workspace module at startup,
/// and kept in step with out-of-editor file changes — not populated only by
/// editor-opened documents.
/// </summary>
public class WorkspaceSeedingTests
{
    private sealed class RecordingPublisher : ILiveDecorationPublisher
    {
        public ConcurrentQueue<LiveDecorationsParams> Notifications { get; } = new();
        public void Publish(LiveDecorationsParams payload) => Notifications.Enqueue(payload);
    }

    private const string LibSource = """
        module Lib

        pure Double(n: Integer): Integer
        {
          return n * 2

          verify "double" { (2) == 4 }
        }
        """;

    private const string AppSource = """
        module App

        import Lib { Double }

        pure Quad(n: Integer): Integer
        {
          return Double(Double(n))

          verify "quad" { (2) == 8 }
        }
        """;

    [Fact]
    public void CollectWorkspaceModules_IncludesUnopenedDiskDocuments()
    {
        var workspace = new TrulicWorkspace();
        // lib is disk-backed (never opened in the editor); app is open.
        workspace.LoadDiskDocument("file:///lib.trulic", LibSource);
        workspace.OpenDocument("file:///app.trulic", AppSource);

        var modules = TrulicLanguageServer.CollectWorkspaceModules(workspace);

        Assert.Contains(modules, m => m.FilePath == "file:///lib.trulic" && m.Module.Name == "Lib");
        Assert.Contains(modules, m => m.FilePath == "file:///app.trulic" && m.Module.Name == "App");
    }

    [Fact]
    public void CollectWorkspaceModules_SkipsUnparsableDocuments()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///broken.trulic", "module ??? not valid");

        var modules = TrulicLanguageServer.CollectWorkspaceModules(workspace);

        Assert.DoesNotContain(modules, m => m.FilePath == "file:///broken.trulic");
    }

    [Fact]
    public async Task Seeding_LetsAnOpenFileVerifyAgainstAnUnopenedImport()
    {
        // The #506 failure scenario: app imports lib and calls into it, but the
        // user only ever opened app. Seeding the coordinator from the workspace
        // (which loaded lib from disk) makes the cross-module discharge resolve
        // the import instead of running against a module set missing lib.
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///lib.trulic", LibSource);
        workspace.OpenDocument("file:///app.trulic", AppSource);

        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        var app = workspace.GetDocumentSource("file:///app.trulic");
        Assert.NotNull(app);
        await coordinator.OnDocumentChangedAsync("file:///app.trulic", app);

        // app's cross-module verify resolves and passes.
        Assert.Contains(
            coordinator.States.SnapshotForFile("file:///app.trulic"),
            r => r.State == VerificationState.Verified);
    }

    [Fact]
    public async Task DiskChangeSync_SeedsANewlyCreatedImportIntoTheMirror()
    {
        // app is open and imports lib; lib is not yet in the workspace. A
        // watcher "created" event for lib must reach the coordinator so app can
        // resolve the import — mirroring the workspace-level file change (#506).
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///app.trulic", AppSource);
        workspace.LoadDiskDocument("file:///lib.trulic", LibSource);

        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        // Seed with only what existed at init would have missed a later-created
        // lib; drive the sync path explicitly.
        coordinator.Initialize(new[]
        {
            ("file:///app.trulic", workspace.GetDocumentSource("file:///app.trulic")!),
        });

        await TrulicLanguageServer.SyncCoordinatorWithDiskChangeAsync(
            workspace, coordinator, "file:///lib.trulic", FileChangeType.Created);

        var app = workspace.GetDocumentSource("file:///app.trulic")!;
        await coordinator.OnDocumentChangedAsync("file:///app.trulic", app);

        Assert.Contains(
            coordinator.States.SnapshotForFile("file:///app.trulic"),
            r => r.State == VerificationState.Verified);
    }

    [Fact]
    public async Task DiskChangeSync_IgnoresEditorOpenFiles()
    {
        // An open file is driven by didOpen/didChange; a watcher event for it
        // must not double-drive the coordinator.
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///app.trulic", AppSource);

        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize(TrulicLanguageServer.CollectWorkspaceModules(workspace));

        // Should be a no-op (open document) — no throw, no state change.
        await TrulicLanguageServer.SyncCoordinatorWithDiskChangeAsync(
            workspace, coordinator, "file:///app.trulic", FileChangeType.Changed);

        Assert.Empty(coordinator.States.SnapshotForFile("file:///app.trulic"));
    }
}
