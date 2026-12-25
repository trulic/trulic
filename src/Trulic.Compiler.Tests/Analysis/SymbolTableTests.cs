using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Analysis;

public class SymbolTableTests
{
    private static string ShapeSource(string name) =>
        $"shape {name} {{\n  Id: String\n}}";

    private static string UnionSource(string name, params string[] variants) =>
        variants.Length == 0
            ? $"union {name} {{\n  Active\n}}"
            : $"union {name} {{\n  {string.Join("\n  ", variants)}\n}}";

    private static string FunctionSource(string name) =>
        $"pure {name}(): String {{\n  return \"\"\n}}";

    private static string ErrorSource(string name, params string[] variants) =>
        variants.Length == 0
            ? $"error {name} {{\n  Failed\n}}"
            : $"error {name} {{\n  {string.Join("\n  ", variants)}\n}}";

    private static string TraitSource(string name) =>
        $"trait {name} {{\n  Id: String\n}}";

    private static ParsedModule ParseModule(string moduleName, params string[] decls) =>
        TrulicParser.Parse($"module {moduleName}\n\n{string.Join("\n\n", decls)}\n");

    // =========================================================================
    // Registration
    // =========================================================================

    [Fact]
    public void RegisterShape_ResolveType_ReturnsEntry()
    {
        var table = new SymbolTable("Test");
        var module = ParseModule("Test", ShapeSource("Order"));
        var shape = module.Declarations.Single();

        table.Register(module);

        var entry = table.ResolveType("Order");
        Assert.NotNull(entry);
        Assert.Equal("Order", entry.Name);
        Assert.Equal(shape, entry.Syntax);
        Assert.Same(shape.Node, entry.Declaration);
    }

    [Fact]
    public void RegisterUnion_ResolveType_ReturnsEntry()
    {
        var table = new SymbolTable("Test");
        var module = ParseModule("Test", UnionSource("Status", "Active"));
        var union = module.Declarations.Single();

        table.Register(module);

        var entry = table.ResolveType("Status");
        Assert.NotNull(entry);
        Assert.Equal(union, entry.Syntax);
        Assert.Same(union.Node, entry.Declaration);
    }

    [Fact]
    public void RegisterFunction_ResolveFunction_ReturnsEntry()
    {
        var table = new SymbolTable("Test");
        var module = ParseModule("Test", FunctionSource("ProcessOrder"));
        var func = module.Declarations.Single();

        table.Register(module);

        var entry = table.ResolveFunction("ProcessOrder");
        Assert.NotNull(entry);
        Assert.Equal("ProcessOrder", entry.Name);
        Assert.Equal(func, entry.Syntax);
        Assert.Same(func.Node, entry.Declaration);
    }

    [Fact]
    public void RegisterDuplicateType_ProducesTRULIC2003()
    {
        var table = new SymbolTable("Test");
        var module = ParseModule("Test", ShapeSource("Order"), ShapeSource("Order"));

        table.Register(module);

        Assert.Contains(table.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    [Fact]
    public void RegisterDuplicateFunction_ProducesTRULIC2003()
    {
        var table = new SymbolTable("Test");
        var module = ParseModule("Test", FunctionSource("DoWork"), FunctionSource("DoWork"));

        table.Register(module);

        Assert.Contains(table.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    [Theory]
    [InlineData("shape Integer { Value: String }")]
    [InlineData("error DaylightSavingFault { Custom }")]
    public void RegisterType_WithBuiltInName_ProducesTRULIC2003(string declaration)
    {
        var module = TrulicParser.Parse($"module Test\n{declaration}");
        var table = new SymbolTable(module.Name);

        table.Register(module);

        var error = Assert.Single(
            table.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Contains("built-in", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(error.Location.Line > 0);
        Assert.True(error.Location.Column > 0);
    }

    [Fact]
    public void RegisterType_WithGenericBuiltInName_ProducesTRULIC2003()
    {
        // `List` is lexed as a keyword so source cannot name a union `List`;
        // rewrite the green tree's identifier token to exercise the symbol-table guard directly.
        var parsed = ParseModule("Test", UnionSource("Placeholder", "One"));
        static GreenElement Rewrite(GreenElement element) => element switch
        {
            GreenToken token when token.Kind == TokenKind.TypeIdentifier && token.Value == "Placeholder"
                => new GreenToken(token.Kind, "List", "List", token.Leading, token.Trailing),
            GreenNode node => new GreenNode(node.Kind, [.. node.Children.Select(Rewrite)]),
            _ => element,
        };
        var rewrittenGreen = (GreenNode)Rewrite(parsed.SyntaxTree.Green);
        var rewrittenText = new StringBuilder();
        rewrittenGreen.WriteTo(rewrittenText, leading: true, trailing: true);
        var rewrittenTree = new SyntaxTree(rewrittenText.ToString(), rewrittenGreen, []);
        var table = new SymbolTable("Test");

        table.Register(ModuleSyntax.Of(rewrittenTree)!);

        var error = Assert.Single(
            table.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Contains("built-in", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    // =========================================================================
    // Resolution
    // =========================================================================

    [Fact]
    public void ResolveType_UnknownName_ReturnsNull()
    {
        var table = new SymbolTable("Test");
        Assert.Null(table.ResolveType("NonExistent"));
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Decimal")]
    [InlineData("String")]
    [InlineData("Boolean")]
    [InlineData("Uuid")]
    [InlineData("Instant")]
    [InlineData("LocalDateTime")]
    [InlineData("Bytes")]
    public void ResolveType_BuiltInTypes_ReturnsNonNull(string typeName)
    {
        var table = new SymbolTable("Test");

        var entry = table.ResolveType(typeName);

        Assert.NotNull(entry);
        Assert.Equal(typeName, entry.Name);
        Assert.Equal("builtin", entry.ModuleName);
        Assert.True(entry.IsBuiltIn);
        Assert.Null(entry.Declaration);
    }

    [Theory]
    [InlineData("List")]
    [InlineData("Option")]
    [InlineData("Result")]
    public void ResolveType_BuiltInGenerics_ReturnsNonNull(string typeName)
    {
        var table = new SymbolTable("Test");

        var entry = table.ResolveType(typeName);

        Assert.NotNull(entry);
        Assert.Equal(typeName, entry.Name);
        Assert.Equal("builtin", entry.ModuleName);
    }

    [Fact]
    public void ResolveFunction_UnknownName_ReturnsNull()
    {
        var table = new SymbolTable("Test");
        Assert.Null(table.ResolveFunction("NonExistent"));
    }

    // =========================================================================
    // Imports
    // =========================================================================

    [Fact]
    public void AddImportedTypes_ImportsTypeFromOtherModule()
    {
        var sourceTable = new SymbolTable("Source");
        sourceTable.Register(ParseModule("Source", ShapeSource("Product")));

        var targetTable = new SymbolTable("Target");
        targetTable.AddImportedTypes(["Source"], ["Product"], sourceTable);

        var entry = targetTable.ResolveType("Product");
        Assert.NotNull(entry);
        Assert.Equal("Product", entry.Name);
    }

    [Fact]
    public void AddImportedTypes_EmptyListImportsAllTypes()
    {
        var sourceTable = new SymbolTable("Source");
        sourceTable.Register(ParseModule("Source", ShapeSource("Product"), ShapeSource("Order")));

        var targetTable = new SymbolTable("Target");
        targetTable.AddImportedTypes(["Source"], Array.Empty<string>(), sourceTable);

        Assert.NotNull(targetTable.ResolveType("Product"));
        Assert.NotNull(targetTable.ResolveType("Order"));
    }

    [Fact]
    public void ImportNonExistentType_ProducesTRULIC2009()
    {
        var sourceTable = new SymbolTable("Source");
        var targetTable = new SymbolTable("Target");

        targetTable.AddImportedTypes(["Source"], ["Ghost"], sourceTable);

        Assert.Contains(targetTable.Diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    [Fact]
    public void AddImportedTypes_SupportsQualifiedAccess()
    {
        var sourceTable = new SymbolTable("Shared");
        sourceTable.Register(ParseModule("Shared", ShapeSource("Money")));

        var targetTable = new SymbolTable("Target");
        targetTable.AddImportedTypes(["Shared"], ["Money"], sourceTable);

        // Unqualified access still works
        var entry = targetTable.ResolveType("Money");
        Assert.NotNull(entry);
        Assert.Equal("Money", entry.Name);

        // Qualified access via alias
        var qualified = targetTable.ResolveType("Shared.Money");
        Assert.NotNull(qualified);
        Assert.Equal("Money", qualified.Name);
        Assert.Same(entry.Declaration, qualified.Declaration);
    }

    [Fact]
    public void ImportSameTypeFromTwoModules_ProducesCrossImportCollision_NamingBothModules()
    {
        // #401: a cross-import collision (same name from two different source
        // modules) is a dedicated hard error naming both exporting modules —
        // not the generic duplicate-declaration used for import-vs-own clashes.
        var sourceA = new SymbolTable("ModuleA");
        sourceA.Register(ParseModule("ModuleA", ShapeSource("Money")));

        var sourceB = new SymbolTable("ModuleB");
        sourceB.Register(ParseModule("ModuleB", ShapeSource("Money")));

        var targetTable = new SymbolTable("Target");
        targetTable.AddImportedTypes(["A"], ["Money"], sourceA);
        targetTable.AddImportedTypes(["B"], ["Money"], sourceB);

        var diag = Assert.Single(targetTable.Diagnostics,
            d => d.Code == DiagnosticCodes.CrossImportCollision);
        Assert.Contains("Money", diag.Message);
        Assert.Contains("ModuleA", diag.Message);
        Assert.Contains("ModuleB", diag.Message);
        // Not double-reported as a generic duplicate declaration.
        Assert.DoesNotContain(targetTable.Diagnostics,
            d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    /// <summary>The private namesake is imported first. The name must still mean a declaration that the author can use.</summary>
    [Theory]
    [InlineData("private shape Item { A: Integer }", "shape Item { B: Integer }",
        """
        pure F(n: Integer): Integer {
          let item = Item { B: n }
          return item.B

          verify "field" { (1) == 1 }
        }
        """)]
    [InlineData("private union Phase { Old }", "union Phase { Open, Closed }",
        """
        shape Door {
          Phase: Phase

          transitions on Phase {
            Shut: Open => Closed

            verify "shut" { Shut(Door { Phase: Open }) == Door { Phase: Closed } }
          }
        }
        """)]
    [InlineData("private union Phase { Old }", "union Phase { Open, Closed\n transitions { Shut: Open => Closed\n verify \"shut\" { Shut(Open) == Closed } } }",
        """
        shape Door {
          Phase: Phase
          Count: Integer

          transitions on Phase {
            Shut
              with { Count: Count + 1 }

            verify "shut" { Shut(Door { Phase: Open, Count: 1 }) == Door { Phase: Closed, Count: 2 } }
          }
        }
        """)]
    public void ACollisionOfPublicImports_DoesNotBlameAPrivateNamesake(string hidden, string visible, string use)
    {
        var diagnostics = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Left\n" + hidden),
            TrulicParser.Parse("module Right\n" + visible),
            TrulicParser.Parse("module Third\n" + visible),
            TrulicParser.Parse("module Use\nimport Left\nimport Right\nimport Third\n" + use),
        ]).Diagnostics;

        var collision = Assert.Single(diagnostics);
        Assert.Equal((DiagnosticCodes.CrossImportCollision, 4), (collision.Code, collision.Location.Line));
    }

    [Fact]
    public void ImportSameFunctionFromTwoModules_ProducesCrossImportCollision_NamingBothModules()
    {
        var sourceA = new SymbolTable("ModuleA");
        sourceA.Register(ParseModule("ModuleA", FunctionSource("Clamp")));

        var sourceB = new SymbolTable("ModuleB");
        sourceB.Register(ParseModule("ModuleB", FunctionSource("Clamp")));

        var targetTable = new SymbolTable("Target");
        targetTable.AddImportedFunctions(["A"], ["Clamp"], sourceA);
        targetTable.AddImportedFunctions(["B"], ["Clamp"], sourceB);

        var diag = Assert.Single(targetTable.Diagnostics,
            d => d.Code == DiagnosticCodes.CrossImportCollision);
        Assert.Contains("Clamp", diag.Message);
        Assert.Contains("ModuleA", diag.Message);
        Assert.Contains("ModuleB", diag.Message);
        Assert.DoesNotContain(targetTable.Diagnostics,
            d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    [Fact]
    public void ImportConflictingType_ProducesTRULIC2003()
    {
        var sourceTable = new SymbolTable("Source");
        sourceTable.Register(ParseModule("Source", ShapeSource("Item")));

        var targetTable = new SymbolTable("Target");
        targetTable.Register(ParseModule("Target", ShapeSource("Item")));

        targetTable.AddImportedTypes(["Source"], ["Item"], sourceTable);

        Assert.Contains(targetTable.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    // =========================================================================
    // AddImportedFunctions
    // =========================================================================

    [Fact]
    public void AddImportedFunctions_ImportsFunctionFromOtherModule()
    {
        var sourceTable = new SymbolTable("Source");
        var sourceModule = ParseModule("Source", FunctionSource("Compute"));
        var func = sourceModule.Declarations.Single();
        sourceTable.Register(sourceModule);

        var targetTable = new SymbolTable("Target");
        targetTable.AddImportedFunctions(["Source"], ["Compute"], sourceTable);

        var entry = targetTable.ResolveFunction("Compute");
        Assert.NotNull(entry);
        Assert.Equal("Compute", entry.Name);
        Assert.Equal(func, entry.Syntax);
        Assert.Same(func.Node, entry.Declaration);
    }

    [Fact]
    public void AddImportedFunctions_EmptyListImportsAllFunctions()
    {
        var sourceTable = new SymbolTable("Source");
        sourceTable.Register(ParseModule("Source", FunctionSource("Foo"), FunctionSource("Bar")));

        var targetTable = new SymbolTable("Target");
        targetTable.AddImportedFunctions(["Source"], Array.Empty<string>(), sourceTable);

        Assert.NotNull(targetTable.ResolveFunction("Foo"));
        Assert.NotNull(targetTable.ResolveFunction("Bar"));
    }

    [Fact]
    public void AddImportedFunctions_SupportsQualifiedAccess()
    {
        var sourceTable = new SymbolTable("Helpers");
        sourceTable.Register(ParseModule("Helpers", FunctionSource("FormatDate")));

        var targetTable = new SymbolTable("Target");
        targetTable.AddImportedFunctions(["Helpers"], ["FormatDate"], sourceTable);

        // Unqualified access still works
        var entry = targetTable.ResolveFunction("FormatDate");
        Assert.NotNull(entry);

        // Qualified access via alias
        var qualified = targetTable.ResolveFunction("Helpers.FormatDate");
        Assert.NotNull(qualified);
        Assert.Same(entry.Declaration, qualified.Declaration);
    }

    [Fact]
    public void ImportNonExistentFunction_ProducesTRULIC2009()
    {
        var sourceTable = new SymbolTable("Source");
        var targetTable = new SymbolTable("Target");

        targetTable.AddImportedFunctions(["Source"], ["GhostFn"], sourceTable);

        Assert.Contains(targetTable.Diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    [Fact]
    public void ImportConflictingFunction_ProducesTRULIC2003()
    {
        var sourceTable = new SymbolTable("Source");
        sourceTable.Register(ParseModule("Source", FunctionSource("Process")));

        var targetTable = new SymbolTable("Target");
        targetTable.Register(ParseModule("Target", FunctionSource("Process")));

        targetTable.AddImportedFunctions(["Source"], ["Process"], sourceTable);

        Assert.Contains(targetTable.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    [Fact]
    public void AllTypes_ReturnsAllRegisteredTypes()
    {
        var table = new SymbolTable("Test");
        var module = ParseModule(
            "Test",
            ShapeSource("Order"),
            UnionSource("Status"),
            ErrorSource("OrderError"),
            TraitSource("Billable"));

        table.Register(module);

        var names = table.AllTypes.Select(e => e.Name).ToHashSet();
        Assert.Contains("Order", names);
        Assert.Contains("Status", names);
        Assert.Contains("OrderError", names);
        Assert.Contains("Billable", names);
        Assert.Equal(4, names.Count);
    }

    [Fact]
    public void AllFunctions_ReturnsAllRegisteredFunctions()
    {
        var table = new SymbolTable("Test");
        var module = ParseModule("Test", FunctionSource("CreateOrder"), FunctionSource("CancelOrder"));

        table.Register(module);

        var names = table.AllFunctions.Select(e => e.Name).ToHashSet();
        Assert.Contains("CreateOrder", names);
        Assert.Contains("CancelOrder", names);
        Assert.Equal(2, names.Count);
    }
}
