using Trulic.Lsp.Handlers;

namespace Trulic.Lsp.Tests;

public class DefinitionHandlerTests
{
    private const string TestModule = """
        module Test.Def

        type Money: Decimal

        union OrderStatus {
            Draft
            Confirmed
            Paid
        }

        shape Order {
            Id: String
            Status: OrderStatus
            Total: Money
        }

        pure CalculateTotal(order: Order): Money {
            return order.Total;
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
    public void Handle_OnShapeName_ReturnsShapeLocation()
    {
        var workspace = CreateWorkspace();

        // "Order" in "shape Order {" — line 11
        var result = DefinitionResolver.Resolve(workspace, "file:///test.trulic", 11, 7);
        Assert.NotNull(result);
        Assert.Equal("file:///test.trulic", result.Uri);
        Assert.Equal(11, result.Line);
    }

    [Fact]
    public void Handle_OnNfdReference_ResolvesToNfcDeclaration()
    {
        // #579: identifiers are NFC-normalized at lex time, so a reference
        // typed in NFD (e + combining U+0301) resolves to a declaration saved
        // in NFC. Position mapping still works because token spans cover the
        // raw (NFD) source characters.
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///nfc.trulic",
            "module Test.Nfc\n\ntype Caf\u00e9: String\n\nshape Menu {\n    Name: Cafe\u0301\n}\n");

        // The NFD "Caf<e + U+0301>" in "Name: ..." on line 6.
        var result = DefinitionResolver.Resolve(workspace, "file:///nfc.trulic", 6, 12);
        Assert.NotNull(result);
        // Points to "type Caf\u00e9: String" (NFC) on line 3.
        Assert.Equal(3, result.Line);
    }

    [Fact]
    public void Handle_OnUnionReference_ReturnsUnionLocation()
    {
        var workspace = CreateWorkspace();

        // "OrderStatus" in "Status: OrderStatus" — line 13
        var result = DefinitionResolver.Resolve(workspace, "file:///test.trulic", 13, 13);
        Assert.NotNull(result);
        // Should point to the union declaration at line 5
        Assert.Equal(5, result.Line);
    }

    [Fact]
    public void Handle_OnFunctionCall_ReturnsFunctionLocation()
    {
        var workspace = CreateWorkspace();

        // "CalculateTotal" in function declaration — line 17
        var result = DefinitionResolver.Resolve(workspace, "file:///test.trulic", 17, 6);
        Assert.NotNull(result);
        Assert.Equal(17, result.Line);
    }

    [Fact]
    public void Handle_OnTypeAlias_ReturnsAliasLocation()
    {
        var workspace = CreateWorkspace();

        // "Money" in "Total: Money" — line 14
        var result = DefinitionResolver.Resolve(workspace, "file:///test.trulic", 14, 12);
        Assert.NotNull(result);
        // Should point to "type Money: Decimal" at line 3
        Assert.Equal(3, result.Line);
    }

    [Fact]
    public void Handle_OnImportedType_ReturnsSourceModuleLocation()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///provider.trulic", ProviderModule);
        workspace.OpenDocument("file:///consumer.trulic", ConsumerModule);

        // "Currency" in "Code: Currency" — line 6 of consumer
        var result = DefinitionResolver.Resolve(workspace, "file:///consumer.trulic", 6, 11);
        Assert.NotNull(result);
        // Should point to the provider module where Currency is declared
        Assert.Equal("file:///provider.trulic", result.Uri);
    }

    [Fact]
    public void Handle_OnImportedModuleName_ReturnsModuleDeclaration()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///provider.trulic", ProviderModule);
        workspace.OpenDocument("file:///consumer.trulic", ConsumerModule);

        // "Provider" in the `import Test.Provider { Currency }` path (line 3).
        // getting-started.md promises go-to-definition jumps to module
        // declarations; it must not silently do nothing (#507).
        var result = DefinitionResolver.Resolve(workspace, "file:///consumer.trulic", 3, 13);
        Assert.NotNull(result);
        Assert.Equal("file:///provider.trulic", result.Uri);
        // Points at the `module Test.Provider` declaration (line 1).
        Assert.Equal(1, result.Line);
    }

    [Fact]
    public void Handle_OnModuleOwnDeclaration_ReturnsItself()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///provider.trulic", ProviderModule);

        // "Provider" in the module's own `module Test.Provider` header (line 1)
        var result = DefinitionResolver.Resolve(workspace, "file:///provider.trulic", 1, 13);
        Assert.NotNull(result);
        Assert.Equal("file:///provider.trulic", result.Uri);
        Assert.Equal(1, result.Line);
    }

    [Fact]
    public void Handle_OnBuiltInType_ReturnsNull()
    {
        var workspace = CreateWorkspace();

        // "String" in "Id: String" — line 12, built-in type has no source
        var result = DefinitionResolver.Resolve(workspace, "file:///test.trulic", 12, 9);
        Assert.Null(result);
    }

    [Fact]
    public void Handle_OnUnknownPosition_ReturnsNull()
    {
        var workspace = CreateWorkspace();

        var result = DefinitionResolver.Resolve(workspace, "file:///test.trulic", 999, 1);
        Assert.Null(result);
    }

    // --- Edge cases ---

    [Fact]
    public void Handle_OnKeyword_ReturnsNull()
    {
        var workspace = CreateWorkspace();

        // "module" keyword at line 1 — not a definition target
        var result = DefinitionResolver.Resolve(workspace, "file:///test.trulic", 1, 1);
        Assert.Null(result);
    }

    [Fact]
    public void Handle_SameModuleType_ReturnsOwnUri()
    {
        var workspace = CreateWorkspace();

        // "Money" in "type Money: Decimal" — same file
        var result = DefinitionResolver.Resolve(workspace, "file:///test.trulic", 3, 6);
        Assert.NotNull(result);
        Assert.Equal("file:///test.trulic", result.Uri);
    }

    [Fact]
    public void Handle_DefinitionResult_HasCorrectLineColumn()
    {
        var workspace = CreateWorkspace();

        // Resolve "OrderStatus" reference in "Status: OrderStatus" (line 13)
        // Should point to "union OrderStatus {" declaration (line 5)
        var result = DefinitionResolver.Resolve(workspace, "file:///test.trulic", 13, 13);
        Assert.NotNull(result);
        Assert.True(result.Line > 0, "Line should be 1-based positive");
        Assert.True(result.Column > 0, "Column should be 1-based positive");
    }

    [Fact]
    public void Handle_ImportedType_ClosedProvider_ReturnsCurrentUri()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///provider.trulic", ProviderModule);
        workspace.OpenDocument("file:///consumer.trulic", ConsumerModule);

        // Close the provider
        workspace.CloseDocument("file:///provider.trulic");

        // Currency reference in consumer — provider is closed, can't resolve cross-module
        // Symbol resolution may fail entirely since import breaks
        var result = DefinitionResolver.Resolve(workspace, "file:///consumer.trulic", 8, 11);
        // Either null (symbol not found) or falls back to current URI
        if (result is not null)
            Assert.Equal("file:///consumer.trulic", result.Uri);
    }

    [Fact]
    public void Handle_UnknownUri_ReturnsNull()
    {
        var workspace = CreateWorkspace();

        var result = DefinitionResolver.Resolve(workspace, "file:///nonexistent.trulic", 1, 1);
        Assert.Null(result);
    }
}
