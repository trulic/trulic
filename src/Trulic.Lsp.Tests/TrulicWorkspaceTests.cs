namespace Trulic.Lsp.Tests;

public class TrulicWorkspaceTests
{
    private const string SimpleModule = """
        module Test.Simple

        type Email: String
        """;

    private const string ModuleWithError = """
        module Test.Bad

        shape Order {
            Status: NonExistentType
        }
        """;

    private const string ModuleA = """
        module Test.ModuleA

        type Money: Decimal
        """;

    private const string ModuleB = """
        module Test.ModuleB

        import Test.ModuleA { Money }

        shape Invoice {
            Total: Money
        }
        """;

    private const string SyntaxErrorModule = """
        module Test.SyntaxError

        shape Order {
        """;

    [Fact]
    public void OpenDocument_StoresContent()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);

        var module = workspace.GetDocumentModule("file:///test.trulic");
        Assert.NotNull(module);
        Assert.Equal("Test.Simple", module.Name);
    }

    [Fact]
    public void UpdateDocument_ReplacesContent()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);

        var updated = """
            module Test.Updated

            type Age: Integer
            """;
        workspace.UpdateDocument("file:///test.trulic", updated);

        var module = workspace.GetDocumentModule("file:///test.trulic");
        Assert.NotNull(module);
        Assert.Equal("Test.Updated", module.Name);
    }

    [Fact]
    public void CloseDocument_RemovesFromTracking()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);
        workspace.CloseDocument("file:///test.trulic");

        var module = workspace.GetDocumentModule("file:///test.trulic");
        Assert.Null(module);
    }

    [Fact]
    public void GetDiagnostics_ReturnsSyntaxErrors()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///bad.trulic", SyntaxErrorModule);

        var diagnostics = workspace.GetDiagnostics("file:///bad.trulic");
        Assert.NotEmpty(diagnostics);
        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void GetDiagnostics_ReturnsSemanticErrors()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///bad.trulic", ModuleWithError);

        var diagnostics = workspace.GetDiagnostics("file:///bad.trulic");
        Assert.NotEmpty(diagnostics);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void GetDiagnostics_MultiModule_ResolvesImports()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", ModuleA);
        workspace.OpenDocument("file:///b.trulic", ModuleB);

        var diagnostics = workspace.GetDiagnostics("file:///b.trulic");
        // No unresolved import errors when both modules are open
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    [Fact]
    public void GetDocumentModule_ReturnsParseResult()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);

        var module = workspace.GetDocumentModule("file:///test.trulic");
        Assert.NotNull(module);
        Assert.Single(module.Declarations);
    }

    [Fact]
    public void GetSymbolTable_ReturnsAnalysisResult()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);

        var table = workspace.GetSymbolTable("file:///test.trulic");
        Assert.NotNull(table);
        Assert.NotNull(table.ResolveType("Email"));
    }

    [Fact]
    public void GetTokens_ReturnsLexerTokens()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);

        var tokens = workspace.GetTokens("file:///test.trulic");
        Assert.NotEmpty(tokens);
        Assert.Contains(tokens, t => t.Kind == TokenKind.Module);
    }

    [Fact]
    public void GetAllModules_ReturnsAllOpenModules()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", ModuleA);
        workspace.OpenDocument("file:///b.trulic", ModuleB);

        var modules = workspace.GetAllModules();
        Assert.Equal(2, modules.Count);
    }

    [Fact]
    public void GetDiagnostics_UnknownUri_ReturnsEmpty()
    {
        var workspace = new TrulicWorkspace();
        var diagnostics = workspace.GetDiagnostics("file:///unknown.trulic");
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void GetDocumentModule_UnknownUri_ReturnsNull()
    {
        var workspace = new TrulicWorkspace();
        Assert.Null(workspace.GetDocumentModule("file:///unknown.trulic"));
    }
}
