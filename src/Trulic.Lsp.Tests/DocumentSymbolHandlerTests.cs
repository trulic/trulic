using Trulic.Lsp.Handlers;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Trulic.Lsp.Tests;

public class DocumentSymbolHandlerTests
{
    private static Trulic.Compiler.Syntax.Tree.SyntaxTree Parse(string source) => Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source);

    [Fact]
    public void Handle_EmptyModule_ReturnsModuleSymbolOnly()
    {
        var module = Parse("""
            module Test.Empty
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);

        Assert.Single(symbols);
        Assert.Equal("Test.Empty", symbols[0].Name);
        Assert.Equal(SymbolKind.Module, symbols[0].Kind);
    }

    [Fact]
    public void Handle_WithShapes_ReturnsNestedFieldSymbols()
    {
        var module = Parse("""
            module Test.Shapes

            shape Order {
                Id: String
                Total: Decimal
            }
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var moduleSymbol = symbols[0];

        var shapeSymbol = Assert.Single(moduleSymbol.Children!);
        Assert.Equal("Order", shapeSymbol.Name);
        Assert.Equal(SymbolKind.Class, shapeSymbol.Kind);

        Assert.Equal(2, shapeSymbol.Children!.Count());
        Assert.Contains(shapeSymbol.Children!, c => c.Name == "Id" && c.Kind == SymbolKind.Field);
        Assert.Contains(shapeSymbol.Children!, c => c.Name == "Total" && c.Kind == SymbolKind.Field);
    }

    [Fact]
    public void Handle_WithUnions_ReturnsNestedVariantSymbols()
    {
        var module = Parse("""
            module Test.Unions

            union Status {
                Draft
                Active
                Closed(Reason: String)
            }
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var unionSymbol = symbols[0].Children!.First();

        Assert.Equal("Status", unionSymbol.Name);
        Assert.Equal(SymbolKind.Enum, unionSymbol.Kind);
        Assert.Equal(3, unionSymbol.Children!.Count());
        Assert.Contains(unionSymbol.Children!, c => c.Name == "Draft" && c.Kind == SymbolKind.EnumMember);
    }

    [Fact]
    public void Handle_WithFunctions_ReturnsFunctionSymbols()
    {
        var module = Parse("""
            module Test.Funcs

            pure Add(a: Integer, b: Integer): Integer {
                return a + b;
            }
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var funcSymbol = symbols[0].Children!.First();

        Assert.Equal("Add", funcSymbol.Name);
        Assert.Equal(SymbolKind.Function, funcSymbol.Kind);
    }

    [Fact]
    public void Handle_WithTraits_ReturnsTraitSymbols()
    {
        var module = Parse("""
            module Test.Traits

            trait Billable {
                Total: Decimal
            }
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var traitSymbol = symbols[0].Children!.First();

        Assert.Equal("Billable", traitSymbol.Name);
        Assert.Equal(SymbolKind.Interface, traitSymbol.Kind);
        Assert.Single(traitSymbol.Children!);
    }

    [Fact]
    public void Handle_WithTypeAliases_ReturnsTypeSymbols()
    {
        var module = Parse("""
            module Test.Types

            type Money: Decimal
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var typeSymbol = symbols[0].Children!.First();

        Assert.Equal("Money", typeSymbol.Name);
        Assert.Equal(SymbolKind.TypeParameter, typeSymbol.Kind);
    }

    [Fact]
    public void Handle_WithTags_ReturnsTagSymbols()
    {
        var module = Parse("""
            module Test.Tags

            tag PII
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var tagSymbol = symbols[0].Children!.First();

        Assert.Equal("PII", tagSymbol.Name);
        Assert.Equal(SymbolKind.Key, tagSymbol.Kind);
    }

    [Fact]
    public void Handle_AllDeclarationTypes_CorrectSymbolKinds()
    {
        var module = Parse("""
            module Test.All

            type Money: Decimal

            trait Billable {
                Total: Decimal
            }

            union Status {
                Active
                Inactive
            }

            shape Order {
                Id: String
            }

            pure GetId(o: Order): String {
                return o.Id;
            }

            tag Audit
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var children = symbols[0].Children!.ToList();

        Assert.Equal(6, children.Count);
        Assert.Contains(children, c => c.Kind == SymbolKind.TypeParameter); // type alias
        Assert.Contains(children, c => c.Kind == SymbolKind.Interface);     // trait
        Assert.Contains(children, c => c.Kind == SymbolKind.Enum);          // union
        Assert.Contains(children, c => c.Kind == SymbolKind.Class);         // shape
        Assert.Contains(children, c => c.Kind == SymbolKind.Function);      // function
        Assert.Contains(children, c => c.Kind == SymbolKind.Key);           // tag
    }

    // --- Edge cases ---

    [Fact]
    public void Handle_WithError_ReturnsEnumSymbol()
    {
        var module = Parse("""
            module Test.Errors

            error OrderError {
                NotFound(Id: String)
                Conflict
            }
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var errorSymbol = symbols[0].Children!.First();

        Assert.Equal("OrderError", errorSymbol.Name);
        Assert.Equal(SymbolKind.Enum, errorSymbol.Kind);
        Assert.Equal(2, errorSymbol.Children!.Count());
    }

    [Fact]
    public void Handle_ShapeWithNoFields_ReturnsEmptyChildren()
    {
        var module = Parse("""
            module Test.EmptyShape

            shape Empty {
            }
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var shapeSymbol = symbols[0].Children!.First();

        Assert.Equal("Empty", shapeSymbol.Name);
        Assert.Empty(shapeSymbol.Children!);
    }

    [Fact]
    public void Handle_TraitWithNoFields_ReturnsEmptyChildren()
    {
        var module = Parse("""
            module Test.EmptyTrait

            trait Marker {
            }
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var traitSymbol = symbols[0].Children!.First();

        Assert.Equal("Marker", traitSymbol.Name);
        Assert.Equal(SymbolKind.Interface, traitSymbol.Kind);
        Assert.Empty(traitSymbol.Children!);
    }

    [Fact]
    public void Handle_ContextualFunction_ReturnsFunctionSymbol()
    {
        var module = Parse("""
            module Test.Ctx

            contextual Now(): Instant using [Moment] {
                return Moment;
            }
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var funcSymbol = symbols[0].Children!.First();

        Assert.Equal("Now", funcSymbol.Name);
        Assert.Equal(SymbolKind.Function, funcSymbol.Kind);
    }

    [Fact]
    public void Handle_SymbolRanges_HaveCorrectLineMapping()
    {
        var module = Parse("""
            module Test.Ranges

            type Money: Decimal
            """);

        var symbols = DocumentSymbolExtractor.Extract(module);
        var moduleSymbol = symbols[0];

        // Module declaration at line 1 → LSP line 0
        Assert.Equal(0, moduleSymbol.Range.Start.Line);

        var typeSymbol = moduleSymbol.Children!.First();
        // Type declaration at line 3 → LSP line 2
        Assert.Equal(2, typeSymbol.Range.Start.Line);
    }
}
