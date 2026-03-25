using Pidgin;
using static Pidgin.Parser;
using Trulic.Compiler.Ast;
using static Trulic.Compiler.Syntax.Parsers.CommonParsers;

// Pidgin LINQ query comprehensions produce false-positive nullable warnings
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
    public static readonly Parser<Token, AstNode> Expr = Rec(() => ExprImpl);

    // -------------------------------------------------------------------------
    // Literals
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, AstNode> StringLiteral = Rec(() =>
        from loc in CurrentPos
        from t in Tok(TokenKind.StringLiteral)
        select (AstNode)new LiteralExpr(LiteralKind.String, t.Value, loc));

    private static readonly Parser<Token, AstNode> IntegerLiteral = Rec(() =>
        from loc in CurrentPos
        from t in Tok(TokenKind.IntegerLiteral)
        select (AstNode)new LiteralExpr(LiteralKind.Integer, t.Value, loc));

    private static readonly Parser<Token, AstNode> DecimalLiteral = Rec(() =>
        from loc in CurrentPos
        from t in Tok(TokenKind.DecimalLiteral)
        select (AstNode)new LiteralExpr(LiteralKind.Decimal, t.Value, loc));

    private static readonly Parser<Token, AstNode> HexLiteral = Rec(() =>
        from loc in CurrentPos
        from t in Tok(TokenKind.HexLiteral)
        select (AstNode)new LiteralExpr(LiteralKind.HexByte, t.Value, loc));

    private static readonly Parser<Token, AstNode> TrueLiteral = Rec(() =>
        from loc in CurrentPos
        from _ in Tok(TokenKind.True)
        select (AstNode)new LiteralExpr(LiteralKind.Boolean, "true", loc));

    private static readonly Parser<Token, AstNode> FalseLiteral = Rec(() =>
        from loc in CurrentPos
        from _ in Tok(TokenKind.False)
        select (AstNode)new LiteralExpr(LiteralKind.Boolean, "false", loc));

    // -------------------------------------------------------------------------
    // None / Some
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, AstNode> NoneExpr = Rec(() =>
        from loc in CurrentPos
        from _ in Tok(TokenKind.None)
        select (AstNode)new NoneExpr(loc));

    private static readonly Parser<Token, AstNode> SomeExpr = Rec(() => SomeExprImpl);
    private static Parser<Token, AstNode> SomeExprImpl =>
        from loc in CurrentPos
        from _ in Tok(TokenKind.Some)
        from _lp in Tok(TokenKind.LParen)
        from value in Expr
        from _rp in Tok(TokenKind.RParen)
        select (AstNode)new SomeExpr(value, loc);

    // -------------------------------------------------------------------------
    // Underscore wildcard
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, AstNode> UnderscoreExpr = Rec(() =>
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
    private static readonly Parser<Token, AstNode> SimpleIdentifier = Rec(() =>
        from loc in CurrentPos
        from name in CommonParsers.Identifier
        select (AstNode)new IdentifierExpr(name, loc));

    /// <summary>
    /// Parses a type identifier, possibly qualified with dots (e.g., OrderStatus.Draft).
    /// Also handles constructor syntax: TypeName { Field: value, ... }.
    /// Also handles call syntax: TypeName.Variant(args).
    /// </summary>
    private static readonly Parser<Token, AstNode> TypeIdentExpr = Rec(() => TypeIdentExprImpl);
    private static Parser<Token, AstNode> TypeIdentExprImpl =>
        from loc in CurrentPos
        from firstName in TypeName
        from rest in Tok(TokenKind.Dot).Then(AnyName).Many()
        from suffix in ConstructorSuffix(loc, firstName, rest.ToList())
        select suffix;

    private static Parser<Token, AstNode> ConstructorSuffix(
        SourceLocation loc, string firstName, List<string> rest)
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
                new TypeRef(qualifiedName, Array.Empty<TypeRef>(), loc),
                (IReadOnlyList<Ast.FieldAssignment>)fields,
                loc);

        // Try call: Qualified.Name(args)
        var callParser =
            from _lp in Tok(TokenKind.LParen)
            from args in CommaSep(Expr)
            from _rp in Tok(TokenKind.RParen)
            let target = MakeQualifiedOrIdent(allParts, loc)
            select (AstNode)new CallExpr(target, args, loc);

        // No suffix - just a qualified identifier or simple type ident
        var plainParser =
            Parser<Token>.Return(MakeQualifiedOrIdent(allParts, loc));

        return Try(constructorParser).Or(Try(callParser)).Or(plainParser);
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

    private static readonly Parser<Token, AstNode> ListLiteral = Rec(() => ListLiteralImpl);
    private static Parser<Token, AstNode> ListLiteralImpl =>
        from loc in CurrentPos
        from _lb in Tok(TokenKind.LBracket)
        from elements in CommaSep(Expr)
        from _rb in Tok(TokenKind.RBracket)
        select (AstNode)new ListExpr(elements, loc);

    // -------------------------------------------------------------------------
    // Parenthesized expression
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, AstNode> ParenExpr = Rec(() =>
        Tok(TokenKind.LParen)
            .Then(Expr)
            .Before(Tok(TokenKind.RParen)));

    // -------------------------------------------------------------------------
    // If expression
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, AstNode> IfExpr = Rec(() => IfExprImpl);
    private static Parser<Token, AstNode> IfExprImpl =>
        from loc in CurrentPos
        from _if in Tok(TokenKind.If)
        from condition in Expr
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

    private static readonly Parser<Token, MatchArm> MatchArm = Rec(() => MatchArmImpl);
    private static Parser<Token, MatchArm> MatchArmImpl =>
        from loc in CurrentPos
        from _nl in SkipNewlines
        from pattern in Expr
        from _arrow in Tok(TokenKind.Arrow)
        from body in Try(StatementParser.Block.Select(b => (AstNode)b))
                        .Or(Try(StatementParser.Statement))
                        .Or(Expr)
        select new MatchArm(pattern, null, body, loc);

    private static readonly Parser<Token, AstNode> MatchExpr = Rec(() => MatchExprImpl);
    private static Parser<Token, AstNode> MatchExprImpl =>
        from loc in CurrentPos
        from _match in Tok(TokenKind.Match)
        from subject in Expr
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from arms in MatchArm.SeparatedAtLeastOnce(
            Tok(TokenKind.Comma).Optional().Between(SkipNewlines, SkipNewlines))
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.MatchExpr(subject, arms.ToList(), loc);

    // -------------------------------------------------------------------------
    // Table expression
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, TableRow> TableRow = Rec(() => TableRowImpl);
    private static Parser<Token, TableRow> TableRowImpl =>
        from loc in CurrentPos
        from _nl in SkipNewlines
        from _lp in Tok(TokenKind.LParen)
        from patterns in CommaSep(Expr)
        from _rp in Tok(TokenKind.RParen)
        from _arrow in Tok(TokenKind.Arrow)
        from result in Expr
        select new TableRow(patterns, result, loc);

    private static readonly Parser<Token, AstNode> TableExpr = Rec(() => TableExprImpl);
    private static Parser<Token, AstNode> TableExprImpl =>
        from loc in CurrentPos
        from _table in Tok(TokenKind.Table)
        from _lp in Tok(TokenKind.LParen)
        from inputs in CommonParsers.Identifier.Separated(Tok(TokenKind.Comma))
        from _rp in Tok(TokenKind.RParen)
        from _lb in Tok(TokenKind.LBrace)
        from rows in TableRow.SeparatedAtLeastOnce(
            Tok(TokenKind.Comma).Optional().Between(SkipNewlines, SkipNewlines))
        from _nl in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.TableExpr(
            inputs.Select(n => new IdentifierExpr(n, loc)).ToList(),
            rows.ToList(),
            loc);

    // -------------------------------------------------------------------------
    // Comparison operators used in pattern position (>=, <=, >, <)
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, AstNode> ComparisonPattern = Rec(() => ComparisonPatternImpl);
    private static Parser<Token, AstNode> ComparisonPatternImpl =>
        from loc in CurrentPos
        from op in Try(Tok(TokenKind.GreaterEqual))
                    .Or(Try(Tok(TokenKind.LessEqual)))
                    .Or(Tok(TokenKind.GreaterThan))
                    .Or(Tok(TokenKind.LessThan))
        from value in PrimaryAtom
        select (AstNode)new BinaryExpr(
            new IdentifierExpr("_", loc), op.Value, value, loc);

    // -------------------------------------------------------------------------
    // Primary atom (no compound expressions like match/table/if)
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, AstNode> PrimaryAtom = Rec(() =>
        OneOf(
            StringLiteral,
            DecimalLiteral,
            IntegerLiteral,
            HexLiteral,
            TrueLiteral,
            FalseLiteral,
            ParenExpr,
            Try(TypeIdentExpr),
            SimpleIdentifier
        ));

    // -------------------------------------------------------------------------
    // Atom (primary expression before postfix operators)
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, AstNode> Atom = Rec(() =>
        OneOf(
            Try(SomeExpr),
            NoneExpr,
            Try(IfExpr),
            Try(MatchExpr),
            Try(TableExpr),
            Try(ComparisonPattern),
            StringLiteral,
            DecimalLiteral,
            IntegerLiteral,
            HexLiteral,
            TrueLiteral,
            FalseLiteral,
            UnderscoreExpr,
            ListLiteral,
            ParenExpr,
            Try(TypeIdentExpr),
            SimpleIdentifier
        ));

    // -------------------------------------------------------------------------
    // Postfix: member access and calls
    // -------------------------------------------------------------------------

    private static Parser<Token, AstNode> PostfixExprImpl =>
        from atom in Atom
        from ops in PostfixOp.Many()
        select ops.Aggregate(atom, (expr, op) => op(expr));

    private static readonly Parser<Token, Func<AstNode, AstNode>> PostfixOp = Rec(() =>
        MemberAccessOp!.Or(Try(CallOp!)));

    private static readonly Parser<Token, Func<AstNode, AstNode>> MemberAccessOp = Rec(() => MemberAccessOpImpl);
    private static Parser<Token, Func<AstNode, AstNode>> MemberAccessOpImpl =>
        from _dot in Tok(TokenKind.Dot)
        from member in CommonParsers.Identifier.Or(CommonParsers.TypeIdentifier)
        select new Func<AstNode, AstNode>(target =>
            new MemberAccessExpr(target, member, target.Location));

    private static readonly Parser<Token, Func<AstNode, AstNode>> CallOp = Rec(() => CallOpImpl);
    private static Parser<Token, Func<AstNode, AstNode>> CallOpImpl =>
        from _lp in Tok(TokenKind.LParen)
        from args in CommaSep(Expr)
        from _rp in Tok(TokenKind.RParen)
        select new Func<AstNode, AstNode>(target =>
            new CallExpr(target, args, target.Location));

    // -------------------------------------------------------------------------
    // Unary: !, -
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, AstNode> UnaryExpr = Rec(() => UnaryExprImpl);
    private static Parser<Token, AstNode> UnaryExprImpl =>
        from loc in CurrentPos
        from op in Tok(TokenKind.Bang).Or(Tok(TokenKind.Minus))
        from operand in PostfixExprImpl
        select (AstNode)new UnaryExpr(op.Value, operand, loc);

    private static readonly Parser<Token, AstNode> UnaryOrPostfix = Rec(() =>
        Try(UnaryExpr).Or(PostfixExprImpl));

    // -------------------------------------------------------------------------
    // Binary expressions with precedence
    // -------------------------------------------------------------------------

    // Precedence (lowest to highest):
    // || -> && -> ==, != -> <, >, <=, >= -> +, - -> *, /

    private static Parser<Token, AstNode> BinaryLeft(
        Parser<Token, AstNode> operand,
        Parser<Token, Token> op)
    {
        return
            from first in operand
            from pairs in (
                from o in op
                from right in operand
                select (o, right)
            ).Many()
            select pairs.Aggregate(first, (left, pair) =>
                (AstNode)new BinaryExpr(left, pair.o.Value, pair.right, left.Location));
    }

    // Multiplication / Division level
    private static Parser<Token, AstNode> MulDivImpl =>
        BinaryLeft(UnaryOrPostfix, Tok(TokenKind.Star).Or(Tok(TokenKind.Slash)));

    // After division, check for rounded ... to ... suffix
    private static Parser<Token, AstNode> MulDivOrRoundedImpl =>
        from left in MulDivImpl
        from rounded in RoundedSuffix.Optional()
        select rounded.HasValue ? rounded.Value!(left) : left;

    private static readonly Parser<Token, Func<AstNode, AstNode>> RoundedSuffix = Rec(() => RoundedSuffixImpl);
    private static Parser<Token, Func<AstNode, AstNode>> RoundedSuffixImpl =>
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

    private static readonly Parser<Token, string> RoundingMode = Rec(() =>
        OneOf(
            TokValue(TokenKind.Ceiling),
            TokValue(TokenKind.Floor),
            TokValue(TokenKind.HalfUp),
            TokValue(TokenKind.HalfDown),
            TokValue(TokenKind.HalfEven),
            TokValue(TokenKind.Truncate),
            TokValue(TokenKind.Away)
        ));

    // Addition / Subtraction level
    private static Parser<Token, AstNode> AddSubImpl =>
        BinaryLeft(MulDivOrRoundedImpl, Tok(TokenKind.Plus).Or(Tok(TokenKind.Minus)));

    // Comparison level: <, >, <=, >=
    private static Parser<Token, AstNode> ComparisonImpl =>
        BinaryLeft(AddSubImpl,
            Try(Tok(TokenKind.LessEqual))
                .Or(Try(Tok(TokenKind.GreaterEqual)))
                .Or(Tok(TokenKind.LessThan))
                .Or(Tok(TokenKind.GreaterThan)));

    // Equality level: ==, !=
    private static Parser<Token, AstNode> EqualityImpl =>
        BinaryLeft(ComparisonImpl,
            Tok(TokenKind.EqualEqual).Or(Tok(TokenKind.NotEqual)));

    // Logical AND
    private static Parser<Token, AstNode> LogicalAndImpl =>
        BinaryLeft(EqualityImpl, Tok(TokenKind.AndAnd));

    // Logical OR
    private static Parser<Token, AstNode> LogicalOrImpl =>
        BinaryLeft(LogicalAndImpl, Tok(TokenKind.OrOr));

    // -------------------------------------------------------------------------
    // With expression: expr with { Field: value, ... }
    // -------------------------------------------------------------------------

    private static Parser<Token, AstNode> WithSuffixImpl =>
        from baseExpr in LogicalOrImpl
        from withPart in WithBlock.Optional()
        select withPart.HasValue
            ? (AstNode)new WithExpr(baseExpr, withPart.Value, baseExpr.Location)
            : baseExpr;

    private static readonly Parser<Token, IReadOnlyList<Ast.FieldAssignment>> WithBlock = Rec(() => WithBlockImpl);
    private static Parser<Token, IReadOnlyList<Ast.FieldAssignment>> WithBlockImpl =>
        from _with in Tok(TokenKind.With)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from fields in CommaSepTrailing(CommonParsers.FieldAssignment)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select fields;

    // -------------------------------------------------------------------------
    // Full expression (entry point implementation)
    // -------------------------------------------------------------------------

    private static Parser<Token, AstNode> ExprImpl => WithSuffixImpl;
}
