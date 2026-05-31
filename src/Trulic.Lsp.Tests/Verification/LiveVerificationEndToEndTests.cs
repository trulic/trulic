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

    [Fact]
    public async Task FailingVerify_ReachesTheMergedPublishWire_NotJustTheConverter()
    {
        // The "converter exists but isn't wired" bug class: a failing verify was
        // projected correctly by VerifyDiagnosticsConverter yet never reached
        // textDocument/publishDiagnostics. Drive a real edit through BOTH the
        // workspace and the coordinator, then assert the actual merged publish
        // payload (TrulicLanguageServer.BuildMergedDiagnostics — the single path
        // to publishDiagnostics) carries the failed-verify diagnostic.
        const string uri = "wire.trulic";
        const string source = """
            module E2E.Wire

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n + 100;
            }
            """;

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);
        var module = workspace.GetDocumentModule(uri);
        Assert.NotNull(module);
        await coordinator.OnDocumentChangedAsync(uri, module!);

        var merged = TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri);

        // The failed verify must be present as TRULIC3010 (VerifyFailed) — the
        // executed-failure code — proving the projection is wired into publish.
        Assert.Contains(merged, d => d.Code == "TRULIC3010");
        // And the parse path stays clean (no spurious parse diagnostics here).
        Assert.DoesNotContain(merged, d => d.Code == "TRULIC3001");
    }

    [Fact]
    public async Task PassingVerify_PublishesNoVerificationDiagnostic_OnTheWire()
    {
        const string uri = "wire-pass.trulic";
        const string source = """
            module E2E.WirePass

            pure G(n: Integer): Integer
              verify "G basic" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """;

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher);
        await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentModule(uri)!);

        var merged = TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri);

        // A passing verify contributes no TRULIC3xxx verification diagnostic to
        // the wire (it's communicated via the decoration channel only).
        Assert.DoesNotContain(merged, d => d.Code?.ToString()?.StartsWith("TRULIC3", StringComparison.Ordinal) == true);
    }

    private static ModuleDecl Parse(string source)
    {
        var (module, _) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        return module;
    }
}
