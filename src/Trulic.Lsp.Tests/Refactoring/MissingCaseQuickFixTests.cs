using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// The quick fix on TRULIC2077 (#1880): a variant match that leaves cases uncovered gets one arm per missing case
/// after its written arms, each with the blank <c>___</c> for its result. The arms keep their order and guards, and
/// the fix never adds a catch-all, which would hide a case the union gains later.
/// </summary>
public class MissingCaseQuickFixTests
{
    private const string Uri = "file:///match.trulic";

    private static async Task<List<CodeAction>> FixesAsync(TrulicWorkspace workspace)
    {
        var diagnostics = workspace.GetDiagnostics(Uri)
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch)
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

    private static async Task<(CodeAction Fix, string Fixed)> FixAsync(string source)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        var fix = Assert.Single(await FixesAsync(workspace));
        return (fix, Apply(source, fix));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task TheMissingCases_FollowTheWrittenArms_WithABlankResult(string newline)
    {
        var source = """
            module Test.Parcel

            union Size {
              Small
              Medium
              Large
            }

            pure Fee(size: Size): Integer {
              return match size {
                Small => 3
              }
              verify "fee" { (Size.Small) == 3 }
            }
            """.ReplaceLineEndings(newline);

        var (fix, fixedSource) = await FixAsync(source);

        Assert.Equal("Add the missing cases `Medium`, `Large`, then state their results", fix.Title);
        Assert.Equal(source.Replace(
            $"    Small => 3{newline}",
            $"    Small => 3{newline}    Medium => ___{newline}    Large => ___{newline}", StringComparison.Ordinal), fixedSource);
        // A blank result keeps the build red until the author states it.
        Assert.Equal([$"{DiagnosticCodes.UndefinedSymbol}@12", $"{DiagnosticCodes.UndefinedSymbol}@13"], Errors(fixedSource));
    }

    [Fact]
    public async Task AGuardedArm_KeepsItsPlace_AndAPayloadCase_IgnoresEachFieldByName()
    {
        var source = """
            module Test.Tender

            union Tender {
              Cash(Note: String)
              Card(Number: String, Expiry: Integer)
              Voucher
            }

            pure Fee(t: Tender): Integer {
              return match t {
                Cash(n) when n == "" => 1
                Cash(_) => 0
              }
              verify "fee" { (Tender.Cash("")) == 1 }
            }
            """;

        var (fix, fixedSource) = await FixAsync(source);

        Assert.Equal("Add the missing cases `Card`, `Voucher`, then state their results", fix.Title);
        Assert.Equal(source.Replace(
            "    Cash(_) => 0\n",
            "    Cash(_) => 0\n    Card { Number: _, Expiry: _ } => ___\n    Voucher => ___\n", StringComparison.Ordinal), fixedSource);
        Assert.Equal([$"{DiagnosticCodes.UndefinedSymbol}@13", $"{DiagnosticCodes.UndefinedSymbol}@14"], Errors(fixedSource));
    }

    [Fact]
    public async Task AMissingTypeCase_IsNamedByItsType_AndAOneFieldCase_IgnoresItsField()
    {
        var source = """
            module Test.Pay

            shape Card {
              Number: Integer
            }

            shape Invoice {
              Total: Integer
            }

            union Pay(Card, Invoice) {
              Cash(Amount: Integer)
            }

            pure Number(p: Pay): Integer {
              return match p {
                Card c => c.Number
              }
              verify "fee" { (Card { Number: 4 }) == 4 }
            }
            """;

        var (fix, fixedSource) = await FixAsync(source);

        Assert.Equal("Add the missing cases `Invoice`, `Cash`, then state their results", fix.Title);
        Assert.Equal(source.Replace(
            "    Card c => c.Number\n",
            "    Card c => c.Number\n    Invoice => ___\n    Cash(_) => ___\n", StringComparison.Ordinal), fixedSource);
        Assert.Equal([$"{DiagnosticCodes.UndefinedSymbol}@18", $"{DiagnosticCodes.UndefinedSymbol}@19"], Errors(fixedSource));
    }
}
