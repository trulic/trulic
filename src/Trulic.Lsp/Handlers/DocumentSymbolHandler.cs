using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Trulic.Lsp.Handlers;

/// <summary>
/// Produces hierarchical document symbols from a parsed module AST.
/// </summary>
public static class DocumentSymbolExtractor
{
    public static IReadOnlyList<DocumentSymbol> Extract(ModuleDecl module)
    {
        var children = new List<DocumentSymbol>();

        foreach (var decl in module.Declarations)
        {
            var symbol = ExtractDeclaration(decl);
            if (symbol is not null)
                children.Add(symbol);
        }

        var moduleSymbol = new DocumentSymbol
        {
            Name = module.Name,
            Kind = SymbolKind.Module,
            Range = ToRange(module.Location),
            SelectionRange = ToRange(module.Location),
            Children = new Container<DocumentSymbol>(children),
        };

        return [moduleSymbol];
    }

    private static DocumentSymbol? ExtractDeclaration(AstNode decl) => decl switch
    {
        ShapeDecl s => new DocumentSymbol
        {
            Name = s.Name,
            Kind = SymbolKind.Class,
            Range = ToRange(s.Location),
            SelectionRange = ToRange(s.Location),
            Children = new Container<DocumentSymbol>(
                s.Fields.Select(f => FieldSymbol(f)).ToList()),
        },
        UnionDecl u => new DocumentSymbol
        {
            Name = u.Name,
            Kind = SymbolKind.Enum,
            Range = ToRange(u.Location),
            SelectionRange = ToRange(u.Location),
            Children = new Container<DocumentSymbol>(
                u.Variants.Select(v => VariantSymbol(v)).ToList()),
        },
        ErrorDecl e => new DocumentSymbol
        {
            Name = e.Name,
            Kind = SymbolKind.Enum,
            Range = ToRange(e.Location),
            SelectionRange = ToRange(e.Location),
            Children = new Container<DocumentSymbol>(
                e.Variants.Select(v => VariantSymbol(v)).ToList()),
        },
        TraitDecl t => new DocumentSymbol
        {
            Name = t.Name,
            Kind = SymbolKind.Interface,
            Range = ToRange(t.Location),
            SelectionRange = ToRange(t.Location),
            Children = new Container<DocumentSymbol>(
                t.Fields.Select(f => FieldSymbol(f)).ToList()),
        },
        FunctionDecl f => new DocumentSymbol
        {
            Name = f.Name,
            Kind = SymbolKind.Function,
            Range = ToRange(f.Location),
            SelectionRange = ToRange(f.Location),
        },
        TypeAliasDecl a => new DocumentSymbol
        {
            Name = a.Name,
            Kind = SymbolKind.TypeParameter,
            Range = ToRange(a.Location),
            SelectionRange = ToRange(a.Location),
        },
        TagDecl tag => new DocumentSymbol
        {
            Name = tag.Name,
            Kind = SymbolKind.Key,
            Range = ToRange(tag.Location),
            SelectionRange = ToRange(tag.Location),
        },
        ProjectionDecl p => new DocumentSymbol
        {
            Name = p.Name,
            Kind = SymbolKind.Event,
            Range = ToRange(p.Location),
            SelectionRange = ToRange(p.Location),
        },
        _ => null,
    };

    private static DocumentSymbol FieldSymbol(FieldDecl f) => new()
    {
        Name = f.Name,
        Kind = SymbolKind.Field,
        Range = ToRange(f.Location),
        SelectionRange = ToRange(f.Location),
    };

    private static DocumentSymbol VariantSymbol(UnionVariant v) => new()
    {
        Name = v.Name,
        Kind = SymbolKind.EnumMember,
        Range = ToRange(v.Location),
        SelectionRange = ToRange(v.Location),
    };

    private static OmniSharp.Extensions.LanguageServer.Protocol.Models.Range ToRange(SourceLocation loc)
    {
        var line = Math.Max(0, loc.Line - 1);
        var col = Math.Max(0, loc.Column - 1);
        return new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
            new Position(line, col),
            new Position(line, col));
    }
}
