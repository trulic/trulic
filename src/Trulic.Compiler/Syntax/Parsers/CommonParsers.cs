using Pidgin;
using static Pidgin.Parser;
using Trulic.Compiler.Ast;

// Pidgin LINQ query comprehensions produce false-positive nullable warnings
#pragma warning disable CS8602, CS8603, CS8604

namespace Trulic.Compiler.Syntax.Parsers;

/// <summary>
/// Shared parser combinators for matching tokens, identifiers, types, fields, and parameters.
/// </summary>
public static class CommonParsers
{
    // -------------------------------------------------------------------------
    // Source location helper (must be first — other fields depend on it)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Returns the source location of the current token without consuming it.
    /// </summary>
    public static readonly Parser<Token, SourceLocation> CurrentPos =
        Lookahead(Parser<Token>.Any)
            .Select(t => new SourceLocation(t.Line, t.Column))
            .Or(Parser<Token>.Return(new SourceLocation(0, 0)));

    // -------------------------------------------------------------------------
    // Token matchers
    // -------------------------------------------------------------------------

    /// <summary>Matches a token of the given kind and returns it.</summary>
    public static Parser<Token, Token> Tok(TokenKind kind) =>
        Parser<Token>.Token(t => t.Kind == kind);

    /// <summary>Matches a token of the given kind and returns its string value.</summary>
    public static Parser<Token, string> TokValue(TokenKind kind) =>
        Tok(kind).Select(t => t.Value);

    /// <summary>Matches a keyword token with a specific value.</summary>
    public static Parser<Token, Token> Keyword(TokenKind kind) =>
        Tok(kind);

    // -------------------------------------------------------------------------
    // Newline handling
    // -------------------------------------------------------------------------

    /// <summary>Skips zero or more Newline tokens.</summary>
    public static readonly Parser<Token, Unit> SkipNewlines =
        Tok(TokenKind.Newline).SkipMany();

    /// <summary>Skips at least one Newline token.</summary>
    public static readonly Parser<Token, Unit> Newline =
        Tok(TokenKind.Newline).SkipAtLeastOnce();

    // -------------------------------------------------------------------------
    // Identifiers
    // -------------------------------------------------------------------------

    /// <summary>Parses an Identifier token and returns the name string.</summary>
    public static readonly Parser<Token, string> Identifier =
        TokValue(TokenKind.Identifier);

    /// <summary>Parses a TypeIdentifier token and returns the name string.</summary>
    public static readonly Parser<Token, string> TypeIdentifier =
        TokValue(TokenKind.TypeIdentifier);

    /// <summary>Parses either an Identifier or TypeIdentifier.</summary>
    public static readonly Parser<Token, string> AnyName =
        Identifier.Or(TypeIdentifier);

    /// <summary>
    /// Parses a type name which can be a TypeIdentifier or one of the
    /// built-in type keywords (Option, Result, List, Map).
    /// </summary>
    public static readonly Parser<Token, string> TypeName =
        TypeIdentifier
            .Or(TokValue(TokenKind.Option))
            .Or(TokValue(TokenKind.Result))
            .Or(TokValue(TokenKind.List))
            .Or(TokValue(TokenKind.Map));

    /// <summary>
    /// Parses a dotted qualified name like Examples.Shared.
    /// Returns the list of segments.
    /// </summary>
    public static readonly Parser<Token, IReadOnlyList<string>> QualifiedName =
        AnyName.SeparatedAtLeastOnce(Tok(TokenKind.Dot))
            .Select(parts => (IReadOnlyList<string>)parts.ToList());

    /// <summary>
    /// Parses a dotted qualified name as a single joined string.
    /// </summary>
    public static readonly Parser<Token, string> QualifiedNameString =
        QualifiedName.Select(parts => string.Join(".", parts));

    // -------------------------------------------------------------------------
    // Type references
    // -------------------------------------------------------------------------

    /// <summary>
    /// Parses a type reference including generic arguments.
    /// Examples: Integer, List&lt;Order&gt;, Result&lt;T, E&gt;, Option&lt;DateTime&gt;.
    /// </summary>
    public static readonly Parser<Token, TypeRef> TypeRef = Rec(() => TypeRefImpl);

    private static Parser<Token, TypeRef> TypeRefImpl =>
        from loc in CurrentPos
        from name in TypeName
        from args in GenericArgs.Optional()
        select new TypeRef(
            name,
            args.HasValue ? args.Value : Array.Empty<TypeRef>(),
            loc);

    private static Parser<Token, IReadOnlyList<TypeRef>> GenericArgs =>
        Tok(TokenKind.LessThan)
            .Then(CommaSep(TypeRef))
            .Before(Tok(TokenKind.GreaterThan));

    // -------------------------------------------------------------------------
    // Comma-separated lists
    // -------------------------------------------------------------------------

    /// <summary>Parses a comma-separated list of items (zero or more).</summary>
    public static Parser<Token, IReadOnlyList<T>> CommaSep<T>(Parser<Token, T> item) =>
        item.Separated(Tok(TokenKind.Comma).Between(SkipNewlines, SkipNewlines))
            .Select(items => (IReadOnlyList<T>)items.ToList());

    /// <summary>Parses a comma-separated list allowing a trailing comma.</summary>
    public static Parser<Token, IReadOnlyList<T>> CommaSepTrailing<T>(Parser<Token, T> item) =>
        item.SeparatedAndOptionallyTerminated(Tok(TokenKind.Comma).Between(SkipNewlines, SkipNewlines))
            .Select(items => (IReadOnlyList<T>)items.ToList());

    // -------------------------------------------------------------------------
    // Doc comments
    // -------------------------------------------------------------------------

    /// <summary>
    /// Collects zero or more consecutive DocComment tokens into a single DocComment node.
    /// Returns null if no doc comments are present.
    /// </summary>
    public static readonly Parser<Token, DocComment?> DocComments =
        Tok(TokenKind.DocComment).AtLeastOnce()
            .Select(tokens =>
            {
                var list = tokens.ToList();
                var text = string.Join("\n", list.Select(t => t.Value));
                return (DocComment?)new DocComment(text, new SourceLocation(list[0].Line, list[0].Column));
            })
            .Before(SkipNewlines)
            .Optional()
            .Select(opt => opt.HasValue ? opt.Value : null);

    // -------------------------------------------------------------------------
    // Tags
    // -------------------------------------------------------------------------

    /// <summary>
    /// Parses a tag application: @TagName or @TagName(Field: value).
    /// </summary>
    public static readonly Parser<Token, TagApplication> TagApplication =
        Rec(() => TagApplicationImpl);

    private static Parser<Token, TagApplication> TagApplicationImpl =>
        from loc in CurrentPos
        from _at in Tok(TokenKind.At)
        from name in TypeIdentifier
        from args in TagArgs.Optional()
        select new TagApplication(
            name,
            args.HasValue ? args.Value : Array.Empty<FieldAssignment>(),
            loc);

    private static Parser<Token, IReadOnlyList<FieldAssignment>> TagArgs =>
        Tok(TokenKind.LParen)
            .Then(CommaSep(FieldAssignment))
            .Before(Tok(TokenKind.RParen));

    // -------------------------------------------------------------------------
    // Fields and parameters
    // -------------------------------------------------------------------------

    /// <summary>
    /// Parses a field assignment: Name: expr or Name.Subfield: expr.
    /// </summary>
    public static readonly Parser<Token, FieldAssignment> FieldAssignment =
        Rec(() => FieldAssignmentImpl);

    private static Parser<Token, FieldAssignment> FieldAssignmentImpl =>
        from loc in CurrentPos
        from path in AnyName.SeparatedAtLeastOnce(Tok(TokenKind.Dot))
        from _colon in Tok(TokenKind.Colon)
        from value in ExpressionParser.Expr
        select new FieldAssignment(
            (IReadOnlyList<string>)path.ToList(),
            value,
            loc);

    /// <summary>
    /// Parses a field declaration: tags doc Name: Type.
    /// </summary>
    public static readonly Parser<Token, FieldDecl> FieldDecl =
        Rec(() => FieldDeclImpl);

    private static Parser<Token, FieldDecl> FieldDeclImpl =>
        from doc in DocComments
        from tags in TagApplication.Before(SkipNewlines).Many()
        from loc in CurrentPos
        from name in TypeIdentifier
        from _colon in Tok(TokenKind.Colon)
        from type in TypeRef
        select new FieldDecl(
            name,
            type,
            tags.ToList(),
            doc,
            null,
            loc);

    /// <summary>
    /// Parses a function parameter: name: Type.
    /// </summary>
    public static readonly Parser<Token, ParamDecl> ParamDecl =
        Rec(() => ParamDeclImpl);

    private static Parser<Token, ParamDecl> ParamDeclImpl =>
        from loc in CurrentPos
        from name in AnyName
        from _colon in Tok(TokenKind.Colon)
        from tags in TagApplication.Many()
        from type in TypeRef
        select new ParamDecl(name, type, tags.ToList(), loc);

    /// <summary>
    /// Parses a parenthesized parameter list: (param1: Type1, param2: Type2).
    /// </summary>
    public static readonly Parser<Token, IReadOnlyList<ParamDecl>> ParamList =
        Tok(TokenKind.LParen)
            .Then(CommaSep(ParamDecl))
            .Before(Tok(TokenKind.RParen));

    /// <summary>Empty parameter list: ().</summary>
    public static readonly Parser<Token, IReadOnlyList<ParamDecl>> EmptyParamList =
        Tok(TokenKind.LParen)
            .Then(Tok(TokenKind.RParen))
            .Select(_ => (IReadOnlyList<ParamDecl>)Array.Empty<ParamDecl>());

    /// <summary>Parses either a populated or empty parameter list.</summary>
    public static readonly Parser<Token, IReadOnlyList<ParamDecl>> ParamListOrEmpty =
        Try(ParamList).Or(EmptyParamList);

    // -------------------------------------------------------------------------
    // Capabilities list
    // -------------------------------------------------------------------------

    /// <summary>Parses using [Cap1, Cap2].</summary>
    public static readonly Parser<Token, IReadOnlyList<string>> UsingCapabilities =
        Tok(TokenKind.Using)
            .Then(Tok(TokenKind.LBracket))
            .Then(CommaSep(TypeIdentifier))
            .Before(Tok(TokenKind.RBracket));

}
