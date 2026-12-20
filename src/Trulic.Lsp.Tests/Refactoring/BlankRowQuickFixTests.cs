using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// The quick fixes on TRULIC3001 and TRULIC3002 (#1880): a function with no happy-path row, or with a rejection
/// no row shows, gets a row that names each parameter and declared capability and leaves every value blank. The
/// blank keeps the build red, so the draft earns no evidence until the author states the row.
/// </summary>
public class BlankRowQuickFixTests
{
    private const string Uri = "file:///fees.trulic";

    private static async Task<List<CodeAction>> FixesAsync(TrulicWorkspace workspace, string code)
    {
        var diagnostics = workspace.GetDiagnostics(Uri)
            .Where(d => d.Code == code)
            .Select(d => new LspDiagnostic
            {
                Code = d.Code,
                Message = d.Message,
                Range = new LspRange(
                    new Position(d.Location.Line - 1, d.Location.Column - 1),
                    new Position(d.Location.Line - 1, d.Location.Column - 1 + d.Length)),
            })
            .ToArray();
        Assert.True(diagnostics.Length > 0, string.Join("\n", workspace.GetDiagnostics(Uri).Select(d => $"{d.Code}@{d.Location.Line} {d.Message}")));
        var result = await new TrulicCodeActionHandler(workspace).Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                Range = diagnostics[0].Range,
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostics) },
            },
            CancellationToken.None);
        return [.. (result ?? new CommandOrCodeActionContainer())
            .Where(i => i.IsCodeAction && i.CodeAction!.Kind == CodeActionKind.QuickFix)
            .Select(i => i.CodeAction!)];
    }

    private static string Apply(string source, CodeAction action)
    {
        var edit = Assert.Single(Assert.Single(action.Edit!.DocumentEdits()).Value);
        var lines = source.Split('\n');
        int Offset(Position p) => lines.Take(p.Line).Sum(l => l.Length + 1) + p.Character;
        return source[..Offset(edit.Range.Start)] + edit.NewText + source[Offset(edit.Range.End)..];
    }

    /// <summary>The errors of <paramref name="source"/>, by code and line.</summary>
    private static IReadOnlyList<string> Errors(string source)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        return [.. workspace.GetDiagnostics(Uri).Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => $"{d.Code}@{d.Location.Line}")];
    }

    [Fact]
    public async Task AFunctionWithNoRow_GetsABlock_ThatNamesEachInputAndCapability()
    {
        var source = """
            module Test.Fees

            contextual Fee(weight: Integer, zone: Integer): Boolean
              using [Moment]
            {
              return weight * zone > 10 && Moment > "2026-01-01T00:00:00Z"
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);

        var fix = Assert.Single(await FixesAsync(workspace, DiagnosticCodes.MissingHappyPathVerification));

        Assert.Equal("Add a verify block to Fee with the row `(weight: ___, zone: ___, Moment: ___) == ___`, then state its inputs and result", fix.Title);
        var fixedSource = Apply(source, fix);
        Assert.Equal(source.Replace(
            "  return weight * zone > 10 && Moment > \"2026-01-01T00:00:00Z\"\n",
            "  return weight * zone > 10 && Moment > \"2026-01-01T00:00:00Z\"\n\n  verify \"Fee\" {\n    (weight: ___, zone: ___, Moment: ___) == ___\n  }\n",
            StringComparison.Ordinal), fixedSource);
        Assert.Equal(Enumerable.Repeat($"{DiagnosticCodes.UndefinedSymbol}@9", 4), Errors(fixedSource));
    }

    [Fact]
    public async Task ARejectionNoRowShows_GetsARow_ThatNamesTheKind_AndLeavesTheInputsBlank()
    {
        var source = """
            module Test.Fees

            error FeeError {
              TooSmall
            }

            pure Fee(amount: Integer): Integer
              rejects FeeError
            {
              return match amount > 0 {
                true => amount * 2
                false => reject FeeError.TooSmall
              }

              verify "fee" {
                (amount: 3) == 6
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);

        var fix = Assert.Single(await FixesAsync(workspace, DiagnosticCodes.MissingRejectionVerification));

        Assert.Equal("Add verify row `(amount: ___) rejects TooSmall` to Fee, then state its inputs", fix.Title);
        var fixedSource = Apply(source, fix);
        Assert.Equal(source.Replace(
            "    (amount: 3) == 6\n",
            "    (amount: 3) == 6\n    (amount: ___) rejects TooSmall\n", StringComparison.Ordinal), fixedSource);
        Assert.Equal([$"{DiagnosticCodes.UndefinedSymbol}@17"], Errors(fixedSource));
    }
}
