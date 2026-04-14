using Superpower;
using Superpower.Model;
using Trulic.Compiler.Ast;

#pragma warning disable CS8602, CS8603, CS8604

namespace Trulic.Compiler.Syntax.Parsers;

/// <summary>
/// Shared parser combinators for matching tokens, identifiers, types, fields, and parameters.
/// </summary>
public static class CommonParsers
{
    // -------------------------------------------------------------------------
    // Cached expectations arrays — avoids allocating on every Tok() failure
    // -------------------------------------------------------------------------

    private static readonly Dictionary<TokenKind, string[]> ExpectationsCache = BuildExpectationsCache();

    private static Dictionary<TokenKind, string[]> BuildExpectationsCache()
    {
        var values = (TokenKind[])Enum.GetValues(typeof(TokenKind));
        var cache = new Dictionary<TokenKind, string[]>(values.Length);
        foreach (var kind in values)
            cache[kind] = new[] { kind.ToString() };
        return cache;
    }

    // -------------------------------------------------------------------------
    // Source location helper (must be first — other fields depend on it)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Returns the source location of the current token without consuming it.
    /// </summary>
    public static readonly TokenListParser<TokenKind, SourceLocation> CurrentPos =
        input =>
        {
            if (input.IsAtEnd)
                return TokenListParserResult.Value(new SourceLocation(0, 0), input, input);
            var peek = input.ConsumeToken();
            var original = ParseContext.GetOriginalBySpan(peek.Value);
            return TokenListParserResult.Value(
                new SourceLocation(original.Line, original.Column), input, input);
        };

    // -------------------------------------------------------------------------
    // Token matchers
    // -------------------------------------------------------------------------

    /// <summary>Matches a token of the given kind and returns the original Trulic Token.</summary>
    public static TokenListParser<TokenKind, Token> Tok(TokenKind kind) =>
        input =>
        {
            var next = input.ConsumeToken();
            if (!next.HasValue || !next.Value.Kind.Equals(kind))
                return TokenListParserResult.Empty<TokenKind, Token>(input, ExpectationsCache[kind]);
            var original = ParseContext.GetOriginalBySpan(next.Value);
            return TokenListParserResult.Value(original, next.Location, next.Remainder);
        };

    /// <summary>Matches a token of the given kind and returns its string value.</summary>
    public static TokenListParser<TokenKind, string> TokValue(TokenKind kind) =>
        Tok(kind).Select(t => t.Value);

    /// <summary>Matches a token where the kind satisfies a predicate.</summary>
    public static TokenListParser<TokenKind, Token> TokMatching(Func<TokenKind, bool> predicate) =>
        input =>
        {
            var next = input.ConsumeToken();
            if (!next.HasValue || !predicate(next.Value.Kind))
                return TokenListParserResult.Empty<TokenKind, Token>(input);
            var original = ParseContext.GetOriginalBySpan(next.Value);
            return TokenListParserResult.Value(original, next.Location, next.Remainder);
        };

    /// <summary>Matches a keyword token with a specific value.</summary>
    public static TokenListParser<TokenKind, Token> Keyword(TokenKind kind) =>
        Tok(kind);

    // -------------------------------------------------------------------------
    // Newline handling
    // -------------------------------------------------------------------------

    /// <summary>Skips zero or more Newline tokens.</summary>
    public static readonly TokenListParser<TokenKind, Unit> SkipNewlines =
        Tok(TokenKind.Newline).IgnoreMany();

    /// <summary>Skips at least one Newline token.</summary>
    public static readonly TokenListParser<TokenKind, Unit> Newline =
        Tok(TokenKind.Newline).IgnoreAtLeastOnce();

    /// <summary>Skips zero or more Newline or DocComment tokens (non-code tokens).</summary>
    public static readonly TokenListParser<TokenKind, Unit> SkipNonCode =
        Tok(TokenKind.Newline).Or(Tok(TokenKind.DocComment)).IgnoreMany();

    /// <summary>
    /// Member separator: comma (with optional surrounding newlines) or newline.
    /// Allows both C#/TS-style comma-separated and newline-separated members.
    /// </summary>
    public static readonly TokenListParser<TokenKind, Unit> MemberSep =
        Tok(TokenKind.Comma).Between(SkipNewlines, SkipNewlines).Value(Unit.Value).Try().Or(Newline);

    // -------------------------------------------------------------------------
    // Identifiers
    // -------------------------------------------------------------------------

    /// <summary>Parses an Identifier token and returns the name string.</summary>
    public static readonly TokenListParser<TokenKind, string> Identifier =
        TokValue(TokenKind.Identifier);

    /// <summary>Parses a TypeIdentifier token and returns the name string.</summary>
    public static readonly TokenListParser<TokenKind, string> TypeIdentifier =
        TokValue(TokenKind.TypeIdentifier);

    /// <summary>Parses either an Identifier or TypeIdentifier.</summary>
    public static readonly TokenListParser<TokenKind, string> AnyName =
        Identifier.Or(TypeIdentifier);

    /// <summary>
    /// Keyword token kinds that may appear as method/member names after a dot
    /// (e.g. <c>.map()</c>, <c>.some()</c>, <c>.exists()</c>, <c>.forall()</c>).
    /// Only collection intrinsic names are whitelisted to avoid parsing
    /// <c>obj.if</c> or <c>obj.return</c> as valid member access.
    /// </summary>
    private static readonly HashSet<TokenKind> IntrinsicMemberKeywordKinds = new()
    {
        TokenKind.Map,
        TokenKind.Some,
        TokenKind.Exists,
        TokenKind.Forall,
    };

    /// <summary>
    /// Expectations surfaced in parse errors when <see cref="MemberName"/> rejects
    /// a token. Used to produce targeted diagnostics like
    /// <c>expected Identifier near 'Map'</c> instead of a generic
    /// <c>expected valid token</c>.
    /// </summary>
    private static readonly string[] MemberNameExpectations = new[] { "Identifier" };

    /// <summary>
    /// Parses a member name after a dot: accepts regular identifiers, type identifiers
    /// (e.g. <c>OrderStatus</c> in <c>order.OrderStatus</c>), and whitelisted keyword
    /// tokens that serve as intrinsic method names (e.g. <c>map</c>, <c>some</c>).
    /// Intrinsic keyword tokens are only accepted when their lexeme is lowercase, so
    /// <c>items.Map(...)</c> is rejected because codegen only rewrites lowercase
    /// intrinsic suffixes.
    /// </summary>
    public static readonly TokenListParser<TokenKind, string> MemberName =
        input =>
        {
            var next = input.ConsumeToken();
            if (!next.HasValue)
                return TokenListParserResult.Empty<TokenKind, string>(input, MemberNameExpectations);
            var original = ParseContext.GetOriginalBySpan(next.Value);
            var kind = next.Value.Kind;
            if (kind == TokenKind.Identifier || kind == TokenKind.TypeIdentifier)
                return TokenListParserResult.Value(original.Value, next.Location, next.Remainder);
            if (IntrinsicMemberKeywordKinds.Contains(kind) &&
                original.Value.Length > 0 && char.IsLower(original.Value[0]))
                return TokenListParserResult.Value(original.Value, next.Location, next.Remainder);
            return TokenListParserResult.Empty<TokenKind, string>(input, MemberNameExpectations);
        };

    /// Parses a type name which can be a TypeIdentifier or one of the
    /// built-in type keywords (Option, Result, List, Map).
    /// </summary>
    public static readonly TokenListParser<TokenKind, string> TypeName =
        TypeIdentifier
            .Or(TokValue(TokenKind.Option))
            .Or(TokValue(TokenKind.Result))
            .Or(TokValue(TokenKind.List))
            .Or(TokValue(TokenKind.Map));

    /// <summary>
    /// Parses a dotted qualified name like Examples.Shared.
    /// Returns the list of segments.
    /// </summary>
    public static readonly TokenListParser<TokenKind, IReadOnlyList<string>> QualifiedName =
        AnyName.AtLeastOnceDelimitedBy(Tok(TokenKind.Dot))
            .Select(parts => (IReadOnlyList<string>)parts.ToList());

    /// <summary>
    /// Parses a dotted qualified name as a single joined string.
    /// </summary>
    public static readonly TokenListParser<TokenKind, string> QualifiedNameString =
        QualifiedName.Select(parts => string.Join(".", parts));

    // -------------------------------------------------------------------------
    // Type references
    // -------------------------------------------------------------------------

    /// <summary>
    /// Parses a type reference including generic arguments.
    /// Examples: Integer, List&lt;Order&gt;, Result&lt;T, E&gt;, Option&lt;DateTime&gt;.
    /// </summary>
    public static readonly TokenListParser<TokenKind, TypeRef> TypeRef = Parse.Ref(() => TypeRefImpl);

    private static TokenListParser<TokenKind, TypeRef> TypeRefImpl =>
        from loc in CurrentPos
        from name in TypeName
        from args in GenericArgs.Optional()
        select new TypeRef(
            name,
            args.HasValue ? args.Value : Array.Empty<TypeRef>(),
            loc);

    private static TokenListParser<TokenKind, IReadOnlyList<TypeRef>> GenericArgs =>
        Tok(TokenKind.LessThan)
            .IgnoreThen(CommaSep(TypeRef))
            .Before(Tok(TokenKind.GreaterThan));

    // -------------------------------------------------------------------------
    // Comma-separated lists
    // -------------------------------------------------------------------------

    /// <summary>Parses a comma-separated list of items (zero or more).</summary>
    public static TokenListParser<TokenKind, IReadOnlyList<T>> CommaSep<T>(TokenListParser<TokenKind, T> item) =>
        item.ManyDelimitedBy(Tok(TokenKind.Comma).Between(SkipNewlines, SkipNewlines).Try())
            .Select(items => (IReadOnlyList<T>)items.ToList());

    /// <summary>Parses a comma-separated list allowing a trailing comma.</summary>
    public static TokenListParser<TokenKind, IReadOnlyList<T>> CommaSepTrailing<T>(TokenListParser<TokenKind, T> item) =>
        item.SeparatedAndOptionallyTerminated(Tok(TokenKind.Comma).Between(SkipNewlines, SkipNewlines))
            .Select(items => (IReadOnlyList<T>)items.ToList());

    // -------------------------------------------------------------------------
    // Doc comments
    // -------------------------------------------------------------------------

    /// <summary>
    /// Collects zero or more consecutive doc-comment lines into a single DocComment node.
    /// Each <c>///</c> line may be followed by newlines before the next line, so newlines
    /// are consumed after each token to support multi-line doc comments.
    /// Returns null if no doc comments are present.
    /// </summary>
    public static readonly TokenListParser<TokenKind, DocComment?> DocComments =
        Tok(TokenKind.DocComment).Before(SkipNewlines).AtLeastOnce()
            .Select(tokens =>
            {
                var list = tokens.ToList();
                var text = string.Join("\n", list.Select(t => t.Value));
                return (DocComment?)new DocComment(text, new SourceLocation(list[0].Line, list[0].Column));
            })
            .Optional()
            .Select(opt => opt.HasValue ? opt.Value : null);

    // -------------------------------------------------------------------------
    // Tags
    // -------------------------------------------------------------------------

    /// <summary>
    /// Parses a tag application: @TagName or @TagName(Field: value).
    /// </summary>
    public static readonly TokenListParser<TokenKind, TagApplication> TagApplication =
        Parse.Ref(() => TagApplicationImpl);

    private static TokenListParser<TokenKind, TagApplication> TagApplicationImpl =>
        from loc in CurrentPos
        from _at in Tok(TokenKind.At)
        from name in TypeIdentifier
        from args in TagArgs.Optional()
        select new TagApplication(
            name,
            args.HasValue ? args.Value : Array.Empty<FieldAssignment>(),
            loc);

    private static TokenListParser<TokenKind, IReadOnlyList<FieldAssignment>> TagArgs =>
        Tok(TokenKind.LParen)
            .IgnoreThen(CommaSep(FieldAssignment))
            .Before(Tok(TokenKind.RParen));

    // -------------------------------------------------------------------------
    // Fields and parameters
    // -------------------------------------------------------------------------

    /// <summary>
    /// Parses a field assignment: Name: expr or Name.Subfield: expr.
    /// </summary>
    public static readonly TokenListParser<TokenKind, FieldAssignment> FieldAssignment =
        Parse.Ref(() => FieldAssignmentImpl);

    private static TokenListParser<TokenKind, FieldAssignment> FieldAssignmentImpl =>
        from loc in CurrentPos
        from path in AnyName.AtLeastOnceDelimitedBy(Tok(TokenKind.Dot))
        from _colon in Tok(TokenKind.Colon)
        from value in ExpressionParser.Expr
        select new FieldAssignment(
            (IReadOnlyList<string>)path.ToList(),
            value,
            loc);

    /// <summary>
    /// Parses a field assignment that may include indexed paths: Name[expr].Subfield: expr.
    /// Returns AstNode (either FieldAssignment or IndexedFieldAssignment).
    /// </summary>
    public static readonly TokenListParser<TokenKind, AstNode> FieldAssignmentOrIndexed =
        Parse.Ref(() => IndexedFieldAssignmentImpl.Try().Or(FieldAssignmentImpl.Select(f => (AstNode)f)));

    private static TokenListParser<TokenKind, AstNode> IndexedFieldAssignmentImpl =>
        from loc in CurrentPos
        from firstSeg in IndexedPathSegmentWithIndex
        from moreSeg in Tok(TokenKind.Dot).IgnoreThen(IndexedPathSegment).Many()
        from _colon in Tok(TokenKind.Colon)
        from value in ExpressionParser.Expr
        select (AstNode)new IndexedFieldAssignment(
            (IReadOnlyList<PathSegment>)new[] { firstSeg }.Concat(moreSeg).ToList(),
            value,
            loc);

    /// <summary>Path segment that MUST have an index expression — used as the first segment to distinguish from regular field assignments.</summary>
    private static readonly TokenListParser<TokenKind, PathSegment> IndexedPathSegmentWithIndex =
        Parse.Ref(() => IndexedPathSegmentWithIndexImpl);

    private static TokenListParser<TokenKind, PathSegment> IndexedPathSegmentWithIndexImpl =>
        from loc in CurrentPos
        from name in AnyName
        from _lb in Tok(TokenKind.LBracket)
        from idx in ExpressionParser.Expr
        from _rb in Tok(TokenKind.RBracket)
        select new PathSegment(name, idx, loc);

    private static readonly TokenListParser<TokenKind, PathSegment> IndexedPathSegment =
        Parse.Ref(() => IndexedPathSegmentImpl);

    private static TokenListParser<TokenKind, PathSegment> IndexedPathSegmentImpl =>
        from loc in CurrentPos
        from name in AnyName
        from index in (
            from _lb in Tok(TokenKind.LBracket)
            from idx in ExpressionParser.Expr
            from _rb in Tok(TokenKind.RBracket)
            select (AstNode?)idx
        ).Try().Optional()
        select new PathSegment(
            name,
            index.HasValue ? index.Value : null,
            loc);

    /// <summary>
    /// Parses a field declaration: tags doc Name: Type.
    /// </summary>
    public static readonly TokenListParser<TokenKind, FieldDecl> FieldDecl =
        Parse.Ref(() => FieldDeclImpl);

    private static TokenListParser<TokenKind, FieldDecl> FieldDeclImpl =>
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
    public static readonly TokenListParser<TokenKind, ParamDecl> ParamDecl =
        Parse.Ref(() => ParamDeclImpl);

    private static TokenListParser<TokenKind, ParamDecl> ParamDeclImpl =>
        from loc in CurrentPos
        from name in AnyName
        from _colon in Tok(TokenKind.Colon)
        from tags in TagApplication.Many()
        from type in TypeRef
        select new ParamDecl(name, type, tags.ToList(), loc);

    /// <summary>
    /// Parses a parenthesized parameter list: (param1: Type1, param2: Type2).
    /// Supports multi-line parameter declarations with newlines inside parens.
    /// </summary>
    public static readonly TokenListParser<TokenKind, IReadOnlyList<ParamDecl>> ParamList =
        Tok(TokenKind.LParen)
            .IgnoreThen(SkipNewlines)
            .IgnoreThen(CommaSep(ParamDecl))
            .Before(SkipNewlines)
            .Before(Tok(TokenKind.RParen));

    /// <summary>Empty parameter list: ().</summary>
    public static readonly TokenListParser<TokenKind, IReadOnlyList<ParamDecl>> EmptyParamList =
        Tok(TokenKind.LParen)
            .IgnoreThen(Tok(TokenKind.RParen))
            .Select(_ => (IReadOnlyList<ParamDecl>)Array.Empty<ParamDecl>());

    /// <summary>Parses either a populated or empty parameter list.</summary>
    public static readonly TokenListParser<TokenKind, IReadOnlyList<ParamDecl>> ParamListOrEmpty =
        ParamList.Try().Or(EmptyParamList);

    // -------------------------------------------------------------------------
    // Capabilities list
    // -------------------------------------------------------------------------

    /// <summary>Parses using [Cap1, Cap2].</summary>
    public static readonly TokenListParser<TokenKind, IReadOnlyList<string>> UsingCapabilities =
        Tok(TokenKind.Using)
            .IgnoreThen(Tok(TokenKind.LBracket))
            .IgnoreThen(CommaSep(TypeIdentifier))
            .Before(Tok(TokenKind.RBracket));

}
