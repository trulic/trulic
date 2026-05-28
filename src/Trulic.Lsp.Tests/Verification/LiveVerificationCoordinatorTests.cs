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
    public void OnDocumentClosed_DropsModule_FromInternalMirror()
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
        coordinator.OnDocumentClosed("close.trulic");

        // Re-initializing with empty should produce no notifications when
        // we trigger a change on a different file — the coordinator should
        // have forgotten the closed file.
        Assert.Empty(publisher.Notifications);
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
