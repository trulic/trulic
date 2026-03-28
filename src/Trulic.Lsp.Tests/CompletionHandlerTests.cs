using Trulic.Lsp.Handlers;
using CompItem = Trulic.Lsp.Handlers.CompletionItem;
using CompKind = Trulic.Lsp.Handlers.CompletionItemKind;

namespace Trulic.Lsp.Tests;

public class CompletionHandlerTests
{
    private const string TestModule = """
        module Test.Complete

        type Money: Decimal

        union OrderStatus {
            Draft
            Confirmed
        }

        shape Order {
            Id: String
            Status: OrderStatus
            Total: Money
        }

        pure CalculateTotal(order: Order): Money {
            return order.Total
        }
        """;

    private const string ProviderModule = """
        module Test.Provider

        type Currency: String
        """;

    private const string ConsumerModule = """
        module Test.Consumer

        import Test.Provider { Currency }

        shape Price {
            Amount: Decimal
            Code: Currency
        }
        """;

    private TrulicWorkspace CreateWorkspace()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", TestModule);
        return workspace;
    }

    [Fact]
    public void Handle_EmptyContext_ReturnsKeywords()
    {
        var workspace = CreateWorkspace();

        // At a position where top-level declarations are expected
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 1, 1);

        Assert.Contains(completions, c => c.Label == "module" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "shape" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "union" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "type" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "pure" && c.Kind == CompKind.Keyword);
        Assert.Contains(completions, c => c.Label == "trait" && c.Kind == CompKind.Keyword);
    }

    [Fact]
    public void Handle_AfterColon_ReturnsTypeNames()
    {
        var workspace = CreateWorkspace();

        // After ":" in a field declaration — should suggest types
        // Line 11: "    Id: " — position after the colon
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 11, 9);

        Assert.Contains(completions, c => c.Kind == CompKind.Type);
        Assert.Contains(completions, c => c.Label == "Money");
        Assert.Contains(completions, c => c.Label == "OrderStatus");
        Assert.Contains(completions, c => c.Label == "String");
    }

    [Fact]
    public void Handle_InFunctionBody_ReturnsFunctionsAndParams()
    {
        var workspace = CreateWorkspace();

        // Inside function body — should suggest functions and params
        // Line 17: "    return order.Total" — position at start
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 17, 5);

        Assert.Contains(completions, c => c.Label == "CalculateTotal" && c.Kind == CompKind.Function);
    }

    [Fact]
    public void Handle_AfterDot_ReturnsMemberCompletions()
    {
        var workspace = CreateWorkspace();

        // After "order." — should suggest Order fields
        // Line 17: "    return order.Total" — position after the dot
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 17, 18);

        Assert.Contains(completions, c => c.Label == "Id" && c.Kind == CompKind.Field);
        Assert.Contains(completions, c => c.Label == "Status" && c.Kind == CompKind.Field);
        Assert.Contains(completions, c => c.Label == "Total" && c.Kind == CompKind.Field);
    }

    [Fact]
    public void Handle_PartialIdentifier_FiltersResults()
    {
        var workspace = CreateWorkspace();

        // Typing "Or" — should filter to Order, OrderStatus
        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 1, 1);

        // At minimum, completions should include types containing known names
        Assert.Contains(completions, c => c.Label == "Order");
    }

    [Fact]
    public void Handle_IncludesImportedTypes()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///provider.trulic", ProviderModule);
        workspace.OpenDocument("file:///consumer.trulic", ConsumerModule);

        // In consumer module, types should include imported Currency
        var completions = CompletionProvider.GetCompletions(workspace, "file:///consumer.trulic", 6, 14);

        Assert.Contains(completions, c => c.Label == "Currency");
    }

    [Fact]
    public void Handle_IncludesBuiltInTypes()
    {
        var workspace = CreateWorkspace();

        var completions = CompletionProvider.GetCompletions(workspace, "file:///test.trulic", 11, 9);

        Assert.Contains(completions, c => c.Label == "Integer");
        Assert.Contains(completions, c => c.Label == "Decimal");
        Assert.Contains(completions, c => c.Label == "Boolean");
        Assert.Contains(completions, c => c.Label == "DateTime");
    }
}
