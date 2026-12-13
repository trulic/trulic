using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Compiler.Diagnostics;
using Trulic.Lsp.Refactoring;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// The quick fix on a PascalCase value name (TRULIC2165, #1241, D16): the
/// rename the diagnostic names, applied to the declaration and every read of
/// it, and declined where the new spelling is already a name in scope.
/// </summary>
public class ValueNameFixTests
{
    private const string Uri = "file:///values.trulic";

    private const string Source = """
        module Test.Values

        union Status {
          Draft
          Ready(N: Integer)
        }

        pure Make(Status: Status, Count: Integer): Status {
          return match Status {
            Draft => Status.Ready(Count)
            _ => Status
          };
        }
        """;

    private static TrulicWorkspace Open(string source)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        return workspace;
    }

    [Fact]
    public void TheFix_RenamesTheParameterAndItsReads_AndLeavesTheTypeAndItsCases()
    {
        // `Status:` of the parameter is line 8, column 11.
        var fix = ValueNameFix.At(Open(Source), Uri, 8, 11);

        Assert.NotNull(fix);
        Assert.Equal("Rename 'Status' to 'status'", fix.Value.Title);
        var edits = fix.Value.Outcome.Edits!
            .Select(e => (e.Line, e.Column, e.NewText))
            .OrderBy(e => e.Line).ThenBy(e => e.Column)
            .ToList();
        Assert.Equal(
            [(8, 11, "status"), (9, 16, "status"), (11, 10, "status")],
            edits);
    }

    [Fact]
    public void TheFix_Declines_WhereTheNewSpellingIsAlreadyInScope()
    {
        const string taken = """
            module Test.Values

            pure Add(Amount: Integer, amount: Integer): Integer {
              return Amount + amount;
            }
            """;

        Assert.Null(ValueNameFix.At(Open(taken), Uri, 3, 10));
    }

    [Fact]
    public void TheFix_IsNotOffered_OnALowercaseName()
    {
        const string clean = """
            module Test.Values

            pure Add(amount: Integer): Integer {
              return amount;
            }
            """;

        Assert.Null(ValueNameFix.At(Open(clean), Uri, 3, 10));
    }

    [Fact]
    public async Task TheCodeAction_IsOfferedForTheDiagnostic_AsAPreferredQuickFix()
    {
        var workspace = Open(Source);
        var handler = new TrulicCodeActionHandler(workspace);
        var diagnostic = new LspDiagnostic
        {
            Code = DiagnosticCodes.PascalCaseValueName,
            Range = new LspRange(new Position(7, 10), new Position(7, 16)),
            Message = "value name",
        };

        var result = await handler.Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                Range = diagnostic.Range,
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostic) },
            },
            CancellationToken.None);

        var action = Assert.Single(
            (result ?? new CommandOrCodeActionContainer())
                .Where(item => item.IsCodeAction && item.CodeAction!.Title == "Rename 'Status' to 'status'")
                .Select(item => item.CodeAction!));
        Assert.Equal(CodeActionKind.QuickFix, action.Kind);
        Assert.True(action.IsPreferred);
        var edits = Assert.Single(action.Edit!.DocumentEdits()).Value.ToList();
        Assert.Equal(3, edits.Count);
        Assert.All(edits, edit => Assert.Equal("status", edit.NewText));
    }
}
