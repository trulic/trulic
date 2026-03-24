using Pidgin;
using static Pidgin.Parser;
using Trulic.Compiler.Ast;
using static Trulic.Compiler.Syntax.Parsers.CommonParsers;

// Pidgin LINQ query comprehensions produce false-positive nullable warnings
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
    public static readonly Parser<Token, ModuleDecl> Module = Rec(() => ModuleImpl);
    private static Parser<Token, ModuleDecl> ModuleImpl =>
        from _nl1 in SkipNewlines
        from loc in CurrentPos
        from moduleName in DeclarationParsers.ModuleDecl
        from _nl2 in SkipNewlines
        from imports in ImportSection
        from rationale in RationaleSection
        from declarations in DeclarationsSection
        from _nl3 in SkipNewlines
        from _eof in Tok(TokenKind.Eof)
        select new ModuleDecl(
            moduleName,
            imports,
            declarations,
            rationale,
            loc);

    /// <summary>
    /// Skips newlines and stray doc comments that appear between sections.
    /// </summary>
    private static readonly Parser<Token, Unit> SkipNonCode =
        Tok(TokenKind.Newline).Or(Tok(TokenKind.DocComment)).SkipMany();

    // -------------------------------------------------------------------------
    // Import section
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, IReadOnlyList<ImportDecl>> ImportSection = Rec(() =>
        DeclarationParsers.ImportDecl
            .Before(SkipNewlines)
            .Many()
            .Select(imports => (IReadOnlyList<ImportDecl>)imports.ToList()));

    // -------------------------------------------------------------------------
    // Rationale section (optional)
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, RationaleBlock?> RationaleSection = Rec(() =>
        Try(SkipNonCode.Then(DeclarationParsers.RationaleBlock).Before(SkipNewlines))
            .Optional()
            .Select(opt => opt.HasValue ? opt.Value : null));

    // -------------------------------------------------------------------------
    // Declarations section
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, IReadOnlyList<AstNode>> DeclarationsSection = Rec(() =>
        DeclarationParsers.Declaration
            .Before(SkipNewlines)
            .Many()
            .Select(decls => (IReadOnlyList<AstNode>)decls.ToList()));
}
