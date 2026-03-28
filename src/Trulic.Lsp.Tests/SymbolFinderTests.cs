namespace Trulic.Lsp.Tests;

public class SymbolFinderTests
{
    private const string ModuleWithTypes = """
        module Test.Symbols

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

    private const string ModuleA = """
        module Test.Provider

        type Currency: String
        """;

    private const string ModuleB = """
        module Test.Consumer

        import Test.Provider { Currency }

        shape Price {
            Amount: Decimal
            Code: Currency
        }
        """;

    private TrulicWorkspace CreateWorkspace(string source, string uri = "file:///test.trulic")
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);
        return workspace;
    }

    [Fact]
    public void FindTokenAtPosition_ReturnsCorrectToken()
    {
        var source = "module Test.Symbols";
        var tokens = Lexer.Tokenize(source).Tokens;

        // "module" keyword is at line 1, column 1
        var token = SymbolFinder.FindTokenAtPosition(tokens, 1, 1);
        Assert.NotNull(token);
        Assert.Equal(TokenKind.Module, token.Kind);
    }

    [Fact]
    public void FindSymbolAtPosition_OnTypeName_ReturnsTypeSymbol()
    {
        var workspace = CreateWorkspace(ModuleWithTypes);

        // "Money" type declaration — find line/col of "Money" in "type Money: Decimal"
        // Line 3, "type Money: Decimal" — "Money" starts at column 6
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 3, 6);
        Assert.NotNull(result);
        Assert.Equal("Money", result.Symbol.Name);
    }

    [Fact]
    public void FindSymbolAtPosition_OnFunctionName_ReturnsFunctionSymbol()
    {
        var workspace = CreateWorkspace(ModuleWithTypes);

        // "pure CalculateTotal(...)" — "CalculateTotal" starts around column 6
        // Line 18: "pure CalculateTotal(order: Order): Money {"
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 18, 6);
        Assert.NotNull(result);
        Assert.Equal("CalculateTotal", result.Symbol.Name);
    }

    [Fact]
    public void FindSymbolAtPosition_OnFieldType_ReturnsTypeSymbol()
    {
        var workspace = CreateWorkspace(ModuleWithTypes);

        // In "Status: OrderStatus" — "OrderStatus" is the type reference
        // Line 14: "    Status: OrderStatus"
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 14, 13);
        Assert.NotNull(result);
        Assert.Equal("OrderStatus", result.Symbol.Name);
    }

    [Fact]
    public void FindSymbolAtPosition_OnImportedType_ReturnsImportedSymbol()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", ModuleA);
        workspace.OpenDocument("file:///b.trulic", ModuleB);

        // In module B, "Code: Currency" — "Currency" is imported
        // Line 7: "    Code: Currency"
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///b.trulic", 7, 11);
        Assert.NotNull(result);
        Assert.Equal("Currency", result.Symbol.Name);
    }

    [Fact]
    public void FindSymbolAtPosition_OnKeyword_ReturnsNull()
    {
        var workspace = CreateWorkspace(ModuleWithTypes);

        // "module" keyword at line 1, col 1 — not a symbol
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 1, 1);
        Assert.Null(result);
    }

    [Fact]
    public void FindSymbolAtPosition_OnLiteral_ReturnsNull()
    {
        var source = """
            module Test.Lit

            type Age: Integer
                check value > 0 rejects InvalidAge("Must be positive")
            """;
        var workspace = CreateWorkspace(source);

        // String literal "Must be positive" — not a symbol
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 4, 45);
        Assert.Null(result);
    }

    [Fact]
    public void FindSymbolAtPosition_OutOfRange_ReturnsNull()
    {
        var workspace = CreateWorkspace(ModuleWithTypes);

        // Way past the end of file
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 999, 1);
        Assert.Null(result);
    }

    [Fact]
    public void FindTokenAtPosition_OutOfRange_ReturnsNull()
    {
        var tokens = Lexer.Tokenize("module Test").Tokens;
        var token = SymbolFinder.FindTokenAtPosition(tokens, 999, 1);
        Assert.Null(token);
    }
}
