using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Handlers;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>A binder that spells a case (TRULIC2190), or that nothing reads (TRULIC2202, TRULIC2203), gets a quick fix
/// that writes the case or the wildcard over the binder.</summary>
public class BinderQuickFixTests
{
    private const string Uri = "file:///binder-fix.trulic";

    [Theory]
    [InlineData("Closed(_) => true\n    Paid => false\n    draft => false", DiagnosticCodes.BinderSpellsCase, "Write `Draft`", "draft =>", "Draft =>")]
    [InlineData("Closed(_) => true\n    Draft => false\n    padi => false", DiagnosticCodes.UnusedPatternBinder, "Write `Paid`", "padi =>", "Paid =>")]
    [InlineData("Closed(_) => true\n    Draft => false\n    other => false", DiagnosticCodes.UnusedPatternBinder, "Write `_`", "other =>", "_ =>")]
    [InlineData("Closed(reason) => true\n    _ => false", DiagnosticCodes.UnusedBinding, "Write `_`", "(reason)", "(_)")]
    public async Task ABinderFinding_IsFixedOverTheBinder(string arms, string code, string title, string before, string after)
    {
        var source = $$"""
            module Test.Fix

            union OrderStatus {
              Draft
              Paid
              Closed(Reason: String)
            }

            pure IsClosed(s: OrderStatus): Boolean
            {
              return match s {
                {{arms}}
              }

              verify "closed" {
                (OrderStatus.Closed("x")) == true
                (OrderStatus.Draft) == false
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 7);
        var finding = Assert.Single(workspace.GetDiagnostics(Uri));
        Assert.Equal(code, finding.Code);
        var published = DiagnosticsPublisher.ConvertDiagnostics([finding]);
        var request = new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = OmniSharp.Extensions.LanguageServer.Protocol.DocumentUri.From(Uri) },
            Range = Assert.Single(published).Range,
            Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(published) },
        };

        var actions = await new TrulicCodeActionHandler(workspace).Handle(request, CancellationToken.None);

        var action = Assert.Single(actions!, a => a.CodeAction?.Kind == CodeActionKind.QuickFix).CodeAction!;
        Assert.Equal(title, action.Title);
        var document = Assert.Single(action.Edit!.DocumentChanges!).TextDocumentEdit!;
        Assert.Equal(7, document.TextDocument.Version);
        var edit = Assert.Single(document.Edits);
        var lines = source.Split('\n');
        lines[edit.Range.Start.Line] = lines[edit.Range.Start.Line][..edit.Range.Start.Character] + edit.NewText
            + lines[edit.Range.Start.Line][edit.Range.End.Character..];
        var changed = string.Join('\n', lines);
        Assert.Equal(source.Replace(before, after, StringComparison.Ordinal), changed);
        workspace.OpenDocument(Uri, changed, version: 8);
        Assert.Empty(workspace.GetDiagnostics(Uri));
    }
}
