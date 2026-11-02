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

    // The data the server puts on a TRULIC3005 that suggests a row: the row,
    // and the hash of the function's dead-outcome entry over the text it was
    // named for.
    private static Newtonsoft.Json.Linq.JObject RowData(string function, string row, string source) =>
        RowData(function, row, Trulic.Verification.IncrementalDriver.DeadOutcomeEntryHash(
            [Trulic.Compiler.Syntax.TrulicParser.TryParse(source).Module!], $"M.{function}"));

    private static Newtonsoft.Json.Linq.JObject RowData(string function, string row, ulong? hash)
    {
        var data = new Newtonsoft.Json.Linq.JObject { ["function"] = function, ["row"] = row };
        if (hash is { } h) data["hash"] = h.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
        return data;
    }

    private static Task<List<CodeAction>> ActionsAsync(TrulicWorkspace workspace, string message) =>
        ActionsAsync(workspace, message,
            message == Suggesting ? RowData("Sign", "(-1000) == ___", workspace.GetDocumentContent(Uri)!) : null);

    private static async Task<List<CodeAction>> ActionsAsync(
        TrulicWorkspace workspace, string message, Newtonsoft.Json.Linq.JToken? data)
    {
        var at = new Position(7, 15);
        var diagnostic = new LspDiagnostic
        {
            Code = DiagnosticCodes.UntakenOutcome,
            Message = message,
            Range = new LspRange(at, new Position(at.Line, at.Character + 1)),
            Data = data,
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

    /// <summary>
    /// The quick fix reads the row from the diagnostic's data, which the
    /// server sets from the finding (review N7), never from its message: a
    /// message worded otherwise still gets the row, and a message that
    /// names a row with no data gets none.
    /// </summary>
    [Fact]
    public async Task QuickFix_ReadsTheRowFromTheDiagnosticsData_NotItsMessage()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);

        var action = Assert.Single(await ActionsAsync(workspace, "Sign: untaken", RowData("Sign", "(-1000) == ___", Source)));
        Assert.Equal("Add verify row `(-1000) == ___` to Sign", action.Title);
        Assert.Empty(await ActionsAsync(workspace, Suggesting, null));
    }

    /// <summary>The server's diagnostic carries the finding's row as its
    /// data, and the quick fix offered on it inserts that row.</summary>
    [Fact]
    public async Task ThePublishedDiagnostic_CarriesTheRowAsData_AndItsQuickFixInsertsIt()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);
        var finding = new Trulic.Compiler.Diagnostics.Diagnostic(
            DiagnosticCodes.UntakenOutcome, Suggesting, Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
            new Trulic.Compiler.Ast.SourceLocation(8, 16))
        {
            SuggestedRow = new Trulic.Compiler.Diagnostics.SuggestedVerifyRow("Sign", "(-1000) == ___")
            {
                Hash = Trulic.Verification.IncrementalDriver.DeadOutcomeEntryHash(
                    [Trulic.Compiler.Syntax.TrulicParser.TryParse(Source).Module!], "M.Sign"),
            },
        };

        var published = Assert.Single(Trulic.Lsp.Handlers.DiagnosticsPublisher.ConvertDiagnostics([finding]));

        Assert.Equal(
            $$"""{"function":"Sign","row":"(-1000) == ___","hash":"{{finding.SuggestedRow.Hash!.Value:x16}}"}""",
            published.Data!.ToString(Newtonsoft.Json.Formatting.None));
        var action = Assert.Single(await ActionsAsync(workspace, published.Message, published.Data));
        Assert.Equal("Add verify row `(-1000) == ___` to Sign", action.Title);
    }

    /// <summary>
    /// The block the quick fix writes takes the project's indent
    /// (trulic.json `formatting.indentStyle`, review N10): in a Spaces2
    /// project a function with no verify block gets a two-space block, as
    /// the formatter would write it. The step was four spaces whatever the
    /// project asked.
    /// </summary>
    [Fact]
    public async Task QuickFix_WritesANewBlock_InTheProjectsIndent()
    {
        const string twoSpace = """
            module M

            pure Sign(n: Integer): Integer
            {
              if (n < 0) {
                return -1;
              }
              return 1;
            }

            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, twoSpace);
        workspace.ProjectConfig = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Formatting = new Trulic.Compiler.Formatting.FormattingOptions(IndentStyle: Trulic.Compiler.Formatting.IndentStyle.Spaces2),
        };

        var action = Assert.Single(await ActionsAsync(workspace, Suggesting));

        var edit = Assert.Single(action.Edit!.Changes![DocumentUri.From(Uri)]);
        Assert.Equal("""
            module M

            pure Sign(n: Integer): Integer
              verify "Sign" {
                (-1000) == ___
              }
            {
              if (n < 0) {
                return -1;
              }
              return 1;
            }

            """, Apply(twoSpace, edit));
    }

    /// <summary>
    /// A verify block on one line, whose closing brace shares the line, gets
    /// the row as <c>trulic compile fix</c> gives it (review N16): planned on
    /// the formatted text, so the edit writes the document <c>compile fix</c>
    /// writes. The plan ran on the raw text alone and offered nothing.
    /// </summary>
    [Fact]
    public async Task QuickFix_AddsTheRow_ToAVerifyBlockOnOneLine()
    {
        const string oneLine = """
            module M

            pure Sign(n: Integer): Integer
                verify "s" { (3) == 1 }
            {
                if (n < 0) {
                    return -1;
                }
                return 1;
            }

            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, oneLine);

        var action = Assert.Single(await ActionsAsync(workspace, Suggesting));

        Assert.Equal("Add verify row `(-1000) == ___` to Sign", action.Title);
        var edit = Assert.Single(action.Edit!.Changes![DocumentUri.From(Uri)]);
        Assert.Equal("""
            module M

            pure Sign(n: Integer): Integer
                verify "s" {
                    (3) == 1
                    (-1000) == ___
                }
            {
                if (n < 0) {
                    return -1;
                }
                return 1;
            }

            """, Apply(oneLine, edit));
    }

    /// <summary>
    /// A code-action request can carry a diagnostic published for older
    /// text (Copilot r4441051896): the row was named for `Sign(n: Integer)`,
    /// and the document now reads `Sign(n: Boolean)`, so `(-1000)` no longer
    /// fits. The data carries the hash of the function's dead-outcome entry
    /// the row was named under, and the fix is offered only while the
    /// workspace's text has that hash, as the dead-outcome fix checks its
    /// finding's. It matched the function by name and inserted the row.
    /// </summary>
    [Fact]
    public async Task QuickFix_IsNotOffered_WhenTheFunctionChangedSinceTheRowWasNamed()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);
        var data = RowData("Sign", "(-1000) == ___", Source);
        Assert.Single(await ActionsAsync(workspace, Suggesting, data));

        workspace.UpdateDocument(Uri, Source.Replace("Sign(n: Integer)", "Sign(n: Boolean)", StringComparison.Ordinal));

        Assert.Empty(await ActionsAsync(workspace, Suggesting, data));
        Assert.Empty(await ActionsAsync(workspace, Suggesting, RowData("Sign", "(-1000) == ___", hash: null)));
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
