namespace Trulic.Lsp.Tests;

public class DeclarationFinderTests
{
    private const string TestModule = """
        module Test.Finder

        shape Order {
            Id: String
            Total: Decimal
        }

        union Status {
            Draft
            Confirmed
        }

        pure CalculateTotal(order: Order): Decimal {
            return order.Total;
        }
        """;

    private static ModuleDecl GetModule(string source)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);
        return workspace.GetDocumentModule("file:///test.trulic")!;
    }

    [Fact]
    public void FindEnclosingDeclaration_BeforeAllDeclarations_ReturnsNull()
    {
        var module = GetModule(TestModule);

        var result = DeclarationFinder.FindEnclosingDeclaration(module, 1, 1);

        Assert.Null(result);
    }

    [Fact]
    public void FindEnclosingDeclaration_InsideShape_ReturnsShape()
    {
        var module = GetModule(TestModule);

        // Line 4 is inside the shape body (Id: String)
        var result = DeclarationFinder.FindEnclosingDeclaration(module, 4, 5);

        Assert.IsType<ShapeDecl>(result);
        Assert.Equal("Order", ((ShapeDecl)result).Name);
    }

    [Fact]
    public void FindEnclosingDeclaration_InsideUnion_ReturnsUnion()
    {
        var module = GetModule(TestModule);

        // Line 9 is inside the union body (Draft)
        var result = DeclarationFinder.FindEnclosingDeclaration(module, 9, 5);

        Assert.IsType<UnionDecl>(result);
        Assert.Equal("Status", ((UnionDecl)result).Name);
    }

    [Fact]
    public void FindEnclosingDeclaration_InsideFunction_ReturnsFunction()
    {
        var module = GetModule(TestModule);

        // Line 14 is inside the function body (return order.Total)
        var result = DeclarationFinder.FindEnclosingDeclaration(module, 14, 5);

        Assert.IsType<FunctionDecl>(result);
        Assert.Equal("CalculateTotal", ((FunctionDecl)result).Name);
    }

    [Fact]
    public void FindEnclosingFunction_InsideFunction_ReturnsFunction()
    {
        var module = GetModule(TestModule);

        var result = DeclarationFinder.FindEnclosingFunction(module, 14, 5);

        Assert.NotNull(result);
        Assert.Equal("CalculateTotal", result.Name);
    }

    [Fact]
    public void FindEnclosingFunction_InsideShape_ReturnsNull()
    {
        var module = GetModule(TestModule);

        var result = DeclarationFinder.FindEnclosingFunction(module, 4, 5);

        Assert.Null(result);
    }

    [Fact]
    public void FindEnclosingDeclaration_EmptyModule_ReturnsNull()
    {
        var module = GetModule("module Test.Empty");

        var result = DeclarationFinder.FindEnclosingDeclaration(module, 1, 1);

        Assert.Null(result);
    }
}
