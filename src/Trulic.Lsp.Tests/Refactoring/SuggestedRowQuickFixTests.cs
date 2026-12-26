using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Verification;
using Trulic.Verification.Fixes;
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
    [Theory]
    [InlineData("\n", "block", false)]
    [InlineData("\n", "block", true)]
    [InlineData("\r\n", "block", false)]
    [InlineData("\r\n", "block", true)]
    [InlineData("\n", "none", false)]
    [InlineData("\n", "none", true)]
    [InlineData("\r\n", "none", false)]
    [InlineData("\r\n", "none", true)]
    [InlineData("\n", "inline", false)]
    [InlineData("\n", "inline", true)]
    [InlineData("\r\n", "inline", false)]
    [InlineData("\r\n", "inline", true)]
    public async Task AliasCheck_PublishedSuggestion_InsertsThroughTheEditor(string newline, string form, bool collision)
    {
        var aliasSource = "module M\ntype Item: Integer\n    check value > 0 rejects Bad(\"positive\")"
            + (form == "block" ? "\n    verify \"positive\" {\n        (1) == 1\n    }" : form == "inline" ? " verify \"positive\" { (1) == 1 }" : "") + "\n";
        var suffix = collision ? "\npure Item(flag: Boolean): Integer\n{\n    return 0\n\n    verify \"function\" {\n        (false) == 0\n    }\n}\n" : "";
        var source = (aliasSource + suffix).ReplaceLineEndings(newline);
        aliasSource = aliasSource.ReplaceLineEndings(newline);
        suffix = suffix.ReplaceLineEndings(newline);
        var directory = Directory.CreateTempSubdirectory("alias-editor-").FullName;
        try
        {
            var path = Path.Combine(directory, "Item.trulic");
            File.WriteAllText(path, source);
            var run = Trulic.Verification.VerifyRunner.RunFiles([path]);
            var diagnostic = Assert.Single(run.Diagnostics, d =>
                d.SuggestedRow?.Function == "check:Item"
                && d.Message.Contains("the false side of check `value > 0`", StringComparison.Ordinal));
            var suggestedRow = diagnostic.SuggestedRow!.Row;
            var witnessMatch = System.Text.RegularExpressions.Regex.Match(suggestedRow, @"^\((-?\d+)\) == ___$");
            Assert.True(witnessMatch.Success, $"Unexpected suggested row: {suggestedRow}");
            Assert.True(long.Parse(witnessMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) <= 0);
            var hashed = diagnostic with { SuggestedRow = diagnostic.SuggestedRow! with {
                Hash = Trulic.Verification.IncrementalDriver.DeadOutcomeEntryHash(run.Modules, "check:M.Item"),
            } };
            var published = Assert.Single(Trulic.Lsp.Handlers.DiagnosticsPublisher.ConvertDiagnostics([hashed]));
            var workspace = new TrulicWorkspace();
            workspace.OpenDocument(Uri, source);
            var action = Assert.Single(await ActionsAsync(workspace, published.Message, published.Data));
            Assert.Equal($"Add verify row `{suggestedRow}` to Item, then state the result", action.Title);
            var edit = EditOf(action, workspace);
            var expected = form switch {
                "block" => source.Replace("        (1) == 1", "        (1) == 1" + newline + $"        {suggestedRow}", StringComparison.Ordinal),
                "inline" => source.Replace("verify \"positive\" { (1) == 1 }", "verify \"positive\" {" + newline + "        (1) == 1" + newline + $"        {suggestedRow}" + newline + "    }", StringComparison.Ordinal),
                _ => aliasSource.TrimEnd('\r', '\n') + newline + "    verify \"Item\" {" + newline + $"        {suggestedRow}" + newline + "    }" + newline + suffix,
            };
            Assert.Equal(expected, Apply(source, edit));
            Assert.Empty(Trulic.Compiler.Syntax.TrulicParser.TryParse(Apply(source, edit)).Diagnostics);
            if (form == "block") Assert.Equal((5, 0, 5, 0, $"        {suggestedRow}" + newline),
                (edit.Range.Start.Line, edit.Range.Start.Character, edit.Range.End.Line, edit.Range.End.Character, edit.NewText));
        }
        finally { Directory.Delete(directory, true); }
    }

    private const string Uri = "file:///sign.trulic";

    private static readonly string Source = """
        module M

        pure Sign(n: Integer): Integer
        {
            if (n < 0) {
                return -1
            }
            return 1

            verify "sign" {
                (3) == 1
            }
        }

        """.ReplaceLineEndings("\n");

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

    private static Task<List<CodeAction>> ActionsAsync(
        TrulicWorkspace workspace, string message, Newtonsoft.Json.Linq.JToken? data)
    {
        var at = new Position(7, 15);
        return ActionsAsync(workspace, [new LspDiagnostic
        {
            Code = DiagnosticCodes.UntakenOutcome,
            Message = message,
            Range = new LspRange(at, new Position(at.Line, at.Character + 1)),
            Data = data,
        }]);
    }

    private static async Task<List<CodeAction>> ActionsAsync(TrulicWorkspace workspace, LspDiagnostic[] diagnostics)
    {
        var at = new Position(7, 15);
        using var coordinator = new LiveVerificationCoordinator(new NullPublisher(), configuredSeverities: null);
        var handler = new TrulicCodeActionHandler(workspace, () => coordinator);
        var result = await handler.Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                Range = new LspRange(at, at),
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostics) },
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

    /// <summary>A protected value that decides the branch keeps the row out of the message and the action (#1940); the
    /// same tag without <c>redacts</c> keeps both. A change to <c>redacts</c> changes the hash of the function, so the editor
    /// solves its rows again, and the same text reads them from the memo.</summary>
    [Fact]
    public async Task AProtectedValueThatDecidesTheBranch_OffersNoRow_AcrossEditsToTheTag()
    {
        var source = """
            module M

            tag Credential

            pure Pin(): @Credential Integer
            {
                return 917333

                verify "pin" {
                    () == 917333
                }
            }

            pure Gate(n: Integer): Integer
            {
                return n == Pin() + 5 ? n + 1 : 0

                verify "g" {
                    (1) == 0
                }
            }

            """.ReplaceLineEndings("\n");
        const string Missing = "Gate: then branch of `n == Pin() + 5 ? …` (line 16) is reached by no verify row. ";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        using var coordinator = new LiveVerificationCoordinator(new NullPublisher(), configuredSeverities: null);
        foreach (var redacts in new[] { false, true, true, false })
        {
            workspace.UpdateDocument(Uri, redacts ? source.Replace("tag Credential\n", "tag Credential redacts\n", StringComparison.Ordinal) : source);
            await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
            await coordinator.WorkIdle.WaitAsync(Trulic.Testing.HangGuard.Bound);
            var missing = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri),
                d => d.Code?.String == DiagnosticCodes.UntakenOutcome);
            Assert.Equal((15, 28, Missing + (redacts
                    ? "An input reaches it, but the hint leaves it out, because a protected value decides it"
                    : "The inputs (n = 917338) reach it: `trulic compile fix` adds the row `(917338) == ___`, and the expected value is yours to state")),
                (missing.Range.Start.Line, missing.Range.Start.Character, missing.Message));
            Assert.Equal(redacts ? [] : ["Add verify row `(917338) == ___` to Gate, then state the result"], (await ActionsAsync(workspace, [missing])).Select(action => action.Title));
        }
        Assert.Equal(3, coordinator.SuggestionSolves);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task QuickFix_AddsTheRowTheMessageNames_AsCompileFixDoes(string newline)
    {
        var source = Source.ReplaceLineEndings(newline);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);

        var action = Assert.Single(await ActionsAsync(workspace, Suggesting));

        Assert.Equal("Add verify row `(-1000) == ___` to Sign, then state the result", action.Title);
        var edit = EditOf(action, workspace);
        Assert.Equal((11, 0, 11, 0, $"        (-1000) == ___{newline}"),
            (edit.Range.Start.Line, edit.Range.Start.Character, edit.Range.End.Line, edit.Range.End.Character, edit.NewText));
        Assert.Equal("""
            module M

            pure Sign(n: Integer): Integer
            {
                if (n < 0) {
                    return -1
                }
                return 1

                verify "sign" {
                    (3) == 1
                    (-1000) == ___
                }
            }

            """.ReplaceLineEndings(newline), Apply(source, edit));
        Assert.Empty(Trulic.Compiler.Syntax.TrulicParser.TryParse(Apply(source, edit)).Diagnostics);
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
        Assert.Equal("Add verify row `(-1000) == ___` to Sign, then state the result", action.Title);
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
            new Trulic.Compiler.Syntax.SourceLocation(8, 16))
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
        Assert.Equal("Add verify row `(-1000) == ___` to Sign, then state the result", action.Title);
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
        var twoSpace = """
            module M

            pure Sign(n: Integer): Integer
            {
              if (n < 0) {
                return -1
              }
              return 1
            }

            """.ReplaceLineEndings("\n");
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, twoSpace);
        workspace.ProjectConfig = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Formatting = new Trulic.Compiler.Formatting.FormattingOptions(IndentStyle: Trulic.Compiler.Formatting.IndentStyle.Spaces2),
        };

        var action = Assert.Single(await ActionsAsync(workspace, Suggesting));

        var edit = EditOf(action, workspace);
        Assert.Equal("""
            module M

            pure Sign(n: Integer): Integer
            {
              if (n < 0) {
                return -1
              }
              return 1

              verify "Sign" {
                (-1000) == ___
              }
            }

            """.ReplaceLineEndings("\n"), Apply(twoSpace, edit));
    }

    /// <summary>
    /// A verify block on one line, whose closing brace shares the line, gets
    /// the row as <c>trulic compile fix</c> gives it (review N16): planned on
    /// the formatted text, so the edit writes the document <c>compile fix</c>
    /// writes. The plan ran on the raw text alone and offered nothing.
    /// </summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task QuickFix_AddsTheRow_ToAVerifyBlockOnOneLine(string newline)
    {
        var oneLine = """
            module M

            pure Sign(n: Integer): Integer
            {
                if (n < 0) {
                    return -1
                }
                return 1

                verify "s" { (3) == 1 }
            }

            """.ReplaceLineEndings(newline);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, oneLine);

        var action = Assert.Single(await ActionsAsync(workspace, Suggesting));

        Assert.Equal("Add verify row `(-1000) == ___` to Sign, then state the result", action.Title);
        var edit = EditOf(action, workspace);
        Assert.Equal("""
            module M

            pure Sign(n: Integer): Integer
            {
                if (n < 0) {
                    return -1
                }
                return 1

                verify "s" {
                    (3) == 1
                    (-1000) == ___
                }
            }

            """.ReplaceLineEndings(newline), Apply(oneLine, edit));
        Assert.Empty(Trulic.Compiler.Syntax.TrulicParser.TryParse(Apply(oneLine, edit)).Diagnostics);
    }

    [Theory]
    [InlineData("s", " ")]
    [InlineData("s } {", " /* outside } { */ ")]
    public async Task InlineFunctionFix_PreservesAllSyntaxOutsideTheVerifySpan(string title, string trivia)
    {
        var header = "pure Sign(n: Integer): Integer { if (n < 0) { return -1; } return 1; ";
        var block = "verify \"" + title + "\" { (3) == 1 }";
        var body = "}";
        var source = "module M\n" + header + block + trivia + body + "\n";
        Assert.Empty(Trulic.Compiler.Syntax.TrulicParser.TryParse(source).Diagnostics);
        var compileFix = Assert.Single(Trulic.Verification.RowSuggestion.Rewrite([source]));
        Assert.Equal(1, compileFix.Applied);
        var shared = compileFix.Output;
        var rowMatch = System.Text.RegularExpressions.Regex.Match(shared, @"\((-?\d+)\) == ___");
        Assert.True(rowMatch.Success, $"Expected a suggested row in compile fix output:\n{shared}");
        Assert.True(long.Parse(rowMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) < 0);
        var suggestedRow = rowMatch.Value;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 9);
        var action = Assert.Single(await ActionsAsync(workspace, Suggesting, RowData("Sign", suggestedRow, source)));
        var edit = EditOf(action, workspace);
        var actual = Apply(source, edit);
        var expected = "module M\n" + header + "verify \"" + title + "\" {\n    (3) == 1\n    " + suggestedRow + "\n}" + trivia + body + "\n";
        Assert.Equal(expected, actual);
        Assert.Empty(Trulic.Compiler.Syntax.TrulicParser.TryParse(actual).Diagnostics);
        // Without its comments, each text formats to the same module.
        static string? Canonical(string text)
        {
            var bare = new System.Text.StringBuilder();
            foreach (var token in Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(text).Root.DescendantTokens())
            {
                foreach (var piece in token.LeadingTrivia)
                    bare.Append(piece.IsComment ? " " : piece.Text);
                bare.Append(token.Text);
                foreach (var piece in token.TrailingTrivia)
                    bare.Append(piece.IsComment ? " " : piece.Text);
            }
            return Trulic.Compiler.Formatting.Formatter.Format(bare.ToString()).Output;
        }
        Assert.NotNull(Canonical(actual));
        Assert.Equal(Canonical(shared), Canonical(actual));
    }

    [Fact]
    public async Task InlineFunctionWithoutABlock_GetsALocalizedInsertion()
    {
        const string source = "module M\npure Sign(n: Integer): Integer { if (n < 0) { return -1 } return 1 }\n";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 3);
        var action = Assert.Single(await ActionsAsync(workspace, Suggesting));
        var actual = Apply(source, EditOf(action, workspace));
        Assert.Equal("module M\npure Sign(n: Integer): Integer {\n    if (n < 0) { return -1 } return 1\n\n    verify \"Sign\" {\n        (-1000) == ___\n    }\n}\n", actual);
        Assert.Empty(Trulic.Compiler.Syntax.TrulicParser.TryParse(actual).Diagnostics);
    }

    private static readonly string TwoOneLineBlocks = """
        module M

        pure Sign(n: Integer): Integer
        {
            if (n < 0) {
                return -1
            }
            return 1

            verify "s" { (3) == 1 }
        }

        pure Neg(n: Integer): Integer
        {
            if (n > 10) {
                return 10
            }
            return n

            verify "n" { (3) == 3 }
        }

        """.ReplaceLineEndings("\n");

    /// <summary>
    /// Two one-line blocks each owe a row (review N23). The fix on a block
    /// whose closing brace shares its line edits only the lines formatting
    /// and the row change, in a document change that names the version it
    /// was planned for, and one response offers one such fix: applying it,
    /// asking again at the new version, and applying the next leaves the
    /// text <c>trulic compile fix</c> writes. The fix replaced the whole
    /// document in an unversioned change, and one response offered both: the
    /// second, applied after the first, dropped Sign's row and doubled the
    /// file's tail, and a fix applied after a keystroke dropped the
    /// keystroke.
    /// </summary>
    [Fact]
    public async Task TwoQuickFixes_OnOneLineBlocks_LeaveTheTextCompileFixWrites()
    {
        var compileFix = Assert.Single(Trulic.Verification.RowSuggestion.Rewrite([TwoOneLineBlocks]));
        Assert.Equal(2, compileFix.Applied);
        var signRowMatch = System.Text.RegularExpressions.Regex.Match(compileFix.Output, @"\((-?\d+)\) == ___");
        Assert.True(signRowMatch.Success, $"Expected Sign suggested row in:\n{compileFix.Output}");
        Assert.True(long.Parse(signRowMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) < 0);
        var signRow = signRowMatch.Value;

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, TwoOneLineBlocks, version: 1);

        var both = (await ActionsAsync(workspace, TwoDiagnostics(workspace, signRow))).ToList();
        Assert.Equal(2, both.Count);
        var first = both[0];
        Assert.Equal($"Add verify row `{signRow}` to Sign, then state the result", first.Title);
        var firstEdit = EditOf(first, workspace);
        Assert.Equal((9, 16, 9, 26), (firstEdit.Range.Start.Line, firstEdit.Range.Start.Character, firstEdit.Range.End.Line, firstEdit.Range.End.Character));
        workspace.UpdateDocument(Uri, Apply(TwoOneLineBlocks, firstEdit), version: 2);

        var second = Assert.Single(await ActionsAsync(workspace, [TwoDiagnostics(workspace, signRow)[1]]));
        Assert.Equal("Add verify row `(11) == ___` to Neg, then state the result", second.Title);
        var secondEdit = EditOf(second, workspace);
        workspace.UpdateDocument(Uri, Apply(workspace.GetDocumentContent(Uri)!, secondEdit), version: 3);

        Assert.Equal(compileFix.Output, workspace.GetDocumentContent(Uri));
    }

    /// <summary>
    /// A fix planned before a keystroke is one a client refuses (review
    /// N23): its document change names the version it was planned for.
    /// </summary>
    [Fact]
    public async Task AQuickFix_NamesTheVersionItWasPlannedFor()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, TwoOneLineBlocks, version: 7);

        var action = Assert.Single(await ActionsAsync(workspace, [TwoDiagnostics(workspace)[0]]));
        var change = Assert.Single(action.Edit!.DocumentChanges!);
        Assert.Equal(7, change.TextDocumentEdit!.TextDocument.Version);

        workspace.UpdateDocument(Uri, "// typed\n" + TwoOneLineBlocks, version: 8);
        Assert.NotEqual(workspace.GetDocumentVersion(Uri), change.TextDocumentEdit!.TextDocument.Version);
    }

    // TRULIC3005 on Sign and on Neg, each with its row and the hash of its
    // function's entry over the workspace's text, as the server publishes
    // them.
    private static LspDiagnostic[] TwoDiagnostics(TrulicWorkspace workspace, string signRow = "(-1000) == ___")
    {
        var text = workspace.GetDocumentContent(Uri)!;
        LspDiagnostic At(string function, string row) => new()
        {
            Code = DiagnosticCodes.UntakenOutcome,
            Message = $"{function}: then branch is reached by no verify row",
            Range = new LspRange(new Position(0, 0), new Position(0, 1)),
            Data = RowData(function, row, text),
        };
        return [At("Sign", signRow), At("Neg", "(11) == ___")];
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
    public async Task QuickFix_RemainsAvailableDespiteAnIgnoredOverride()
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

        Assert.Single(await ActionsAsync(workspace, Suggesting));
    }

    // The one edit of a fix: a single document change, for this document,
    // at the version the workspace has, as a client applies only then.
    private static TextEdit EditOf(CodeAction action, TrulicWorkspace workspace)
    {
        Assert.Null(action.Edit!.Changes);
        var change = Assert.Single(action.Edit.DocumentChanges!).TextDocumentEdit!;
        Assert.Equal(DocumentUri.From(Uri), change.TextDocument.Uri);
        Assert.Equal(workspace.GetDocumentVersion(Uri), change.TextDocument.Version);
        return Assert.Single(change.Edits);
    }

    [Fact]
    public void ExpandingAnInlineBlock_KeepsTheLineBreaksInItsComment()
    {
        const string source = "module M\r\npure F(n: Integer): Integer\r\n{\r\n    return n\r\n\r\n    verify \"f\" { (1) == 1 /* C\r\nD */ }\r\n}\r\n";
        var module = Trulic.Compiler.Syntax.TrulicParser.TryParse(source).Module!;

        var edit = DiagnosticFixes.SuggestedRowEdit(Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source), module, "F", "(2) == ___", null);

        Assert.NotNull(edit);
        var updated = Trulic.Compiler.Syntax.Tree.TextChange.Apply(source, [edit.Value]);
        Assert.Contains("/* C\r\nD */", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\r", updated, StringComparison.Ordinal);
        Assert.DoesNotMatch("(?<!\r)\n", updated);
        Assert.Contains("(2) == ___", updated, StringComparison.Ordinal);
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
