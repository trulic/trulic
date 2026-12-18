using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Lsp.LspPolicy;

namespace Trulic.Lsp.Handlers;

public static class DocumentSymbolExtractor
{
    // Internal so LspPolicyAdapterTests can pin the full 13-construct mapping.
    internal static SymbolKind KindFor(OutlineDecl decl) => decl.SymbolRendering() switch
    {
        LspSymbolKind.Variants.Module => SymbolKind.Module,
        LspSymbolKind.Variants.Class => SymbolKind.Class,
        LspSymbolKind.Variants.Enum => SymbolKind.Enum,
        LspSymbolKind.Variants.Interface => SymbolKind.Interface,
        LspSymbolKind.Variants.Function => SymbolKind.Function,
        LspSymbolKind.Variants.Constant => SymbolKind.Constant,
        LspSymbolKind.Variants.TypeParameter => SymbolKind.TypeParameter,
        LspSymbolKind.Variants.Key => SymbolKind.Key,
        LspSymbolKind.Variants.Field => SymbolKind.Field,
        LspSymbolKind.Variants.EnumMember => SymbolKind.EnumMember,
        _ => throw new ArgumentOutOfRangeException(nameof(decl), decl, "unmapped symbol kind"),
    };
    public static IReadOnlyList<DocumentSymbol> Extract(SyntaxTree tree)
    {
        if (ModuleSyntax.Of(tree) is not { } module)
            return [];
        var children = new List<DocumentSymbol>();

        foreach (var decl in module.Declarations)
        {
            var symbol = ExtractDeclaration(decl);
            if (symbol is not null)
                children.Add(symbol);
        }

        var moduleSymbol = new DocumentSymbol
        {
            Name = module.Name ?? "",
            Kind = KindFor(OutlineDecl.Module),
            Range = ToRange(module.Location),
            SelectionRange = ToRange(module.Location),
            Children = new Container<DocumentSymbol>(children),
        };

        return [moduleSymbol];
    }

    private static DocumentSymbol? ExtractDeclaration(DeclarationSyntax decl) => decl switch
    {
        ShapeDeclarationSyntax s => Symbol(s, OutlineDecl.Shape, s.Fields.Select(f => Symbol(f, OutlineDecl.Field))),
        UnionDeclarationSyntax u => Symbol(u, OutlineDecl.Union, u.Variants.Select(v => Symbol(v, OutlineDecl.Variant))),
        EnumDeclarationSyntax en => Symbol(en, OutlineDecl.Enum, en.Members.Select(m => Symbol(m, OutlineDecl.Member))),
        ErrorDeclarationSyntax e => Symbol(e, OutlineDecl.Error, e.Variants.Select(v => Symbol(v, OutlineDecl.Variant))),
        TraitDeclarationSyntax t => Symbol(t, OutlineDecl.Trait, t.Fields.Select(f => Symbol(f, OutlineDecl.Field))),
        FunctionDeclarationSyntax f => Symbol(f, OutlineDecl.Function),
        ConstDeclarationSyntax c => Symbol(c, OutlineDecl.Constant),
        TypeAliasDeclarationSyntax a => Symbol(a, OutlineDecl.TypeAlias),
        TagDeclarationSyntax tag => Symbol(tag, OutlineDecl.Tag),
        _ => null,
    };

    private static DocumentSymbol Symbol(SyntaxView view, OutlineDecl kind, IEnumerable<DocumentSymbol>? children = null) => new()
    {
        Name = NameOf(view) ?? "",
        Kind = KindFor(kind),
        Range = ToRange(view.Location),
        SelectionRange = ToRange(view.Location),
        Children = children is null ? null : new Container<DocumentSymbol>(children.ToList()),
    };

    private static string? NameOf(SyntaxView view) => view switch
    {
        DeclarationSyntax declaration => declaration.Name,
        FieldDeclarationSyntax field => field.Name,
        EnumMemberSyntax member => member.Name,
        UnionVariantSyntax variant => variant.Name,
        _ => null,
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
