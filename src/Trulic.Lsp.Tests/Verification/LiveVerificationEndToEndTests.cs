using System.Collections.Concurrent;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// End-to-end LSP-side verification flow: workspace edit → coordinator →
/// scheduler → driver → state store → publisher notification → CodeLens
/// title + diagnostic projection. Lock the integration shape so refactors
/// inside individual layers don't break the contract the VSCode extension
/// observes.
/// </summary>
public class LiveVerificationEndToEndTests
{
    private sealed class RecordingPublisher : ILiveDecorationPublisher
    {
        public ConcurrentQueue<LiveDecorationsParams> Notifications { get; } = new();
        public void Publish(LiveDecorationsParams payload) => Notifications.Enqueue(payload);
    }

    [Fact]
    public async Task FailingEdit_PropagatesEnd_To_End_Through_All_Layers()
    {
        // 1. Spin up the coordinator + capture notifications.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);

        var module = Parse("""
            module E2E.Verify

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n + 100;
            }
            """);

        // 2. Drive through the document-change pipeline.
        await coordinator.OnDocumentChangedAsync("e2e.trulic", module);

        // 3. The notification carries one failed decoration row.
        var notification = Assert.Single(publisher.Notifications);
        Assert.Equal("e2e.trulic", notification.Uri);
        var failed = Assert.Single(notification.Decorations, d => d.State == LiveDecorationState.Failed);
        Assert.Contains("F_", failed.EntryName, StringComparison.Ordinal);

        // 4. The state store carries the same row.
        var stored = coordinator.States.TryGet("e2e.trulic", failed.EntryName);
        Assert.NotNull(stored);
        Assert.Equal(VerificationState.Failed, stored!.State);

        // 5. The CodeLens provider renders the short state-word form.
        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "e2e.trulic", coordinator.States));
        Assert.Equal("F", lens.FunctionName);
        Assert.Equal("1 failed", lens.Title);

        // 6. The diagnostics converter projects it to TRULIC3010 (VerifyFailed,
        // the executed-failure code) / Error — not TRULIC3001, which is the
        // static "missing happy-path verify" finding.
        var diag = VerifyDiagnosticsConverter.Convert(stored);
        Assert.NotNull(diag);
        Assert.Equal("TRULIC3010", diag!.Code);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, diag.Severity);
    }

    [Fact]
    public async Task PassingEdit_LeavesNoFailureDiagnostic_AndShowsVerifiedLens()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);

        var module = Parse("""
            module E2E.Pass

            pure G(n: Integer): Integer
              verify "G basic" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        await coordinator.OnDocumentChangedAsync("e2e-pass.trulic", module);

        var notification = Assert.Single(publisher.Notifications);
        var verified = Assert.Single(notification.Decorations);
        Assert.Equal(LiveDecorationState.Verified, verified.State);

        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "e2e-pass.trulic", coordinator.States));
        Assert.Equal("verified", lens.Title);

        var diag = VerifyDiagnosticsConverter.Convert(
            coordinator.States.TryGet("e2e-pass.trulic", verified.EntryName)!);
        Assert.Null(diag);
    }

    private static ModuleDecl Parse(string source)
    {
        var (module, _) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        return module;
    }
}
