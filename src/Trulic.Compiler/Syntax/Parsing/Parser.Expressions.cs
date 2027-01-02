using System.Text;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax.Parsing;

public sealed partial class Parser
{
    private enum NumericLiteralSign : byte
    {
        None = 0,
        Unsigned = 1,
        Signed = 2,
    }

    /// <summary>Lightweight stack-only summary of a parsed expression or pattern, carrying only the
    /// facts the parser inspects for grammar disambiguation and authoring diagnostics.</summary>
    private readonly record struct ExprInfo(
        NumericLiteralSign NumericSign,
        bool IsLiteralOne,
        SourceLocation? LiteralOneLoc,
        bool IsDivisionByOne,
        int DivLeftStart,
        int DivLeftEnd,
        bool IsLeafBinderOrWildcard,
        string? BindingStateName, bool IsSubject = false)
    {
        public static ExprInfo UnsignedNumeric =>
            new(NumericLiteralSign.Unsigned, false, null, false, 0, 0, false, null);

        public static ExprInfo SignedNumeric =>
            new(NumericLiteralSign.Signed, false, null, false, 0, 0, false, null);

        public static ExprInfo UnsignedNumericLiteral(SourceLocation loc, bool isOne) =>
            new(NumericLiteralSign.Unsigned, isOne, isOne ? loc : null, false, 0, 0, false, null);

        public static ExprInfo ForDivisionByOne(int leftStart, int leftEnd, SourceLocation? divisorLoc) =>
            new(NumericLiteralSign.None, false, divisorLoc, true, leftStart, leftEnd, false, null);

        public static ExprInfo LeafBinder =>
            new(NumericLiteralSign.None, false, null, false, 0, 0, true, null);

        public static ExprInfo ForBindingState(string stateName) =>
            new(NumericLiteralSign.None, false, null, false, 0, 0, false, stateName);
    }

    private readonly record struct FieldAssignmentInfo(
        bool IsMapEntry,
        int PathStart,
        int PathEnd,
        bool IsSimpleBinder);

    internal void ParseExprFragment() => _ = ParseExpr();

    internal void ParseFieldAssignmentFragment() => _ = ParseFieldAssignmentInternal();

    private ExprInfo ParseExpr() => ParseTernary(allowWith: true);

    private ExprInfo ParseTernary(bool allowWith)
    {
        var condStart = _pos;
        var start = Checkpoint();
        var expr = ParseWith(allowWith, out var condRounded);
        var condEnd = _pos;

        return _armPatternDepth > 0 || !TryAdvancePastNewlineTo(TokenKind.Question)
            ? expr
            : ParseBranches(allowWith, start, condStart, condEnd, condRounded);
    }

    // Its own method, so a nested operand without a `?` takes little stack (ADR-0104).
    private ExprInfo ParseBranches(bool allowWith, int start, int condStart, int condEnd, Token? condRounded)
    {
        OpenAt(start, SyntaxKind.TernaryExpression);
        var question = Advance(); // ?
        if (Kind == TokenKind.Question)
        {
            throw Error(
                "`??` is not an operator in Trulic",
                question,
                label: "unsupported `??` operator",
                help: "Trulic models optional values with `Option<T>`; handle `Some(v)` and `None` with `match`");
        }
        if (Kind == TokenKind.Dot)
        {
            throw Error(
                "`?.` is not an operator in Trulic",
                question,
                label: "unsupported `?.` operator",
                help: "Trulic models optional values with `Option<T>`; unwrap with `match` instead of optional chaining");
        }
        if (condRounded is { } cr)
        {
            throw AmbiguousRoundedOperand(cr, question,
                $"write `({SourceSlice(condStart, condEnd)}) ? … : …`");
        }

        SkipNewlines();
        var thenStart = _pos;
        _ = ParseWith(allowWith, out var thenRounded);
        var thenEnd = _pos;
        if (TryAdvancePastNewlineTo(TokenKind.Question))
            throw UnparenthesizedNestedTernary(Current);
        if (thenRounded is { } tr)
        {
            throw AmbiguousRoundedOperand(tr, question,
                $"write `… ? ({SourceSlice(thenStart, thenEnd)}) : …`");
        }

        if (!TryAdvancePastNewlineTo(TokenKind.Colon) && Kind == TokenKind.Newline && PeekNonNewline().Kind == TokenKind.Colon)
        {
            SkipNewlines();
            throw ItemCannotStartHere();
        }
        var colon = Expect(TokenKind.Colon, "between the true and false branches of the `? :` conditional",
            help: "conditionals are written `condition ? whenTrue : whenFalse`");

        SkipNewlines();
        var elseStart = _pos;
        _ = ParseWith(allowWith, out var elseRounded);
        var elseEnd = _pos;
        if (TryAdvancePastNewlineTo(TokenKind.Question))
            throw UnparenthesizedNestedTernary(Current);
        if (elseRounded is { } er)
        {
            var condSlice = SourceSlice(condStart, condEnd);
            var thenSlice = SourceSlice(thenStart, thenEnd);
            var elseSlice = SourceSlice(elseStart, elseEnd);
            var roundedIdx = FindTokenIndex(elseStart, elseEnd, er);
            var help = roundedIdx > elseStart
                ? $"parenthesize to say which you mean: `({condSlice} ? {thenSlice} : {SourceSlice(elseStart, roundedIdx)}) {SourceSlice(roundedIdx, elseEnd)}` rounds the selected value; `{condSlice} ? {thenSlice} : ({elseSlice})` rounds only the false branch"
                : $"write `{condSlice} ? {thenSlice} : ({elseSlice})`";
            throw AmbiguousRoundedOperand(er, colon, help);
        }

        CloseNode();
        return default;
    }

    private ParseFailureException UnparenthesizedNestedTernary(Token at) =>
        Error(
            "nested `? :` conditionals must be parenthesized",
            at,
            label: "parenthesize the nested `? :` conditional, or use `match`",
            help: "write `a ? (b ? c : d) : e`, `a ? b : (c ? d : e)`, or replace multi-way conditionals with `match` or `if` / `else if`");

    private bool TryAdvanceToWithContinuation()
    {
        if (IsContextual("with"))
            return true;
        if (AllowLeadingNewlineInExpr && Kind == TokenKind.Newline)
        {
            var withPos = NextNonNewlineIndex(_pos);
            var tok = TokenAt(withPos);
            if (tok.Kind == TokenKind.Identifier && tok.Value == "with"
                && NextNonNewlineToken(withPos + 1).Kind == TokenKind.LBrace)
            {
                SkipNewlines();
                return true;
            }
        }
        return false;
    }

    private bool TryAdvanceToRoundedContinuation()
    {
        if (IsContextual("rounded"))
            return true;
        if (AllowLeadingNewlineInExpr && Kind == TokenKind.Newline)
        {
            var rPos = NextNonNewlineIndex(_pos);
            var tok = TokenAt(rPos);
            if (tok.Kind == TokenKind.Identifier && tok.Value == "rounded")
            {
                var mode = NextNonNewlineToken(rPos + 1);
                if (mode.Kind == TokenKind.TypeIdentifier && Token.RoundingModes.ContainsKey(mode.Value))
                {
                    SkipNewlines();
                    return true;
                }
            }
        }
        return false;
    }

    private ExprInfo ParseWith(bool allowWith, out Token? roundedToken)
    {
        var start = Checkpoint();
        var expr = ParseLogicalOr(out roundedToken);

        // with-suffix: expr with { Field: value, ... }
        if (allowWith && _armPatternDepth == 0 && TryAdvanceToWithContinuation())
        {
            OpenAt(start, SyntaxKind.WithExpression);
            AdvanceContextual(TokenKind.With);
            SkipNewlines();
            ParseWithBlock();
            CloseNode();
            roundedToken = null;
            return default;
        }

        return expr;
    }

    private void ParseWithBlock()
    {
        using (Newlines(NewlineMode.Separator))
        {
            using var node = Node(SyntaxKind.WithUpdateList);
            Expect(TokenKind.LBrace, "to open the `with` update block");
            SkipNewlines();
            _ = ParseMemberSepTrailing(ParseFieldAssignmentOrIndexed, TokenKind.RBrace);
            SkipNewlines();
            ExpectMemberListClose(TokenKind.RBrace, "to close the `with` update block", "`with` fields");
        }
    }

    private ExprInfo ParseLogicalOr() => ParseLogicalOr(out _);

    private ExprInfo ParseLogicalOr(out Token? roundedToken)
    {
        var start = Checkpoint();
        var left = ParseLogicalAnd(out roundedToken);
        while (TryAdvancePastNewlineTo(TokenKind.OrOr))
        {
            RefuseLogicalPattern();
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            Advance();
            SkipNewlines();
            _ = ParseLogicalAnd(out _);
            CloseNode();
            left = default;
            roundedToken = null;
        }
        RefuseAndOrWords();
        return left;
    }

    private void RefuseLogicalPattern()
    {
        // A state or a binding has its own message.
        if (_armPatternDepth == 0 || _bindingPatternRole is not null)
            return;
        throw Error(
            Kind == TokenKind.Bang ? "a pattern has no `!`" : $"a pattern tests one thing, and `{Current.Value}` joins two",
            Current,
            help: (Kind == TokenKind.Bang, Current.Value is "&&" or "and", _inTableRowPattern) switch
            {
                (true, _, false) => "write the value that matches, or use a guard: `_ when !done => …`",
                (true, _, true) => "write the value that matches, or name the test before the `match`: `let open = !done`",
                (_, true, false) => "test the rest in a guard: `_ when n > 5 && n < 10 => …`",
                (_, true, true) => "name the test before the `match`, `let within = n > 5 && n < 10`, and match `within` with `true`",
                (_, _, false) => "write one arm for each pattern, or use a guard: `_ when n < 5 || n > 10 => …`",
                (_, _, true) => "write one arm for each pattern, or name the test before the `match`: `let outside = n < 5 || n > 10`",
            });
    }

    private void RefuseAndOrWords()
    {
        if (Kind == TokenKind.Identifier && Current.Value is "and" or "or")
            RefuseLogicalPattern();
        if (_armPatternDepth == 0 && Kind == TokenKind.Identifier && Current.Value is "and" or "or"
            && !(TreeDepth == _stepExpressionDepth && IsContextual("and") && Peek(1).Kind == TokenKind.TypeIdentifier && Peek(2).Kind == TokenKind.LParen))
        {
            var op = Current.Value == "and" ? "&&" : "||";
            throw Error($"Use `{op}` in place of `{Current.Value}`.", Current);
        }
    }

    private ExprInfo ParseLogicalAnd(out Token? roundedToken)
    {
        var start = Checkpoint();
        var left = ParseEquality(out roundedToken);
        while (TryAdvancePastNewlineTo(TokenKind.AndAnd))
        {
            RefuseLogicalPattern();
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            Advance();
            SkipNewlines();
            _ = ParseEquality(out _);
            CloseNode();
            left = default;
            roundedToken = null;
        }
        return left;
    }

    private ExprInfo ParseEquality(out Token? roundedToken)
    {
        var start = Checkpoint();
        var left = ParseComparison(out roundedToken);
        while (TryAdvancePastNewlineTo(TokenKind.EqualEqual, TokenKind.NotEqual))
        {
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            Advance();
            SkipNewlines();
            _ = ParseComparison(out _);
            CloseNode();
            left = default;
            roundedToken = null;
        }
        return left;
    }

    private ExprInfo ParseComparison(out Token? roundedToken)
    {
        var start = Checkpoint();
        var left = ParseAddSub(out roundedToken);
        while (TryAdvancePastNewlineToComparison())
        {
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            Advance();
            SkipNewlines();
            _ = ParseAddSub(out _);
            CloseNode();
            left = default;
            roundedToken = null;
        }
        return left;
    }

    private ExprInfo ParseAddSub() => ParseAddSub(out _);

    private ExprInfo ParseAddSub(out Token? roundedToken)
    {
        var leftStart = _pos;
        var start = Checkpoint();
        var left = ParseMulDivRounded(out var leftRounded);
        roundedToken = leftRounded;
        while (true)
        {
            var leftEnd = _pos;
            if (!TryAdvancePastNewlineTo(TokenKind.Plus, TokenKind.Minus))
                break;
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            var op = Advance();
            if (leftRounded is { } lr)
            {
                throw AmbiguousRoundedOperand(lr, op,
                    $"write `({SourceSlice(leftStart, leftEnd)}) {op.Value} …`");
            }
            SkipNewlines();
            var rightStart = _pos;
            _ = ParseMulDivRounded(out var rightRounded);
            var rightEnd = _pos;
            if (rightRounded is { } rr)
                throw AmbiguousRoundedTerm(rr, op, SourceSlice(leftStart, leftEnd), rightStart, rightEnd);
            CloseNode();
            left = default;
            leftRounded = null;
            roundedToken = null;
        }
        return left;
    }

    private string SourceSlice(int startPos, int endPos)
    {
        while (startPos < endPos && _tokens[startPos].Kind == TokenKind.Newline)
            startPos++;
        while (endPos > startPos && _tokens[endPos - 1].Kind == TokenKind.Newline)
            endPos--;
        if (startPos >= endPos)
            return string.Empty;
        var first = _tokens[startPos];
        var last = _tokens[endPos - 1];
        if (first.Start >= 0 && last.End >= first.Start && last.End <= _source.Length)
            return _source.Substring(first.Start, last.End - first.Start).Trim();
        return SpellExprSlice(startPos, endPos);
    }

    private int FindTokenIndex(int startPos, int endPos, Token target)
    {
        for (var i = endPos - 1; i >= startPos; i--)
        {
            if (_tokens[i].Start == target.Start && _tokens[i].End == target.End)
                return i;
        }
        return -1;
    }

    private ParseFailureException AmbiguousRoundedOperand(Token rounded, Token op, string help) =>
        Error(
            $"a `rounded` term cannot be an operand of `{op.Value}`; parenthesise the part you round",
            rounded,
            help: help,
            code: DiagnosticCodes.AmbiguousRoundedOperand);

    private ParseFailureException AmbiguousRoundedTerm(Token rounded, Token op, string head, int rightStart, int rightEnd)
    {
        var whole = op.Value == "+" ? "sum" : "difference";
        var roundedIdx = FindTokenIndex(rightStart, rightEnd, rounded);
        var wholeRight = SourceSlice(rightStart, rightEnd);
        var (operand, suffix) = roundedIdx > rightStart
            ? (SourceSlice(rightStart, roundedIdx), SourceSlice(roundedIdx, rightEnd))
            : (wholeRight, string.Empty);
        return AmbiguousRoundedOperand(rounded, op,
            $"write `({head} {op.Value} {operand}) {suffix}` "
            + $"to round the {whole}, or `{head} {op.Value} ({wholeRight})` "
            + "to round one term");
    }

    private ExprInfo ParseMulDivRounded(out Token? roundedToken)
    {
        roundedToken = null;
        var checkpoint = Checkpoint();
        var expr = ParseMulDiv();
        if (_armPatternDepth > 0 || !TryAdvanceToRoundedContinuation())
            return expr;

        roundedToken = ParseRounding(checkpoint, expr);
        return default;
    }

    private Token ParseRounding(int checkpoint, ExprInfo expr)
    {
        OpenAt(checkpoint, SyntaxKind.RoundedExpression);
        var rounded = AdvanceContextual(TokenKind.Rounded);
        if (_authoringRules && expr.IsDivisionByOne)
        {
            throw Error(
                "dividing by 1 changes nothing; round the value directly",
                rounded,
                help: $"write `{SpellExprSlice(expr.DivLeftStart, expr.DivLeftEnd)} rounded …`",
                code: DiagnosticCodes.RoundedDivisionByOne,
                location: expr.LiteralOneLoc);
        }

        SkipNewlines();
        ParseRoundingMode();

        if (AllowLeadingNewlineInExpr && Kind == TokenKind.Newline
            && PeekNonNewline() is { Kind: TokenKind.Identifier, Value: "to" or "by" })
            SkipNewlines();

        if (IsContextual("by"))
        {
            AdvanceContextual(TokenKind.By);
            SkipNewlines();
            ParseRoundingIncrement();
        }
        else
        {
            ExpectContextual("to", TokenKind.To, "after the rounding mode (`rounded <Mode> to <places>` or `rounded <Mode> by <increment>`)");
            SkipNewlines();
            var places = Expect(TokenKind.IntegerLiteral, "for the number of decimal places");

            // The exponent uses the host index width; allocation remains an operational limit.
            if (!int.TryParse(places.Value, out _))
            {
                throw Error(
                    $"the number of decimal places must be between 0 and 2147483647, found `{places.Value}`",
                    places,
                    help: "use a nonnegative Integer exponent, e.g. `rounded HalfUp to 2`");
            }
        }

        CloseNode();
        return rounded;
    }

    private static bool IsLiteralOneValue(string rawValue)
    {
        var i = 0;
        var len = rawValue.Length;
        while (i < len && rawValue[i] == '0')
            i++;
        if (i == len || rawValue[i] != '1')
            return false;
        i++;
        if (i == len)
            return true;
        if (rawValue[i] != '.')
            return false;
        i++;
        while (i < len)
        {
            if (rawValue[i] != '0')
                return false;
            i++;
        }
        return true;
    }

    private void ParseRoundingMode()
    {
        if (Kind == TokenKind.TypeIdentifier && Token.RoundingModes.TryGetValue(Current.Value, out var modeKind))
        {
            AdvanceContextual(modeKind);
            return;
        }

        throw Error(
            $"expected a rounding mode after `rounded`, found {DescribeActual(Current)}",
            Current,
            help: "valid modes are Ceiling, Floor, HalfUp, HalfDown, HalfEven, Truncate, and Away");
    }

    private void ParseRoundingIncrement()
    {
        if (Kind is TokenKind.DecimalLiteral or TokenKind.IntegerLiteral)
        {
            var tok = AdvanceAs(SyntaxKind.LiteralExpression);
            if (Trulic.Runtime.Rational.ParseExact(tok.Value).Numerator.Sign <= 0)
            {
                throw Error(
                    $"the rounding increment must be positive, found `{tok.Value}`",
                    tok,
                    help: "the increment is the grid to round to, e.g. `rounded HalfUp by 0.05`");
            }
            return;
        }

        throw Error(
            $"expected a positive number after `by`, found {DescribeActual(Current)}",
            Current,
            help: "the increment is the grid to round to, e.g. `rounded HalfUp by 0.05`");
    }

    private ExprInfo ParseMulDiv()
    {
        var exprStartPos = _pos;
        var start = Checkpoint();
        var left = ParseUnaryOrPostfix();
        while (true)
        {
            var leftEndPos = _pos;
            if (!TryAdvancePastNewlineTo(TokenKind.Star, TokenKind.Slash))
                break;
            OpenAt(start, ExprOrPattern(SyntaxKind.BinaryExpression));
            var op = Advance();
            SkipNewlines();
            var right = ParseUnaryOrPostfix();
            CloseNode();
            left = op.Kind == TokenKind.Slash && right.IsLiteralOne
                ? ExprInfo.ForDivisionByOne(exprStartPos, leftEndPos, right.LiteralOneLoc)
                : default;
        }
        return left;
    }

    private ExprInfo ParseUnaryOrPostfix()
    {
        if (Kind is TokenKind.Bang or TokenKind.Minus)
        {
            if (Kind == TokenKind.Bang)
                RefuseLogicalPattern();
            using var node = Node(ExprOrPattern(SyntaxKind.UnaryExpression));
            var loc = Loc;
            var op = Advance();
            var bare = Kind is TokenKind.IntegerLiteral or TokenKind.DecimalLiteral or TokenKind.HexLiteral;
            if (!bare)
                SkipNewlines();
            var operand = ParsePostfixExpr();
            if (_armPatternDepth > 0
                && op.Kind == TokenKind.Minus
                && operand.NumericSign != NumericLiteralSign.None)
            {
                if (operand.NumericSign == NumericLiteralSign.Signed)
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
                    _cst.UnwrapLastClosed();
                    node.Retag(SyntaxKind.LiteralPattern);
                }
                return ExprInfo.SignedNumeric;
            }
            return default;
        }

        return ParsePostfixExpr();
    }

    private ExprInfo ParsePostfixExpr()
    {
        var start = Checkpoint();
        return ParsePostfixSuffixes(ParseAtom(), start);
    }

    private ExprInfo ParsePostfixSuffixes(ExprInfo expr, int start)
    {
        while (TryAdvancePastNewlineToPostfix())
        {
            if (Kind == TokenKind.Dot)
            {
                OpenAt(start, ExprOrPattern(SyntaxKind.MemberAccessExpression));
                Advance();
                SkipNewlines();
                ParseMemberName();
                CloseNode();
                expr = default;
            }
            else if (Kind == TokenKind.LBracket)
            {
                OpenAt(start, SyntaxKind.IndexExpression);
                Advance();
                using (Newlines(NewlineMode.Whitespace))
                {
                    SkipNewlines();
                    _ = ParseExpr();
                    SkipNewlines();
                    Expect(TokenKind.RBracket, "to close the index expression");
                }
                CloseNode();
                expr = default;
            }
            else if (Kind == TokenKind.LParen)
            {
                OpenAt(start, ExprOrPattern(SyntaxKind.CallExpression));
                _ = ParseArgumentList("to close the argument list", expr.IsSubject);
                CloseNode();
                expr = default;
            }
            else
            {
                break;
            }
        }

        return expr;
    }

    private void ParseMemberName()
    {
        if (IsAnyName(Kind))
        {
            Advance();
            return;
        }

        if (KeywordMemberNames.Contains(Kind)
            && Current.Value.Length > 0 && char.IsLower(Current.Value[0]))
        {
            Advance();
            return;
        }

        throw Error(
            $"expected a member name after `.`, found {DescribeActual(Current)}",
            Current,
            expected: ["Identifier"]);
    }

    public static readonly IReadOnlyCollection<TokenKind> KeywordMemberNames =
        new HashSet<TokenKind>
        {
            TokenKind.Map, TokenKind.Some, TokenKind.Union,
        };

    /// <summary>A parenthesized argument list, opening at the current <c>(</c>.</summary>
    private bool ParseArgumentList(string closeContext, bool labels = false)
    {
        var savedCanFollow = _canFollowWithMatchGuard;
        _canFollowWithMatchGuard = false;
        try
        {
            using var newlines = Newlines(NewlineMode.Whitespace);
            using var node = Node(SyntaxKind.ArgumentList);
            Advance(); // (
            SkipNewlines();
            var allBinders = true;
            _ = ParseCommaSep(() =>
            {
                if (labels && IsAnyName(Kind) && Peek().Kind == TokenKind.Colon)
                {
                    ParseVerifyInput();
                    allBinders = false;
                }
                else if (!ParseCallArg().IsLeafBinderOrWildcard)
                    allBinders = false;
            }, TokenKind.RParen);
            SkipNewlines();
            Expect(TokenKind.RParen, closeContext);
            return allBinders;
        }
        finally
        {
            _canFollowWithMatchGuard = savedCanFollow;
        }
    }

    /// <summary>Advances over the current token as a node of its own, such as a literal or a name.</summary>
    private Token AdvanceAs(SyntaxKind kind)
    {
        using var node = Node(kind);
        return Advance();
    }

    private SyntaxKind NameKind() =>
        _armPatternDepth > 0 ? SyntaxKind.NamePattern : SyntaxKind.NameExpression;

    private ExprInfo ParseCallArg()
    {
        if (LambdaHeadEnd(_pos) is null)
            return ParseExpr();

        using var node = Node(SyntaxKind.LambdaExpression);
        var parameters = ParseLambdaParameters();
        SkipNewlines();
        Advance(); // =>
        SkipNewlines();
        if (LambdaHeadEnd(_pos) is { } innerEnd)
            throw CurriedLambdaError(parameters, innerEnd);
        _lambdaDiscards.Add(parameters.Count(name => name == "_"));
        try
        {
            if (Kind == TokenKind.LBrace && !LooksLikeBareConstruction())
                ParseLambdaBlock();
            else
                _ = ParseExpr();
        }
        finally
        {
            _lambdaDiscards.RemoveAt(_lambdaDiscards.Count - 1);
        }
        return default;
    }

    /// <summary>The number of <c>_</c> parameters each enclosing lambda names, innermost last.</summary>
    private readonly List<int> _lambdaDiscards = [];

    /// <summary>Refuses a read of <c>_</c> where the lambda that binds it names <c>_</c> more than once, so the read
    /// would pick one of several values.</summary>
    private void RefuseAmbiguousDiscardRead()
    {
        for (var i = _lambdaDiscards.Count - 1; i >= 0; i--)
        {
            if (_lambdaDiscards[i] == 0)
                continue;
            if (_lambdaDiscards[i] > 1)
                throw Error(
                    "the lambda names `_` for more than one parameter, so its body cannot read `_`",
                    Current,
                    label: "a read of `_`",
                    help: "give the parameter that the body reads its own name");
            return;
        }
    }

    /// <summary>The index of the <c>=&gt;</c> that ends a lambda head starting at <paramref name="start"/>
    /// (<c>x =&gt;</c> or <c>(a, b) =&gt;</c>), or null when no lambda starts there.</summary>
    private int? LambdaHeadEnd(int start)
    {
        var first = TokenAt(start).Kind;
        if (IsAnyName(first) || first == TokenKind.Underscore)
        {
            var arrow = AllowLeadingNewlineInExpr ? NextNonNewlineIndex(start + 1) : start + 1;
            return TokenAt(arrow).Kind == TokenKind.Arrow ? arrow : null;
        }
        if (first != TokenKind.LParen)
            return null;
        var i = NextNonNewlineIndex(start + 1);
        while (true)
        {
            var name = TokenAt(i).Kind;
            if (!IsAnyName(name) && name != TokenKind.Underscore)
                return null;
            i = NextNonNewlineIndex(i + 1);
            if (TokenAt(i).Kind == TokenKind.RParen)
                break;
            if (TokenAt(i).Kind != TokenKind.Comma)
                return null;
            i = NextNonNewlineIndex(i + 1);
        }
        var end = AllowLeadingNewlineInExpr ? NextNonNewlineIndex(i + 1) : i + 1;
        return TokenAt(end).Kind == TokenKind.Arrow ? end : null;
    }

    /// <summary>The parameter names of a lambda head, bare (<c>x</c>) or in parentheses (<c>(a, b)</c>).</summary>
    private List<string> ParseLambdaParameters()
    {
        var names = new List<string>();
        if (Kind != TokenKind.LParen)
        {
            names.Add(ParseLambdaParameter());
            return names;
        }
        using (Newlines(NewlineMode.Whitespace))
        {
            Advance(); // (
            SkipNewlines();
            while (true)
            {
                var at = Current;
                var name = ParseLambdaParameter();
                if (name != "_" && names.Contains(name))
                    throw Error(
                        $"the lambda names the parameter `{name}` twice",
                        at,
                        label: "a second parameter with this name",
                        help: "give each parameter its own name, or write `_` for a value the body does not read");
                names.Add(name);
                SkipNewlines();
                if (Kind != TokenKind.Comma)
                    break;
                Advance();
                SkipNewlines();
            }
            Expect(TokenKind.RParen, "to close the lambda parameters");
        }
        return names;
    }

    private string ParseLambdaParameter()
    {
        if (_verifyBlockDepth > 0 && Current.Value == "it")
            throw ItCannotBeBinderError(Current);
        return Advance().Value;
    }

    /// <summary>A lambda's body written as a statement block; its <c>return</c> leaves the lambda.</summary>
    private void ParseLambdaBlock()
    {
        var (armDepth, patternDepth, role, canFollow) =
            (_armPatternDepth, _patternContextDepth, _bindingPatternRole, _canFollowWithMatchGuard);
        (_armPatternDepth, _patternContextDepth, _bindingPatternRole, _canFollowWithMatchGuard) = (0, 0, null, false);
        try
        {
            ParseBlockInternal();
        }
        finally
        {
            (_armPatternDepth, _patternContextDepth, _bindingPatternRole, _canFollowWithMatchGuard) =
                (armDepth, patternDepth, role, canFollow);
        }
    }

    private ParseFailureException CurriedLambdaError(IReadOnlyList<string> outer, int innerArrow)
    {
        var inner = new List<string>();
        for (var i = _pos; i < innerArrow; i++)
            if (TokenAt(i).Kind == TokenKind.Underscore || IsAnyName(TokenAt(i).Kind))
                inner.Add(TokenAt(i).Value);
        var all = string.Join(", ", outer.Concat(inner));
        return Error(
            "a lambda cannot return another lambda",
            Current,
            label: "a second lambda starts here",
            help: $"a callback with more than one parameter takes them in one list: `({all}) => ...`");
    }

    private ExprInfo ParseAtom()
    {
        var loc = Loc;
        var start = Checkpoint();
        var literal = ExprOrPattern(SyntaxKind.LiteralExpression);
        switch (Kind)
        {
            case TokenKind.StringLiteral:
                AdvanceAs(literal);
                return default;
            case TokenKind.IntegerLiteral:
                {
                    var tok = AdvanceAs(literal);
                    return ExprInfo.UnsignedNumericLiteral(loc, IsLiteralOneValue(tok.Value));
                }
            case TokenKind.DecimalLiteral:
                {
                    var tok = AdvanceAs(literal);
                    return ExprInfo.UnsignedNumericLiteral(loc, IsLiteralOneValue(tok.Value));
                }
            case TokenKind.HexLiteral:
                AdvanceAs(literal);
                return ExprInfo.UnsignedNumeric;
            case TokenKind.True:
            case TokenKind.False:
                AdvanceAs(literal);
                return default;

            case TokenKind.None:
                AdvanceAs(ExprOrPattern(SyntaxKind.NoneExpression));
                return ArmBinding(default, acceptsPayloadAfterBinder: false, start);

            case TokenKind.Some when _armPatternDepth > 0 && PeekPastWrap().Kind != TokenKind.LParen:
                AdvanceAs(SyntaxKind.SomePattern);
                return ArmBinding(default, acceptsPayloadAfterBinder: false, start);

            case TokenKind.Some:
                ParseSomeExpr();
                return ArmBinding(default, acceptsPayloadAfterBinder: false, start);

            case TokenKind.Underscore:
                if (_armPatternDepth == 0)
                    RefuseAmbiguousDiscardRead();
                AdvanceAs(_armPatternDepth > 0 ? SyntaxKind.WildcardPattern : SyntaxKind.NameExpression);
                return ExprInfo.LeafBinder;

            case TokenKind.If:
                throw IfAsValueError();

            case TokenKind.Match:
                ParseMatchExpr();
                return default;

            case TokenKind.Table:
                ParseTableExpr();
                return default;

            case TokenKind.GreaterEqual:
            case TokenKind.LessEqual:
            case TokenKind.GreaterThan:
            case TokenKind.LessThan:
                if (_patternContextDepth > 0)
                {
                    ParseComparisonPattern();
                    return default;
                }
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
                ParseListLiteral();
                return default;

            case TokenKind.LBrace when (_patternContextDepth == 0 || _armPatternDepth > 0) && LooksLikeBareConstruction():
                ParseBareConstruction();
                return default;

            case TokenKind.LParen:
                {
                    var savedCanFollow = _canFollowWithMatchGuard;
                    _canFollowWithMatchGuard = false;
                    try
                    {
                        using var newlines = Newlines(NewlineMode.Whitespace);
                        using var node = Node(ExprOrPattern(SyntaxKind.ParenthesizedExpression));
                        Advance();
                        SkipNewlines();
                        var inner = ParseExpr();
                        SkipNewlines();
                        Expect(TokenKind.RParen, "to close the parenthesized expression");
                        return inner;
                    }
                    finally
                    {
                        _canFollowWithMatchGuard = savedCanFollow;
                    }
                }

            case TokenKind.Identifier:
                {
                    if (_verifyBlockDepth > 0 && Current.Value == "it")
                    {
                        using var itNode = Node(SyntaxKind.ItExpression);
                        AdvanceContextual(TokenKind.It);
                        return new ExprInfo { IsSubject = true };
                    }
                    var tok = AdvanceAs(NameKind());
                    return SyntaxPatternHelpers.IsValueName(tok.Value) ? ExprInfo.LeafBinder : default;
                }

            default:
                if (IsTypeNameStart(Kind))
                {
                    var head = ParseTypeIdentExpr(out var acceptsPayloadAfterBinder);
                    return ArmBinding(head, acceptsPayloadAfterBinder, start);
                }

                throw Error(
                    $"expected an expression, found {DescribeActual(Current)}",
                    Current,
                    help: ExpressionHelpFor(Current));
        }
    }

    private static string? ExpressionHelpFor(Token found) => found.Kind switch
    {
        TokenKind.Identifier when found.Value == "check" =>
            "`check` clauses appear after the function signature, before the body — they are not statements",
        TokenKind.Identifier when found.Value == "rejects" =>
            "`rejects` is declared on the function signature, not inside the body",
        TokenKind.RBrace =>
            "a `return` or `let` needs a value before `}`",
        TokenKind.Semicolon or TokenKind.RParen or TokenKind.Comma or TokenKind.RBracket =>
            "a value or right-hand operand is missing here (e.g. a binary operator needs an operand: `a + b`)",
        _ => null,
    };

    private void ParseSomeExpr()
    {
        var savedCanFollow = _canFollowWithMatchGuard;
        var wraps = AllowLeadingNewlineInExpr;
        _canFollowWithMatchGuard = false;
        try
        {
            using var newlines = Newlines(NewlineMode.Whitespace);
            using var node = Node(ExprOrPattern(SyntaxKind.SomeExpression));
            Advance(); // Some
            if (wraps)
                SkipNewlines();
            Expect(TokenKind.LParen, "after `Some` (option values are written `Some(value)`)");
            SkipNewlines();
            _ = ParseExpr();
            SkipNewlines();
            Expect(TokenKind.RParen, "to close `Some(...)`");
        }
        finally
        {
            _canFollowWithMatchGuard = savedCanFollow;
        }
    }

    private ExprInfo ArmBinding(ExprInfo head, bool acceptsPayloadAfterBinder, int start)
    {
        if (_armPatternDepth == 0 || Kind != TokenKind.Identifier)
            return head;
        // `Case when <guard> => ...`: `when` starts a match guard unless it is clearly in binder position.
        if (Current.Value == "when" && !IsWhenUsedAsPatternBinder(acceptsPayloadAfterBinder))
            return head;
        // `Red or Blue`: a pattern after the word makes it an operator, which RefuseAndOrWords reports.
        if (Current.Value is "and" or "or" && StartsPattern(Peek()))
            return head;
        if (_verifyBlockDepth > 0 && Current.Value == "it")
            throw ItCannotBeBinderError(Current);
        OpenAt(start, SyntaxKind.BoundCasePattern);
        Advance(); // binder
        var validPayload = true;
        if (acceptsPayloadAfterBinder)
        {
            if (Kind == TokenKind.LParen)
            {
                validPayload = ParseArgumentList("to close the case's payload");
            }
            else if (LooksLikeConstructorBlock())
            {
                SkipNewlines();
                validPayload = ParseConstructFieldList(
                    isMap: false, "to close the case's payload", "payload fields");
            }
        }
        CloseNode();
        return validPayload && head.BindingStateName is { } state
            ? ExprInfo.ForBindingState(state)
            : default;
    }

    private static bool StartsPattern(Token token) => token.Kind switch
    {
        TokenKind.Identifier => token.Value != "when",
        TokenKind.TypeIdentifier or TokenKind.Some or TokenKind.None or TokenKind.Underscore or TokenKind.LBracket
            or TokenKind.StringLiteral or TokenKind.IntegerLiteral or TokenKind.DecimalLiteral or TokenKind.HexLiteral
            or TokenKind.True or TokenKind.False or TokenKind.Bang or TokenKind.Minus or TokenKind.LessThan or TokenKind.LessEqual
            or TokenKind.GreaterThan or TokenKind.GreaterEqual => true,
        _ => false,
    };

    private bool IsWhenUsedAsPatternBinder(bool acceptsPayloadAfterBinder)
    {
        if (!_canFollowWithMatchGuard)
            return true;

        var next = Peek();
        if (next.Kind is TokenKind.Arrow or TokenKind.Comma or TokenKind.RParen or TokenKind.RBrace
            or TokenKind.Colon or TokenKind.RBracket)
            return true;

        // `Case when when ... =>`: decide in O(1) whether the second `when` continues a guard
        // expression reading a variable named `when`, or opens a guard after a binder named `when`.
        if (IsContextual("when", offset: 1))
        {
            var afterSecond = Peek(2);
            if (afterSecond.Kind is TokenKind.Arrow or TokenKind.Dot or TokenKind.LBracket
                or TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash
                or TokenKind.EqualEqual or TokenKind.NotEqual or TokenKind.LessThan or TokenKind.LessEqual
                or TokenKind.GreaterThan or TokenKind.GreaterEqual or TokenKind.AndAnd or TokenKind.OrOr
                or TokenKind.Question)
            {
                return false;
            }
            if (afterSecond.Kind == TokenKind.Identifier
                && ((afterSecond.Value == "with" && NextNonNewlineToken(_pos + 3).Kind == TokenKind.LBrace)
                    || (afterSecond.Value == "rounded" && Peek(3).Kind == TokenKind.TypeIdentifier
                        && Token.RoundingModes.ContainsKey(Peek(3).Value))))
            {
                return false;
            }
            return true;
        }

        if (!acceptsPayloadAfterBinder)
            return false;

        // Top-level `Case when(...)` or `Case when { ... }`: use a lazily cached delimiter map so
        // deeply nested parenthesized guards stay strictly O(N) total across the file.
        if (next.Kind == TokenKind.LParen)
        {
            var delimiters = EnsureMatchingDelimiters();
            var closeIdx = delimiters[_pos + 1];
            if (closeIdx <= 0)
                return false;
            var after = NextNonNewlineToken(closeIdx + 1);
            if (after.Kind == TokenKind.Identifier && after.Value == "when")
                return true;
            return after.Kind == TokenKind.Arrow
                && HasTopLevelPayloadMarker(_pos + 1, closeIdx, delimiters);
        }

        if (next.Kind == TokenKind.LBrace && LooksLikeConstructorBlockAt(_pos + 1))
        {
            var closeIdx = EnsureMatchingDelimiters()[_pos + 1];
            if (closeIdx <= 0)
                return false;
            var after = NextNonNewlineToken(closeIdx + 1);
            return after.Kind == TokenKind.Arrow
                || (after.Kind == TokenKind.Identifier && after.Value == "when");
        }

        return false;
    }

    private int[] EnsureMatchingDelimiters()
    {
        if (_matchingDelimiters is not null)
            return _matchingDelimiters;

        var map = new int[_tokens.Count];
        var stack = new Stack<int>();
        for (var i = 0; i < _tokens.Count; i++)
        {
            var kind = _tokens[i].Kind;
            if (kind is TokenKind.LParen or TokenKind.LBracket or TokenKind.LBrace)
            {
                stack.Push(i);
            }
            else if (kind is TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace && stack.Count > 0)
            {
                var open = stack.Peek();
                if ((_tokens[open].Kind, kind) is (TokenKind.LParen, TokenKind.RParen)
                    or (TokenKind.LBracket, TokenKind.RBracket)
                    or (TokenKind.LBrace, TokenKind.RBrace))
                {
                    stack.Pop();
                    map[open] = i;
                }
            }
        }
        _matchingDelimiters = map;
        return map;
    }

    private bool HasTopLevelPayloadMarker(int openIdx, int closeIdx, int[] matchingDelimiters)
    {
        var seenFirstInner = false;
        var seenQuestion = false;
        for (var i = openIdx + 1; i < closeIdx; i++)
        {
            var tok = _tokens[i];
            if (tok.Kind == TokenKind.Newline)
                continue;
            if (tok.Kind is TokenKind.LParen or TokenKind.LBracket or TokenKind.LBrace)
            {
                seenFirstInner = true;
                var jump = matchingDelimiters[i];
                if (jump > i && jump < closeIdx)
                    i = jump;
                continue;
            }
            if (!seenFirstInner)
            {
                seenFirstInner = true;
                if (tok.Kind is TokenKind.GreaterThan or TokenKind.GreaterEqual
                    or TokenKind.LessThan or TokenKind.LessEqual or TokenKind.Underscore)
                {
                    return true;
                }
            }
            if (tok.Kind == TokenKind.LessThan && i > openIdx + 1 && IsTypeNameStart(_tokens[i - 1].Kind))
            {
                var genericEnd = TrySkipGenericTypeArgs(i, closeIdx);
                if (genericEnd > i)
                {
                    i = genericEnd;
                    continue;
                }
            }
            if (tok.Kind == TokenKind.Comma)
                return true;
            if (tok.Kind == TokenKind.Question)
                seenQuestion = true;
            else if (tok.Kind == TokenKind.Colon && !seenQuestion)
                return true;
        }
        return false;
    }

    private int TrySkipGenericTypeArgs(int ltIdx, int limit)
    {
        var angleDepth = 0;
        for (var i = ltIdx; i < limit; i++)
        {
            var kind = _tokens[i].Kind;
            if (kind == TokenKind.LessThan)
            {
                angleDepth++;
            }
            else if (kind == TokenKind.GreaterThan)
            {
                angleDepth--;
                if (angleDepth == 0)
                {
                    var after = NextNonNewlineToken(i + 1);
                    return after.Kind is TokenKind.LBrace or TokenKind.Dot or TokenKind.LParen ? i : -1;
                }
            }
            else if (kind is not (TokenKind.TypeIdentifier or TokenKind.Option or TokenKind.Result
                or TokenKind.List or TokenKind.Map or TokenKind.Identifier or TokenKind.Dot
                or TokenKind.Comma or TokenKind.Newline))
            {
                return -1;
            }
        }
        return -1;
    }

    /// <summary>The error for an <c>if</c> where a value belongs, after the whole chain, so that recovery resumes after
    /// it instead of reparsing its branches as statements.</summary>
    private ParseFailureException IfAsValueError()
    {
        var ifToken = Current;
        var atIf = Mark();
        if (!TrySkipIfChain())
        {
            Reset(atIf);
            Advance();
        }
        return Error(
            "`if` is a statement, so a conditional value is written `condition ? whenTrue : whenFalse`",
            ifToken,
            label: "`if` cannot appear in an expression",
            help: "write the value with `?:`, or move the `if` to a statement");
    }

    /// <summary>Advances past <c>if (…) { … } else if (…) { … } else { … }</c> without parsing it, or returns false
    /// when a bracket in it never closes.</summary>
    private bool TrySkipIfChain()
    {
        while (true)
        {
            Advance(); // if
            SkipNewlines();
            if (!TrySkipBalanced(TokenKind.LParen, TokenKind.RParen))
                return false;
            SkipNewlines();
            if (!TrySkipBalanced(TokenKind.LBrace, TokenKind.RBrace))
                return false;
            var afterBranch = Mark();
            SkipNewlines();
            if (Kind != TokenKind.Else)
            {
                Reset(afterBranch);
                return true;
            }
            Advance(); // else
            SkipNewlines();
            if (Kind != TokenKind.If)
                return TrySkipBalanced(TokenKind.LBrace, TokenKind.RBrace);
        }
    }

    /// <summary>Advances past a bracketed group that starts at the current token, or returns false when the input
    /// ends inside it.</summary>
    private bool TrySkipBalanced(TokenKind open, TokenKind close)
    {
        if (Kind != open)
            return true;
        var depth = 0;
        do
        {
            if (Kind == TokenKind.Eof)
                return false;
            if (Kind == open)
                depth++;
            else if (Kind == close)
                depth--;
            Advance();
        }
        while (depth > 0);
        return true;
    }

    private Token NextNonNewlineToken(int startIdx) => TokenAt(NextNonNewlineIndex(startIdx));

    private int NextNonNewlineIndex(int startIdx)
    {
        var i = startIdx;
        while (i < _tokens.Count - 1 && _tokens[i].Kind == TokenKind.Newline)
            i++;
        return i;
    }

    private void ParseComparisonPattern()
    {
        using var node = Node(SyntaxKind.ComparisonPattern);
        Advance(); // operator
        var armDepth = _armPatternDepth;
        _armPatternDepth = 0;
        try
        {
            if (Kind == TokenKind.Minus
                && Peek().Kind is TokenKind.IntegerLiteral or TokenKind.DecimalLiteral or TokenKind.HexLiteral)
            {
                // `< -1` reads as `< (-1)`: a sign binds only to the numeric literal right after it.
                using var negated = Node(SyntaxKind.UnaryExpression);
                Advance();
                AdvanceAs(SyntaxKind.LiteralExpression);
                return;
            }
            var start = Checkpoint();
            _ = ParsePostfixSuffixes(ParsePrimaryAtom(), start);
        }
        finally
        {
            _armPatternDepth = armDepth;
        }
    }

    private ExprInfo ParsePrimaryAtom()
    {
        var literal = ExprOrPattern(SyntaxKind.LiteralExpression);
        switch (Kind)
        {
            case TokenKind.If:
                throw IfAsValueError();
            case TokenKind.StringLiteral:
            case TokenKind.DecimalLiteral:
            case TokenKind.IntegerLiteral:
            case TokenKind.HexLiteral:
            case TokenKind.True:
            case TokenKind.False:
                AdvanceAs(literal);
                return default;
            case TokenKind.LParen:
                {
                    var savedCanFollow = _canFollowWithMatchGuard;
                    _canFollowWithMatchGuard = false;
                    try
                    {
                        using var newlines = Newlines(NewlineMode.Whitespace);
                        using var node = Node(ExprOrPattern(SyntaxKind.ParenthesizedExpression));
                        Advance();
                        SkipNewlines();
                        var inner = ParseExpr();
                        SkipNewlines();
                        Expect(TokenKind.RParen, "to close the parenthesized expression");
                        return inner;
                    }
                    finally
                    {
                        _canFollowWithMatchGuard = savedCanFollow;
                    }
                }
            case TokenKind.Identifier:
                if (_verifyBlockDepth > 0 && Current.Value == "it")
                {
                    using var itNode = Node(SyntaxKind.ItExpression);
                    AdvanceContextual(TokenKind.It);
                    return new ExprInfo { IsSubject = true };
                }
                AdvanceAs(NameKind());
                return default;
            default:
                if (IsTypeNameStart(Kind))
                {
                    _ = ParseTypeIdentExpr(out _);
                    return default;
                }

                throw Error(
                    $"expected a value after the comparison operator, found {DescribeActual(Current)}",
                    Current);
        }
    }

    private void ParseListLiteral()
    {
        using var node = Node(ExprOrPattern(SyntaxKind.ListExpression));
        ParseSequenceLiteral(TokenKind.RBracket, "to close the list literal");
    }

    private void ParseSequenceLiteral(TokenKind close, string context)
    {
        var savedCanFollow = _canFollowWithMatchGuard;
        _canFollowWithMatchGuard = false;
        try
        {
            using var newlines = Newlines(NewlineMode.Whitespace);
            Advance();
            SkipNewlines();
            _ = ParseCommaSepTrailing(() => _ = ParseExpr(), close);
            SkipNewlines();
            Expect(close, context);
        }
        finally
        {
            _canFollowWithMatchGuard = savedCanFollow;
        }
    }

    private ExprInfo ParseTypeIdentExpr(out bool acceptsPayloadAfterBinder)
    {
        acceptsPayloadAfterBinder = false;
        var start = Checkpoint();
        var expectedPayload = _expectedPayloadAt == _pos;
        _expectedPayloadAt = -1;
        var firstName = Advance();
        var partCount = 1;

        while (true)
        {
            var beforeDot = Mark();
            if (!TryAdvancePastNewlineTo(TokenKind.Dot) || !IsAnyName(NextNonNewlineToken(_pos + 1).Kind))
            {
                Reset(beforeDot);
                break;
            }
            Advance(); // .
            SkipNewlines();
            Advance();
            partCount++;
        }

        var typeArgCount = 0;
        var isMapConstructor = partCount == 1 && firstName.Value == "Map";
        var isSetConstructor = partCount == 1 && firstName.Value == "Set";
        if (Kind == TokenKind.LessThan)
        {
            var speculatedCount = 0;
            if (Speculate(() =>
            {
                speculatedCount = ParseGenericArgList();
                if (!LooksLikeConstructorBlock(isMapConstructor || isSetConstructor) && !LooksLikeVariantAfterTypeArguments()
                    && !LooksLikeTypeCaseEnd())
                    throw ParseFailureException.Instance;
            }))
            {
                typeArgCount = speculatedCount;
            }
        }

        if (typeArgCount > 0 && LooksLikeTypeCaseEnd())
        {
            WrapFrom(start, SyntaxKind.TypeReference);
            WrapFrom(start, SyntaxKind.TypeCasePattern);
            acceptsPayloadAfterBinder = true;
            return default;
        }

        if (typeArgCount > 0 && LooksLikeVariantAfterTypeArguments())
        {
            SkipNewlines();
            Advance(); // .
            SkipNewlines();
            Advance(); // variantName
            WrapFrom(start, ExprOrPattern(SyntaxKind.QualifiedNameExpression));
            if (Kind != TokenKind.LParen)
            {
                acceptsPayloadAfterBinder = true;
                return default;
            }
            OpenAt(start, ExprOrPattern(SyntaxKind.CallExpression));
            _ = ParseArgumentList("to close the argument list");
            CloseNode();
            return default;
        }

        if (isSetConstructor && typeArgCount > 0 && LooksLikeConstructorBlock(true))
        {
            WrapFrom(start, SyntaxKind.TypeReference);
            OpenAt(start, SyntaxKind.SetExpression);
            SkipNewlines();
            using (Node(SyntaxKind.ConstructFieldList))
                ParseSequenceLiteral(TokenKind.RBrace, "to close the set literal");
            CloseNode();
            return default;
        }

        var isMapLiteral = isMapConstructor && typeArgCount > 0;
        // The braces after an expected case always hold its payload, so an item may open them with a bare predicate.
        if (LooksLikeConstructorBlock(isMapLiteral) || expectedPayload && Kind == TokenKind.LBrace)
        {
            WrapFrom(start, SyntaxKind.TypeReference);
            OpenAt(start, ExprOrPattern(SyntaxKind.ConstructExpression));
            SkipNewlines();
            var allSimpleBinders = ParseConstructFieldList(
                isMapLiteral, "to close the constructor", "constructor fields", expectedPayload && !isMapLiteral,
                allowEntries: isMapConstructor);
            CloseNode();
            return !isMapLiteral && typeArgCount == 0 && partCount == 1 && allSimpleBinders
                && firstName.Value.Length > 0 && char.IsUpper(firstName.Value[0])
                ? ExprInfo.ForBindingState(firstName.Value)
                : default;
        }

        WrapFrom(start, ExprOrPattern(partCount == 1 ? SyntaxKind.NameExpression : SyntaxKind.QualifiedNameExpression));

        // Call suffix: QualifiedName(args)
        if (Kind == TokenKind.LParen)
        {
            OpenAt(start, ExprOrPattern(SyntaxKind.CallExpression));
            var allBinders = ParseArgumentList("to close the argument list", labels: _armPatternDepth == 0);
            CloseNode();
            return partCount == 1 && allBinders && firstName.Value.Length > 0 && char.IsUpper(firstName.Value[0])
                ? ExprInfo.ForBindingState(firstName.Value)
                : default;
        }

        acceptsPayloadAfterBinder = true;
        return partCount == 1 && firstName.Value.Length > 0 && char.IsUpper(firstName.Value[0])
            ? ExprInfo.ForBindingState(firstName.Value)
            : default;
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

    /// <summary>A one-name <c>Field: value</c> item of an expected payload, which compares the field as a construction
    /// states it; a path, a comparison, a nested block or a bare predicate is an expectation item instead.</summary>
    private bool LooksLikePlainField()
    {
        if (!IsAnyName(Kind) || Peek().Kind != TokenKind.Colon)
            return false;
        var after = NextNonNewlineToken(_pos + 2).Kind;
        return !IsPatternComparisonOp(after) && after != TokenKind.LBrace;
    }

    private void ParseBareConstruction()
    {
        using var node = Node(ExprOrPattern(SyntaxKind.BareConstructExpression));
        _ = ParseConstructFieldList(isMap: false, "to close the constructor", "constructor fields");
    }

    /// <summary>A constructor's or a record pattern's braced fields, opening at the current <c>{</c>.</summary>
    private bool ParseConstructFieldList(
        bool isMap, string closeContext, string itemNoun, bool expectedPayload = false, bool allowEntries = false)
    {
        var savedCanFollow = _canFollowWithMatchGuard;
        _canFollowWithMatchGuard = false;
        try
        {
            using var newlines = Newlines(NewlineMode.Separator);
            using var node = Node(SyntaxKind.ConstructFieldList);
            Advance(); // {
            SkipNewlines();
            var allSimpleBinders = ParseConstructFields(isMap, expectedPayload, allowEntries);
            SkipNewlines();
            ExpectMemberListClose(TokenKind.RBrace, closeContext, itemNoun);
            return allSimpleBinders;
        }
        finally
        {
            _canFollowWithMatchGuard = savedCanFollow;
        }
    }

    private bool ParseConstructFields(bool isMap, bool expectedPayload, bool allowEntries)
    {
        var total = 0;
        var mapEntries = 0;
        var firstFieldStart = -1;
        var firstFieldEnd = -1;
        var allSimpleBinders = true;

        _ = ParseMemberSepTrailing(() =>
        {
            total++;
            if (_armPatternDepth > 0 && IsMapEntryKey(Kind))
            {
                throw Error(
                    "a pattern reads the fields of a value, not the entries of a map",
                    Current,
                    label: "a field name goes here",
                    help: "bind the map and read the entry in a guard: `m when m.containsKey(…) => …`");
            }
            if (isMap && _armPatternDepth == 0)
            {
                ParseMapEntry();
                mapEntries++;
                allSimpleBinders = false;
            }
            else if (expectedPayload && !LooksLikePlainField())
            {
                InPatternContext(ParseVerifyPatternItem);
                allSimpleBinders = false;
            }
            else if (!allowEntries && IsMapEntryKey(Kind))
            {
                throw Error(
                    "a construction sets the fields of a value, not the entries of a map",
                    Current,
                    label: "a field name goes here",
                    help: "write `Field: value` to set a field, or `Map<K, V> { \"key\": value }` to build a map");
            }
            else
            {
                var item = ParseFieldAssignmentInternal(allowMapEntry: true);
                if (item.IsMapEntry)
                {
                    mapEntries++;
                    allSimpleBinders = false;
                }
                else
                {
                    if (firstFieldStart < 0)
                    {
                        firstFieldStart = item.PathStart;
                        firstFieldEnd = item.PathEnd;
                    }
                    if (!item.IsSimpleBinder)
                        allSimpleBinders = false;
                }
            }
        }, TokenKind.RBrace);

        if (mapEntries > 0 && mapEntries < total)
        {
            var offenderPath = JoinTokenValues(firstFieldStart, firstFieldEnd);
            throw Error(
                "a block mixes map entries with constructor fields",
                Current,
                label: "the block starts as one and continues as the other",
                help: $"write a map as `Map<K, V> {{ \"key\": value }}` or a value as "
                    + $"`Type {{ {offenderPath}: value }}` — not both in one block");
        }

        return allSimpleBinders;
    }

    private string JoinTokenValues(int startPos, int endPos)
    {
        if (startPos < 0 || endPos <= startPos)
            return string.Empty;
        if (endPos - startPos == 1)
            return _tokens[startPos].Value;
        var sb = new StringBuilder();
        for (var i = startPos; i < endPos; i++)
            sb.Append(_tokens[i].Value);
        return sb.ToString();
    }

    private void ParseMapEntry()
    {
        using var node = Node(SyntaxKind.MapEntry);
        _ = ParseExpr();
        Expect(TokenKind.Colon, "between the map key and its value");
        SkipNewlines();
        _ = ParseExpr();
    }

    private void ExpectMemberListClose(TokenKind closing, string closeContext, string itemNoun)
    {
        if (Kind != closing && IsAnyName(Kind))
        {
            throw Error(
                $"expected `,` or a line break between {itemNoun}, found {DescribeActual(Current)}",
                Current,
                label: "expected `,` or a line break here",
                help: $"separate {itemNoun} with commas on one line (`{{ A: 1, B: 2 }}`) or put each on its own line",
                expected: [TokenKind.Comma.ToString()]);
        }

        Expect(closing, closeContext);
    }

    private bool LooksLikeTypeCaseEnd() =>
        _armPatternDepth > 0
        && (Kind is TokenKind.Identifier or TokenKind.Arrow or TokenKind.Comma or TokenKind.RParen or TokenKind.LParen);

    private bool LooksLikeVariantAfterTypeArguments()
    {
        var dot = AllowLeadingNewlineInExpr ? NextNonNewlineIndex(_pos) : _pos;
        return TokenAt(dot).Kind == TokenKind.Dot && IsAnyName(NextNonNewlineToken(dot + 1).Kind);
    }

    /// <summary>The token after the current one, past line breaks where a line break is whitespace.</summary>
    private Token PeekPastWrap() => AllowLeadingNewlineInExpr ? NextNonNewlineToken(_pos + 1) : Peek();

    private bool LooksLikeConstructorBlock(bool isMapConstructor = false) =>
        LooksLikeConstructorBlockAt(_pos, isMapConstructor);

    private bool LooksLikeConstructorBlockAt(int startIndex, bool isMapConstructor = false)
    {
        var i = startIndex;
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

    private int ParseGenericArgList()
    {
        using var node = Node(SyntaxKind.TypeArgumentList);
        Expect(TokenKind.LessThan, "to open the generic argument list");
        var count = ParseCommaSep(() => _ = ParseTypeRefInternal(), TokenKind.GreaterThan);
        Expect(TokenKind.GreaterThan, "to close the generic argument list");
        return count;
    }

    private void ParseMatchExpr(bool statementPosition = false, bool fold = false)
    {
        if (!fold && StartsInputList())
        {
            if (statementPosition)
            {
                _ = Error(
                    "a `match` over several inputs gives a value; it cannot stand as a statement",
                    Current,
                    help: "return its value with `return match (…) { … }`, or name it with `let`");
                // The whole decision is the one error: its rows may hold statements, which a row cannot.
                using (Node(SyntaxKind.Error))
                    SkipDecision();
                return;
            }
            ParseTableExpr();
            return;
        }
        using var node = Node(SyntaxKind.MatchExpression);
        if (fold)
            AdvanceContextual(TokenKind.Fold);
        else
            Advance();
        if (fold || AllowLeadingNewlineInExpr)
            SkipNewlines();
        _ = ParseExpr();
        if (Kind == TokenKind.Newline && PeekNonNewline().Kind == TokenKind.LBrace)
            SkipNewlines();
        Expect(TokenKind.LBrace, fold ? "to open the `fold` body" : "to open the `match` body");

        using (Newlines(NewlineMode.Separator))
        {
            SkipNewlines();
            if (Kind == TokenKind.RBrace)
            {
                if (fold) throw Error("a `fold` must have an arm for each case", Current);
                throw Error(
                    "a `match` expression must have at least one arm",
                    Current,
                    help: "add arms of the form `pattern => result`, ending with a wildcard arm `_ => ...`");
            }

            ParseMatchArm(statementPosition);
            while (true)
            {
                if (!ConsumeMemberSep())
                    break;
                SkipNewlines();
                if (Kind == TokenKind.RBrace)
                    break; // trailing separator
                ParseMatchArm(statementPosition);
            }

            SkipNewlines();
            Expect(TokenKind.RBrace, fold ? "to close the `fold` body" : "to close the `match` body");
        }
    }

    /// <summary>Consumes <c>match</c>, its parenthesized inputs and its braced rows, with balanced brackets. An unclosed
    /// bracket stops at the next declaration line, and an unclosed input list also at a <c>}</c> that no brace inside
    /// the list opened, as statement recovery does.</summary>
    private void SkipDecision()
    {
        Advance(); // match
        foreach (var (open, close) in new[] { (TokenKind.LParen, TokenKind.RParen), (TokenKind.LBrace, TokenKind.RBrace) })
        {
            SkipNewlines();
            if (Kind != open)
                return;
            var depth = 0;
            var braces = 0;
            do
            {
                if (Kind == open) depth++;
                else if (Kind == close) depth--;
                else if (Kind == TokenKind.LBrace) braces++;
                else if (Kind == TokenKind.RBrace) braces--;
                Advance();
            }
            while (depth > 0 && Kind != TokenKind.Eof && !AtDeclarationLine
                && !(open == TokenKind.LParen && Kind == TokenKind.RBrace && braces == 0));
            if (depth > 0)
                return;
        }
    }

    private void ParseMatchArm(bool statementPosition)
    {
        SkipNewlines();
        using var node = Node(SyntaxKind.MatchArm);
        var savedCanFollow = _canFollowWithMatchGuard;
        _canFollowWithMatchGuard = true;
        try
        {
            InArmPattern(() => _ = ParseExpr());
        }
        finally
        {
            _canFollowWithMatchGuard = savedCanFollow;
        }

        if (IsContextual("when"))
        {
            using var guardClause = Node(SyntaxKind.GuardClause);
            AdvanceContextual(TokenKind.When);
            SkipNewlines();
            _ = ParseExpr();
        }

        Expect(TokenKind.Arrow, "between the match pattern and its result",
            help: "match arms are written `pattern => result`");
        SkipNewlines();

        ParseMatchArmBody(statementPosition);
        ParseDecisions(arm: true);
    }

    private void ParseMatchArmBody(bool statementPosition)
    {
        if (Kind == TokenKind.LBrace && !LooksLikeBareConstruction())
        {
            ParseBlockInternal();
            return;
        }

        if (statementPosition)
        {
            if (TryParseKeywordStatement(matchIsStatement: true, inArm: true) is null)
            {
                throw Error(
                    $"expected a block or statement (`let`, `return`, `reject`, `emit`, `if`, or `match`) in a statement `match` arm, found {DescribeActual(Current)}",
                    Current,
                    label: "expected a statement or block here",
                    help: "write `return match ...` to return the match result, or `return <value>` inside the arm");
            }
            return;
        }

        if (Kind == TokenKind.If)
            throw IfAsValueError();
        ParseStandaloneStatement(inArm: true);
    }

    /// <summary>Whether the <c>match</c> at the cursor lists its inputs: <c>match (a, b)</c> or <c>match ()</c>. One
    /// parenthesized input, <c>match (a)</c>, is a subject in parentheses.</summary>
    private bool StartsInputList()
    {
        var i = _pos + 1;
        while (TokenAt(i).Kind == TokenKind.Newline) i++;
        if (TokenAt(i).Kind != TokenKind.LParen)
            return false;
        var depth = 0;
        for (; i < _tokens.Count; i++)
        {
            switch (TokenAt(i).Kind)
            {
                case TokenKind.LParen or TokenKind.LBracket or TokenKind.LBrace:
                    depth++;
                    break;
                case TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace:
                    depth--;
                    if (depth == 0)
                        return TokenAt(i - 1).Kind == TokenKind.LParen;
                    break;
                case TokenKind.Comma when depth == 1:
                    return true;
                case TokenKind.Eof:
                    return false;
            }
        }
        return false;
    }

    /// <summary>A decision over a list of inputs: <c>match (a, b) { (p, q) => r }</c>, or the retired spelling
    /// <c>table (a, b) { … }</c>, which analysis refuses with a fix (TRULIC2225).</summary>
    private void ParseTableExpr()
    {
        using var node = Node(SyntaxKind.TableExpression);
        var keyword = Advance(); // match or table
        if (AllowLeadingNewlineInExpr)
            SkipNewlines();
        var inputs = ParseTableInputs(keyword);
        if (inputs == 0 && keyword.Kind == TokenKind.Match)
            throw Error(
                "a `match` needs at least one input",
                Previous,
                help: "list the values it decides on, as in `match (zip, total)`; a decision with no input is its result");
        if (Kind == TokenKind.Newline && PeekNonNewline().Kind == TokenKind.LBrace)
            SkipNewlines();

        Expect(TokenKind.LBrace, "to open the `match` body");

        using (Newlines(NewlineMode.Separator))
        {
            SkipNewlines();
            if (Kind == TokenKind.RBrace)
            {
                throw Error(
                    "a `match` must have at least one arm",
                    Current,
                    help: "add arms of the form `(pattern, ...) => result`");
            }

            ParseTableRow();
            while (true)
            {
                if (!ConsumeMemberSep())
                    break;
                SkipNewlines();
                if (Kind == TokenKind.RBrace)
                    break;
                ParseTableRow();
            }

            SkipNewlines();
            Expect(TokenKind.RBrace, "to close the `match` body");
        }
    }

    private int ParseTableInputs(Token keyword)
    {
        using (Newlines(NewlineMode.Whitespace))
        {
            using var node = Node(SyntaxKind.TableInputList);
            Expect(TokenKind.LParen, $"after `{keyword.Value}` to list its inputs",
                help: "a `match` over several inputs lists them: `match (input1, input2) { ... }`");
            SkipNewlines();

            var count = Kind == TokenKind.RParen ? 0 : ParseCommaSep(() => _ = ParseExpr(), TokenKind.RParen);
            SkipNewlines();
            Expect(TokenKind.RParen, "to close the input list");
            return count;
        }
    }

    private void ParseTableRow()
    {
        SkipNewlines();
        using var node = Node(SyntaxKind.TableRow);
        using (Node(SyntaxKind.TablePatternList))
        {
            using (Newlines(NewlineMode.Whitespace))
            {
                Expect(TokenKind.LParen, "to open the arm's patterns");
                SkipNewlines();
                InArmPattern(() => _ = ParseCommaSep(() => _ = ParseExpr(), TokenKind.RParen), tableRow: true);
                SkipNewlines();
                Expect(TokenKind.RParen, "to close the arm's patterns");
            }
        }
        Expect(TokenKind.Arrow, "between the arm's patterns and its result",
            help: "an arm over several inputs is written `(pattern, ...) => result`");
        SkipNewlines();
        if (Kind == TokenKind.Reject)
            ParseRejectStatement(inArm: true);
        else
            _ = ParseExpr();
        ParseDecisions(arm: true);
    }

    private FieldAssignmentInfo ParseFieldAssignmentInternal() =>
        ParseFieldAssignmentInternal(allowMapEntry: false);

    private FieldAssignmentInfo ParseFieldAssignmentInternal(bool allowMapEntry)
    {
        using var node = Node(ExprOrPattern(SyntaxKind.FieldAssignment));

        if (allowMapEntry && IsMapEntryKey(Kind))
        {
            node.Retag(SyntaxKind.MapEntry);
            _ = ParsePrimaryAtom();
            Expect(TokenKind.Colon, "between the map key and its value");
            SkipNewlines();
            _ = ParseExpr();
            return new FieldAssignmentInfo(IsMapEntry: true, 0, 0, IsSimpleBinder: false);
        }

        var pathStart = _pos;
        var segmentCount = ParseDottedNamePath();
        var pathEnd = _pos;
        Expect(TokenKind.Colon, "between the field name and its value");
        SkipNewlines();
        var value = ParseExpr();
        return new FieldAssignmentInfo(
            IsMapEntry: false,
            PathStart: pathStart,
            PathEnd: pathEnd,
            IsSimpleBinder: segmentCount == 1 && value.IsLeafBinderOrWildcard);
    }

    private void ParseFieldAssignmentOrIndexed()
    {
        if (AtIndexedPath())
        {
            ParseIndexedFieldAssignment();
            return;
        }

        _ = ParseFieldAssignmentInternal();
    }

    private bool AtIndexedPath()
    {
        var at = 0;
        while (IsAnyName(Peek(at).Kind))
        {
            switch (Peek(at + 1).Kind)
            {
                case TokenKind.LBracket: return true;
                case TokenKind.Dot: at += 2; continue;
                default: return false;
            }
        }
        return false;
    }

    private void ParseIndexedFieldAssignment()
    {
        using var node = Node(SyntaxKind.IndexedFieldAssignment);
        ParsePathSegment();

        while (Kind == TokenKind.Dot)
        {
            Advance();
            ParsePathSegment();
        }

        Expect(TokenKind.Colon, "between the field path and its value");
        SkipNewlines();
        _ = ParseExpr();
    }

    private void ParsePathSegment()
    {
        using var node = Node(SyntaxKind.PathSegment);
        if (!IsAnyName(Kind))
        {
            throw Error(
                $"expected a field name, found {DescribeActual(Current)}",
                Current);
        }
        Advance();

        if (Kind == TokenKind.LBracket)
        {
            using (Newlines(NewlineMode.Whitespace))
            {
                Advance();
                SkipNewlines();
                _ = ParseExpr();
                SkipNewlines();
                Expect(TokenKind.RBracket, "to close the index");
            }
        }
    }

    private int ParseDottedNamePath()
    {
        using var node = Node(SyntaxKind.FieldPath);
        if (!IsAnyName(Kind))
        {
            throw Error(
                $"expected a field name, found {DescribeActual(Current)}",
                Current,
                expected: ["Identifier"]);
        }
        Advance();
        var count = 1;

        while (Kind == TokenKind.Dot)
        {
            Advance();
            if (!IsAnyName(Kind))
            {
                throw Error(
                    $"expected a field name after `.`, found {DescribeActual(Current)}",
                    Current);
            }
            Advance();
            count++;
        }

        return count;
    }

    private int ParseCommaSep(Action parseItem, TokenKind closing)
    {
        if (Kind == closing)
            return 0;

        parseItem();
        var count = 1;
        while (TryConsumeListComma())
        {
            parseItem();
            count++;
        }
        return count;
    }

    private int ParseMemberSepTrailing(Action parseItem, TokenKind closing)
    {
        SkipNewlines();
        if (Kind == closing)
            return 0;

        parseItem();
        var count = 1;
        while (ConsumeMemberSep())
        {
            SkipNewlines();
            if (Kind == closing)
                return count; // trailing separator
            parseItem();
            count++;
        }
        return count;
    }

    private int ParseCommaSepTrailing(Action parseItem, TokenKind closing)
    {
        SkipNewlines();
        if (Kind == closing)
            return 0;

        parseItem();
        var count = 1;
        while (TryConsumeListComma())
        {
            SkipNewlines();
            if (Kind == closing)
                return count; // trailing comma
            parseItem();
            count++;
        }
        return count;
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
