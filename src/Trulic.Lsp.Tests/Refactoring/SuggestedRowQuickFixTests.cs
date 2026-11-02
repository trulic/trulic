using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Verification;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// "Add verify row" on an untaken outcome (TRULIC3005, #1276 Q2): the quick
/// fix inserts the row the message names, by the plan <c>trulic compile
/// fix</c> applies (RowSuggestion.Plan), so the document it leaves is the
/// one <c>compile fix</c> writes
/// (CompileFixCommandTests.Default_AddsTheSuggestedRow_WhoseBlankKeepsTheBuildRed).
/// A message that suggests no row offers none, and neither does a project
/// that lowers TRULIC3005.
/// </summary>
public class SuggestedRowQuickFixTests
{
    private const string Uri = "file:///sign.trulic";

    private const string Source = """
        module M

        pure Sign(n: Integer): Integer
            verify "sign" {
                (3) == 1
            }
        {
            if (n < 0) {
                return -1;
            }
            return 1;
        }

        """;

    private const string Suggesting =
        "Sign: then branch of `if (n < 0)` (line 8) is reached by no verify row. The inputs (n = -1000) reach it: "
        + "`trulic compile fix` adds the row `(-1000) == ___`, and the expected value is yours to state";

    private const string NotSuggesting =
        "Sign: then branch of `if (n < 0)` (line 8) is reached by no verify row. "
        + "The verifier could not name inputs a row can write that reach it, so no row is suggested";

    private static async Task<List<CodeAction>> ActionsAsync(TrulicWorkspace workspace, string message)
    {
        var at = new Position(7, 15);
        var diagnostic = new LspDiagnostic
        {
            Code = DiagnosticCodes.UntakenOutcome,
            Message = message,
            Range = new LspRange(at, new Position(at.Line, at.Character + 1)),
        };
        using var coordinator = new LiveVerificationCoordinator(new NullPublisher());
        var handler = new TrulicCodeActionHandler(workspace, () => coordinator);
        var result = await handler.Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                Range = new LspRange(at, at),
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostic) },
            },
            CancellationToken.None);
        return [.. (result ?? new CommandOrCodeActionContainer())
            .Where(i => i.IsCodeAction && i.CodeAction!.Diagnostics?.Any(d => d.Code?.String == DiagnosticCodes.UntakenOutcome) == true)
            .Select(i => i.CodeAction!)];
    }

    private sealed class NullPublisher : ILiveDecorationPublisher
    {
        public void Publish(LiveDecorationsParams payload) { }
    }

    [Fact]
    public async Task QuickFix_AddsTheRowTheMessageNames_AsCompileFixDoes()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);

        var action = Assert.Single(await ActionsAsync(workspace, Suggesting));

        Assert.Equal("Add verify row `(-1000) == ___` to Sign", action.Title);
        var edit = Assert.Single(action.Edit!.Changes![DocumentUri.From(Uri)]);
        Assert.Equal((5, 0, 5, 0, "        (-1000) == ___\n"),
            (edit.Range.Start.Line, edit.Range.Start.Character, edit.Range.End.Line, edit.Range.End.Character, edit.NewText));
        Assert.Equal("""
            module M

            pure Sign(n: Integer): Integer
                verify "sign" {
                    (3) == 1
                    (-1000) == ___
                }
            {
                if (n < 0) {
                    return -1;
                }
                return 1;
            }

            """, Apply(Source, edit));
    }

    [Fact]
    public async Task QuickFix_IsNotOffered_WhenTheMessageSuggestsNoRow()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);

        Assert.Empty(await ActionsAsync(workspace, NotSuggesting));
    }

    [Fact]
    public async Task QuickFix_IsNotOffered_WhenTrulicJsonLowersTheCode()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);
        workspace.ProjectConfig = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
            {
                [DiagnosticCodes.UntakenOutcome] = Trulic.Compiler.Config.ConfigSeverityOverride.Warning,
            },
        };

        Assert.Empty(await ActionsAsync(workspace, Suggesting));
    }

    private static string Apply(string source, TextEdit edit)
    {
        int Offset(Position at)
        {
            var offset = 0;
            for (var line = 0; line < at.Line; line++)
                offset = source.IndexOf('\n', offset) + 1;
            return offset + at.Character;
        }
        var start = Offset(edit.Range.Start);
        var end = Offset(edit.Range.End);
        return source[..start] + edit.NewText + source[end..];
    }
}
