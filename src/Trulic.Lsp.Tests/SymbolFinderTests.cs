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
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 16, 6);
        Assert.NotNull(result);
        Assert.Equal("CalculateTotal", result.Symbol.Name);
    }

    [Fact]
    public void FindSymbolAtPosition_OnFieldType_ReturnsTypeSymbol()
    {
        var workspace = CreateWorkspace(ModuleWithTypes);

        // In "Status: OrderStatus" — "OrderStatus" is the type reference
        // Line 12: "    Status: OrderStatus" — OrderStatus at column 13
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 12, 13);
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

    // --- Token boundary edge cases ---

    [Fact]
    public void FindTokenAtPosition_AtTokenStart_ReturnsToken()
    {
        var tokens = Lexer.Tokenize("module Test").Tokens;
        // "module" starts at col 1
        var token = SymbolFinder.FindTokenAtPosition(tokens, 1, 1);
        Assert.NotNull(token);
        Assert.Equal(TokenKind.Module, token.Kind);
    }

    [Fact]
    public void FindTokenAtPosition_AtTokenEnd_ReturnsNull()
    {
        var tokens = Lexer.Tokenize("module Test").Tokens;
        // "module" occupies cols 1-6, col 7 is space (between tokens)
        var token = SymbolFinder.FindTokenAtPosition(tokens, 1, 7);
        // Position 7 is the space between "module" and "Test" — no token
        Assert.Null(token);
    }

    [Fact]
    public void FindTokenAtPosition_LastCharOfToken_ReturnsToken()
    {
        var tokens = Lexer.Tokenize("module Test").Tokens;
        // "module" is cols 1-6, last char is col 6
        var token = SymbolFinder.FindTokenAtPosition(tokens, 1, 6);
        Assert.NotNull(token);
        Assert.Equal(TokenKind.Module, token.Kind);
    }

    [Fact]
    public void FindTokenAtPosition_SecondTokenOnLine_ReturnsCorrectly()
    {
        var tokens = Lexer.Tokenize("module Test").Tokens;
        // "Test" starts at col 8
        var token = SymbolFinder.FindTokenAtPosition(tokens, 1, 8);
        Assert.NotNull(token);
        Assert.Equal("Test", token.Value);
    }

    [Fact]
    public void FindTokenAtPosition_EmptyTokenList_ReturnsNull()
    {
        var token = SymbolFinder.FindTokenAtPosition([], 1, 1);
        Assert.Null(token);
    }

    [Fact]
    public void FindTokenAtPosition_MultiLine_FindsTokenOnSecondLine()
    {
        var source = "module Test\ntype Email: String";
        var tokens = Lexer.Tokenize(source).Tokens;
        // "type" should be on line 2
        var token = SymbolFinder.FindTokenAtPosition(tokens, 2, 1);
        Assert.NotNull(token);
        Assert.Equal(TokenKind.Type, token.Kind);
    }

    [Fact]
    public void FindTokenAtPosition_SkipsNewlineTokens()
    {
        var source = "module Test\ntype Email: String";
        var tokens = Lexer.Tokenize(source).Tokens;
        // Newline tokens should be skipped
        var allNewlines = tokens.Where(t => t.Kind == TokenKind.Newline).ToList();
        foreach (var nl in allNewlines)
        {
            var result = SymbolFinder.FindTokenAtPosition(tokens, nl.Line, nl.Column);
            Assert.True(result is null || result.Kind != TokenKind.Newline);
        }
    }

    // --- Symbol resolution edge cases ---

    [Fact]
    public void FindSymbolAtPosition_OnOperator_ReturnsNull()
    {
        var source = """
            module Test.Op

            pure Add(a: Integer, b: Integer): Integer {
                return a + b
            }
            """;
        var workspace = CreateWorkspace(source);

        // The "+" operator — not a symbol
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 4, 14);
        Assert.Null(result);
    }

    [Fact]
    public void FindSymbolAtPosition_UnknownIdentifier_ReturnsNull()
    {
        var source = """
            module Test.Unknown

            pure Foo(x: Integer): Integer {
                return x
            }
            """;
        var workspace = CreateWorkspace(source);

        // "x" is a parameter name, not in symbol table as type/function
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 4, 12);
        Assert.Null(result);
    }

    [Fact]
    public void FindSymbolAtPosition_BuiltInType_ReturnsBuiltIn()
    {
        var source = """
            module Test.BuiltIn

            type Age: Integer
            """;
        var workspace = CreateWorkspace(source);

        // "Integer" is a built-in type
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 3, 11);
        Assert.NotNull(result);
        Assert.Equal("Integer", result.Symbol.Name);
        Assert.True(result.Symbol.IsBuiltIn);
        Assert.Null(result.Symbol.Declaration);
    }

    private const string ModuleWithIt = """
        module Test.It

        pure Sum(a: Integer, b: Integer): Integer
        {
          return a + b

          verify "addition commutes" forall (a, b) {
            assert it(a, b) == it(b, a)
          }
        }
        """;

    [Fact]
    public void FindSymbolAtPosition_OnSubjectKeywordIt_ResolvesToEnclosingFunction()
    {
        var workspace = CreateWorkspace(ModuleWithIt);

        // The first `it` on the law row (line 8, column 12).
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 8, 12);

        Assert.NotNull(result);
        Assert.Equal("Sum", result.Symbol.Name);
        Assert.Equal(TokenKind.It, result.Token.Kind);
    }

    [Fact]
    public void FindSymbolAtPosition_OnItInExpectation_AlsoResolvesToTheSubject()
    {
        var workspace = CreateWorkspace(ModuleWithIt);

        // The second `it` (right-hand side of the equality) — `it(b, a)`.
        var result = SymbolFinder.FindSymbolAtPosition(workspace, "file:///test.trulic", 8, 24);

        Assert.NotNull(result);
        Assert.Equal("Sum", result.Symbol.Name);
    }
}
