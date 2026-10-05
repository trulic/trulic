using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.LspPolicy;

namespace Trulic.Lsp.Handlers;

/// <summary>
/// Produces hierarchical document symbols from a parsed module AST. Which
/// LSP symbol kind each construct renders as is decided by the dogfooded
/// <c>LspPolicy.trulic</c> (<c>SymbolRendering</c>); this extractor only
/// classifies AST nodes and builds the outline tree.
/// </summary>
public static class DocumentSymbolExtractor
{
    // Internal so LspPolicyAdapterTests can pin the full 11-variant mapping.
    internal static SymbolKind KindFor(OutlineDecl decl) => decl.SymbolRendering() switch
    {
        LspSymbolKind.Variants.Module => SymbolKind.Module,
        LspSymbolKind.Variants.Class => SymbolKind.Class,
        LspSymbolKind.Variants.Enum => SymbolKind.Enum,
        LspSymbolKind.Variants.Interface => SymbolKind.Interface,
        LspSymbolKind.Variants.Function => SymbolKind.Function,
        LspSymbolKind.Variants.TypeParameter => SymbolKind.TypeParameter,
        LspSymbolKind.Variants.Key => SymbolKind.Key,
        LspSymbolKind.Variants.Event => SymbolKind.Event,
        LspSymbolKind.Variants.Field => SymbolKind.Field,
        LspSymbolKind.Variants.EnumMember => SymbolKind.EnumMember,
        _ => throw new ArgumentOutOfRangeException(nameof(decl), decl, "unmapped symbol kind"),
    };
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
            Kind = KindFor(OutlineDecl.Module),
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
            Kind = KindFor(OutlineDecl.Shape),
            Range = ToRange(s.Location),
            SelectionRange = ToRange(s.Location),
            Children = new Container<DocumentSymbol>(
                s.Fields.Select(f => FieldSymbol(f)).ToList()),
        },
        UnionDecl u => new DocumentSymbol
        {
            Name = u.Name,
            Kind = KindFor(OutlineDecl.Union),
            Range = ToRange(u.Location),
            SelectionRange = ToRange(u.Location),
            Children = new Container<DocumentSymbol>(
                u.Variants.Select(v => VariantSymbol(v)).ToList()),
        },
        EnumDecl en => new DocumentSymbol
        {
            Name = en.Name,
            Kind = KindFor(OutlineDecl.Enum),
            Range = ToRange(en.Location),
            SelectionRange = ToRange(en.Location),
            Children = new Container<DocumentSymbol>(
                en.Members.Select(m => MemberSymbol(m)).ToList()),
        },
        ErrorDecl e => new DocumentSymbol
        {
            Name = e.Name,
            Kind = KindFor(OutlineDecl.Error),
            Range = ToRange(e.Location),
            SelectionRange = ToRange(e.Location),
            Children = new Container<DocumentSymbol>(
                e.Variants.Select(v => VariantSymbol(v)).ToList()),
        },
        TraitDecl t => new DocumentSymbol
        {
            Name = t.Name,
            Kind = KindFor(OutlineDecl.Trait),
            Range = ToRange(t.Location),
            SelectionRange = ToRange(t.Location),
            Children = new Container<DocumentSymbol>(
                t.Fields.Select(f => FieldSymbol(f)).ToList()),
        },
        FunctionDecl f => new DocumentSymbol
        {
            Name = f.Name,
            Kind = KindFor(OutlineDecl.Function),
            Range = ToRange(f.Location),
            SelectionRange = ToRange(f.Location),
        },
        TypeAliasDecl a => new DocumentSymbol
        {
            Name = a.Name,
            Kind = KindFor(OutlineDecl.TypeAlias),
            Range = ToRange(a.Location),
            SelectionRange = ToRange(a.Location),
        },
        TagDecl tag => new DocumentSymbol
        {
            Name = tag.Name,
            Kind = KindFor(OutlineDecl.Tag),
            Range = ToRange(tag.Location),
            SelectionRange = ToRange(tag.Location),
        },
        ProjectionDecl p => new DocumentSymbol
        {
            Name = p.Name,
            Kind = KindFor(OutlineDecl.Projection),
            Range = ToRange(p.Location),
            SelectionRange = ToRange(p.Location),
        },
        _ => null,
    };

    private static DocumentSymbol FieldSymbol(FieldDecl f) => new()
    {
        Name = f.Name,
        Kind = KindFor(OutlineDecl.Field),
        Range = ToRange(f.Location),
        SelectionRange = ToRange(f.Location),
    };

    private static DocumentSymbol MemberSymbol(EnumMember m) => new()
    {
        Name = m.Name,
        Kind = KindFor(OutlineDecl.Member),
        Range = ToRange(m.Location),
        SelectionRange = ToRange(m.Location),
    };

    private static DocumentSymbol VariantSymbol(UnionVariant v) => new()
    {
        Name = v.Name,
        Kind = KindFor(OutlineDecl.Variant),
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
