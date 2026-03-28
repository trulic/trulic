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
}
