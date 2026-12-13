using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Parsing;

public sealed partial class Parser
{

    internal AstNode ParseExpr()
    {
        var start = Checkpoint();
        var expr = ParseLogicalOr();

        // with-suffix: expr with { Field: value, ... }
        if (Kind == TokenKind.With)
        {
            OpenAt(start, SyntaxKind.WithExpression);
            Advance();
            var assignments = ParseWithBlock(out var trailingComma);
            CloseNode();
            return Spanned(new WithExpr(expr, assignments, expr.Location) { TrailingComma = trailingComma });
        }

        return expr;
    }

    private List<AstNode> ParseWithBlock(out bool trailingComma)
    {
        using var node = Node(SyntaxKind.WithUpdateList);
        Expect(TokenKind.LBrace, "to open the `with` update block");
        SkipNewlines();
        var fields = ParseCommaSepTrailing(ParseFieldAssignmentOrIndexed, TokenKind.RBrace, out trailingComma);
        SkipNewlines();
        ExpectMemberListClose(TokenKind.RBrace, "to close the `with` update block", "`with` fields");
        return fields;
    }

    private AstNode ParseLogicalOr()
    {
        var start = Checkpoint();
        var left = ParseLogicalAnd();
        while (Kind == TokenKind.OrOr)
        {
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            var op = Advance();
            var right = ParseLogicalAnd();
            CloseNode();
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
        }
        return left;
    }

    private AstNode ParseLogicalAnd()
    {
        var start = Checkpoint();
        var left = ParseEquality();
        while (Kind == TokenKind.AndAnd)
        {
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            var op = Advance();
            var right = ParseEquality();
            CloseNode();
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
        }
        return left;
    }

    private AstNode ParseEquality()
    {
        var start = Checkpoint();
        var left = ParseComparison();
        while (Kind is TokenKind.EqualEqual or TokenKind.NotEqual)
        {
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            var op = Advance();
            var right = ParseComparison();
            CloseNode();
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
        }
        return left;
    }

    private AstNode ParseComparison()
    {
        var start = Checkpoint();
        var left = ParseAddSub();
        while (Kind is TokenKind.LessEqual or TokenKind.GreaterEqual
               or TokenKind.LessThan or TokenKind.GreaterThan)
        {
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            var op = Advance();
            var right = ParseAddSub();
            CloseNode();
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
        }
        return left;
    }

    private AstNode ParseAddSub()
    {
        var start = Checkpoint();
        var left = ParseMulDivRounded(out var leftRounded);
        while (Kind is TokenKind.Plus or TokenKind.Minus)
        {
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            var op = Advance();
            if (leftRounded is not null)
            {
                throw AmbiguousRoundedOperand(leftRounded, op,
                    $"write `({TrulicExpressionFormatter.Format(left)}) {op.Value} …`");
            }
            var right = ParseMulDivRounded(out var rightRounded);
            if (rightRounded is not null && right is RoundedExpr r)
            {
                var whole = op.Value == "+" ? "sum" : "difference";
                var head = TrulicExpressionFormatter.Format(left);
                throw AmbiguousRoundedOperand(rightRounded, op,
                    $"write `({head} {op.Value} {TrulicExpressionFormatter.Format(r.Operand)}) {Analysis.Rounding.Suffix(r)}` "
                    + $"to round the {whole}, or `{head} {op.Value} ({TrulicExpressionFormatter.Format(r)})` "
                    + "to round one term");
            }
            CloseNode();
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
            leftRounded = null;
        }
        return left;
    }

    private ParseFailureException AmbiguousRoundedOperand(Token rounded, Token op, string help) =>
        Error(
            $"a `rounded` term cannot be an operand of `{op.Value}`; parenthesise the part you round",
            rounded,
            help: help,
            code: DiagnosticCodes.AmbiguousRoundedOperand);

    private AstNode ParseMulDivRounded(out Token? roundedToken)
    {
        roundedToken = null;
        var start = Loc;
        var checkpoint = Checkpoint();
        var expr = ParseMulDiv();
        if (Kind != TokenKind.Rounded)
            return expr;

        OpenAt(checkpoint, SyntaxKind.RoundedExpression);
        var rounded = Advance();
        if (_authoringRules
            && expr is BinaryExpr { Operator: "/", Right: LiteralExpr divisor } division && IsLiteralOne(divisor))
        {
            throw Error(
                "dividing by 1 changes nothing; round the value directly",
                rounded,
                help: $"write `{TrulicExpressionFormatter.Format(division.Left)} rounded …`",
                code: DiagnosticCodes.RoundedDivisionByOne,
                location: divisor.Location);
        }

        var mode = ParseRoundingMode();

        var placesValue = 0;
        AstNode? increment = null;

        if (Kind == TokenKind.By)
        {
            Advance();
            increment = ParseRoundingIncrement();
        }
        else
        {
            Expect(TokenKind.To, "after the rounding mode (`rounded <Mode> to <places>` or `rounded <Mode> by <increment>`)");
            var places = Expect(TokenKind.IntegerLiteral, "for the number of decimal places");

            // The exponent uses the host index width; allocation remains an operational limit.
            if (!int.TryParse(places.Value, out placesValue))
            {
                throw Error(
                    $"the number of decimal places must be between 0 and 2147483647, found `{places.Value}`",
                    places,
                    help: "use a nonnegative Integer exponent, e.g. `rounded HalfUp to 2`");
            }
        }

        roundedToken = rounded;
        CloseNode();
        return Spanned(new RoundedExpr(expr, mode, placesValue, start, increment));
    }

    private static bool IsLiteralOne(LiteralExpr literal) =>
        literal.Kind is LiteralKind.Integer or LiteralKind.Decimal
        && Trulic.Runtime.Rational.ParseExact(literal.RawValue) == new Trulic.Runtime.Rational(1);

    private string ParseRoundingMode()
    {
        if (Kind is TokenKind.Ceiling or TokenKind.Floor or TokenKind.HalfUp
            or TokenKind.HalfDown or TokenKind.HalfEven or TokenKind.Truncate
            or TokenKind.Away)
        {
            return Advance().Value;
        }

        throw Error(
            $"expected a rounding mode after `rounded`, found {DescribeActual(Current)}",
            Current,
            help: "valid modes are Ceiling, Floor, HalfUp, HalfDown, HalfEven, Truncate, and Away");
    }

    private LiteralExpr ParseRoundingIncrement()
    {
        var loc = Loc;
        if (Kind is TokenKind.DecimalLiteral or TokenKind.IntegerLiteral)
        {
            var kind = Kind == TokenKind.DecimalLiteral ? LiteralKind.Decimal : LiteralKind.Integer;
            var tok = AdvanceAs(SyntaxKind.LiteralExpression);
            if (Trulic.Runtime.Rational.ParseExact(tok.Value).Numerator.Sign <= 0)
            {
                throw Error(
                    $"the rounding increment must be positive, found `{tok.Value}`",
                    tok,
                    help: "the increment is the grid to round to, e.g. `rounded HalfUp by 0.05`");
            }

            return Spanned(new LiteralExpr(kind, tok.Value, loc));
        }

        throw Error(
            $"expected a positive number after `by`, found {DescribeActual(Current)}",
            Current,
            help: "the increment is the grid to round to, e.g. `rounded HalfUp by 0.05`");
    }

    private AstNode ParseMulDiv()
    {
        var start = Checkpoint();
        var left = ParseUnaryOrPostfix();
        while (Kind is TokenKind.Star or TokenKind.Slash)
        {
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            var op = Advance();
            var right = ParseUnaryOrPostfix();
            CloseNode();
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
        }
        return left;
    }

    private AstNode ParseUnaryOrPostfix()
    {
        if (Kind is TokenKind.Bang or TokenKind.Minus)
        {
            using var node = Node(ExprOrPattern(SyntaxKind.UnaryExpression));
            var loc = Loc;
            var op = Advance();
            var bare = Kind is TokenKind.IntegerLiteral or TokenKind.DecimalLiteral or TokenKind.HexLiteral;
            var operand = ParsePostfixExpr();
            if (_armPatternDepth > 0
                && op.Kind == TokenKind.Minus
                && operand is LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal or LiteralKind.HexByte } literal)
            {
                if (literal.RawValue.StartsWith("-", StringComparison.Ordinal))
                {
                    throw Error(
                        "a signed numeric literal pattern cannot take another `-`",
                        op,
                        label: "remove one sign or write the positive literal directly",
                        location: loc,
                        length: 1);
                }
                if (bare)
                {
                    _cst?.UnwrapLastClosed();
                    node.Retag(SyntaxKind.LiteralPattern);
                }
                return Spanned(new LiteralExpr(literal.Kind, "-" + literal.RawValue, loc));
            }
            return Spanned(new UnaryExpr(op.Value, operand, loc));
        }

        return ParsePostfixExpr();
    }

    private AstNode ParsePostfixExpr()
    {
        var start = Checkpoint();
        return ParsePostfixSuffixes(ParseAtom(), start);
    }

    private AstNode ParsePostfixSuffixes(AstNode expr, int start)
    {
        while (true)
        {
            if (Kind == TokenKind.Dot)
            {
                OpenAt(start, ExprOrPattern(SyntaxKind.MemberAccessExpression));
                Advance();
                var member = ParseMemberName();
                CloseNode();
                expr = Spanned(new MemberAccessExpr(expr, member, expr.Location) { MemberSpan = SpanOf(Previous) });
            }
            else if (Kind == TokenKind.LBracket)
            {
                OpenAt(start, SyntaxKind.IndexExpression);
                Advance();
                var index = ParseExpr();
                Expect(TokenKind.RBracket, "to close the index expression");
                CloseNode();
                expr = Spanned(new IndexExpr(expr, index, expr.Location));
            }
            else if (Kind == TokenKind.LParen)
            {
                OpenAt(start, ExprOrPattern(SyntaxKind.CallExpression));
                var args = ParseArgumentList("to close the argument list");
                CloseNode();
                expr = Spanned(new CallExpr(expr, args, expr.Location));
            }
            else
            {
                break;
            }
        }

        return expr;
    }

    private string ParseMemberName()
    {
        if (IsAnyName(Kind))
            return Advance().Value;

        if (KeywordMemberNames.Contains(Kind)
            && Current.Value.Length > 0 && char.IsLower(Current.Value[0]))
        {
            return Advance().Value;
        }

        throw Error(
            $"expected a member name after `.`, found {DescribeActual(Current)}",
            Current,
            expected: ["Identifier"]);
    }

    public static readonly IReadOnlyCollection<TokenKind> KeywordMemberNames =
        new HashSet<TokenKind>
        {
            TokenKind.Map, TokenKind.Some, TokenKind.Forall,
        };

    /// <summary>A parenthesized argument list, opening at the current <c>(</c>.</summary>
    private List<AstNode> ParseArgumentList(string closeContext)
    {
        using var node = Node(SyntaxKind.ArgumentList);
        Advance(); // (
        var args = ParseCommaSep(ParseCallArg, TokenKind.RParen);
        Expect(TokenKind.RParen, closeContext);
        return args;
    }

    /// <summary>Advances over the current token as a node of its own, such as a literal or a name.</summary>
    private Token AdvanceAs(SyntaxKind kind)
    {
        using var node = Node(kind);
        return Advance();
    }

    private SyntaxKind NameKind() =>
        _armPatternDepth > 0 ? SyntaxKind.NamePattern : SyntaxKind.NameExpression;

    private AstNode ParseCallArg()
    {
        if ((IsAnyName(Kind) || Kind == TokenKind.Underscore) && Peek().Kind == TokenKind.Arrow)
        {
            using var node = Node(SyntaxKind.LambdaExpression);
            var loc = Loc;
            var param = Advance().Value;
            Advance(); // =>
            var body = ParseCallArg();
            return Spanned(new LambdaExpr(param, body, loc));
        }

        return ParseExpr();
    }

    private AstNode ParseAtom()
    {
        var loc = Loc;
        var start = Checkpoint();
        var literal = ExprOrPattern(SyntaxKind.LiteralExpression);
        switch (Kind)
        {
            case TokenKind.StringLiteral:
                return Spanned(new LiteralExpr(LiteralKind.String, AdvanceAs(literal).Value, loc));
            case TokenKind.IntegerLiteral:
                return Spanned(new LiteralExpr(LiteralKind.Integer, AdvanceAs(literal).Value, loc));
            case TokenKind.DecimalLiteral:
                return Spanned(new LiteralExpr(LiteralKind.Decimal, AdvanceAs(literal).Value, loc));
            case TokenKind.HexLiteral:
                return Spanned(new LiteralExpr(LiteralKind.HexByte, AdvanceAs(literal).Value, loc));
            case TokenKind.True:
                AdvanceAs(literal);
                return Spanned(new LiteralExpr(LiteralKind.Boolean, "true", loc));
            case TokenKind.False:
                AdvanceAs(literal);
                return Spanned(new LiteralExpr(LiteralKind.Boolean, "false", loc));

            case TokenKind.None:
                AdvanceAs(ExprOrPattern(SyntaxKind.NoneExpression));
                return ArmBinding(Spanned(new NoneExpr(loc)), start);

            case TokenKind.Some when _armPatternDepth > 0 && Peek().Kind != TokenKind.LParen:
                AdvanceAs(SyntaxKind.SomePattern);
                return ArmBinding(Spanned(new SomeExpr(new IdentifierExpr("_", loc) { End = new SourceLocation(loc.Line, loc.Column + 4) }, loc) { NoPayload = true }), start);

            case TokenKind.Some:
                return ArmBinding(ParseSomeExpr(), start);

            case TokenKind.Underscore:
                AdvanceAs(_armPatternDepth > 0 ? SyntaxKind.WildcardPattern : SyntaxKind.NameExpression);
                return Spanned(new IdentifierExpr("_", loc));

            case TokenKind.If:
                return ParseIfExpr();

            case TokenKind.Match:
                return ParseMatchExpr();

            case TokenKind.Table:
                return ParseTableExpr();

            case TokenKind.GreaterEqual:
            case TokenKind.LessEqual:
            case TokenKind.GreaterThan:
            case TokenKind.LessThan:
                if (_patternContextDepth > 0)
                    return ParseComparisonPattern();
                if (_bindingPatternRole is { } role)
                    throw Error(
                        $"a {role} pattern binds names; a comparison (`{Current.Value} ...`) tests a value, which is reserved",
                        Current,
                        help: "bind it to a name and test it in a `when` guard: `... when name >= ...`",
                        code: DiagnosticCodes.ReservedTransitionForm);

                throw Error(
                    $"expected an expression, found {DescribeActual(Current)}",
                    Current,
                    help: "comparison patterns like `>= 5` are only valid in match arms, "
                        + "table rows, and `is { ... }` patterns; a comparison here needs a "
                        + "left-hand operand (e.g. `a >= 5`)");

            case TokenKind.LBracket:
                return ParseListLiteral();

            case TokenKind.LBrace when (_patternContextDepth == 0 || _armPatternDepth > 0) && LooksLikeBareConstruction():
                return ParseBareConstruction();

            case TokenKind.LParen:
                {
                    using var node = Node(ExprOrPattern(SyntaxKind.ParenthesizedExpression));
                    Advance();
                    var inner = ParseExpr();
                    Expect(TokenKind.RParen, "to close the parenthesized expression");
                    return inner;
                }

            case TokenKind.Identifier:
                return Spanned(new IdentifierExpr(AdvanceAs(NameKind()).Value, loc));

            case TokenKind.It:
                AdvanceAs(SyntaxKind.ItExpression);
                return Spanned(new ItExpr(loc));

            default:
                if (IsTypeNameStart(Kind))
                    return ArmBinding(ParseTypeIdentExpr(), start);

                throw Error(
                    $"expected an expression, found {DescribeActual(Current)}",
                    Current,
                    help: ExpressionHelpFor(Current));
        }
    }

    private static string? ExpressionHelpFor(Token found) => found.Kind switch
    {
        TokenKind.Check =>
            "`check` clauses appear after the function signature, before the body — they are not statements",
        TokenKind.Rejects =>
            "`rejects` is declared on the function signature, not inside the body",
        TokenKind.RBrace =>
            "this block may be missing its final expression or statement",
        TokenKind.Semicolon or TokenKind.RParen or TokenKind.Comma or TokenKind.RBracket =>
            "a value or right-hand operand is missing here (e.g. a binary operator needs an operand: `a + b`)",
        _ => null,
    };

    private SomeExpr ParseSomeExpr()
    {
        using var node = Node(ExprOrPattern(SyntaxKind.SomeExpression));
        var loc = Loc;
        Advance(); // Some
        Expect(TokenKind.LParen, "after `Some` (option values are written `Some(value)`)");
        var value = ParseExpr();
        Expect(TokenKind.RParen, "to close `Some(...)`");
        return Spanned(new SomeExpr(value, loc));
    }

    private AstNode ArmBinding(AstNode head, int start)
    {
        if (_armPatternDepth == 0 || Kind != TokenKind.Identifier || !IsCaseHead(head))
            return head;
        OpenAt(start, SyntaxKind.BoundCasePattern);
        var name = Advance();
        var binder = Spanned(new IdentifierExpr(name.Value, new SourceLocation(name.Line, name.Column)));
        var matched = head;
        if (head is IdentifierExpr or QualifiedIdentifierExpr or TypeCasePattern)
        {
            if (Kind == TokenKind.LParen)
            {
                var args = ParseArgumentList("to close the case's payload");
                matched = new CallExpr(head, args, head.Location) { End = PrevEnd };
            }
            else if (LooksLikeConstructorBlock())
            {
                SkipNewlines();
                var fields = ParseConstructFieldList(
                    isMap: false, out var trailingComma, out var written, "to close the case's payload", "payload fields");
                // The head is one of the three the branch admits.
                var typeRef = head is TypeCasePattern typeCase
                    ? typeCase.Type
                    : head is IdentifierExpr id
                        ? new TypeRef(id.Name, [], id.Location) { End = id.End }
                        : new TypeRef(string.Join(".", ((QualifiedIdentifierExpr)head).Parts), [], head.Location) { End = head.End };
                matched = new ConstructExpr(typeRef, fields, head.Location)
                {
                    TrailingComma = trailingComma,
                    WrittenAssignments = written,
                    End = PrevEnd,
                };
            }
        }
        CloseNode();
        return new BindingPattern(matched, binder, head.Location) { End = PrevEnd };
    }

    private static AstNode TopBinding(AstNode pattern) =>
        pattern is IdentifierExpr { Name: not "_" } name && !char.IsUpper(name.Name[0])
            ? new BindingPattern(new IdentifierExpr("_", name.Location) { End = name.Location }, name, name.Location)
            {
                End = name.End,
            }
            : pattern;

    private static bool IsCaseHead(AstNode head) => head switch
    {
        IdentifierExpr id => id.Name.Length > 0 && char.IsUpper(id.Name[0]),
        QualifiedIdentifierExpr or TypeCasePattern or SomeExpr or NoneExpr => true,
        CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr } call => IsCaseHead(call.Target),
        ConstructExpr { Bare: false } => true,
        _ => false,
    };

    private BinaryExpr ParseComparisonPattern()
    {
        using var node = Node(SyntaxKind.ComparisonPattern);
        var loc = Loc;
        var op = Advance();
        var armDepth = _armPatternDepth;
        _armPatternDepth = 0;
        try
        {
            var start = Checkpoint();
            var value = ParsePostfixSuffixes(ParsePrimaryAtom(), start);
            return Spanned(new BinaryExpr(new IdentifierExpr("_", loc), op.Value, value, loc));
        }
        finally
        {
            _armPatternDepth = armDepth;
        }
    }

    private AstNode ParsePrimaryAtom()
    {
        var loc = Loc;
        var literal = ExprOrPattern(SyntaxKind.LiteralExpression);
        switch (Kind)
        {
            case TokenKind.StringLiteral:
                return Spanned(new LiteralExpr(LiteralKind.String, AdvanceAs(literal).Value, loc));
            case TokenKind.DecimalLiteral:
                return Spanned(new LiteralExpr(LiteralKind.Decimal, AdvanceAs(literal).Value, loc));
            case TokenKind.IntegerLiteral:
                return Spanned(new LiteralExpr(LiteralKind.Integer, AdvanceAs(literal).Value, loc));
            case TokenKind.HexLiteral:
                return Spanned(new LiteralExpr(LiteralKind.HexByte, AdvanceAs(literal).Value, loc));
            case TokenKind.True:
                AdvanceAs(literal);
                return Spanned(new LiteralExpr(LiteralKind.Boolean, "true", loc));
            case TokenKind.False:
                AdvanceAs(literal);
                return Spanned(new LiteralExpr(LiteralKind.Boolean, "false", loc));
            case TokenKind.LParen:
                {
                    using var node = Node(ExprOrPattern(SyntaxKind.ParenthesizedExpression));
                    Advance();
                    var inner = ParseExpr();
                    Expect(TokenKind.RParen, "to close the parenthesized expression");
                    return inner;
                }
            case TokenKind.Identifier:
                return Spanned(new IdentifierExpr(AdvanceAs(NameKind()).Value, loc));
            case TokenKind.It:
                AdvanceAs(SyntaxKind.ItExpression);
                return Spanned(new ItExpr(loc));
            default:
                if (IsTypeNameStart(Kind))
                    return ParseTypeIdentExpr();

                throw Error(
                    $"expected a value after the comparison operator, found {DescribeActual(Current)}",
                    Current);
        }
    }

    private ListExpr ParseListLiteral()
    {
        using var node = Node(ExprOrPattern(SyntaxKind.ListExpression));
        var loc = Loc;
        Advance(); // [
        var elements = ParseCommaSep(ParseExpr, TokenKind.RBracket);
        Expect(TokenKind.RBracket, "to close the list literal");
        return Spanned(new ListExpr(elements, loc));
    }

    private AstNode ParseTypeIdentExpr()
    {
        var loc = Loc;
        var start = Checkpoint();
        var firstName = Advance();
        var parts = new List<string> { firstName.Value };
        var spans = new List<NameSpan> { SpanOf(firstName) };

        while (Kind == TokenKind.Dot && IsAnyName(Peek().Kind))
        {
            Advance();
            var part = Advance();
            parts.Add(part.Value);
            spans.Add(SpanOf(part));
        }

        var nameEnd = PrevEnd;

        IReadOnlyList<TypeRef> typeArgs = Array.Empty<TypeRef>();
        var isMapConstructor = parts.Count == 1 && parts[0] == "Map";
        if (Kind == TokenKind.LessThan)
        {
            var speculated = Speculate(() =>
            {
                var args = ParseGenericArgList();
                if (!LooksLikeConstructorBlock(isMapConstructor) && !LooksLikeVariantAfterTypeArguments()
                    && !LooksLikeTypeCaseEnd())
                    throw ParseFailureException.Instance;
                return args;
            });
            if (speculated is not null)
                typeArgs = speculated;
        }

        if (typeArgs.Count > 0 && LooksLikeTypeCaseEnd())
        {
            WrapFrom(start, SyntaxKind.TypeReference);
            WrapFrom(start, SyntaxKind.TypeCasePattern);
            return new TypeCasePattern(
                new TypeRef(string.Join(".", parts), typeArgs, loc) { End = PrevEnd }, loc) { End = PrevEnd };
        }

        if (typeArgs.Count > 0 && LooksLikeVariantAfterTypeArguments())
        {
            Advance(); // .
            var variantName = Advance();
            parts.Add(variantName.Value);
            spans.Add(SpanOf(variantName));
            var variantEnd = PrevEnd;
            WrapFrom(start, ExprOrPattern(SyntaxKind.QualifiedNameExpression));
            var variant = new QualifiedIdentifierExpr(parts, loc)
            {
                HeadTypeArguments = typeArgs, End = variantEnd, PartSpans = spans,
            };
            if (Kind != TokenKind.LParen)
                return variant;
            OpenAt(start, ExprOrPattern(SyntaxKind.CallExpression));
            var variantArgs = ParseArgumentList("to close the argument list");
            CloseNode();
            return Spanned(new CallExpr(variant, variantArgs, loc));
        }

        var typeEnd = PrevEnd;

        var isMapLiteral = isMapConstructor && typeArgs.Count > 0;
        if (LooksLikeConstructorBlock(isMapLiteral))
        {
            WrapFrom(start, SyntaxKind.TypeReference);
            OpenAt(start, ExprOrPattern(SyntaxKind.ConstructExpression));
            SkipNewlines();
            var fields = ParseConstructFieldList(
                isMapLiteral, out var trailingComma, out var written, "to close the constructor", "constructor fields");
            CloseNode();
            return Spanned(new ConstructExpr(
                new TypeRef(string.Join(".", parts), typeArgs, loc) { End = typeEnd },
                fields,
                loc)
            { TrailingComma = trailingComma, WrittenAssignments = written });
        }

        WrapFrom(start, ExprOrPattern(parts.Count == 1 ? SyntaxKind.NameExpression : SyntaxKind.QualifiedNameExpression));

        // Call suffix: QualifiedName(args)
        if (Kind == TokenKind.LParen)
        {
            OpenAt(start, ExprOrPattern(SyntaxKind.CallExpression));
            var args = ParseArgumentList("to close the argument list");
            CloseNode();
            var callee = MakeQualifiedOrIdent(parts, spans, loc) with { End = nameEnd };
            return Spanned(new CallExpr(callee, args, loc));
        }

        return MakeQualifiedOrIdent(parts, spans, loc) with { End = nameEnd };
    }

    /// <summary>Wraps everything recorded since <paramref name="start"/> in a node of <paramref name="kind"/>.</summary>
    private void WrapFrom(int start, SyntaxKind kind)
    {
        OpenAt(start, kind);
        CloseNode();
    }

    private bool LooksLikeBareConstruction()
    {
        var i = _pos + 1;
        while (TokenAt(i).Kind == TokenKind.Newline) i++;
        if (!IsAnyName(TokenAt(i).Kind))
            return false;
        i++;
        while (TokenAt(i).Kind == TokenKind.Dot && IsAnyName(TokenAt(i + 1).Kind))
            i += 2;
        return TokenAt(i).Kind == TokenKind.Colon;
    }

    private ConstructExpr ParseBareConstruction()
    {
        using var node = Node(ExprOrPattern(SyntaxKind.BareConstructExpression));
        var loc = Loc;
        var fields = ParseConstructFieldList(
            isMap: false, out var trailingComma, out var written, "to close the constructor", "constructor fields");
        return Spanned(new ConstructExpr(new TypeRef("", [], loc) { End = new SourceLocation(loc.Line, loc.Column + 1) }, fields, loc)
        {
            TrailingComma = trailingComma,
            Bare = true,
            WrittenAssignments = written,
        });
    }

    /// <summary>A constructor's or a record pattern's braced fields, opening at the current <c>{</c>.</summary>
    private List<FieldAssignment> ParseConstructFieldList(
        bool isMap, out bool trailingComma, out List<FieldAssignment>? written, string closeContext, string itemNoun)
    {
        using var node = Node(SyntaxKind.ConstructFieldList);
        Advance(); // {
        SkipNewlines();
        var fields = ParseConstructFields(isMap, out trailingComma, out written);
        SkipNewlines();
        ExpectMemberListClose(TokenKind.RBrace, closeContext, itemNoun);
        return fields;
    }

    private List<FieldAssignment> ParseConstructFields(
        bool isMap, out bool trailingComma, out List<FieldAssignment>? written)
    {
        var fields = ParseCommaSepTrailing(
            () => isMap
                ? ParseMapEntry()
                : ParseFieldAssignmentInternal(allowMapEntry: true),
            TokenKind.RBrace, out trailingComma);

        var entries = 0;
        for (var i = 0; i < fields.Count; i++)
            if (fields[i].IsMapEntry) entries++;

        if (entries > 0 && entries < fields.Count)
        {
            var offender = fields.Find(f => !f.IsMapEntry) ?? fields[0];
            throw Error(
                "a block mixes map entries with constructor fields",
                Current,
                label: "the block starts as one and continues as the other",
                help: $"write a map as `Map<K, V> {{ \"key\": value }}` or a value as "
                    + $"`Type {{ {string.Join(".", offender.Path)}: value }}` — not both in one block");
        }

        written = null;
        if (_armPatternDepth > 0 && _patternContextDepth > 0 && fields.Exists(field => field.Path.Count > 1))
        {
            written = fields;
            return ThroughPaths(fields);
        }
        return fields;
    }

    private static List<FieldAssignment> ThroughPaths(List<FieldAssignment> fields)
    {
        var result = new List<FieldAssignment>();
        var heads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field.Path.Count < 2)
            {
                result.Add(field);
                continue;
            }
            var head = field.Path[0];
            if (!heads.Add(head))
                continue;
            var tails = fields
                .Where(other => other.Path.Count > 1 && string.Equals(other.Path[0], head, StringComparison.Ordinal))
                .Select(other => new FieldAssignment(other.Path.Skip(1).ToList(), other.Value, other.PartSpans![1].Start)
                {
                    PartSpans = other.PartSpans.Skip(1).ToList(),
                    End = other.End,
                })
                .ToList();
            var end = tails.Count == 1 ? tails[0].End : null;
            var brace = field.PartSpans![0].End;
            var destructure = new ConstructExpr(new TypeRef("", [], brace) { End = brace }, ThroughPaths(tails), brace)
            {
                Bare = true,
                FromPath = true,
                End = end,
            };
            result.Add(new FieldAssignment([head], destructure, field.Location)
            {
                PartSpans = [field.PartSpans[0]],
                End = end,
            });
        }
        return result;
    }

    private FieldAssignment ParseMapEntry()
    {
        using var node = Node(SyntaxKind.MapEntry);
        var loc = Loc;
        var key = ParseExpr();
        Expect(TokenKind.Colon, "between the map key and its value");
        var value = ParseExpr();
        return Spanned(new FieldAssignment([], value, loc) { Key = key });
    }

    private void ExpectMemberListClose(TokenKind closing, string closeContext, string itemNoun)
    {
        if (Kind != closing && IsAnyName(Kind))
        {
            throw Error(
                $"expected `,` between {itemNoun}, found {DescribeActual(Current)}",
                Current,
                label: "expected `,` here",
                help: $"separate {itemNoun} with commas: `{{ A: 1, B: 2 }}`",
                expected: [TokenKind.Comma.ToString()]);
        }

        Expect(closing, closeContext);
    }

    private bool LooksLikeTypeCaseEnd() =>
        _armPatternDepth > 0
        && Kind is TokenKind.Identifier or TokenKind.Arrow or TokenKind.When or TokenKind.Comma or TokenKind.RParen or TokenKind.LParen;

    private bool LooksLikeVariantAfterTypeArguments() => Kind == TokenKind.Dot && IsAnyName(Peek().Kind);

    private bool LooksLikeConstructorBlock(bool isMapConstructor = false)
    {
        var i = _pos;
        while (TokenAt(i).Kind == TokenKind.Newline) i++;
        if (TokenAt(i).Kind != TokenKind.LBrace)
            return false;
        i++;
        while (TokenAt(i).Kind == TokenKind.Newline) i++;

        if (TokenAt(i).Kind == TokenKind.RBrace)
            return true; // empty constructor

        if (isMapConstructor)
            return true;

        if (IsMapEntryKey(TokenAt(i).Kind))
            return TokenAt(i + 1).Kind == TokenKind.Colon;

        // Field path: AnyName (.AnyName)* :
        if (!IsAnyName(TokenAt(i).Kind))
            return false;
        i++;
        while (TokenAt(i).Kind == TokenKind.Dot && IsAnyName(TokenAt(i + 1).Kind))
            i += 2;
        return TokenAt(i).Kind == TokenKind.Colon;
    }

    private static bool IsMapEntryKey(TokenKind kind) =>
        kind is TokenKind.StringLiteral or TokenKind.IntegerLiteral
            or TokenKind.DecimalLiteral or TokenKind.HexLiteral;

    private Token TokenAt(int index) =>
        index < _tokens.Count ? _tokens[index] : _tokens[_tokens.Count - 1];

    private static AstNode MakeQualifiedOrIdent(List<string> parts, List<NameSpan> spans, SourceLocation loc) =>
        parts.Count == 1
            ? new IdentifierExpr(parts[0], loc)
            : new QualifiedIdentifierExpr(parts, loc) { PartSpans = spans };

    private static NameSpan SpanOf(Token token) =>
        new(new SourceLocation(token.Line, token.Column), new SourceLocation(token.EndLine, token.EndColumn));

    private List<TypeRef> ParseGenericArgList()
    {
        using var node = Node(SyntaxKind.TypeArgumentList);
        Expect(TokenKind.LessThan, "to open the generic argument list");
        var args = ParseCommaSep(ParseTypeRefInternal, TokenKind.GreaterThan);
        Expect(TokenKind.GreaterThan, "to close the generic argument list");
        return args;
    }

    private IfExpr ParseIfExpr()
    {
        using var node = Node(SyntaxKind.IfExpression);
        var loc = Loc;
        Advance(); // if
        Expect(TokenKind.LParen, "after `if` (conditions are parenthesized)",
            help: "write the condition in parentheses: `if (condition)`");
        var condition = ParseExpr();
        Expect(TokenKind.RParen, "to close the `if` condition");

        Expect(TokenKind.LBrace, "to open the `if` branch");
        SkipNewlines();
        var thenBody = ParseExpr();
        SkipNewlines();
        Expect(TokenKind.RBrace, "to close the `if` branch");

        SkipNewlines();
        using var elseClause = Node(SyntaxKind.ElseExpressionClause);
        Expect(TokenKind.Else, "after the `if` branch",
            help: "`if` expressions must have an `else` branch so they always produce a value");
        ExpectElseBranch();
        if (Kind == TokenKind.If)
        {
            var inner = ParseIfExpr();
            return Spanned(new IfExpr(condition, thenBody, inner, loc) { IsElseIf = true });
        }
        Advance(); // {, checked by ExpectElseBranch
        SkipNewlines();
        var elseBody = ParseExpr();
        SkipNewlines();
        Expect(TokenKind.RBrace, "to close the `else` branch");

        return Spanned(new IfExpr(condition, thenBody, elseBody, loc));
    }

    private MatchExpr ParseMatchExpr()
    {
        using var node = Node(SyntaxKind.MatchExpression);
        var loc = Loc;
        Advance(); // match
        var subject = ParseExpr();
        Expect(TokenKind.LBrace, "to open the `match` body");

        SkipNewlines();
        if (Kind == TokenKind.RBrace)
        {
            throw Error(
                "a `match` expression must have at least one arm",
                Current,
                help: "add arms of the form `pattern => result`, ending with a wildcard arm `_ => ...`");
        }

        var arms = new List<MatchArm> { ParseMatchArm() };
        while (true)
        {
            if (!ConsumeMemberSep())
                break;
            SkipNewlines();
            if (Kind == TokenKind.RBrace)
                break; // trailing separator
            arms.Add(ParseMatchArm());
        }

        SkipNewlines();
        Expect(TokenKind.RBrace, "to close the `match` body");
        return Spanned(new MatchExpr(subject, arms, loc));
    }

    private MatchArm ParseMatchArm()
    {
        SkipNewlines();
        using var node = Node(SyntaxKind.MatchArm);
        var loc = Loc;
        var pattern = TopBinding(InArmPattern(ParseExpr));

        AstNode? guard = null;
        if (Kind == TokenKind.When)
        {
            using var guardClause = Node(SyntaxKind.GuardClause);
            Advance();
            guard = ParseExpr();
        }

        Expect(TokenKind.Arrow, "between the match pattern and its result",
            help: "match arms are written `pattern => result`");

        var body = ParseMatchArmBody();
        return Spanned(new MatchArm(pattern, guard, body, loc));
    }

    private AstNode ParseMatchArmBody()
    {
        if (Kind == TokenKind.LBrace && !LooksLikeBareConstruction())
            return ParseBlockInternal();

        return ParseStandaloneStatement();
    }

    private TableExpr ParseTableExpr()
    {
        using var node = Node(SyntaxKind.TableExpression);
        var loc = Loc;
        Advance(); // table
        var inputs = ParseTableInputs();

        Expect(TokenKind.LBrace, "to open the table body");

        SkipNewlines();
        if (Kind == TokenKind.RBrace)
        {
            throw Error(
                "a decision table must have at least one row",
                Current,
                help: "add rows of the form `(pattern, ...) => result`");
        }

        var rows = new List<TableRow> { ParseTableRow() };
        while (true)
        {
            if (!ConsumeMemberSep())
                break;
            SkipNewlines();
            if (Kind == TokenKind.RBrace)
                break;
            rows.Add(ParseTableRow());
        }

        SkipNewlines();
        Expect(TokenKind.RBrace, "to close the table body");
        return Spanned(new TableExpr(inputs, rows, loc));
    }

    private List<AstNode> ParseTableInputs()
    {
        using var node = Node(SyntaxKind.TableInputList);
        Expect(TokenKind.LParen, "after `table` to list its input columns",
            help: "decision tables name their inputs: `table (input1, input2) { ... }`");

        var inputs = new List<AstNode>();
        if (Kind == TokenKind.Identifier)
        {
            var first = AdvanceAs(SyntaxKind.NameExpression);
            inputs.Add(Spanned(new IdentifierExpr(first.Value, new SourceLocation(first.Line, first.Column))));
            while (Kind == TokenKind.Comma)
            {
                Advance();
                Token name;
                using (Node(SyntaxKind.NameExpression))
                    name = Expect(TokenKind.Identifier, "for the table input column");
                inputs.Add(Spanned(new IdentifierExpr(name.Value, new SourceLocation(name.Line, name.Column))));
            }
        }
        Expect(TokenKind.RParen, "to close the table input list");
        return inputs;
    }

    private TableRow ParseTableRow()
    {
        SkipNewlines();
        using var node = Node(SyntaxKind.TableRow);
        var loc = Loc;
        List<AstNode> patterns;
        using (Node(SyntaxKind.TablePatternList))
        {
            Expect(TokenKind.LParen, "to open the table row patterns");
            patterns = InArmPattern(() => ParseCommaSep(() => TopBinding(ParseExpr()), TokenKind.RParen));
            Expect(TokenKind.RParen, "to close the table row patterns");
        }
        Expect(TokenKind.Arrow, "between the table row patterns and its result",
            help: "table rows are written `(pattern, ...) => result`");
        var result = ParseExpr();
        return Spanned(new TableRow(patterns, result, loc));
    }

    internal FieldAssignment ParseFieldAssignmentInternal() =>
        ParseFieldAssignmentInternal(allowMapEntry: false);

    private FieldAssignment ParseFieldAssignmentInternal(bool allowMapEntry)
    {
        var loc = Loc;
        using var node = Node(ExprOrPattern(SyntaxKind.FieldAssignment));

        if (allowMapEntry && IsMapEntryKey(Kind))
        {
            node.Retag(SyntaxKind.MapEntry);
            var key = ParsePrimaryAtom();
            Expect(TokenKind.Colon, "between the map key and its value");
            var entryValue = ParseExpr();
            return Spanned(new FieldAssignment([], entryValue, loc) { Key = key });
        }

        var path = ParseDottedNamePath(out var spans);
        Expect(TokenKind.Colon, "between the field name and its value");
        var value = ParseExpr();
        return Spanned(new FieldAssignment(path, value, loc) { PartSpans = spans });
    }

    private AstNode ParseFieldAssignmentOrIndexed()
    {
        // Indexed form: the first segment must carry an index.
        if (IsAnyName(Kind) && Peek().Kind == TokenKind.LBracket)
            return ParseIndexedFieldAssignment();

        return ParseFieldAssignmentInternal();
    }

    private IndexedFieldAssignment ParseIndexedFieldAssignment()
    {
        using var node = Node(SyntaxKind.IndexedFieldAssignment);
        var loc = Loc;
        var segments = new List<PathSegment> { ParsePathSegment() };

        while (Kind == TokenKind.Dot)
        {
            Advance();
            segments.Add(ParsePathSegment());
        }

        Expect(TokenKind.Colon, "between the field path and its value");
        var value = ParseExpr();
        return Spanned(new IndexedFieldAssignment(segments, value, loc));
    }

    private PathSegment ParsePathSegment()
    {
        using var node = Node(SyntaxKind.PathSegment);
        var loc = Loc;
        if (!IsAnyName(Kind))
        {
            throw Error(
                $"expected a field name, found {DescribeActual(Current)}",
                Current);
        }
        var name = Advance().Value;

        AstNode? index = null;
        if (Kind == TokenKind.LBracket)
        {
            Advance();
            index = ParseExpr();
            Expect(TokenKind.RBracket, "to close the index");
        }

        return Spanned(new PathSegment(name, index, loc));
    }

    private List<string> ParseDottedNamePath() => ParseDottedNamePath(out _);

    private List<string> ParseDottedNamePath(out List<NameSpan> spans)
    {
        using var node = Node(SyntaxKind.FieldPath);
        var parts = new List<string>();
        spans = [];
        if (!IsAnyName(Kind))
        {
            throw Error(
                $"expected a field name, found {DescribeActual(Current)}",
                Current,
                expected: ["Identifier"]);
        }
        var first = Advance();
        parts.Add(first.Value);
        spans.Add(SpanOf(first));

        while (Kind == TokenKind.Dot)
        {
            Advance();
            if (!IsAnyName(Kind))
            {
                throw Error(
                    $"expected a field name after `.`, found {DescribeActual(Current)}",
                    Current);
            }
            var next = Advance();
            parts.Add(next.Value);
            spans.Add(SpanOf(next));
        }

        return parts;
    }

    private List<T> ParseCommaSep<T>(Func<T> parseItem, TokenKind closing)
    {
        var items = new List<T>();
        if (Kind == closing)
            return items;

        items.Add(parseItem());
        while (TryConsumeListComma())
        {
            items.Add(parseItem());
        }
        return items;
    }

    private List<T> ParseCommaSepTrailing<T>(Func<T> parseItem, TokenKind closing) =>
        ParseCommaSepTrailing(parseItem, closing, out _);

    private List<T> ParseCommaSepTrailing<T>(Func<T> parseItem, TokenKind closing, out bool trailingComma)
    {
        trailingComma = false;
        var items = new List<T>();
        SkipNewlines();
        if (Kind == closing)
            return items;

        items.Add(parseItem());
        while (TryConsumeListComma())
        {
            SkipNewlines();
            if (Kind == closing)
            {
                trailingComma = true;
                return items; // trailing comma
            }
            items.Add(parseItem());
        }
        return items;
    }

    private bool TryConsumeListComma()
    {
        if (Kind == TokenKind.Comma)
        {
            Advance();
            SkipNewlines();
            return true;
        }

        if (Kind == TokenKind.Newline)
        {
            var saved = Mark();
            SkipNewlines();
            if (Kind == TokenKind.Comma)
            {
                Advance();
                SkipNewlines();
                return true;
            }
            Reset(saved);
        }

        return false;
    }
}
