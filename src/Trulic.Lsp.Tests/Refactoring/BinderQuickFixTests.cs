using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Handlers;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>A binder that spells a case (TRULIC2190), or that nothing reads where a case can stand (TRULIC2202), gets a
/// quick fix that writes the case or the wildcard over the binder.</summary>
public class BinderQuickFixTests
{
    private const string Uri = "file:///binder-fix.trulic";

    [Theory]
    [InlineData("Paid", "draft => false", DiagnosticCodes.BinderSpellsCase, "Write `Draft`", "Draft => false")]
    [InlineData("Draft", "padi => false", DiagnosticCodes.UnusedPatternBinder, "Write `Paid`", "Paid => false")]
    [InlineData("Draft", "other => false", DiagnosticCodes.UnusedPatternBinder, "Write `_`", "_ => false")]
    public async Task ABinderFinding_IsFixedOverTheBinder(string other, string arm, string code, string title, string fixedArm)
    {
        var source = $$"""
            module Test.Fix

            union OrderStatus {
              Draft
              Paid
              Closed
            }

            pure IsClosed(s: OrderStatus): Boolean
              verify "closed" {
                (OrderStatus.Closed) == true
                (OrderStatus.Draft) == false
              }
            {
              return match s {
                Closed => true
                {{other}} => false
                {{arm}}
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 7);
        var finding = Assert.Single(workspace.GetDiagnostics(Uri), d => d.Severity == CompilerSeverity.Error);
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
        Assert.Equal(source.Replace(arm, fixedArm, StringComparison.Ordinal), changed);
        workspace.OpenDocument(Uri, changed, version: 8);
        Assert.DoesNotContain(workspace.GetDiagnostics(Uri), d => d.Severity == CompilerSeverity.Error);
    }
}
