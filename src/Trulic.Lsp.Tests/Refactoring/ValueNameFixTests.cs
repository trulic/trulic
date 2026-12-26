using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Compiler.Diagnostics;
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
          }
        }
        """;

    private static TrulicWorkspace Open(string source)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        return workspace;
    }

    private static IReadOnlyList<CodeAction> FixesAt(TrulicWorkspace workspace, int line, int column) =>
        [.. new TrulicCodeActionHandler(workspace).FixActions(Uri, new Container<LspDiagnostic>(new LspDiagnostic
        {
            Code = DiagnosticCodes.PascalCaseValueName,
            Range = new LspRange(new Position(line - 1, column - 1), new Position(line - 1, column)),
            Message = "value name",
        })).Select(item => item.CodeAction!)];

    [Fact]
    public void TheFix_RenamesTheParameterAndItsReads_AndLeavesTheTypeAndItsCases()
    {
        // `Status:` of the parameter is line 8, column 11.
        var fix = Assert.Single(FixesAt(Open(Source), 8, 11));

        Assert.Equal("Rename 'Status' to 'status'", fix.Title);
        var edits = Assert.Single(fix.Edit!.DocumentEdits()).Value
            .Select(e => (e.Range.Start.Line + 1, e.Range.Start.Character + 1, e.NewText))
            .OrderBy(e => e)
            .ToList();
        Assert.Equal(
            [(8, 11, "status"), (9, 16, "status"), (11, 10, "status")],
            edits);
    }

    [Fact]
    public void TheFix_RenamesTheLabelsOfTheParameter_InEachDocument()
    {
        const string callerUri = "file:///caller.trulic";
        const string caller = "module Test.Caller\n\nimport Test.Values { Make, Status }\n\npure Draft(n: Integer): Status {\n  return Make(Status: Status.Draft, Count: n)\n}\n";
        var labelled = Source.Replace("    _ => Status\n  }\n", "    _ => Status\n  }\n\n  verify \"labels\" {\n    (Status: Status.Draft, Count: 3) == Status.Ready(3)\n  }\n", StringComparison.Ordinal);
        var workspace = Open(labelled);
        workspace.OpenDocument(callerUri, caller);

        var edits = Assert.Single(FixesAt(workspace, 8, 27)).Edit!.DocumentEdits();

        Assert.Equal(["(8,27) count", "(10,27) count", "(15,28) count"], Shown(edits.Single(e => e.Key.ToString() == Uri).Value));
        Assert.Equal(["(6,37) count"], Shown(edits.Single(e => e.Key.ToString() == callerUri).Value));

        static IEnumerable<string> Shown(IEnumerable<TextEdit> edits) =>
            edits.OrderBy(e => (e.Range.Start.Line, e.Range.Start.Character))
                .Select(e => $"({e.Range.Start.Line + 1},{e.Range.Start.Character + 1}) {e.NewText}");
    }

    [Fact]
    public void TheFix_Declines_WhereTheNewSpellingIsAlreadyInScope()
    {
        const string taken = """
            module Test.Values

            pure Add(Amount: Integer, amount: Integer): Integer {
              return Amount + amount
            }
            """;

        Assert.Empty(FixesAt(Open(taken), 3, 10));
    }

    [Fact]
    public void TheFix_IsNotOffered_OnALowercaseName()
    {
        const string clean = """
            module Test.Values

            pure Add(amount: Integer): Integer {
              return amount
            }
            """;

        Assert.Empty(FixesAt(Open(clean), 3, 10));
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
