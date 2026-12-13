using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Handlers;
using CompKind = Trulic.Lsp.Handlers.CompletionItemKind;

namespace Trulic.Lsp.Tests;

/// <summary>
/// An <c>enum</c> (#353) in the editor: an outline entry with one child per
/// member, a hover that prints the declaration with its discriminants and
/// aliases, and member completion after <c>Channel.</c>.
/// </summary>
public class EnumLspTests
{
    private const string Source = """
        module Test.Enums

        /// Where an order was placed.
        enum Channel {
            Web
            Store = 5
            Phone as "call_center"
        }

        pure Pick(): Channel {
            return Channel.Web;
        }
        """;

    private static TrulicWorkspace Open()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///enums.trulic", Source);
        return workspace;
    }

    [Fact]
    public void DocumentSymbols_ListTheEnumAndItsMembers()
    {
        var symbols = DocumentSymbolExtractor.Extract(Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(Source));
        var enumSymbol = symbols[0].Children!.First();

        Assert.Equal("Channel", enumSymbol.Name);
        Assert.Equal(SymbolKind.Enum, enumSymbol.Kind);
        Assert.Equal(new[] { "Web", "Store", "Phone" }, enumSymbol.Children!.Select(c => c.Name));
        Assert.All(enumSymbol.Children!, c => Assert.Equal(SymbolKind.EnumMember, c.Kind));
    }

    [Fact]
    public void Hover_OnTheEnum_PrintsMembersWithDiscriminantsAndAliases()
    {
        // "Channel" on the `enum Channel {` line.
        var result = HoverProvider.GetHover(Open(), "file:///enums.trulic", 4, 6);

        Assert.NotNull(result);
        // The whole hover, so a malformed fence, a reordered or duplicated
        // member, or stray text cannot pass.
        Assert.Equal(
            "```trulic\n"
            + "enum Channel\n"
            + "  Web\n"
            + "  Store = 5\n"
            + "  Phone as \"call_center\"\n"
            + "```\n"
            + "---\n"
            + "Where an order was placed.\n",
            result!.Markdown.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Completion_InsideTheEnumBody_OffersNothing()
    {
        // Between `Web` and `Store`: only a new member name is legal, and no
        // keyword, type or function is one.
        var completions = CompletionProvider.GetCompletions(Open(), "file:///enums.trulic", 5, 9);

        Assert.Empty(completions);
    }

    [Fact]
    public void Completion_AfterTheEnumName_OffersItsMembers()
    {
        // After "Channel." on the `return Channel.Web;` line.
        var completions = CompletionProvider.GetCompletions(Open(), "file:///enums.trulic", 11, 20);

        Assert.Contains(completions, c => c.Label == "Web" && c.Kind == CompKind.EnumMember);
        Assert.Contains(completions, c => c.Label == "Store" && c.Kind == CompKind.EnumMember);
        Assert.Contains(completions, c => c.Label == "Phone" && c.Kind == CompKind.EnumMember);
    }
}
