using Trulic.Compiler.Ast;
using Trulic.Lsp.Verification;
using Trulic.Testing;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// The obligation-map CodeLens (#204): the docs' summary line above each
/// function with a body, and where a click goes.
/// </summary>
public class ObligationCodeLensProviderTests
{
    [Fact]
    public async Task LiveCodeLens_UsesVerifiedCallerRejections_AndDoesNotSuggestAHelperRow()
    {
        var source = "module Lens.Private\n\nerror Fault { Bad }\n\nprivate pure Helper(n: Integer): Integer\n  rejects Fault\n  check n > 0 rejects Fault.Bad\n{ return n; }\n\npure Caller(n: Integer): Integer\n  rejects Fault\n  verify \"caller\" {\n    (1) == 1\n    (0) rejects Fault.Bad\n  }\n{ return Helper(n); }\n";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        using var coordinator = new LiveVerificationCoordinator(new QuietPublisher(), configuredSeverities: null);
        var module = workspace.GetDocumentModule(Uri)!;
        var handler = new TrulicCodeLensHandler(workspace, () => coordinator);
        var request = new OmniSharp.Extensions.LanguageServer.Protocol.Models.CodeLensParams
        {
            TextDocument = new OmniSharp.Extensions.LanguageServer.Protocol.Models.TextDocumentIdentifier
            { Uri = OmniSharp.Extensions.LanguageServer.Protocol.DocumentUri.From(Uri) },
        };
        var pending = await handler.Handle(request, CancellationToken.None);
        Assert.Equal("Happy paths 0/0 · Rejections 0/1 (missing: Bad)",
            Assert.Single(pending!, l => l.Range.Start.Line == 4 && l.Command?.Name == ObligationCodeLensProvider.GoToCommand).Command!.Title);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => handler.Handle(request, new CancellationToken(canceled: true)));
        await coordinator.OnDocumentChangedAsync(Uri, module);
        await coordinator.ReverifyAllAsync();
        var rows = coordinator.States.SnapshotForFile(Uri).Where(r => r.EntryName.StartsWith("Caller_", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, r => Assert.Equal(Trulic.Verification.VerificationState.Verified, r.State));
        var wait = System.Diagnostics.Stopwatch.StartNew();
        var observed = coordinator.MeasuredObligationsForFile(Uri, module, workspace.GetAllModules);
        while (observed.Count == 0 && wait.Elapsed < HangGuard.Bound)
        {
            await Task.Delay(20);
            observed = coordinator.MeasuredObligationsForFile(Uri, module, workspace.GetAllModules);
        }
        Assert.Equal(new[] { "Lens.Private.Helper" }, observed.Keys);
        Assert.Equal("Happy paths 0/0 · Rejections 1/1", observed["Lens.Private.Helper"].Summary);
        var lenses = await handler.Handle(request, CancellationToken.None);
        var lens = Assert.Single(lenses!, l => l.Range.Start.Line == 4 && l.Command?.Name == ObligationCodeLensProvider.GoToCommand);
        Assert.Equal("Happy paths 0/0 · Rejections 1/1", lens.Command!.Title);
        Assert.Equal(new Newtonsoft.Json.Linq.JArray { Uri, 4, 0 }.ToString(), lens.Command.Arguments!.ToString());
        workspace.OpenDocument(Uri, source.Replace("Bad", "Other", StringComparison.Ordinal));
        var stale = await handler.Handle(request, CancellationToken.None);
        Assert.Equal("Happy paths 0/0 · Rejections 0/1 (missing: Other)",
            Assert.Single(stale!, l => l.Range.Start.Line == 4 && l.Command?.Name == ObligationCodeLensProvider.GoToCommand).Command!.Title);
    }

    private sealed class QuietPublisher : ILiveDecorationPublisher
    {
        public void Publish(LiveDecorationsParams payload) { }
    }

    private const string Uri = "file:///obligations.trulic";

    private static IReadOnlyList<ObligationCodeLens> Lenses(string source)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        var module = workspace.GetDocumentModule(Uri)!;
        return ObligationCodeLensProvider.GetCodeLenses(module, workspace.GetAllModules(), source, workspace.GetTokens(Uri));
    }

    [Fact]
    public void TwoFunctionsWithOneName_EachGetALens()
    {
        // TRULIC2003 is reported, and the editor still shows the lenses while
        // the user fixes it.
        var lenses = Lenses("""
            module Test.Obligations

            pure Twice(n: Integer): Integer
              verify "rows" {
                (2) == 4
              }
            {
              return n * 2;
            }

            pure Twice(n: Integer): Integer
            {
              return n * 2;
            }
            """);

        Assert.Equal(
            [
                new ObligationCodeLens("Twice", 3, 1, "Happy paths 1/1", 4, 4),
                new ObligationCodeLens("Twice", 11, 1, "Happy paths 0/1", 11, 0),
            ],
            lenses);
    }

    [Fact]
    public void ACountTheModuleSetCannotDecide_OwesOneRow_AsTheDiagnosticsJudgeIt()
    {
        // `Marker` comes from a module the editor has not opened, so the
        // match's Boolean closure is undetermined. The diagnostics then ask
        // only for one happy-path row (ContractValidator), and so does the lens.
        var lenses = Lenses("""
            module Test.Obligations

            import Test.Absent { Marker }

            pure Asks(n: Marker, p: Boolean, q: Boolean): Integer
              verify "rows" {
                (Marker.A, true, true) == 1
              }
            {
              return match n {
                true => 1
                false => 2
                _ when p && q => 3
              };
            }
            """);

        Assert.Equal("Happy paths 1/1", Assert.Single(lenses).Title);
    }

    [Fact]
    public void EachFunctionWithABody_GetsItsSummary_AndAClickTarget()
    {
        var lenses = Lenses("""
            module Test.Obligations

            error SizeError {
              TooSmall
              TooLarge
            }

            pure Covered(n: Integer): Integer
              rejects SizeError
              verify "rows" {
                (5) == 5
                (0) rejects SizeError.TooSmall
              }
            {
              if (n < 1) {
                reject SizeError.TooSmall;
              }
              return n;
            }

            pure Missing(n: Integer): Integer
              rejects SizeError
              verify "rows" {
                (5) == 5
                (0) rejects SizeError.TooSmall
              }
            {
              if (n < 1) {
                reject SizeError.TooSmall;
              }
              if (n > 9) {
                reject SizeError.TooLarge;
              }
              return n;
            }

            pure Bare(n: Integer): Integer
            {
              return n;
            }
            """);

        Assert.Equal(
            [
                // Met: a click goes to the first row that covers it.
                new ObligationCodeLens("Covered", 8, 1, "Happy paths 1/1 · Rejections 1/1", 10, 4),
                // Unmet: to where the next row goes, the end of the last block.
                new ObligationCodeLens("Missing", 21, 1, "Happy paths 1/1 · Rejections 1/2 (missing: TooLarge)", 25, 0),
                // No block: to where a new block goes, before the body.
                new ObligationCodeLens("Bare", 37, 1, "Happy paths 0/1", 37, 0),
            ],
            lenses);
    }

    [Fact]
    public void AnExtern_HasNoObligationLens()
    {
        var lenses = Lenses("""
            extern module Test.Obligations impl "Obligations.impl.cs"

            public extern Hash(data: Bytes): Bytes
              because "deterministic"
            """);

        Assert.Empty(lenses);
    }
}
