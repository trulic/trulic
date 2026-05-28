using Superpower;
using Trulic.Compiler.Ast;
using static Trulic.Compiler.Syntax.Parsers.CommonParsers;

#pragma warning disable CS8602, CS8603, CS8604

namespace Trulic.Compiler.Syntax.Parsers;

/// <summary>
/// Parses Trulic expressions including literals, identifiers, operators,
/// calls, member access, constructors, match, table, if, with, and more.
/// </summary>
public static class ExpressionParser
{
    // -------------------------------------------------------------------------
    // Public entry point
    // -------------------------------------------------------------------------

    /// <summary>Top-level expression parser.</summary>
    public static readonly TokenListParser<TokenKind, AstNode> Expr = Parse.Ref(() => ExprImpl);

    // -------------------------------------------------------------------------
    // Literals
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, AstNode> StringLiteral = Parse.Ref(() =>
        from loc in CurrentPos
        from t in Tok(TokenKind.StringLiteral)
        select (AstNode)new LiteralExpr(LiteralKind.String, t.Value, loc));

    private static readonly TokenListParser<TokenKind, AstNode> IntegerLiteral = Parse.Ref(() =>
        from loc in CurrentPos
        from t in Tok(TokenKind.IntegerLiteral)
        select (AstNode)new LiteralExpr(LiteralKind.Integer, t.Value, loc));

    private static readonly TokenListParser<TokenKind, AstNode> DecimalLiteral = Parse.Ref(() =>
        from loc in CurrentPos
        from t in Tok(TokenKind.DecimalLiteral)
        select (AstNode)new LiteralExpr(LiteralKind.Decimal, t.Value, loc));

    private static readonly TokenListParser<TokenKind, AstNode> HexLiteral = Parse.Ref(() =>
        from loc in CurrentPos
        from t in Tok(TokenKind.HexLiteral)
        select (AstNode)new LiteralExpr(LiteralKind.HexByte, t.Value, loc));

    private static readonly TokenListParser<TokenKind, AstNode> TrueLiteral = Parse.Ref(() =>
        from loc in CurrentPos
        from _ in Tok(TokenKind.True)
        select (AstNode)new LiteralExpr(LiteralKind.Boolean, "true", loc));

    private static readonly TokenListParser<TokenKind, AstNode> FalseLiteral = Parse.Ref(() =>
        from loc in CurrentPos
        from _ in Tok(TokenKind.False)
        select (AstNode)new LiteralExpr(LiteralKind.Boolean, "false", loc));

    // -------------------------------------------------------------------------
    // None / Some
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, AstNode> NoneExpr = Parse.Ref(() =>
        from loc in CurrentPos
        from _ in Tok(TokenKind.None)
        select (AstNode)new NoneExpr(loc));

    private static readonly TokenListParser<TokenKind, AstNode> SomeExpr = Parse.Ref(() => SomeExprImpl);
    private static TokenListParser<TokenKind, AstNode> SomeExprImpl =>
        from loc in CurrentPos
        from _ in Tok(TokenKind.Some)
        from _lp in Tok(TokenKind.LParen)
        from value in Expr
        from _rp in Tok(TokenKind.RParen)
        select (AstNode)new SomeExpr(value, loc);

    // -------------------------------------------------------------------------
    // Underscore wildcard
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, AstNode> UnderscoreExpr = Parse.Ref(() =>
        from loc in CurrentPos
        from _ in Tok(TokenKind.Underscore)
        select (AstNode)new IdentifierExpr("_", loc));

    // -------------------------------------------------------------------------
    // Identifiers and qualified identifiers
    // -------------------------------------------------------------------------

    /// <summary>
    /// Parses a simple identifier (lowercase) as IdentifierExpr.
    /// Call syntax is handled by the postfix chain.
    /// </summary>
    private static readonly TokenListParser<TokenKind, AstNode> SimpleIdentifier = Parse.Ref(() =>
        from loc in CurrentPos
        from name in CommonParsers.Identifier
        select (AstNode)new IdentifierExpr(name, loc));

    /// <summary>
    /// Parses a type identifier, possibly qualified with dots (e.g., OrderStatus.Draft).
    /// Also handles constructor syntax: TypeName { Field: value, ... }.
    /// Also handles call syntax: TypeName.Variant(args).
    /// </summary>
    private static readonly TokenListParser<TokenKind, AstNode> TypeIdentExpr = Parse.Ref(() => TypeIdentExprImpl);
    private static TokenListParser<TokenKind, AstNode> TypeIdentExprImpl =>
        from loc in CurrentPos
        from firstName in TypeName
        from rest in Tok(TokenKind.Dot).IgnoreThen(AnyName).Many()
        from typeArgs in GenericTypeArgs.Try().Optional()
        from suffix in ConstructorSuffix(loc, firstName, rest.ToList(),
            typeArgs.HasValue ? typeArgs.Value : Array.Empty<TypeRef>())
        select suffix;

    /// <summary>Parses generic type arguments in expression position: &lt;Type, ...&gt;.</summary>
    private static readonly TokenListParser<TokenKind, IReadOnlyList<TypeRef>> GenericTypeArgs =
        Tok(TokenKind.LessThan)
            .IgnoreThen(CommaSep(CommonParsers.TypeRef))
            .Before(Tok(TokenKind.GreaterThan));

    private static TokenListParser<TokenKind, AstNode> ConstructorSuffix(
        SourceLocation loc, string firstName, List<string> rest,
        IReadOnlyList<TypeRef> typeArgs)
    {
        var allParts = new[] { firstName }.Concat(rest).ToList();
        var qualifiedName = string.Join(".", allParts);

        // Try constructor: TypeName { ... } or Qualified.TypeName { ... }
        var constructorParser =
            from _nl in SkipNewlines
            from _lb in Tok(TokenKind.LBrace)
            from _nl2 in SkipNewlines
            from fields in CommaSepTrailing(CommonParsers.FieldAssignment)
            from _nl3 in SkipNewlines
            from _rb in Tok(TokenKind.RBrace)
            select (AstNode)new ConstructExpr(
                new TypeRef(qualifiedName, typeArgs, loc),
                (IReadOnlyList<Ast.FieldAssignment>)fields,
                loc);

        // Try call: Qualified.Name(args)
        var callParser =
            from _lp in Tok(TokenKind.LParen)
            from args in CommaSep(CallArg)
            from _rp in Tok(TokenKind.RParen)
            let target = MakeQualifiedOrIdent(allParts, loc)
            select (AstNode)new CallExpr(target, args, loc);

        // No suffix - just a qualified identifier or simple type ident
        var plainParser =
            Parse.Return<TokenKind, AstNode>(MakeQualifiedOrIdent(allParts, loc));

        return constructorParser.Try().Or(callParser.Try()).Or(plainParser);
    }

    private static AstNode MakeQualifiedOrIdent(List<string> parts, SourceLocation loc)
    {
        if (parts.Count == 1)
            return new IdentifierExpr(parts[0], loc);
        return new QualifiedIdentifierExpr(parts, loc);
    }

    // -------------------------------------------------------------------------
    // List literal: [expr, expr, ...]
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, AstNode> ListLiteral = Parse.Ref(() => ListLiteralImpl);
    private static TokenListParser<TokenKind, AstNode> ListLiteralImpl =>
        from loc in CurrentPos
        from _lb in Tok(TokenKind.LBracket)
        from elements in CommaSep(Expr)
        from _rb in Tok(TokenKind.RBracket)
        select (AstNode)new ListExpr(elements, loc);

    // -------------------------------------------------------------------------
    // Parenthesized expression
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, AstNode> ParenExpr = Parse.Ref(() =>
        Tok(TokenKind.LParen)
            .IgnoreThen(Expr)
            .Before(Tok(TokenKind.RParen)));

    // -------------------------------------------------------------------------
    // If expression
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, AstNode> IfExpr = Parse.Ref(() => IfExprImpl);
    private static TokenListParser<TokenKind, AstNode> IfExprImpl =>
        from loc in CurrentPos
        from _if in Tok(TokenKind.If)
        from _lp in Tok(TokenKind.LParen)
        from condition in Expr
        from _rp in Tok(TokenKind.RParen)
        from _lb in Tok(TokenKind.LBrace)
        from _nl1 in SkipNewlines
        from thenBody in Expr
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        from _nl3 in SkipNewlines
        from _else in Tok(TokenKind.Else)
        from _lb2 in Tok(TokenKind.LBrace)
        from _nl4 in SkipNewlines
        from elseBody in Expr
        from _nl5 in SkipNewlines
        from _rb2 in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.IfExpr(condition, thenBody, elseBody, loc);

    // -------------------------------------------------------------------------
    // Match expression
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, MatchArm> MatchArm = Parse.Ref(() => MatchArmImpl);
    private static TokenListParser<TokenKind, MatchArm> MatchArmImpl =>
        from loc in CurrentPos
        from _nl in SkipNewlines
        from pattern in Expr
        from guard in Tok(TokenKind.When).IgnoreThen(Expr).Try().Optional()
        from _arrow in Tok(TokenKind.Arrow)
        from body in StatementParser.Block.Select(b => (AstNode)b).Try()
                        .Or(StatementParser.Statement.Try())
                        .Or(Expr)
        select new MatchArm(pattern, guard.HasValue ? guard.Value : null, body, loc);

    private static readonly TokenListParser<TokenKind, AstNode> MatchExpr = Parse.Ref(() => MatchExprImpl);
    private static TokenListParser<TokenKind, AstNode> MatchExprImpl =>
        from loc in CurrentPos
        from _match in Tok(TokenKind.Match)
        from subject in Expr
        from _lb in Tok(TokenKind.LBrace)
        from firstArm in MatchArm
        from moreArms in MemberSep.IgnoreThen(MatchArm).Try().Many()
        from _sep in MemberSep.Try().Optional()
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.MatchExpr(subject, new[] { firstArm }.Concat(moreArms).ToList(), loc);

    // -------------------------------------------------------------------------
    // Table expression
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, TableRow> TableRow = Parse.Ref(() => TableRowImpl);
    private static TokenListParser<TokenKind, TableRow> TableRowImpl =>
        from loc in CurrentPos
        from _nl in SkipNewlines
        from _lp in Tok(TokenKind.LParen)
        from patterns in CommaSep(Expr)
        from _rp in Tok(TokenKind.RParen)
        from _arrow in Tok(TokenKind.Arrow)
        from result in Expr
        select new TableRow(patterns, result, loc);

    private static readonly TokenListParser<TokenKind, AstNode> TableExpr = Parse.Ref(() => TableExprImpl);
    private static TokenListParser<TokenKind, AstNode> TableExprImpl =>
        from loc in CurrentPos
        from _table in Tok(TokenKind.Table)
        from _lp in Tok(TokenKind.LParen)
        from inputs in CommonParsers.Identifier.ManyDelimitedBy(Tok(TokenKind.Comma))
        from _rp in Tok(TokenKind.RParen)
        from _lb in Tok(TokenKind.LBrace)
        from firstRow in TableRow
        from moreRows in MemberSep.IgnoreThen(TableRow).Try().Many()
        from _sep in MemberSep.Try().Optional()
        from _nl in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.TableExpr(
            inputs.Select(n => (AstNode)new IdentifierExpr(n, loc)).ToList(),
            new[] { firstRow }.Concat(moreRows).ToList(),
            loc);

    // -------------------------------------------------------------------------
    // Comparison operators used in pattern position (>=, <=, >, <)
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, AstNode> ComparisonPattern = Parse.Ref(() => ComparisonPatternImpl);
    private static TokenListParser<TokenKind, AstNode> ComparisonPatternImpl =>
        from loc in CurrentPos
        from op in Tok(TokenKind.GreaterEqual).Try()
                    .Or(Tok(TokenKind.LessEqual).Try())
                    .Or(Tok(TokenKind.GreaterThan))
                    .Or(Tok(TokenKind.LessThan))
        from value in PrimaryAtom
        select (AstNode)new BinaryExpr(
            new IdentifierExpr("_", loc), op.Value, value, loc);

    // -------------------------------------------------------------------------
    // Primary atom (no compound expressions like match/table/if)
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, AstNode> PrimaryAtom = Parse.Ref(() =>
        StringLiteral
            .Or(DecimalLiteral)
            .Or(IntegerLiteral)
            .Or(HexLiteral)
            .Or(TrueLiteral)
            .Or(FalseLiteral)
            .Or(ParenExpr)
            .Or(TypeIdentExpr.Try())
            .Or(SimpleIdentifier));

    // -------------------------------------------------------------------------
    // Atom (primary expression before postfix operators)
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, AstNode> Atom = Parse.Ref(() =>
        SomeExpr.Try()
            .Or(NoneExpr)
            .Or(IfExpr.Try())
            .Or(MatchExpr.Try())
            .Or(TableExpr.Try())
            .Or(ComparisonPattern.Try())
            .Or(StringLiteral)
            .Or(DecimalLiteral)
            .Or(IntegerLiteral)
            .Or(HexLiteral)
            .Or(TrueLiteral)
            .Or(FalseLiteral)
            .Or(UnderscoreExpr)
            .Or(ListLiteral)
            .Or(ParenExpr)
            .Or(TypeIdentExpr.Try())
            .Or(SimpleIdentifier));

    // -------------------------------------------------------------------------
    // Postfix: member access and calls
    // -------------------------------------------------------------------------

    private static TokenListParser<TokenKind, AstNode> PostfixExprImpl =>
        from atom in Atom
        from ops in PostfixOp.Many()
        select ops.Aggregate(atom, (expr, op) => op(expr));

    private static readonly TokenListParser<TokenKind, Func<AstNode, AstNode>> PostfixOp = Parse.Ref(() =>
        MemberAccessOp!.Or(IndexOp!.Try()).Or(CallOp!.Try()));

    private static readonly TokenListParser<TokenKind, Func<AstNode, AstNode>> MemberAccessOp = Parse.Ref(() => MemberAccessOpImpl);
    private static TokenListParser<TokenKind, Func<AstNode, AstNode>> MemberAccessOpImpl =>
        from _dot in Tok(TokenKind.Dot)
        from member in CommonParsers.MemberName
        select new Func<AstNode, AstNode>(target =>
            new MemberAccessExpr(target, member, target.Location));

    private static readonly TokenListParser<TokenKind, Func<AstNode, AstNode>> IndexOp = Parse.Ref(() => IndexOpImpl);
    private static TokenListParser<TokenKind, Func<AstNode, AstNode>> IndexOpImpl =>
        from _lb in Tok(TokenKind.LBracket)
        from index in Expr
        from _rb in Tok(TokenKind.RBracket)
        select new Func<AstNode, AstNode>(target =>
            new IndexExpr(target, index, target.Location));

    /// <summary>
    /// Parses a call argument: tries lambda syntax first (<c>x =&gt; expr</c>),
    /// falls back to a regular expression. Lambda is only valid in argument position,
    /// avoiding ambiguity with <c>=&gt;</c> in match arms and table rows.
    /// </summary>
    private static readonly TokenListParser<TokenKind, AstNode> CallArg = Parse.Ref(() => CallArgImpl);
    private static TokenListParser<TokenKind, AstNode> CallArgImpl =>
        LambdaExprParser.Try().Or(Expr);

    private static readonly TokenListParser<TokenKind, Func<AstNode, AstNode>> CallOp = Parse.Ref(() => CallOpImpl);
    private static TokenListParser<TokenKind, Func<AstNode, AstNode>> CallOpImpl =>
        from _lp in Tok(TokenKind.LParen)
        from args in CommaSep(CallArg)
        from _rp in Tok(TokenKind.RParen)
        select new Func<AstNode, AstNode>(target =>
            new CallExpr(target, args, target.Location));

    // -------------------------------------------------------------------------
    // Unary: !, -
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, AstNode> UnaryExpr = Parse.Ref(() => UnaryExprImpl);
    private static TokenListParser<TokenKind, AstNode> UnaryExprImpl =>
        from loc in CurrentPos
        from op in Tok(TokenKind.Bang).Or(Tok(TokenKind.Minus))
        from operand in PostfixExprImpl
        select (AstNode)new UnaryExpr(op.Value, operand, loc);

    private static readonly TokenListParser<TokenKind, AstNode> UnaryOrPostfix = Parse.Ref(() =>
        UnaryExpr.Try().Or(PostfixExprImpl));

    // -------------------------------------------------------------------------
    // Binary expressions with precedence
    // -------------------------------------------------------------------------

    // Precedence (lowest to highest):
    // || -> && -> ==, != -> <, >, <=, >= -> +, - -> *, /

    private static TokenListParser<TokenKind, AstNode> BinaryLeft(
        TokenListParser<TokenKind, AstNode> operand,
        TokenListParser<TokenKind, Token> op)
    {
        return Parse.Chain(op, operand, (o, left, right) =>
            (AstNode)new BinaryExpr(left, o.Value, right, left.Location));
    }

    // Multiplication / Division level
    private static TokenListParser<TokenKind, AstNode> MulDivImpl =>
        BinaryLeft(UnaryOrPostfix, Tok(TokenKind.Star).Or(Tok(TokenKind.Slash)));

    // After division, check for rounded ... to ... suffix
    private static TokenListParser<TokenKind, AstNode> MulDivOrRoundedImpl =>
        from left in MulDivImpl
        from rounded in RoundedSuffix.Optional()
        select rounded.HasValue ? rounded.Value!(left) : left;

    private static readonly TokenListParser<TokenKind, Func<AstNode, AstNode>> RoundedSuffix = Parse.Ref(() => RoundedSuffixImpl);
    private static TokenListParser<TokenKind, Func<AstNode, AstNode>> RoundedSuffixImpl =>
        from _rounded in Tok(TokenKind.Rounded)
        from mode in RoundingMode
        from _to in Tok(TokenKind.To)
        from places in Tok(TokenKind.IntegerLiteral)
        select new Func<AstNode, AstNode>(expr =>
        {
            if (expr is BinaryExpr { Operator: "/" } bin)
                return new RoundedDivisionExpr(
                    bin.Left, bin.Right, mode, int.Parse(places.Value), expr.Location);
            return expr;
        });

    private static readonly TokenListParser<TokenKind, string> RoundingMode = Parse.Ref(() =>
        TokValue(TokenKind.Ceiling)
            .Or(TokValue(TokenKind.Floor))
            .Or(TokValue(TokenKind.HalfUp))
            .Or(TokValue(TokenKind.HalfDown))
            .Or(TokValue(TokenKind.HalfEven))
            .Or(TokValue(TokenKind.Truncate))
            .Or(TokValue(TokenKind.Away)));

    // Addition / Subtraction level
    private static TokenListParser<TokenKind, AstNode> AddSubImpl =>
        BinaryLeft(MulDivOrRoundedImpl, Tok(TokenKind.Plus).Or(Tok(TokenKind.Minus)));

    // Comparison level: <, >, <=, >=
    private static TokenListParser<TokenKind, AstNode> ComparisonImpl =>
        BinaryLeft(AddSubImpl,
            Tok(TokenKind.LessEqual).Try()
                .Or(Tok(TokenKind.GreaterEqual).Try())
                .Or(Tok(TokenKind.LessThan))
                .Or(Tok(TokenKind.GreaterThan)));

    // Equality level: ==, !=
    private static TokenListParser<TokenKind, AstNode> EqualityImpl =>
        BinaryLeft(ComparisonImpl,
            Tok(TokenKind.EqualEqual).Or(Tok(TokenKind.NotEqual)));

    // Logical AND
    private static TokenListParser<TokenKind, AstNode> LogicalAndImpl =>
        BinaryLeft(EqualityImpl, Tok(TokenKind.AndAnd));

    // Logical OR
    private static TokenListParser<TokenKind, AstNode> LogicalOrImpl =>
        BinaryLeft(LogicalAndImpl, Tok(TokenKind.OrOr));

    // -------------------------------------------------------------------------
    // With expression: expr with { Field: value, ... }
    // -------------------------------------------------------------------------

    private static TokenListParser<TokenKind, AstNode> WithSuffixImpl =>
        from baseExpr in LogicalOrImpl
        from withPart in WithBlock.Optional()
        select withPart.HasValue
            ? (AstNode)new WithExpr(baseExpr, withPart.Value, baseExpr.Location)
            : baseExpr;

    private static readonly TokenListParser<TokenKind, IReadOnlyList<AstNode>> WithBlock = Parse.Ref(() => WithBlockImpl);
    private static TokenListParser<TokenKind, IReadOnlyList<AstNode>> WithBlockImpl =>
        from _with in Tok(TokenKind.With)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from fields in CommaSepTrailing(CommonParsers.FieldAssignmentOrIndexed)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select fields;

    // -------------------------------------------------------------------------
    // Lambda expression: identifier => expr
    //
    // Parameter accepts any name (Identifier or TypeIdentifier) plus the `_`
    // discard token. Body is parsed through CallArg so nested lambdas like
    // `x => y => x + y` are supported inside call-argument position.
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, AstNode> LambdaExprParser = Parse.Ref(() => LambdaExprImpl);
    private static TokenListParser<TokenKind, AstNode> LambdaExprImpl =>
        from loc in CurrentPos
        from param in CommonParsers.AnyName.Or(TokValue(TokenKind.Underscore))
        from _ in Tok(TokenKind.Arrow)
        from body in CallArg
        select (AstNode)new LambdaExpr(param, body, loc);

    // -------------------------------------------------------------------------
    // Full expression (entry point implementation)
    // -------------------------------------------------------------------------

    private static TokenListParser<TokenKind, AstNode> ExprImpl => WithSuffixImpl;
}
