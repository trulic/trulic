using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;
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
    public void AnArmHead_CompletesToTheRemainingCases_TypeCasesByTheirPatternName()
    {
        var (workspace, line, column) = Open("""
                Card c => c.Number
                ‸
                _ => 0
            """);

        var completions = CompletionProvider.GetCompletions(workspace, Uri, line, column);

        // An earlier arm takes `Card`, so only the remaining cases are offered.
        Assert.Equal(
            ["List<Integer>:Type", "Cash:EnumMember"],
            completions.Select(c => $"{c.Label}:{c.Kind}"));
        Assert.Equal("type case of Tender", completions[0].Detail);
    }

    /// <summary>
    /// Where the cases are offered: at an arm's head, also just after the
    /// opening brace on the <c>match</c> line, and nowhere else: not on the
    /// subject, not inside a guard, not after a pattern's first token, and
    /// not in a <c>match</c> whose subject is no union.
    /// </summary>
    [Theory]
    [InlineData("return match t {‸\n  Card c => 1\n  _ => 0\n};", true)]
    [InlineData("return match t‸ {\n  Card c => 1\n  _ => 0\n};", false)]
    [InlineData("return match t {\n  Card c when c.Number > ‸0 => 1\n  _ => 0\n};", false)]
    [InlineData("return match t {\n  Card ‸c => 1\n  _ => 0\n};", false)]
    [InlineData("let n = 1;\nreturn match n {\n  ‸\n  _ => 0\n};", false)]
    public void TheCases_AreOfferedAtAnArmsHeadOnly(string body, bool offered)
    {
        var lines = ("""
            module Test.Tender

            shape Card {
              Number: Integer
            }

            union Tender(Card, List<Integer>) {
              Cash(Amount: Integer)
            }

            pure Amount(t: Tender): Integer
            {
            """ + "\n" + body + "\n}").Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(Marker));
        var column = lines[line].IndexOf(Marker) + 1;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, string.Join('\n', lines).Replace(Marker.ToString(), "", StringComparison.Ordinal));

        var completions = CompletionProvider.GetCompletions(workspace, Uri, line + 1, column);

        Assert.Equal(offered, completions.Any(c => c.Label == "List<Integer>"));
    }

    /// <summary>An arm body completes as a value: it offers the value its own pattern binds, at the type of its case,
    /// and no binder of a sibling arm, also while the body is not written yet (#1980).</summary>
    [Theory]
    [InlineData("    Card c => ‸c.Number\n    List<Integer> l => 0\n    Cash(a) => a", "c: Card, t: Tender")]
    [InlineData("    Card c => ‸\n    List<Integer> l => 0\n    Cash(a) => a", "c: Card, t: Tender")]
    [InlineData("    Card c => c.Number\n    List<Integer> l => ‸0\n    Cash(a) => a", "l: List<Integer>, t: Tender")]
    [InlineData("    Card c => c.Number\n    List<Integer> l => 0\n    Cash k => ‸k.Amount", "k: Tender.Cash, t: Tender")]
    public void AnArmBody_OffersTheValueItsOwnPatternBinds(string arms, string locals)
    {
        var (workspace, line, column) = Open(arms);

        var completions = CompletionProvider.GetCompletions(workspace, Uri, line, column);

        Assert.Equal(locals, string.Join(", ", completions
            .Where(c => c.Kind == CompKind.Variable)
            .Select(c => $"{c.Label}: {c.Detail}")
            .Order(StringComparer.Ordinal)));
        Assert.DoesNotContain(completions, c => c.Label is "List<Integer>" or "let");
    }

    [Fact]
    public void TheValueATypeCaseBinds_CompletesToTheFieldsOfItsCase()
    {
        var (workspace, line, column) = Open("""
                Card c => c.‸Number
                _ => 0
            """);

        var completions = CompletionProvider.GetCompletions(workspace, Uri, line, column);

        Assert.Equal(["Number"], completions.Select(c => c.Label));
    }

    [Fact]
    public void TheValueATypeCaseBinds_HoversAsTheCaseType()
    {
        var (workspace, line, column) = Open("""
                Card c => ‸c.Number
                List<Integer> xs => xs.Length
                Cash(amount) => amount
            """);

        var hover = HoverProvider.GetHover(workspace, Uri, line, column);

        Assert.NotNull(hover);
        Assert.Equal("```trulic\nCard\n```", hover.Markdown);
    }

    /// <summary>
    /// A name a type case binds reads the fields of the type the case holds
    /// (#1241): <c>Card c</c> binds a <c>Card</c>, and <c>Card { Owner: o }</c>
    /// binds the card's <c>Owner</c>, as an inline case's payload binder
    /// reads its field. So renaming the field a body reads off such a name
    /// renames that read too, as it does through an inline case's binder.
    /// </summary>
    [Theory]
    [InlineData("Card { Owner: o } => o.Name.Length", 21, 28)]
    [InlineData("Card c => c.Owner.Name.Length", 21, 23)]
    [InlineData("Wire { Who: w } => w.Name.Length", 21, 26)]
    public void ARenamedField_IsRenamedWhereANameItsCaseBindsReadsIt(string arm, int line, int column)
    {
        const string uri = "file:///owner.trulic";
        var source = $$"""
            module Test.Owner

            shape Person {
              Email: String
              Name: String
            }

            shape Card {
              Number: Integer
              Owner: Person
            }

            union Tender(Card) {
              Cash(Amount: Integer)
              Wire(Who: Person)
            }

            pure Named(t: Tender): Integer
            {
              return match t {
                {{arm}}
                _ => 0
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var outcome = RenameEngine.Rename(workspace, uri, 5, 4, "FullName");

        Assert.Null(outcome.Refusal);
        Assert.Equal(["5:3", $"{line}:{column}"], outcome.Edits!.Select(e => $"{e.Line}:{e.Column}").OrderBy(e => e.Length).ThenBy(e => e, StringComparer.Ordinal));
    }

    /// <summary>
    /// After a <c>.</c> the receiver's members are offered wherever the
    /// typing pass knows the receiver's type (#1241): a name a type case binds
    /// (<c>Card c => c.</c>), one an inline case binds (<c>Cash c => c.</c>),
    /// a destructured name (<c>Card { Owner: o } => o.</c>), a name that binds
    /// a plain match's subject whole, a field read off a parameter
    /// (<c>card.Owner.</c>), and an entity's fields.
    /// </summary>
    [Theory]
    [InlineData("return match t {\n    Card c => c.‸Number\n    _ => 0\n  };", new[] { "Number", "Owner" })]
    [InlineData("return match t {\n    Cash c => c.‸Amount\n    _ => 0\n  };", new[] { "Amount" })]
    [InlineData("return match t {\n    Card { Owner: o } => o.‸Name.Length\n    _ => 0\n  };", new[] { "Email", "Name" })]
    [InlineData("return match card {\n    x => x.‸Number\n  };", new[] { "Number", "Owner" })]
    [InlineData("return card.Owner.‸Name.Length;", new[] { "Email", "Name" })]
    [InlineData("return account.‸Handle.Length;", new[] { "Id", "Handle" })]
    public void AfterADot_TheReceiversMembersAreOffered(string body, string[] expected)
    {
        var lines = ("""
            module Test.Members

            shape Person {
              Email: String
              Name: String
            }

            shape Card {
              Number: Integer
              Owner: Person
            }

            entity Account {
              Id: Uuid
              Handle: String
            }

            union Tender(Card) {
              Cash(Amount: Integer)
            }

            pure Pick(t: Tender, card: Card, account: Account): Integer
            {
            """ + "\n  " + body + "\n}").Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(Marker));
        var column = lines[line].IndexOf(Marker) + 1;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, string.Join('\n', lines).Replace(Marker.ToString(), "", StringComparison.Ordinal));

        var completions = CompletionProvider.GetCompletions(workspace, Uri, line + 1, column);

        foreach (var member in expected)
            Assert.Contains(completions, c => c.Label == member && c.Kind == CompKind.Field);
    }
}
