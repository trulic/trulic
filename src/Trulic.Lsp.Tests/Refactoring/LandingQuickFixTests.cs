using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Refactoring;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// The two quick fixes on an unproven landing, TRULIC3020 (#751, R2.6): one
/// declares the rejection with the row Z3's counterexample gives, and one
/// handles it with <c>match Alias(value)</c>. Both read the message the
/// landing gate writes; each result is a module the build accepts.
/// </summary>
public class LandingQuickFixTests
{
    private const string Uri = "file:///landing.trulic";

    // As the editor shows it: the gate's row carries the remedies after the
    // first line, and the reading stops at that line.
    private const string Counterexample =
        "`i` may not be a valid WireId: Z3 found it can be -1, which fails `value >= 0` (WireId.OutOfRange).\n"
        + "Remedies, in order: 1) take `i` as a `WireId` parameter, so the caller lands it; "
        + "2) guard the landing with `if (i >= 0) { … }`; "
        + "3) handle it with `match WireId(i) { WireId.OutOfRange => …  w => … }`; "
        + "4) declare the rejection: `rejects WireId.OutOfRange`.";

    // The landing `i` is on (1-based) line 11, column 19: LSP (10, 18).
    private const string Source = """
        module Test.Landing

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        pure Bare(i: Integer): Integer
          verify "rows" {
            (1) == 1
          }
        {
          let w: WireId = i;
          return w.Value;
        }
        """;

    [Fact]
    public void ACounterexample_IsRead()
    {
        var reading = LandingQuickFixes.Read(Counterexample);

        Assert.NotNull(reading);
        Assert.Equal("i", reading.Expression);
        Assert.Equal("WireId", reading.Alias);
        Assert.Equal("WireId.OutOfRange", reading.Rejection);
        Assert.Equal("-1", Assert.Single(reading.Inputs, kv => kv.Key == "i").Value);
    }

    [Fact]
    public void ACounterexampleOverSeveralInputs_IsRead()
    {
        var reading = LandingQuickFixes.Read(
            "`a - b` may not be a valid WireId: Z3 found that for a = 0, b = 1 it is -1, which fails `value >= 0` (WireId.OutOfRange).");

        Assert.NotNull(reading);
        Assert.Equal("a - b", reading.Expression);
        Assert.Equal("0", reading.Inputs["a"]);
        Assert.Equal("1", reading.Inputs["b"]);
    }

    [Fact]
    public void ALandingZ3CannotRead_HasNoRejectionToDeclare()
    {
        var reading = LandingQuickFixes.Read(
            "cannot prove that `x` is a valid WireId: Z3 does not read what `xs.filter(x => x >= 0)` holds beyond its element type.");

        Assert.NotNull(reading);
        Assert.Equal("x", reading.Expression);
        Assert.Equal("WireId", reading.Alias);
        Assert.Null(reading.Rejection);
        Assert.Null(LandingQuickFixes.Read("expected 4 got 5"));
    }

    private static async Task<List<CodeAction>> LandingActionsAsync(string message)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);
        var diagnostic = new LspDiagnostic
        {
            Code = "TRULIC3020",
            Message = message,
            Range = new LspRange(new Position(10, 18), new Position(10, 19)),
        };
        var handler = new TrulicCodeActionHandler(workspace);
        var result = await handler.Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                Range = new LspRange(new Position(10, 18), new Position(10, 18)),
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostic) },
            },
            CancellationToken.None);
        return [.. (result ?? new CommandOrCodeActionContainer())
            .Where(i => i.IsCodeAction && i.CodeAction!.Kind == CodeActionKind.QuickFix
                && i.CodeAction.Diagnostics?.Any(d => d.Code?.String == "TRULIC3020") == true)
            .Select(i => i.CodeAction!)];
    }

    /// <summary>Applies the edits from the last position to the first, so
    /// each edit's range still names the text it replaces.</summary>
    private static string Apply(string source, CodeAction action)
    {
        var edits = Assert.Single(action.Edit!.Changes!).Value
            .OrderByDescending(e => e.Range.Start.Line)
            .ThenByDescending(e => e.Range.Start.Character);
        foreach (var edit in edits)
        {
            var lines = source.Split('\n');
            int Offset(Position p) => lines.Take(p.Line).Sum(l => l.Length + 1) + p.Character;
            var start = Offset(edit.Range.Start);
            source = source[..start] + edit.NewText + source[Offset(edit.Range.End)..];
        }
        return source;
    }

    [Fact]
    public async Task DeclaringTheRejection_AddsTheClauseAndTheWitnessRow()
    {
        var action = Assert.Single(await LandingActionsAsync(Counterexample), a => a.Title.StartsWith("Declare", StringComparison.Ordinal));

        Assert.Equal("Declare `rejects WireId.OutOfRange` on Bare and add the row `(-1) rejects WireId.OutOfRange`", action.Title);
        Assert.Equal(
            """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Bare(i: Integer): Integer
              rejects WireId.OutOfRange
              verify "rows" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
            {
              let w: WireId = i;
              return w.Value;
            }
            """,
            Apply(Source, action));
    }

    [Fact]
    public async Task HandlingTheRejection_WrapsTheValueInAMatch()
    {
        var action = Assert.Single(await LandingActionsAsync(Counterexample), a => a.Title.StartsWith("Handle", StringComparison.Ordinal));

        Assert.Equal("Handle `WireId.OutOfRange`: wrap `i` in `match WireId(…)`", action.Title);
        Assert.Equal(
            """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Bare(i: Integer): Integer
              verify "rows" {
                (1) == 1
              }
            {
              let w: WireId = match WireId(i) {
                WireId.OutOfRange => 0
                landed => landed
              };
              return w.Value;
            }
            """,
            Apply(Source, action));
    }

    [Fact]
    public async Task ALandingZ3CannotRead_GetsNoFix()
    {
        // Without a counterexample there is no rejection to name and no row
        // to witness it; the author chooses the remedy.
        Assert.Empty(await LandingActionsAsync(
            "cannot prove that `i` is a valid WireId: Z3 does not read the condition that leads here."));
    }
}
