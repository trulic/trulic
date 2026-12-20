using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Handlers;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>The editor offers a quick fix for each retired row form (#1673). The fix for <c>is v</c> is preferred, as
/// <c>trulic compile fix</c> makes it. A fix that drops a tag claim or turns an entity comparison into a pattern
/// changes what the row checks, so the editor offers it without preferring it, one row at a time.</summary>
public class RowExpectationQuickFixTests
{
    private const string Uri = "file:///row-fix.trulic";

    private static string Module(string row) => $$"""
        module Test.Rows

        tag Sensitive propagates

        entity Invoice {
          Id: Integer
          Paid: Boolean

          example Open {
            Id: 1
            Paid: false
          }
        }

        pure Echo(x: @Sensitive String): String
        {
          return x

          verify "echo" { ("yes") == "yes" }
        }

        pure Pay(i: Invoice): Invoice
        {
          return i with { Paid: true }

          verify "row" { {{row}} }
        }
        """;

    [Theory]
    [InlineData("(Invoice.Open) is Invoice.Open", DiagnosticCodes.RetiredIsComparison, "Write `==`", true,
        "(Invoice.Open) == Invoice.Open")]
    [InlineData("(Invoice.Open) is Invoice.Open not tagged [@Sensitive]", DiagnosticCodes.RowTagClaim,
        "Remove the tag claim and keep only the value check", false, "(Invoice.Open) == Invoice.Open")]
    [InlineData("(Invoice.Open) == Invoice { Id: 1, Paid: true }", DiagnosticCodes.IgnoredEntityField,
        "Check the written fields with `is { … }`", false, "(Invoice.Open) is { Id: 1, Paid: true }")]
    public void EachRetiredForm_HasOneQuickFix(string row, string code, string title, bool preferred, string fixedRow)
    {
        var source = Module(row);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 1);
        var finding = Assert.Single(workspace.GetDiagnostics(Uri), d => d.Severity == CompilerSeverity.Error);
        Assert.Equal(code, finding.Code);

        var action = Assert.Single(new TrulicCodeActionHandler(workspace).SourceFixActions(Uri,
            new Container<LspDiagnostic>(DiagnosticsPublisher.ConvertDiagnostics([finding])))).CodeAction!;
        Assert.Equal((title, CodeActionKind.QuickFix, preferred), (action.Title, action.Kind, action.IsPreferred));

        var document = Assert.Single(action.Edit!.DocumentChanges!).TextDocumentEdit!;
        var lines = source.Split('\n');
        int Offset(Position position) => lines.Take(position.Line).Sum(line => line.Length + 1) + position.Character;
        var repaired = source;
        foreach (var edit in document.Edits.OrderByDescending(edit => Offset(edit.Range.Start)))
            repaired = repaired[..Offset(edit.Range.Start)] + edit.NewText + repaired[Offset(edit.Range.End)..];
        Assert.Equal(Module(fixedRow), repaired);

        workspace.OpenDocument(Uri, repaired, version: 2);
        Assert.DoesNotContain(workspace.GetDiagnostics(Uri), d => d.Severity == CompilerSeverity.Error);
    }
}
