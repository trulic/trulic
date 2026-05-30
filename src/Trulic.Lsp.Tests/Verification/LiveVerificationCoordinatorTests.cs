using System.Collections.Concurrent;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

public class LiveVerificationCoordinatorTests
{
    private sealed class RecordingPublisher : ILiveDecorationPublisher
    {
        public ConcurrentQueue<LiveDecorationsParams> Notifications { get; } = new();
        public void Publish(LiveDecorationsParams payload) => Notifications.Enqueue(payload);
    }

    [Fact]
    public async Task OnDocumentChangedAsync_PublishesNotification_ForChangedFile()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);
        var module = Parse("""
            module Coord.Basic

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        await coordinator.OnDocumentChangedAsync("coord.trulic", module);

        var notification = Assert.Single(publisher.Notifications);
        Assert.Equal("coord.trulic", notification.Uri);
        Assert.NotEmpty(notification.Decorations);
    }

    [Fact]
    public async Task OnDocumentChangedAsync_StoresVerificationResults_InStateStore()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);
        var module = Parse("""
            module Coord.Store

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        await coordinator.OnDocumentChangedAsync("store.trulic", module);

        Assert.True(coordinator.States.Count > 0);
        var verifyName = coordinator.States.Snapshot()
            .Single(r => r.EntryName.StartsWith("F_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, verifyName.State);
    }

    [Fact]
    public async Task OnDocumentChangedAsync_PublishesFailedDecoration_OnBrokenVerify()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);
        var failing = Parse("""
            module Coord.Fail

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n + 100;
            }
            """);

        await coordinator.OnDocumentChangedAsync("fail.trulic", failing);

        var notification = publisher.Notifications.Last();
        Assert.Contains(notification.Decorations, d => d.State == LiveDecorationState.Failed);
    }

    [Fact]
    public async Task Initialize_SeedsWorkspace_BeforeFirstEdit()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);

        var module = Parse("""
            module Coord.Seed

            pure F(n: Integer): Integer
              verify "F basic" {
                (1) == 2
              }
            {
              return n;
            }
            """);

        coordinator.Initialize(new[] { ("seed.trulic", module) });
        await coordinator.OnDocumentChangedAsync("seed.trulic", module);

        var notification = Assert.Single(publisher.Notifications);
        Assert.Equal("seed.trulic", notification.Uri);
    }

    [Fact]
    public async Task OnDocumentChangedAsync_InvokesResultsChanged_SoDiagnosticsRefresh()
    {
        // The diagnostics refresh hook must fire for the edited file —
        // this is the trigger that pushes verification failures into the
        // Problems panel (it was missing, so failed verifies never reached
        // textDocument/publishDiagnostics).
        var publisher = new RecordingPublisher();
        var changed = new ConcurrentQueue<string>();
        using var coordinator = new LiveVerificationCoordinator(
            publisher, onResultsChanged: changed.Enqueue);
        var module = Parse("""
            module Coord.Diag

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n + 100;
            }
            """);

        await coordinator.OnDocumentChangedAsync("diag.trulic", module);

        Assert.Contains("diag.trulic", changed);
    }

    [Fact]
    public async Task OnDocumentChangedAsync_AfterObligationRemoved_DropsStaleResultAndDecoration()
    {
        // Deleting a verify block must stop its last result republishing —
        // the coordinator reconciles per-file state against the obligations
        // that still exist after the edit.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);

        var withVerify = Parse("""
            module Coord.Del

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n + 100;
            }
            """);
        await coordinator.OnDocumentChangedAsync("del.trulic", withVerify);
        Assert.NotEmpty(coordinator.States.SnapshotForFile("del.trulic"));

        var withoutVerify = Parse("""
            module Coord.Del

            pure F(n: Integer): Integer
            {
              return n + 100;
            }
            """);
        await coordinator.OnDocumentChangedAsync("del.trulic", withoutVerify);

        Assert.Empty(coordinator.States.SnapshotForFile("del.trulic"));
        var last = publisher.Notifications.Last();
        Assert.Empty(last.Decorations);
    }

    [Fact]
    public async Task OnDocumentClosed_DropsModule_SoLaterEditsIgnoreIt()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);

        var module = Parse("""
            module Coord.Close

            pure F(n: Integer): Integer
              verify "F basic" {
                (1) == 1
              }
            {
              return n;
            }
            """);

        coordinator.Initialize(new[] { ("close.trulic", module) });
        await coordinator.OnDocumentClosedAsync("close.trulic");

        var other = Parse("""
            module Coord.Other

            pure G(n: Integer): Integer
              verify "G basic" {
                (1) == 1
              }
            {
              return n;
            }
            """);
        // Editing a different file must publish only for that file; the
        // closed module must be gone from the mirror, so nothing is published
        // for it.
        await coordinator.OnDocumentChangedAsync("other.trulic", other);

        Assert.Contains(publisher.Notifications, n => n.Uri == "other.trulic");
        Assert.DoesNotContain(publisher.Notifications, n => n.Uri == "close.trulic");
    }

    [Fact]
    public async Task InvalidateFile_ClearsStaleResultsAndPublishesEmpty()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);
        var module = Parse("""
            module Coord.Invalid

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n + 100;
            }
            """);
        await coordinator.OnDocumentChangedAsync("inv.trulic", module);
        Assert.NotEmpty(coordinator.States.SnapshotForFile("inv.trulic"));

        await coordinator.InvalidateFileAsync("inv.trulic");

        Assert.Empty(coordinator.States.SnapshotForFile("inv.trulic"));
        Assert.Empty(publisher.Notifications.Last().Decorations);
    }

    [Fact]
    public async Task InvalidateFile_DropsModuleFromMirror_SoLaterEditsIgnoreIt()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);
        var module = Parse("""
            module Coord.Invalidated

            pure F(n: Integer): Integer
              verify "F basic" {
                (1) == 1
              }
            {
              return n;
            }
            """);
        await coordinator.OnDocumentChangedAsync("inv.trulic", module);

        // The file no longer parses: the last-valid module must leave the
        // workspace mirror, not just the result/decoration cache.
        await coordinator.InvalidateFileAsync("inv.trulic");
        publisher.Notifications.Clear();

        // Editing a different file must publish only for that file; the
        // invalidated module must be gone from the mirror, so nothing is
        // published or discharged for it.
        var other = Parse("""
            module Coord.Other

            pure G(n: Integer): Integer
              verify "G basic" {
                (1) == 1
              }
            {
              return n;
            }
            """);
        await coordinator.OnDocumentChangedAsync("other.trulic", other);

        Assert.Contains(publisher.Notifications, n => n.Uri == "other.trulic");
        Assert.DoesNotContain(publisher.Notifications, n => n.Uri == "inv.trulic");
        Assert.Empty(coordinator.States.SnapshotForFile("inv.trulic"));
    }

    [Fact]
    public async Task OnDocumentChanged_LocationOnlyEdit_RepositionsStoredResult()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);

        const string body = """
            pure F(n: Integer): Integer
              verify "F basic" {
                (1) == 1
              }
            {
              return n;
            }
            """;
        var v1 = Parse("module Coord.Reposition\n\n" + body);
        await coordinator.OnDocumentChangedAsync("repo.trulic", v1);

        var before = Assert.Single(coordinator.States.SnapshotForFile("repo.trulic"));

        // Prepend a comment line: identical Logic Hash (no re-dispatch), but the
        // verify shifts down one line. The stored result — which diagnostics are
        // projected from — must move with the decoration, not stay at the old line.
        var v2 = Parse("// a leading comment\nmodule Coord.Reposition\n\n" + body);
        await coordinator.OnDocumentChangedAsync("repo.trulic", v2);

        var after = Assert.Single(coordinator.States.SnapshotForFile("repo.trulic"));
        Assert.Equal(before.EntryName, after.EntryName);
        Assert.Equal(before.Line + 1, after.Line);
    }

    [Fact]
    public async Task OnDocumentClosed_AfterDecorationsPublished_PublishesEmptySet()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);
        var module = Parse("""
            module Coord.CloseEmpty

            pure F(n: Integer): Integer
              verify "F basic" {
                (1) == 1
              }
            {
              return n;
            }
            """);
        await coordinator.OnDocumentChangedAsync("ce.trulic", module);
        Assert.NotEmpty(publisher.Notifications.Last().Decorations);

        await coordinator.OnDocumentClosedAsync("ce.trulic");

        // The last notification for the file must be an empty set, so the
        // client drops the gutter/inline dots instead of keeping the prior
        // session's rows and reapplying them on reopen.
        var last = publisher.Notifications.Last(n => n.Uri == "ce.trulic");
        Assert.Empty(last.Decorations);
    }

    [Fact]
    public async Task RunDiagnosticsForFile_AfterCleanRun_IsEmpty()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);
        var module = Parse("""
            module Coord.RunDiag

            pure F(n: Integer): Integer
              verify "F basic" {
                (1) == 1
              }
            {
              return n;
            }
            """);
        await coordinator.OnDocumentChangedAsync("rd.trulic", module);

        // A clean discharge produces no tool-internal (TRULIC0001/8xxx)
        // diagnostics, so nothing is retained for the Problems-panel merge.
        Assert.Empty(coordinator.RunDiagnosticsForFile("rd.trulic"));
    }

    [Fact]
    public async Task ExtraDiagnosticsForFile_WhenVerifyRowsShareTrace_ReturnsTrulic3005()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);
        // Two passing verify rows that exercise the same execution trace fall
        // short of the function's distinct-trace requirement (TRULIC3005). The
        // coordinator recomputes this from stored results + the module AST.
        var module = Parse("""
            module Coord.Trace

            pure Classify(n: Integer): Integer
              verify "row 1" {
                (10) == 1
              }
              verify "row 2" {
                (10) == 1
              }
            {
              if (n > 100) { return 4; }
              if (n > 50)  { return 3; }
              if (n > 25)  { return 2; }
              if (n > 0)   { return 1; }
              return 0;
            }
            """);
        await coordinator.OnDocumentChangedAsync("trace.trulic", module);

        var extra = coordinator.ExtraDiagnosticsForFile("trace.trulic");
        Assert.Contains(extra, d => d.Code == "TRULIC3005");
        // A file with no module mirrored returns nothing.
        Assert.Empty(coordinator.ExtraDiagnosticsForFile("unknown.trulic"));
    }

    [Fact]
    public void LiveDecorationsMethod_NameMatchesProtocolContract()
    {
        Assert.Equal("trulic/liveDecorations", LiveDecorationsMethod.Name);
    }

    private static ModuleDecl Parse(string source)
    {
        var (module, _) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        return module;
    }
}
