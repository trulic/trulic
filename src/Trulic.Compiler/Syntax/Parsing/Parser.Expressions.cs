using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Syntax.Parsing;

/// <summary>
/// Expression productions: literals, identifiers, operators with precedence,
/// calls, member access, indexing, constructors, match, table, if, with,
/// lambdas, and rounding.
/// </summary>
public sealed partial class Parser
{
    // Precedence (lowest to highest):
    // with-suffix -> || -> && -> ==, != -> <, >, <=, >= -> +, - -> *, / (rounded) -> unary -> postfix -> atom

    /// <summary>Top-level expression entry point.</summary>
    internal AstNode ParseExpr()
    {
        var expr = ParseLogicalOr();

        // with-suffix: expr with { Field: value, ... }
        if (Kind == TokenKind.With)
        {
            Advance();
            var assignments = ParseWithBlock(out var trailingComma);
            return Spanned(new WithExpr(expr, assignments, expr.Location) { TrailingComma = trailingComma });
        }

        return expr;
    }

    private List<AstNode> ParseWithBlock(out bool trailingComma)
    {
        Expect(TokenKind.LBrace, "to open the `with` update block");
        SkipNewlines();
        var fields = ParseCommaSepTrailing(ParseFieldAssignmentOrIndexed, TokenKind.RBrace, out trailingComma);
        SkipNewlines();
        ExpectMemberListClose(TokenKind.RBrace, "to close the `with` update block", "`with` fields");
        return fields;
    }

    // -------------------------------------------------------------------------
    // Binary operator levels
    // -------------------------------------------------------------------------

    private AstNode ParseLogicalOr()
    {
        var left = ParseLogicalAnd();
        while (Kind == TokenKind.OrOr)
        {
            var op = Advance();
            var right = ParseLogicalAnd();
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
        }
        return left;
    }

    private AstNode ParseLogicalAnd()
    {
        var left = ParseEquality();
        while (Kind == TokenKind.AndAnd)
        {
            var op = Advance();
            var right = ParseEquality();
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
        }
        return left;
    }

    private AstNode ParseEquality()
    {
        var left = ParseComparison();
        while (Kind is TokenKind.EqualEqual or TokenKind.NotEqual)
        {
            var op = Advance();
            var right = ParseComparison();
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
        }
        return left;
    }

    private AstNode ParseComparison()
    {
        var left = ParseAddSub();
        while (Kind is TokenKind.LessEqual or TokenKind.GreaterEqual
               or TokenKind.LessThan or TokenKind.GreaterThan)
        {
            var op = Advance();
            var right = ParseAddSub();
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
        }
        return left;
    }

    private AstNode ParseAddSub()
    {
        var left = ParseMulDivRounded(out var leftRounded);
        while (Kind is TokenKind.Plus or TokenKind.Minus)
        {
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
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
            leftRounded = null;
        }
        return left;
    }

    /// <summary>
    /// A <c>rounded</c> term written as an operand of <c>+</c> or <c>-</c>.
    /// It binds at the <c>*</c> <c>/</c> level, so <c>a + b rounded …</c>
    /// rounds only <c>b</c>; a reader cannot tell which part the author meant.
    /// </summary>
    private ParseFailureException AmbiguousRoundedOperand(Token rounded, Token op, string help) =>
        Error(
            $"a `rounded` term cannot be an operand of `{op.Value}`; parenthesise the part you round",
            rounded,
            help: help,
            code: DiagnosticCodes.AmbiguousRoundedOperand);

    /// <summary>
    /// A multiplicative term with an optional rounding suffix:
    /// <c>term rounded &lt;Mode&gt; to &lt;places&gt;</c> (scale) or
    /// <c>term rounded &lt;Mode&gt; by &lt;increment&gt;</c> (nearest multiple).
    /// <paramref name="roundedToken"/> is the <c>rounded</c> token when the
    /// suffix is present, so the caller can refuse it beside <c>+</c> or <c>-</c>.
    /// </summary>
    private AstNode ParseMulDivRounded(out Token? roundedToken)
    {
        roundedToken = null;
        var start = Loc;
        var expr = ParseMulDiv();
        if (Kind != TokenKind.Rounded)
            return expr;

        var rounded = Advance();
        if (expr is BinaryExpr { Operator: "/", Right: LiteralExpr divisor } division && IsLiteralOne(divisor))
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

    /// <summary>
    /// Parses the increment after <c>by</c> in <c>rounded &lt;Mode&gt; by
    /// &lt;increment&gt;</c>: a positive numeric literal (the grid the result
    /// snaps to, e.g. <c>0.05</c> for the nearest nickel).
    /// </summary>
    private LiteralExpr ParseRoundingIncrement()
    {
        var loc = Loc;
        if (Kind is TokenKind.DecimalLiteral or TokenKind.IntegerLiteral)
        {
            var kind = Kind == TokenKind.DecimalLiteral ? LiteralKind.Decimal : LiteralKind.Integer;
            var tok = Advance();
            // The increment is the grid to round to; a non-positive grid is
            // meaningless and the runtime helper rejects it. The literal is
            // known at parse time (the lexer strips any sign), so fail here
            // rather than deferring to a runtime throw.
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
        var left = ParseUnaryOrPostfix();
        while (Kind is TokenKind.Star or TokenKind.Slash)
        {
            var op = Advance();
            var right = ParseUnaryOrPostfix();
            left = Spanned(new BinaryExpr(left, op.Value, right, left.Location));
        }
        return left;
    }

    // -------------------------------------------------------------------------
    // Unary and postfix
    // -------------------------------------------------------------------------

    private AstNode ParseUnaryOrPostfix()
    {
        if (Kind is TokenKind.Bang or TokenKind.Minus)
        {
            var loc = Loc;
            var op = Advance();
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
                return Spanned(new LiteralExpr(literal.Kind, "-" + literal.RawValue, loc));
            }
            return Spanned(new UnaryExpr(op.Value, operand, loc));
        }

        return ParsePostfixExpr();
    }

    private AstNode ParsePostfixExpr() => ParsePostfixSuffixes(ParseAtom());

    /// <summary>
    /// The postfix suffixes — <c>.member</c>, <c>[index]</c>, <c>(args)</c> —
    /// over <paramref name="expr"/>. The atom is a parameter because two
    /// productions admit different atoms and the same suffixes:
    /// <see cref="ParseAtom"/> and <see cref="ParsePrimaryAtom"/>.
    /// </summary>
    private AstNode ParsePostfixSuffixes(AstNode expr)
    {
        while (true)
        {
            if (Kind == TokenKind.Dot)
            {
                Advance();
                var member = ParseMemberName();
                expr = Spanned(new MemberAccessExpr(expr, member, expr.Location) { MemberSpan = SpanOf(Previous) });
            }
            else if (Kind == TokenKind.LBracket)
            {
                Advance();
                var index = ParseExpr();
                Expect(TokenKind.RBracket, "to close the index expression");
                expr = Spanned(new IndexExpr(expr, index, expr.Location));
            }
            else if (Kind == TokenKind.LParen)
            {
                Advance();
                var args = ParseCommaSep(ParseCallArg, TokenKind.RParen);
                Expect(TokenKind.RParen, "to close the argument list");
                expr = Spanned(new CallExpr(expr, args, expr.Location));
            }
            else
            {
                break;
            }
        }

        return expr;
    }

    /// <summary>
    /// Keyword tokens that may appear as intrinsic method names after a dot
    /// (<c>.map()</c>, <c>.some()</c>, <c>.exists()</c>, <c>.forall()</c>,
    /// <c>.in()</c>) — accepted only with a lowercase lexeme.
    /// <para>
    /// <c>in</c> joins the list for <c>at.in(zone)</c>, the projection from the
    /// timeline to a civil label (ADR-0029). No parser rule reads
    /// <see cref="TokenKind.In"/> anywhere else, so the lexeme is free in this
    /// position.
    /// </para>
    /// </summary>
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

    /// <summary>
    /// The keyword token kinds a member position accepts. Published so the LSP
    /// colours exactly these as members rather than as keywords, instead of
    /// carrying a second list that drifts from this one.
    /// </summary>
    public static readonly IReadOnlyCollection<TokenKind> KeywordMemberNames =
        new HashSet<TokenKind>
        {
            TokenKind.Map, TokenKind.Some, TokenKind.Exists, TokenKind.Forall, TokenKind.In,
        };

    // -------------------------------------------------------------------------
    // Call arguments and lambdas
    // -------------------------------------------------------------------------

    /// <summary>
    /// A call argument: lambda (<c>x =&gt; expr</c>) when the next two tokens are a
    /// name (or <c>_</c>) followed by <c>=&gt;</c>, otherwise a regular expression.
    /// </summary>
    private AstNode ParseCallArg()
    {
        if ((IsAnyName(Kind) || Kind == TokenKind.Underscore) && Peek().Kind == TokenKind.Arrow)
        {
            var loc = Loc;
            var param = Advance().Value;
            Advance(); // =>
            var body = ParseCallArg();
            return Spanned(new LambdaExpr(param, body, loc));
        }

        return ParseExpr();
    }

    // -------------------------------------------------------------------------
    // Atoms
    // -------------------------------------------------------------------------

    private AstNode ParseAtom()
    {
        var loc = Loc;
        switch (Kind)
        {
            case TokenKind.StringLiteral:
                return Spanned(new LiteralExpr(LiteralKind.String, Advance().Value, loc));
            case TokenKind.IntegerLiteral:
                return Spanned(new LiteralExpr(LiteralKind.Integer, Advance().Value, loc));
            case TokenKind.DecimalLiteral:
                return Spanned(new LiteralExpr(LiteralKind.Decimal, Advance().Value, loc));
            case TokenKind.HexLiteral:
                return Spanned(new LiteralExpr(LiteralKind.HexByte, Advance().Value, loc));
            case TokenKind.True:
                Advance();
                return Spanned(new LiteralExpr(LiteralKind.Boolean, "true", loc));
            case TokenKind.False:
                Advance();
                return Spanned(new LiteralExpr(LiteralKind.Boolean, "false", loc));

            case TokenKind.None:
                Advance();
                return ArmBinding(Spanned(new NoneExpr(loc)));

            // `Some s`, `Some =>`: the case without its payload, which
            // matches any value inside (#1241, D16).
            case TokenKind.Some when _armPatternDepth > 0 && Peek().Kind != TokenKind.LParen:
                Advance();
                return ArmBinding(Spanned(new SomeExpr(new IdentifierExpr("_", loc) { End = new SourceLocation(loc.Line, loc.Column + 4) }, loc) { NoPayload = true }));

            case TokenKind.Some:
                return ArmBinding(ParseSomeExpr());

            case TokenKind.Underscore:
                Advance();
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
                // A leading comparison operator is a comparison pattern
                // (`>= 5` ≡ `_ >= 5`) only in pattern positions; anywhere else
                // it is a missing left-hand operand (#483).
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

            // `{ Amount: 10 }`: a construction of the shape its slot states
            // (#1241, D14), or in an arm pattern a destructure of the
            // subject's own shape (D16). Not in an `is { … }` item, which
            // reads its own braces.
            case TokenKind.LBrace when (_patternContextDepth == 0 || _armPatternDepth > 0) && LooksLikeBareConstruction():
                return ParseBareConstruction();

            case TokenKind.LParen:
                Advance();
                {
                    var inner = ParseExpr();
                    Expect(TokenKind.RParen, "to close the parenthesized expression");
                    return inner;
                }

            case TokenKind.Identifier:
                return Spanned(new IdentifierExpr(Advance().Value, loc));

            case TokenKind.It:
                // The verify subject keyword (ADR-0012). The
                // postfix chain turns a following `(args)` into an application
                // `it(args)` = CallExpr(ItExpr, args).
                Advance();
                return Spanned(new ItExpr(loc));

            default:
                if (IsTypeNameStart(Kind))
                    return ArmBinding(ParseTypeIdentExpr());

                throw Error(
                    $"expected an expression, found {DescribeActual(Current)}",
                    Current,
                    help: ExpressionHelpFor(Current));
        }
    }

    /// <summary>Targeted help for tokens commonly misplaced in expression position.</summary>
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
        var loc = Loc;
        Advance(); // Some
        Expect(TokenKind.LParen, "after `Some` (option values are written `Some(value)`)");
        var value = ParseExpr();
        Expect(TokenKind.RParen, "to close `Some(...)`");
        return Spanned(new SomeExpr(value, loc));
    }

    /// <summary>
    /// In an arm pattern, a case followed by a lowercase name binds the value
    /// the case matches: <c>Gone a</c>, <c>Card c</c>, <c>Some s</c>
    /// (#1241, D16). A payload may follow the name, as the grammar
    /// <c>Case [name] [payload]</c> writes it: <c>Card c { Number: n }</c>.
    /// Anywhere else, or with no name after it, the case is returned as is.
    /// </summary>
    private AstNode ArmBinding(AstNode head)
    {
        if (_armPatternDepth == 0 || Kind != TokenKind.Identifier || !IsCaseHead(head))
            return head;
        var name = Advance();
        var binder = Spanned(new IdentifierExpr(name.Value, new SourceLocation(name.Line, name.Column)));
        var matched = head;
        if (head is IdentifierExpr or QualifiedIdentifierExpr or TypeCasePattern)
        {
            if (Kind == TokenKind.LParen)
            {
                Advance();
                var args = ParseCommaSep(ParseCallArg, TokenKind.RParen);
                Expect(TokenKind.RParen, "to close the case's payload");
                matched = new CallExpr(head, args, head.Location) { End = PrevEnd };
            }
            else if (LooksLikeConstructorBlock())
            {
                SkipNewlines();
                Advance(); // {
                SkipNewlines();
                var fields = ParseConstructFields(isMap: false, out var trailingComma, out var written);
                SkipNewlines();
                ExpectMemberListClose(TokenKind.RBrace, "to close the case's payload", "payload fields");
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
        return new BindingPattern(matched, binder, head.Location) { End = PrevEnd };
    }

    /// <summary>
    /// A lowercase name at the top of an arm or a table cell binds the whole
    /// value (#1241, D16). It is read as the wildcard case with that name, so
    /// a name at the top of a pattern is always a case and every binding at
    /// the top is a <see cref="BindingPattern"/>.
    /// </summary>
    private static AstNode TopBinding(AstNode pattern) =>
        pattern is IdentifierExpr { Name: not "_" } name && !char.IsUpper(name.Name[0])
            // The wildcard is written nowhere: it spans no text, so no table
            // keyed by place confuses it with the name.
            ? new BindingPattern(new IdentifierExpr("_", name.Location) { End = name.Location }, name, name.Location)
            {
                End = name.End,
            }
            : pattern;

    /// <summary>Whether <paramref name="head"/> is a case a name may follow:
    /// a PascalCase name, a qualified name, a type case, <c>Some</c>,
    /// <c>None</c>, or one of them with a payload.</summary>
    private static bool IsCaseHead(AstNode head) => head switch
    {
        IdentifierExpr id => id.Name.Length > 0 && char.IsUpper(id.Name[0]),
        QualifiedIdentifierExpr or TypeCasePattern or SomeExpr or NoneExpr => true,
        CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr } call => IsCaseHead(call.Target),
        ConstructExpr { Bare: false } => true,
        _ => false,
    };

    /// <summary>
    /// A leading-operator comparison pattern (<c>&gt;= 100.00</c>,
    /// <c>&gt; limits.Heavy</c>), read as <c>_ &lt;op&gt; &lt;operand&gt;</c>.
    /// The operand consumes its own postfix suffixes, which the caller's loop
    /// would otherwise read as suffixes of the COMPARISON. The atom stays
    /// <see cref="ParsePrimaryAtom"/>, so the heads the operand admits are the
    /// narrower set. <c>ComparisonPatternOperandTests</c> holds both halves.
    /// </summary>
    private BinaryExpr ParseComparisonPattern()
    {
        var loc = Loc;
        var op = Advance();
        // The operand is a value, not a pattern: the D16 arm forms do not
        // apply inside it.
        var armDepth = _armPatternDepth;
        _armPatternDepth = 0;
        try
        {
            var value = ParsePostfixSuffixes(ParsePrimaryAtom());
            return Spanned(new BinaryExpr(new IdentifierExpr("_", loc), op.Value, value, loc));
        }
        finally
        {
            _armPatternDepth = armDepth;
        }
    }

    /// <summary>
    /// A primary atom (no compound expressions): the head of a comparison
    /// pattern's operand (<c>&gt;= 100.00</c>), and a map entry's key.
    /// </summary>
    private AstNode ParsePrimaryAtom()
    {
        var loc = Loc;
        switch (Kind)
        {
            case TokenKind.StringLiteral:
                return Spanned(new LiteralExpr(LiteralKind.String, Advance().Value, loc));
            case TokenKind.DecimalLiteral:
                return Spanned(new LiteralExpr(LiteralKind.Decimal, Advance().Value, loc));
            case TokenKind.IntegerLiteral:
                return Spanned(new LiteralExpr(LiteralKind.Integer, Advance().Value, loc));
            case TokenKind.HexLiteral:
                return Spanned(new LiteralExpr(LiteralKind.HexByte, Advance().Value, loc));
            case TokenKind.True:
                Advance();
                return Spanned(new LiteralExpr(LiteralKind.Boolean, "true", loc));
            case TokenKind.False:
                Advance();
                return Spanned(new LiteralExpr(LiteralKind.Boolean, "false", loc));
            case TokenKind.LParen:
                Advance();
                {
                    var inner = ParseExpr();
                    Expect(TokenKind.RParen, "to close the parenthesized expression");
                    return inner;
                }
            case TokenKind.Identifier:
                return Spanned(new IdentifierExpr(Advance().Value, loc));
            case TokenKind.It:
                // The subject keyword is a value as it is in an expression; the
                // pattern typer refuses it as no constant (TRULIC2158).
                Advance();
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
        var loc = Loc;
        Advance(); // [
        var elements = ParseCommaSep(ParseExpr, TokenKind.RBracket);
        Expect(TokenKind.RBracket, "to close the list literal");
        return Spanned(new ListExpr(elements, loc));
    }

    // -------------------------------------------------------------------------
    // Type-identifier expressions: qualified names, constructors, calls
    // -------------------------------------------------------------------------

    /// <summary>
    /// Parses an expression starting with a type name: a (possibly dotted)
    /// qualified identifier, optionally with generic arguments, optionally
    /// followed by a constructor block <c>{ Field: value }</c> or a call
    /// <c>(args)</c>.
    /// </summary>
    private AstNode ParseTypeIdentExpr()
    {
        // Callers dispatch on IsTypeNameStart, so the leading token is always
        // a valid type name.
        var loc = Loc;
        var firstName = Advance();
        var parts = new List<string> { firstName.Value };
        var spans = new List<NameSpan> { SpanOf(firstName) };

        // Dotted segments — only consume the dot when a plain name follows, so
        // intrinsic member calls (`.map(...)`) are left for the postfix chain.
        while (Kind == TokenKind.Dot && IsAnyName(Peek().Kind))
        {
            Advance();
            var part = Advance();
            parts.Add(part.Value);
            spans.Add(SpanOf(part));
        }

        // End of the (dotted) name itself, before any generic args — the tight
        // span for the identifier/qualified-name node used as a value or call target.
        var nameEnd = PrevEnd;

        // Generic arguments are ambiguous with less-than; resolved speculatively.
        // In expression position generic arguments are only meaningful in front
        // of a constructor block (`Type<Arg> { ... }`). Without a following `{`
        // the `<` is a comparison operator, so commit the speculation only when
        // a constructor block follows — otherwise rewind and let the comparison
        // parser handle `<` (mirrors C# spec §6.2.5). This keeps shapes like
        // `A < B, C > x` and `Max2(Total < Cap, Reserve > D)` parsing as
        // comparisons instead of being misread as generics (#512).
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

        // A type case with type arguments in an arm pattern:
        // `List<Money> xs =>` (#1241, D8b).
        if (typeArgs.Count > 0 && LooksLikeTypeCaseEnd())
            return new TypeCasePattern(
                new TypeRef(string.Join(".", parts), typeArgs, loc) { End = PrevEnd }, loc) { End = PrevEnd };

        // A variant of a generic union with its type arguments written on the
        // union: `Box<Integer>.Empty`, `Box<Integer>.Full(1)` (#1241, D2).
        if (typeArgs.Count > 0 && LooksLikeVariantAfterTypeArguments())
        {
            Advance(); // .
            var variantName = Advance();
            parts.Add(variantName.Value);
            spans.Add(SpanOf(variantName));
            var variantEnd = PrevEnd;
            var variant = new QualifiedIdentifierExpr(parts, loc)
            {
                HeadTypeArguments = typeArgs, End = variantEnd, PartSpans = spans,
            };
            if (Kind != TokenKind.LParen)
                return variant;
            Advance();
            var variantArgs = ParseCommaSep(ParseCallArg, TokenKind.RParen);
            Expect(TokenKind.RParen, "to close the argument list");
            return Spanned(new CallExpr(variant, variantArgs, loc));
        }

        // The type reference ends here — at the last name part or the closing `>`
        // of the generic args — before any constructor/call suffix. Capture it so
        // the TypeRef carries its own tight span rather than the constructor's.
        var typeEnd = PrevEnd;

        // Constructor suffix: [newlines] { [newlines] Field: value, ... }. When
        // generic args were committed above, a constructor block is guaranteed to
        // follow (the speculation required it), so this also handles the
        // generic-constructor case `Type<Arg> { ... }`.
        var isMapLiteral = isMapConstructor && typeArgs.Count > 0;
        if (LooksLikeConstructorBlock(isMapLiteral))
        {
            SkipNewlines();
            Advance(); // {
            SkipNewlines();
            var fields = ParseConstructFields(
                isMapLiteral, out var trailingComma, out var written);
            SkipNewlines();
            ExpectMemberListClose(TokenKind.RBrace, "to close the constructor", "constructor fields");
            return Spanned(new ConstructExpr(
                new TypeRef(string.Join(".", parts), typeArgs, loc) { End = typeEnd },
                fields,
                loc)
            { TrailingComma = trailingComma, WrittenAssignments = written });
        }

        // Call suffix: QualifiedName(args)
        if (Kind == TokenKind.LParen)
        {
            Advance();
            var args = ParseCommaSep(ParseCallArg, TokenKind.RParen);
            Expect(TokenKind.RParen, "to close the argument list");
            // The callee spans just the name (ending before `(` / any generic args),
            // not the whole call that `Spanned` would give it.
            var callee = MakeQualifiedOrIdent(parts, spans, loc) with { End = nameEnd };
            return Spanned(new CallExpr(callee, args, loc));
        }

        return MakeQualifiedOrIdent(parts, spans, loc) with { End = nameEnd };
    }

    /// <summary>Whether the <c>{</c> at the cursor opens a construction that
    /// names no type: a dotted field path ending in <c>:</c> follows it. No
    /// block statement starts that way.</summary>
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
        var loc = Loc;
        Advance(); // {
        SkipNewlines();
        var fields = ParseConstructFields(isMap: false, out var trailingComma, out var written);
        SkipNewlines();
        ExpectMemberListClose(TokenKind.RBrace, "to close the constructor", "constructor fields");
        return Spanned(new ConstructExpr(new TypeRef("", [], loc) { End = new SourceLocation(loc.Line, loc.Column + 1) }, fields, loc)
        {
            TrailingComma = trailingComma,
            Bare = true,
            WrittenAssignments = written,
        });
    }

    private List<FieldAssignment> ParseConstructFields(
        bool isMap, out bool trailingComma, out List<FieldAssignment>? written)
    {
        var fields = ParseCommaSepTrailing(
            () => isMap
                ? ParseMapEntry()
                : ParseFieldAssignmentInternal(allowMapEntry: true),
            TokenKind.RBrace, out trailingComma);

        // A block is a map literal or a constructor, never both. Mixing them
        // has no meaning — a map has no field named `B`, and a shape has no
        // key `"a"` — and left to reach codegen the mix crashed the compiler
        // outright, because the emitter took the map path from the FIRST entry
        // and then read a null key off a named field. Rejected here, where the
        // shape of the block is still visible, rather than by a diagnostic that
        // would have to re-derive it.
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

        // A record pattern reads the field at the end of a path through the
        // destructures it abbreviates, so every reader of a pattern reads one
        // form. An `is { … }` item's value is a construction, where a path is
        // no field (TRULIC2010).
        written = null;
        if (_armPatternDepth > 0 && _patternContextDepth > 0 && fields.Exists(field => field.Path.Count > 1))
        {
            written = fields;
            return ThroughPaths(fields);
        }
        return fields;
    }

    /// <summary>
    /// The fields of a record pattern with each path read as the destructure
    /// it abbreviates: <c>In.A: 3, In.B: 2</c> is <c>In: { A: 3, B: 2 }</c>.
    /// Paths that share a head share one destructure; a field written whole
    /// beside them stays a field of its own.
    /// </summary>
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
            // Paths that share a head may stand apart, with other fields
            // between them, so the destructure they share spans no source:
            // a position lookup passes through it to the tails.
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
        var loc = Loc;
        var key = ParseExpr();
        Expect(TokenKind.Colon, "between the map key and its value");
        var value = ParseExpr();
        return Spanned(new FieldAssignment([], value, loc) { Key = key });
    }

    /// <summary>
    /// Closes a comma-separated braced member list. When another member plainly
    /// follows without a separator (a name where the closing brace was
    /// expected), reports the missing comma instead of the bare
    /// <c>expected `}`</c> — these blocks require commas, unlike newline-separated
    /// shape bodies (#483).
    /// </summary>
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

    /// <summary>Whether, in an arm pattern, what follows the closing
    /// <c>&gt;</c> of type arguments ends a type case: a binding name, the
    /// arm's arrow or guard, or the end of a table cell.</summary>
    private bool LooksLikeTypeCaseEnd() =>
        _armPatternDepth > 0
        && Kind is TokenKind.Identifier or TokenKind.Arrow or TokenKind.When or TokenKind.Comma or TokenKind.RParen;

    /// <summary>Whether a <c>.</c> and a name follow the closing <c>&gt;</c>
    /// of type arguments: the variant of a generic union.</summary>
    private bool LooksLikeVariantAfterTypeArguments() => Kind == TokenKind.Dot && IsAnyName(Peek().Kind);

    /// <summary>
    /// Lookahead deciding whether a <c>{</c> (possibly after newlines) opens a
    /// constructor block: the brace must be followed by <c>}</c> (empty
    /// constructor) or a dotted field path ending in <c>:</c>.
    /// </summary>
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

        // Map entry: <literal> : — the map-literal spelling (#729). A literal
        // cannot start a block statement, so committing here costs no other
        // parse. Only a literal key is recognised: an arbitrary expression key
        // would need unbounded lookahead to tell `{ a: 1 }` (a field) from
        // `{ a: 1 }` (a key named `a`), and the field reading is the older one.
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

    /// <summary>The literal kinds a map key may be written as. Deliberately
    /// narrow: a key is a value, and these are the values a literal spells.</summary>
    private static bool IsMapEntryKey(TokenKind kind) =>
        kind is TokenKind.StringLiteral or TokenKind.IntegerLiteral
            or TokenKind.DecimalLiteral or TokenKind.HexLiteral;

    private Token TokenAt(int index) =>
        index < _tokens.Count ? _tokens[index] : _tokens[_tokens.Count - 1];

    private static AstNode MakeQualifiedOrIdent(List<string> parts, List<NameSpan> spans, SourceLocation loc) =>
        parts.Count == 1
            ? new IdentifierExpr(parts[0], loc)
            : new QualifiedIdentifierExpr(parts, loc) { PartSpans = spans };

    /// <summary>Where <paramref name="token"/> is written, from its own span:
    /// a name's value is NFC, so its length is not its width.</summary>
    private static NameSpan SpanOf(Token token) =>
        new(new SourceLocation(token.Line, token.Column), new SourceLocation(token.EndLine, token.EndColumn));

    /// <summary>Speculative production for generic args in expression position.</summary>
    private List<TypeRef> ParseGenericArgList()
    {
        Expect(TokenKind.LessThan, "to open the generic argument list");
        var args = ParseCommaSep(ParseTypeRefInternal, TokenKind.GreaterThan);
        Expect(TokenKind.GreaterThan, "to close the generic argument list");
        return args;
    }

    // -------------------------------------------------------------------------
    // If expression: if (cond) { expr } else { expr }
    // -------------------------------------------------------------------------

    private IfExpr ParseIfExpr()
    {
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

    // -------------------------------------------------------------------------
    // Match expression
    // -------------------------------------------------------------------------

    private MatchExpr ParseMatchExpr()
    {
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
        var loc = Loc;
        var pattern = TopBinding(InArmPattern(ParseExpr));

        AstNode? guard = null;
        if (Kind == TokenKind.When)
        {
            Advance();
            guard = ParseExpr();
        }

        Expect(TokenKind.Arrow, "between the match pattern and its result",
            help: "match arms are written `pattern => result`");

        var body = ParseMatchArmBody();
        return Spanned(new MatchArm(pattern, guard, body, loc));
    }

    /// <summary>
    /// A match arm body: a block, or a statement (let/return/reject/emit/if),
    /// or a plain expression wrapped as an expression statement.
    /// </summary>
    private AstNode ParseMatchArmBody()
    {
        if (Kind == TokenKind.LBrace && !LooksLikeBareConstruction())
            return ParseBlockInternal();

        return ParseStandaloneStatement();
    }

    // -------------------------------------------------------------------------
    // Table expression
    // -------------------------------------------------------------------------

    private TableExpr ParseTableExpr()
    {
        var loc = Loc;
        Advance(); // table
        Expect(TokenKind.LParen, "after `table` to list its input columns",
            help: "decision tables name their inputs: `table (input1, input2) { ... }`");

        var inputs = new List<AstNode>();
        if (Kind == TokenKind.Identifier)
        {
            // Each input's span is the identifier token itself, not `loc` (which
            // points at the `table` keyword); `Spanned` then fixes the end.
            var first = Advance();
            inputs.Add(Spanned(new IdentifierExpr(first.Value, new SourceLocation(first.Line, first.Column))));
            while (Kind == TokenKind.Comma)
            {
                Advance();
                var name = Expect(TokenKind.Identifier, "for the table input column");
                inputs.Add(Spanned(new IdentifierExpr(name.Value, new SourceLocation(name.Line, name.Column))));
            }
        }
        Expect(TokenKind.RParen, "to close the table input list");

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

    private TableRow ParseTableRow()
    {
        SkipNewlines();
        var loc = Loc;
        Expect(TokenKind.LParen, "to open the table row patterns");
        var patterns = InArmPattern(() => ParseCommaSep(() => TopBinding(ParseExpr()), TokenKind.RParen));
        Expect(TokenKind.RParen, "to close the table row patterns");
        Expect(TokenKind.Arrow, "between the table row patterns and its result",
            help: "table rows are written `(pattern, ...) => result`");
        var result = ParseExpr();
        return Spanned(new TableRow(patterns, result, loc));
    }

    // -------------------------------------------------------------------------
    // Field assignments
    // -------------------------------------------------------------------------

    /// <summary>Parses <c>Path.To.Field: expr</c>.</summary>
    internal FieldAssignment ParseFieldAssignmentInternal() =>
        ParseFieldAssignmentInternal(allowMapEntry: false);

    /// <param name="allowMapEntry">
    /// Whether a literal-keyed entry is legal here. True only inside a
    /// constructor block, which is where a map literal is written. A `with`
    /// block updates NAMED fields, so a literal there stays the error it was
    /// (<c>WithBlock_FieldNameNotAName_Fails</c>).
    /// </param>
    private FieldAssignment ParseFieldAssignmentInternal(bool allowMapEntry)
    {
        var loc = Loc;

        // Map entry: <literal> : <expr>. The key is parsed as a primary rather
        // than a full expression, so a `:` cannot be swallowed by an operator
        // and the entry boundary stays where the reader sees it (#729).
        if (allowMapEntry && IsMapEntryKey(Kind))
        {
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

    /// <summary>
    /// Parses a with-block entry: either an indexed field assignment
    /// (<c>Items[0].Qty: expr</c>) or a regular field assignment.
    /// </summary>
    private AstNode ParseFieldAssignmentOrIndexed()
    {
        // Indexed form: the first segment must carry an index.
        if (IsAnyName(Kind) && Peek().Kind == TokenKind.LBracket)
            return ParseIndexedFieldAssignment();

        return ParseFieldAssignmentInternal();
    }

    private IndexedFieldAssignment ParseIndexedFieldAssignment()
    {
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
        // The dispatch in ParseFieldAssignmentOrIndexed guarantees the first
        // segment's name and `[`; later segments dispatch on the dot.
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

    /// <param name="spans">Where each name is written.</param>
    private List<string> ParseDottedNamePath(out List<NameSpan> spans)
    {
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

    // -------------------------------------------------------------------------
    // Comma-separated lists
    // -------------------------------------------------------------------------

    /// <summary>
    /// Parses a comma-separated list (zero or more items) up to the closing
    /// token. Commas may have newlines around them. No trailing comma.
    /// </summary>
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

    /// <summary>
    /// Parses a comma-separated list (zero or more items) allowing a trailing
    /// comma before the closing token.
    /// </summary>
    private List<T> ParseCommaSepTrailing<T>(Func<T> parseItem, TokenKind closing) =>
        ParseCommaSepTrailing(parseItem, closing, out _);

    /// <summary>
    /// As <see cref="ParseCommaSepTrailing{T}(Func{T}, TokenKind)"/>, additionally
    /// reporting whether a trailing comma preceded the closing token. The
    /// formatter consumes this as its multi-line escape hatch (#216).
    /// </summary>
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

    /// <summary>
    /// Consumes a list separator comma, with optional newlines on either side.
    /// Restores the position (leaving newlines unconsumed) when no comma follows.
    /// </summary>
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
            var saved = _pos;
            SkipNewlines();
            if (Kind == TokenKind.Comma)
            {
                Advance();
                SkipNewlines();
                return true;
            }
            _pos = saved;
        }

        return false;
    }
}
