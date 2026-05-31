using Superpower;
using Trulic.Compiler.Ast;
using static Trulic.Compiler.Syntax.Parsers.CommonParsers;

#pragma warning disable CS8602, CS8603, CS8604

namespace Trulic.Compiler.Syntax.Parsers;

/// <summary>
/// Composes all sub-parsers into the top-level module parser.
/// </summary>
public static class ModuleParser
{
    /// <summary>
    /// Parses a complete Trulic module from a token stream.
    /// </summary>
    public static readonly TokenListParser<TokenKind, ModuleDecl> Module = Parse.Ref(() => ModuleImpl);
    private static TokenListParser<TokenKind, ModuleDecl> ModuleImpl =>
        from _nl1 in SkipNewlines
        from loc in CurrentPos
        from header in DeclarationParsers.ModuleHeader
        from _nl2 in SkipNewlines
        from imports in ImportSection
        from rationale in RationaleSection
        from declarations in DeclarationsSection
        from _nl3 in SkipNewlines
        from _eof in Tok(TokenKind.Eof)
        select new ModuleDecl(
            header.Name,
            imports,
            declarations,
            rationale,
            loc,
            header.IsExtern)
        {
            ImplPaths = header.ImplPaths,
        };

    /// <summary>
    /// Skips newlines and stray doc comments that appear between sections.
    /// </summary>
    private static readonly TokenListParser<TokenKind, Unit> SkipNonCode =
        Tok(TokenKind.Newline).Or(Tok(TokenKind.DocComment)).IgnoreMany();

    // -------------------------------------------------------------------------
    // Import section
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, IReadOnlyList<ImportDecl>> ImportSection = Parse.Ref(() =>
        DeclarationParsers.ImportDecl
            .Before(SkipNewlines)
            .Many()
            .Select(imports => (IReadOnlyList<ImportDecl>)imports.ToList()));

    // -------------------------------------------------------------------------
    // Rationale section (optional)
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, RationaleBlock?> RationaleSection = Parse.Ref(() =>
        SkipNonCode.IgnoreThen(DeclarationParsers.RationaleBlock).Before(SkipNewlines).Try()
            .Optional()
            .Select(opt => opt.HasValue ? opt.Value : null));

    // -------------------------------------------------------------------------
    // Declarations section
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, IReadOnlyList<AstNode>> DeclarationsSection = Parse.Ref(() =>
        DeclarationParsers.Declaration
            .Before(SkipNewlines)
            .Many()
            .Select(decls => (IReadOnlyList<AstNode>)decls.ToList()));
}
