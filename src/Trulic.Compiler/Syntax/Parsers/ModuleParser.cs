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
        from nsPrefix in NamespaceSection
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
            NamespacePrefix = nsPrefix,
        };

    /// <summary>
    /// Skips newlines and stray doc comments that appear between sections.
    /// </summary>
    private static readonly TokenListParser<TokenKind, Unit> SkipNonCode =
        Tok(TokenKind.Newline).Or(Tok(TokenKind.DocComment)).IgnoreMany();

    // -------------------------------------------------------------------------
    // Namespace section (optional, #306)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Optional <c>namespace Dotted.Prefix</c> line between the module header
    /// and the import section. The prefix is prepended to the module name to
    /// form the emit namespace (ADR-0006); it never replaces the module name.
    /// No <c>Try()</c>: once the <c>namespace</c> keyword is consumed nothing
    /// else can legally follow but a qualified name, so a malformed clause
    /// fails right there with a targeted "expected Identifier" error instead
    /// of backtracking into a confusing unexpected-token failure later.
    /// </summary>
    private static readonly TokenListParser<TokenKind, string?> NamespaceSection = Parse.Ref(() =>
        DeclarationParsers.NamespaceClause.Before(SkipNewlines)
            .Optional()
            .Select(opt => opt.HasValue ? opt.Value : null));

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
