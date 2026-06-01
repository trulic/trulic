using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// Tests for the References resolver: standard flat results for
/// textDocument/references and kind-grouped results for the custom
/// trulic/references request.
/// </summary>
public class ReferencesResolverTests
{
    private const string LibModule = """
        module Refs.Lib

        type Money: Decimal

        pure Discount(amount: Money, rate: Decimal): Money
        {
          return amount * rate;
        }
        """;

    private const string AppModule = """
        module Refs.App

        import Refs.Lib { Money, Discount }

        shape Cart {
          Total: Money
        }

        pure Checkout(cart: Cart): Money
        {
          return Discount(cart.Total, 0.1);
        }
        """;

    private const string SpecsModule = """
        module Refs.Specs

        pure Double(x: Integer): Integer
          fulfills("SPEC-001")
          verify "doubles" {
            (2) == 4
          }
        {
          return x * 2;
        }

        pure Triple(x: Integer): Integer
          fulfills("SPEC-001")
        {
          return x * 3;
        }
        """;

    private static TrulicWorkspace CreateWorkspace()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///lib.trulic", LibModule);
        workspace.OpenDocument("file:///app.trulic", AppModule);
        workspace.OpenDocument("file:///specs.trulic", SpecsModule);
        return workspace;
    }

    // -------------------------------------------------------------------------
    // Standard references (flat list)
    // -------------------------------------------------------------------------

    [Fact]
    public void Resolve_OnTypeDefinition_FindsAllReferencesAcrossModules()
    {
        var workspace = CreateWorkspace();

        // Cursor on "Money" in "type Money: Decimal" (line 3, col 6)
        var results = ReferencesResolver.Resolve(
            workspace, "file:///lib.trulic", 3, 7, includeDeclaration: false);

        // Lib: param type + return type = 2; App: import + field type + return type = 3
        Assert.Equal(5, results.Count);
        Assert.Equal(2, results.Count(r => r.Uri == "file:///lib.trulic"));
        Assert.Equal(3, results.Count(r => r.Uri == "file:///app.trulic"));
    }

    [Fact]
    public void Resolve_IncludeDeclaration_PrependsDefinition()
    {
        var workspace = CreateWorkspace();

        var without = ReferencesResolver.Resolve(
            workspace, "file:///lib.trulic", 3, 7, includeDeclaration: false);
        var with = ReferencesResolver.Resolve(
            workspace, "file:///lib.trulic", 3, 7, includeDeclaration: true);

        Assert.Equal(without.Count + 1, with.Count);
        Assert.Contains(with, r =>
            r.Uri == "file:///lib.trulic" && r.Line == 3 && r.Column == 6 && r.Usage == UsageKind.Definition);
    }

    [Fact]
    public void Resolve_OnReference_FindsSameResultsAsOnDefinition()
    {
        var workspace = CreateWorkspace();

        // Cursor on "Money" in app.trulic "  Total: Money" (line 6, col 10)
        var fromReference = ReferencesResolver.Resolve(
            workspace, "file:///app.trulic", 6, 11, includeDeclaration: true);
        var fromDefinition = ReferencesResolver.Resolve(
            workspace, "file:///lib.trulic", 3, 7, includeDeclaration: true);

        Assert.Equal(fromDefinition.Count, fromReference.Count);
    }

    [Fact]
    public void Resolve_OnFunction_FindsImportAndCall()
    {
        var workspace = CreateWorkspace();

        // Cursor on "Discount" definition (line 5, col 6 in lib)
        var results = ReferencesResolver.Resolve(
            workspace, "file:///lib.trulic", 5, 8, includeDeclaration: false);

        Assert.Equal(2, results.Count);
        Assert.Equal(1, results.Count(r => r.Usage == UsageKind.Import));
        Assert.Equal(1, results.Count(r => r.Usage == UsageKind.ValuePosition));
    }

    [Fact]
    public void Resolve_OnFulfillsId_GroupsAllFulfillingDeclarations()
    {
        var workspace = CreateWorkspace();

        // Cursor inside "SPEC-001" string on line 4 of specs.trulic
        var results = ReferencesResolver.Resolve(
            workspace, "file:///specs.trulic", 4, 14, includeDeclaration: true);

        // Two fulfills occurrences, no definition (fulfills IDs are definition-less)
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(UsageKind.Fulfills, r.Usage));
    }

    [Fact]
    public void Resolve_OnKeyword_ReturnsEmpty()
    {
        var workspace = CreateWorkspace();

        var results = ReferencesResolver.Resolve(
            workspace, "file:///lib.trulic", 3, 2, includeDeclaration: true);

        Assert.Empty(results);
    }

    [Fact]
    public void Resolve_OnUnknownDocument_ReturnsEmpty()
    {
        var workspace = CreateWorkspace();

        var results = ReferencesResolver.Resolve(
            workspace, "file:///unknown.trulic", 1, 1, includeDeclaration: true);

        Assert.Empty(results);
    }

    // -------------------------------------------------------------------------
    // Kind-grouped references (custom trulic/references request)
    // -------------------------------------------------------------------------

    [Fact]
    public void ResolveWithKinds_ReturnsSymbolMetadata()
    {
        var workspace = CreateWorkspace();

        var result = ReferencesResolver.ResolveWithKinds(workspace, "file:///lib.trulic", 3, 7);

        Assert.NotNull(result);
        Assert.Equal("Money", result.Name);
        Assert.Equal(SymbolKind.Type, result.Kind);
        Assert.Equal("Refs.Lib", result.Module);
    }

    [Fact]
    public void ResolveWithKinds_IncludesDefinitionSeparately()
    {
        var workspace = CreateWorkspace();

        var result = ReferencesResolver.ResolveWithKinds(workspace, "file:///lib.trulic", 3, 7);

        Assert.NotNull(result);
        Assert.NotNull(result.Definition);
        Assert.Equal(3, result.Definition.Line);
        Assert.Equal(6, result.Definition.Column);
    }

    [Fact]
    public void ResolveWithKinds_FulfillsId_HasNullDefinition()
    {
        var workspace = CreateWorkspace();

        var result = ReferencesResolver.ResolveWithKinds(workspace, "file:///specs.trulic", 4, 14);

        Assert.NotNull(result);
        Assert.Equal(SymbolKind.FulfillsId, result.Kind);
        Assert.Null(result.Definition);
        Assert.Equal(2, result.References.Count);
    }

    [Fact]
    public void ResolveWithKinds_ReferencesCarryUsageKinds()
    {
        var workspace = CreateWorkspace();

        var result = ReferencesResolver.ResolveWithKinds(workspace, "file:///lib.trulic", 3, 7);

        Assert.NotNull(result);

        var byUsage = result.References
            .GroupBy(r => r.Usage)
            .ToDictionary(g => g.Key, g => g.Count());

        // Money: 4 type positions (lib param/return + app field/return) + 1 import
        Assert.Equal(4, byUsage[UsageKind.TypePosition]);
        Assert.Equal(1, byUsage[UsageKind.Import]);
    }

    [Fact]
    public void ResolveWithKinds_OnNonSymbol_ReturnsNull()
    {
        var workspace = CreateWorkspace();

        Assert.Null(ReferencesResolver.ResolveWithKinds(workspace, "file:///lib.trulic", 2, 1));
    }
}
