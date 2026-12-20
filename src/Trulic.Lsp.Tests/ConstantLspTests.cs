using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Handlers;
using CompKind = Trulic.Lsp.Handlers.CompletionItemKind;

namespace Trulic.Lsp.Tests;

/// <summary>A module constant (#1674) in the editor: an outline entry, a hover that prints the declaration, completion
/// in a body, a value colour where a rule reads it, go-to-definition from a read, and a bound that updates the
/// warnings of the rules that read it (#1987).</summary>
public class ConstantLspTests
{
    private const string Uri = "file:///limits.trulic";

    private const string Source = """
        module Test.Limits

        /// Orders above this total need a manager.
        const ApprovalLimit: Integer = BaseLimit * 2

        private const BaseLimit: Integer = 10

        pure NeedsApproval(total: Integer): Boolean {
            return total > ApprovalLimit
        }
        """;

    private static TrulicWorkspace Open()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);
        return workspace;
    }

    [Fact]
    public void DocumentSymbols_ListEachConstantAsAConstant()
    {
        var symbols = DocumentSymbolExtractor.Extract(Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(Source));

        Assert.Equal(
            [("ApprovalLimit", SymbolKind.Constant), ("BaseLimit", SymbolKind.Constant), ("NeedsApproval", SymbolKind.Function)],
            symbols[0].Children!.Select(s => (s.Name, s.Kind)));
    }

    [Fact]
    public void Hover_OnARead_PrintsTheDeclarationAndItsDocs()
    {
        // "ApprovalLimit" in `return total > ApprovalLimit`.
        var result = HoverProvider.GetHover(Open(), Uri, 9, 20);

        Assert.Equal(
            "```trulic\nconst ApprovalLimit: Integer = BaseLimit * 2\n```\n---\nOrders above this total need a manager.\n",
            result!.Markdown.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Completion_InABody_OffersEachConstantAsAConstant()
    {
        var completions = CompletionProvider.GetCompletions(Open(), Uri, 9, 20);

        Assert.Equal(
            [("ApprovalLimit", CompKind.Constant), ("BaseLimit", CompKind.Constant)],
            completions.Where(c => c.Label is "ApprovalLimit" or "BaseLimit").Select(c => (c.Label, c.Kind)).OrderBy(c => c.Label));
    }

    [Fact]
    public void SemanticTokens_ColourAReadAsAValue()
    {
        var workspace = Open();
        var encoded = SemanticTokensEncoder.Encode(
            workspace.GetTokens(Uri), workspace.GetSymbolTable(Uri), workspace.GetDocumentSource(Uri)!.Tree);

        var (line, column) = (0, 0);
        int? read = null;
        for (var i = 0; i + 4 < encoded.Count; i += 5)
        {
            line += encoded[i];
            column = encoded[i] == 0 ? column + encoded[i + 1] : encoded[i + 1];
            if ((line, column) == (8, 19))
                read = encoded[i + 3];
        }
        Assert.Equal(TrulicSemanticTokenTypes.Variable, read);
    }

    [Fact]
    public void Definition_FromARead_ReachesTheDeclaration()
    {
        var result = DefinitionResolver.Resolve(Open(), Uri, 9, 20);

        Assert.Equal(new DefinitionResult(Uri, 4, 1), result);
    }

    [Fact]
    public void AnEditToAnImportedBound_UpdatesTheReadersWarnings()
    {
        const string reader = """
            module Test.Band

            import Test.Bound { Limit }

            pure Band(n: Integer): Integer {
                return match n {
                    < 10 => 1
                    >= Limit => 2
                }
            }

            pure Banded(n: Integer): Integer {
                return match n {
                    < 10 => 1
                    >= Limit => 2
                    _ => 3
                }
            }
            """;
        static string Bound(int value) => $"module Test.Bound\n\nconst Limit: Integer = {value}\n";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///bound.trulic", Bound(10), version: 1);
        workspace.OpenDocument("file:///band.trulic", reader, version: 1);
        (bool Gap, bool Shadowed) Warns()
        {
            var codes = workspace.GetDiagnostics("file:///band.trulic").Select(d => d.Code).ToList();
            return (codes.Contains(Trulic.Compiler.Diagnostics.DiagnosticCodes.NonExhaustiveMatch),
                codes.Contains(Trulic.Compiler.Diagnostics.DiagnosticCodes.UnreachableMatchArm));
        }

        var closed = Warns();
        workspace.UpdateDocument("file:///bound.trulic", Bound(11), version: 2);
        var open = Warns();
        workspace.UpdateDocument("file:///bound.trulic", Bound(10), version: 3);

        Assert.Equal(((false, true), (true, false), (false, true)), (closed, open, Warns()));
    }
}
