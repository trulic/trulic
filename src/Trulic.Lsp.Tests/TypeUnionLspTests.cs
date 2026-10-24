using Trulic.Lsp.Handlers;
using CompKind = Trulic.Lsp.Handlers.CompletionItemKind;

namespace Trulic.Lsp.Tests;

/// <summary>
/// A union that lists types as its cases in the editor (#1241, D8): the head
/// of a <c>match</c> arm completes to the subject's cases, type cases by the
/// name a pattern writes and inline cases by their own, and a hover on the
/// value a type case binds shows the case's type.
/// </summary>
public class TypeUnionLspTests
{
    private const string Uri = "file:///tender.trulic";
    private const char Marker = '‸';

    private static (TrulicWorkspace Workspace, int Line, int Column) Open(string arms)
    {
        var lines = $$"""
            module Test.Tender

            shape Card {
              Number: Integer
            }

            shape Invoice {
              Total: Integer
            }

            union Tender(Card, List<Integer>) {
              Cash(Amount: Integer)
            }

            pure Amount(t: Tender): Integer
            {
              return match t {
            {{arms}}
              };
            }
            """.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(Marker));
        var column = lines[line].IndexOf(Marker) + 1;
        var source = string.Join('\n', lines).Replace(Marker.ToString(), "", StringComparison.Ordinal);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        return (workspace, line + 1, column);
    }

    [Fact]
    public void AnArmHead_CompletesToTheSubjectsCases_TypeCasesByTheirPatternName()
    {
        var (workspace, line, column) = Open("""
                Card c => c.Number
                ‸
                _ => 0
            """);

        var completions = CompletionProvider.GetCompletions(workspace, Uri, line, column);

        Assert.Equal(
            ["Card:Type", "List<Integer>:Type", "Cash:EnumMember"],
            completions.Select(c => $"{c.Label}:{c.Kind}"));
        Assert.Equal("type case of Tender", completions[0].Detail);
    }

    [Fact]
    public void AnArmBody_IsNoArmHead_AndCompletesAsABody()
    {
        var (workspace, line, column) = Open("""
                Card c => ‸c.Number
                _ => 0
            """);

        var completions = CompletionProvider.GetCompletions(workspace, Uri, line, column);

        Assert.DoesNotContain(completions, c => c.Label == "List<Integer>");
        Assert.Contains(completions, c => c.Label == "let" && c.Kind == CompKind.Keyword);
    }

    [Fact]
    public void TheValueATypeCaseBinds_HoversAsTheCaseType()
    {
        var (workspace, line, column) = Open("""
                Card c => ‸c.Number
                List<Integer> xs => xs.length
                Cash(amount) => amount
            """);

        var hover = HoverProvider.GetHover(workspace, Uri, line, column);

        Assert.NotNull(hover);
        Assert.Equal("```trulic\nCard\n```", hover.Markdown);
    }
}
