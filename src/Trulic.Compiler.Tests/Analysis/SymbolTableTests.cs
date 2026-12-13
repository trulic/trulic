using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SymbolTableTests
{
    private static SourceLocation Loc => new(0, 0);

    private static ShapeDecl MakeShape(string name, params FieldDecl[] fields) =>
        new(name, [], [], fields, [], null, [], [], [], null, Loc);

    private static UnionDecl MakeUnion(string name, params UnionVariant[] variants) =>
        new(name, [], variants, null, Loc);

    private static FunctionDecl MakeFunction(string name) =>
        new(FunctionKind.Pure, name, [], TypeRef.Simple("String"), null, [], [], [], EmptyBlock(), null, [], Loc);

    private static ErrorDecl MakeError(string name, params UnionVariant[] variants) =>
        new(name, variants, null, Loc);

    private static TraitDecl MakeTrait(string name, params FieldDecl[] fields) =>
        new(name, fields, null, Loc);

    private static Block EmptyBlock() =>
        new([], null, Loc);

    private static ModuleDecl MakeModule(string moduleName, params AstNode[] decls) =>
        new(moduleName, Array.Empty<ImportDecl>(), decls, null, Loc);

    // =========================================================================
    // Registration
    // =========================================================================

    [Fact]
    public void RegisterShape_ResolveType_ReturnsEntry()
    {
        var table = new SymbolTable("Test");
        var shape = MakeShape("Order");
        var module = MakeModule("Test", shape);

        table.Register(module);

        var entry = table.ResolveType("Order");
        Assert.NotNull(entry);
        Assert.Equal("Order", entry.Name);
        Assert.Same(shape, entry.Declaration);
    }

    [Fact]
    public void RegisterUnion_ResolveType_ReturnsEntry()
    {
        var table = new SymbolTable("Test");
        var union = MakeUnion("Status", new UnionVariant("Active", [], null, Loc));
        var module = MakeModule("Test", union);

        table.Register(module);

        var entry = table.ResolveType("Status");
        Assert.NotNull(entry);
        Assert.Same(union, entry.Declaration);
    }

    [Fact]
    public void RegisterFunction_ResolveFunction_ReturnsEntry()
    {
        var table = new SymbolTable("Test");
        var func = MakeFunction("ProcessOrder");
        var module = MakeModule("Test", func);

        table.Register(module);

        var entry = table.ResolveFunction("ProcessOrder");
        Assert.NotNull(entry);
        Assert.Equal("ProcessOrder", entry.Name);
        Assert.Same(func, entry.Declaration);
    }

    [Fact]
    public void RegisterDuplicateType_ProducesTRULIC2003()
    {
        var table = new SymbolTable("Test");
        var shape1 = MakeShape("Order");
        var shape2 = MakeShape("Order");
        var module = MakeModule("Test", shape1, shape2);

        table.Register(module);

        Assert.Contains(table.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    [Fact]
    public void RegisterDuplicateFunction_ProducesTRULIC2003()
    {
        var table = new SymbolTable("Test");
        var func1 = MakeFunction("DoWork");
        var func2 = MakeFunction("DoWork");
        var module = MakeModule("Test", func1, func2);

        table.Register(module);

        Assert.Contains(table.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    [Theory]
    [InlineData("shape Integer { Value: String }")]
    [InlineData("error DaylightSavingFault { Custom }")]
    public void RegisterType_WithBuiltInName_ProducesTRULIC2003(string declaration)
    {
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse($"module Test\n{declaration}");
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
        var declaration = MakeUnion("List", new UnionVariant("One", [], null, Loc));
        var table = new SymbolTable("Test");

        table.Register(MakeModule("Test", declaration));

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
        Assert.IsType<BuiltInMarker>(entry.Declaration);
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
        var shape = MakeShape("Product");
        sourceTable.Register(MakeModule("Source", shape));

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
        sourceTable.Register(MakeModule("Source", MakeShape("Product"), MakeShape("Order")));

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
        var shape = MakeShape("Money");
        sourceTable.Register(MakeModule("Shared", shape));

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
        sourceA.Register(MakeModule("ModuleA", MakeShape("Money")));

        var sourceB = new SymbolTable("ModuleB");
        sourceB.Register(MakeModule("ModuleB", MakeShape("Money")));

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

    [Fact]
    public void ImportSameFunctionFromTwoModules_ProducesCrossImportCollision_NamingBothModules()
    {
        var sourceA = new SymbolTable("ModuleA");
        sourceA.Register(MakeModule("ModuleA", MakeFunction("Clamp")));

        var sourceB = new SymbolTable("ModuleB");
        sourceB.Register(MakeModule("ModuleB", MakeFunction("Clamp")));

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
        sourceTable.Register(MakeModule("Source", MakeShape("Item")));

        var targetTable = new SymbolTable("Target");
        targetTable.Register(MakeModule("Target", MakeShape("Item")));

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
        var func = MakeFunction("Compute");
        sourceTable.Register(MakeModule("Source", func));

        var targetTable = new SymbolTable("Target");
        targetTable.AddImportedFunctions(["Source"], ["Compute"], sourceTable);

        var entry = targetTable.ResolveFunction("Compute");
        Assert.NotNull(entry);
        Assert.Equal("Compute", entry.Name);
        Assert.Same(func, entry.Declaration);
    }

    [Fact]
    public void AddImportedFunctions_EmptyListImportsAllFunctions()
    {
        var sourceTable = new SymbolTable("Source");
        sourceTable.Register(MakeModule("Source", MakeFunction("Foo"), MakeFunction("Bar")));

        var targetTable = new SymbolTable("Target");
        targetTable.AddImportedFunctions(["Source"], Array.Empty<string>(), sourceTable);

        Assert.NotNull(targetTable.ResolveFunction("Foo"));
        Assert.NotNull(targetTable.ResolveFunction("Bar"));
    }

    [Fact]
    public void AddImportedFunctions_SupportsQualifiedAccess()
    {
        var sourceTable = new SymbolTable("Helpers");
        var func = MakeFunction("FormatDate");
        sourceTable.Register(MakeModule("Helpers", func));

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
        sourceTable.Register(MakeModule("Source", MakeFunction("Process")));

        var targetTable = new SymbolTable("Target");
        targetTable.Register(MakeModule("Target", MakeFunction("Process")));

        targetTable.AddImportedFunctions(["Source"], ["Process"], sourceTable);

        Assert.Contains(targetTable.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    [Fact]
    public void AllTypes_ReturnsAllRegisteredTypes()
    {
        var table = new SymbolTable("Test");
        var shape = MakeShape("Order");
        var union = MakeUnion("Status");
        var error = MakeError("OrderError");
        var trait = MakeTrait("Billable");
        var module = MakeModule("Test", shape, union, error, trait);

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
        var f1 = MakeFunction("CreateOrder");
        var f2 = MakeFunction("CancelOrder");
        var module = MakeModule("Test", f1, f2);

        table.Register(module);

        var names = table.AllFunctions.Select(e => e.Name).ToHashSet();
        Assert.Contains("CreateOrder", names);
        Assert.Contains("CancelOrder", names);
        Assert.Equal(2, names.Count);
    }
}
