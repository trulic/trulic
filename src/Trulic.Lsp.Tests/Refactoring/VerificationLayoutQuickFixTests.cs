using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Handlers;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>The editor's quick fixes for a layout or spelling that <c>trulic compile fix</c> rewrites make the same move
/// (ADR-0073, ADR-0081).</summary>
public class VerificationLayoutQuickFixTests
{
    private const string Uri = "file:///layout-fix.trulic";

    [Fact]
    public void VerificationBeforeTheBody_HasAQuickFix_ThatMovesItLastIntoTheBody()
    {
        const string source = """
            module Test.Layout

            /// Doubles a number.
            pure Double(n: Integer): Integer
              // The rows a reader checks first.
              verify "doubles" { (2) == 4 }
            {
              return n * 2
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 7);
        var finding = Assert.Single(workspace.GetDiagnostics(Uri), d => d.Severity == CompilerSeverity.Error);
        Assert.Equal(DiagnosticCodes.VerificationBeforeBody, finding.Code);

        var action = Assert.Single(new TrulicCodeActionHandler(workspace).SourceFixActions(Uri,
            new Container<LspDiagnostic>(
                DiagnosticsPublisher.ConvertDiagnostics([finding])))).CodeAction!;
        Assert.Equal(("Move the verification into the body", CodeActionKind.QuickFix), (action.Title, action.Kind));
        var document = Assert.Single(action.Edit!.DocumentChanges!).TextDocumentEdit!;
        var lines = source.Split('\n');
        int Offset(Position position) => lines.Take(position.Line).Sum(line => line.Length + 1) + position.Character;
        var moved = source;
        foreach (var edit in document.Edits.OrderByDescending(edit => Offset(edit.Range.Start)))
            moved = moved[..Offset(edit.Range.Start)] + edit.NewText + moved[Offset(edit.Range.End)..];

        Assert.Equal("""
            module Test.Layout

            /// Doubles a number.
            pure Double(n: Integer): Integer
            {
              return n * 2

              // The rows a reader checks first.
              verify "doubles" { (2) == 4 }
            }
            """, moved);
        workspace.OpenDocument(Uri, moved, version: 8);
        Assert.DoesNotContain(workspace.GetDiagnostics(Uri), d => d.Severity == CompilerSeverity.Error);
    }

    [Fact]
    public void ARowLeadingIt_HasAQuickFix_ThatDeletesTheIt()
    {
        const string source = """
            module Test.Leading

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "doubles" { it(2) == it(1) * 2 }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 3);
        var finding = Assert.Single(workspace.GetDiagnostics(Uri), d => d.Severity == CompilerSeverity.Error);
        Assert.Equal(DiagnosticCodes.RowLeadingSubject, finding.Code);

        var action = Assert.Single(new TrulicCodeActionHandler(workspace).SourceFixActions(Uri,
            new Container<LspDiagnostic>(DiagnosticsPublisher.ConvertDiagnostics([finding])))).CodeAction!;
        Assert.Equal(("Start the row with `(`", CodeActionKind.QuickFix), (action.Title, action.Kind));
        var edit = Assert.Single(Assert.Single(action.Edit!.DocumentChanges!).TextDocumentEdit!.Edits);
        Assert.Equal(((6, 21), (6, 23), ""), ((edit.Range.Start.Line, edit.Range.Start.Character), (edit.Range.End.Line, edit.Range.End.Character), edit.NewText));
        var fixedSource = source.Replace("{ it(2) ==", "{ (2) ==", StringComparison.Ordinal);
        workspace.OpenDocument(Uri, fixedSource, version: 4);
        Assert.DoesNotContain(workspace.GetDiagnostics(Uri), d => d.Severity == CompilerSeverity.Error);
    }

    [Fact]
    public void TheRetiredTableKeyword_HasAQuickFix_ThatWritesAMatch()
    {
        const string source = """
            module Test.Retired

            pure Fee(kg: Integer): Integer
            {
              return table (kg) {
                (< -1) => 0 // a refund
                (_) => 5
              }

              verify "fees" { (-2) == 0
                (3) == 5 }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 5);
        var finding = Assert.Single(workspace.GetDiagnostics(Uri), d => d.Severity == CompilerSeverity.Error);
        Assert.Equal(DiagnosticCodes.RetiredTableKeyword, finding.Code);

        var action = Assert.Single(new TrulicCodeActionHandler(workspace).SourceFixActions(Uri,
            new Container<LspDiagnostic>(DiagnosticsPublisher.ConvertDiagnostics([finding])))).CodeAction!;
        Assert.Equal(("Write `match`", CodeActionKind.QuickFix, true), (action.Title, action.Kind, action.IsPreferred));
        var document = Assert.Single(action.Edit!.DocumentChanges!).TextDocumentEdit!;
        var lines = source.Split('\n');
        int Offset(Position position) => lines.Take(position.Line).Sum(line => line.Length + 1) + position.Character;
        var written = source;
        foreach (var edit in document.Edits.OrderByDescending(edit => Offset(edit.Range.Start)))
            written = written[..Offset(edit.Range.Start)] + edit.NewText + written[Offset(edit.Range.End)..];

        Assert.Equal(source.Replace("table (kg) {", "match kg {", StringComparison.Ordinal)
            .Replace("(< -1) => 0", "< -1 => 0", StringComparison.Ordinal)
            .Replace("(_) => 5", "_ => 5", StringComparison.Ordinal), written);
        workspace.OpenDocument(Uri, written, version: 6);
        Assert.DoesNotContain(workspace.GetDiagnostics(Uri), d => d.Severity == CompilerSeverity.Error);
    }
}
