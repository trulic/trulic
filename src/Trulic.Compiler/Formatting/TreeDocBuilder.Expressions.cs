using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsing;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Formatting;

internal sealed partial class TreeDocBuilder
{
    /// <param name="statementsOnly">Leaves out a function body's verification and the comments after it, as a
    /// listing of what the body runs does.</param>
    /// <param name="headerComment">A comment of the header before the block, which goes after its opening brace.</param>
    private Doc BuildBlock(SyntaxNode block, bool statementsOnly = false, Doc? headerComment = null)
    {
        if (IsRedacted(block))
            return T(DocRedaction.Placeholder);
        var children = block.ChildNodes().ToList();
        if (statementsOnly && children.FindIndex(IsVerification) is var first and >= 0)
        {
            var statements = children.Take(first).Select(s => Member(s, () => BuildStatement(s))).ToList();
            return BracedMembers(Doc.Nil, LineOf(block), statements, closing: null, spaceBeforeBrace: false);
        }
        var items = children
            .Select(s => Member(s, () => BuildStatement(s)))
            .ToList();
        // A function's verification follows its statements after one blank line.
        var verification = children.FindIndex(IsVerification);
        return BracedMembers(Doc.Nil, LineOf(block), items, Closing(block), spaceBeforeBrace: false,
            blankBefore: verification > 0 ? verification : null, headerComment: headerComment);
    }

    private static bool IsVerification(SyntaxNode node) =>
        node.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock;

    private Doc BuildStatement(SyntaxNode node)
    {
        if (IsRedacted(node))
            return T(DocRedaction.Placeholder);
        switch (node.Kind)
        {
            case SyntaxKind.LetStatement:
                var typeAnno = node.ChildNode(SyntaxKind.TypeReference) is { } type ? ": " + TypeText(type) : string.Empty;
                var value = WithoutDecisions(node).Last();
                return WithDecisions(node, Doc.Concat(T("let " + node.ChildToken(TokenKind.Identifier)!.Value + typeAnno + " = "), Expr(value)));
            case SyntaxKind.ReturnStatement:
                return WithDecisions(node, Doc.Concat(T("return "), Expr(WithoutDecisions(node).Single())));
            case SyntaxKind.RejectStatement:
                return WithDecisions(node, Doc.Concat(T("reject "), Expr(WithoutDecisions(node).Single())));
            case SyntaxKind.EmitStatement:
                return Doc.Concat(T("emit "), Expr(node.ChildNodes().Single()));
            case SyntaxKind.IfStatement:
                return BuildIfStatement(node);
            case SyntaxKind.ExpressionStatement:
                return Expr(node.ChildNodes().Single());
            case SyntaxKind.VerifyBlock:
                return BuildVerifyBlock(node);
            case SyntaxKind.VerifyForallBlock:
                return BuildForall(node);
            default:
                return Expr(node);
        }
    }

    private Doc BuildIfStatement(SyntaxNode ifs)
    {
        var nodes = WithoutDecisions(ifs).ToList();
        var doc = Doc.Concat(T("if ("), Expr(nodes[0]), WithDecisions(ifs, T(")")), T(" "), BuildBlock(nodes[1]));
        if (ifs.ChildNode(SyntaxKind.ElseClause) is { } elseClause)
        {
            var branch = WithoutDecisions(elseClause).Single();
            // A comment after the closing brace keeps its line, so `else` starts the next one.
            var comment = TrailingAtLineEnd(Closing(nodes[1]));
            doc = Doc.Concat(WithComment(doc, comment), comment is null ? T(" ") : Doc.Hardline, WithDecisions(elseClause, T("else")), T(" "), branch.Kind == SyntaxKind.IfStatement
                ? BuildIfStatement(branch)
                : BuildBlock(branch));
        }
        return doc;
    }

    /// <summary>The expression a parenthesized one holds; the formatter writes the parentheses its operators
    /// need, not the ones the source has.</summary>
    private static SyntaxNode Unwrap(SyntaxNode node)
    {
        while (node.Kind is SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern)
            node = node.ChildNodes().Single();
        return node;
    }

    private Doc Expr(SyntaxNode node)
    {
        if (IsRedacted(node))
            return T(DocRedaction.Placeholder);
        node = Unwrap(node);
        if (IsRedacted(node))
            return T(DocRedaction.Placeholder);
        switch (node.Kind)
        {
            case SyntaxKind.LiteralExpression:
            case SyntaxKind.LiteralPattern:
                return T(Literal(node));
            case SyntaxKind.NameExpression:
            case SyntaxKind.NamePattern:
            case SyntaxKind.WildcardPattern:
            case SyntaxKind.QualifiedNameExpression:
            case SyntaxKind.CasePattern:
                return T(NameText(node));
            case SyntaxKind.ItExpression:
                return T("it");
            case SyntaxKind.NoneExpression:
            case SyntaxKind.NonePattern:
                return T("None");
            case SyntaxKind.BinaryExpression:
            case SyntaxKind.BinaryPattern:
            case SyntaxKind.ComparisonPattern:
                return BuildBinary(node);
            case SyntaxKind.UnaryExpression:
            case SyntaxKind.UnaryPattern:
                var operand = node.ChildNodes().Single();
                return Doc.Concat(T(node.ChildTokens().First().Value), ParenIf(operand, NeedsParenthesesAsPostfixTarget(operand)));
            case SyntaxKind.RoundedExpression:
                return BuildRounded(node);
            case SyntaxKind.CallExpression:
            case SyntaxKind.CasePayloadPattern:
                var target = node.ChildNodes().First();
                return Doc.Concat(ParenIf(target, Prec(target) < PostfixLevel), ArgList(node.ChildNodes().Last()));
            case SyntaxKind.MemberAccessExpression:
            case SyntaxKind.MemberAccessPattern:
                var obj = node.ChildNodes().First();
                return Doc.Concat(
                    ParenIf(obj, NeedsParenthesesAsPostfixTarget(obj) || AbsorbsAFollowingDot(obj)),
                    T("." + node.ChildTokens().Last().Value));
            case SyntaxKind.IndexExpression:
                var collection = node.ChildNodes().First();
                return Doc.Concat(
                    ParenIf(collection, NeedsParenthesesAsPostfixTarget(collection)),
                    T("["), Expr(node.ChildNodes().Last()), T("]"));
            case SyntaxKind.WithExpression:
                var baseValue = node.ChildNodes().First();
                var updates = node.ChildNode(SyntaxKind.WithUpdateList)!;
                return Doc.Concat(
                    ParenIf(baseValue, Prec(baseValue) < LogicalOrLevel),
                    T(" with "),
                    BraceFields(updates, updates.ChildNodes(), Expr));
            case SyntaxKind.ConstructExpression:
            case SyntaxKind.BareConstructExpression:
            case SyntaxKind.RecordPattern:
                var type = node.ChildNode(SyntaxKind.TypeReference);
                return Doc.Concat(T(type is null ? "" : TypeText(type) + " "), ConstructFields(node.ChildNode(SyntaxKind.ConstructFieldList)!));
            case SyntaxKind.SomeExpression:
            case SyntaxKind.SomePattern:
                return node.ChildNodes().FirstOrDefault() is { } payload
                    ? Doc.Concat(T("Some("), Expr(payload), T(")"))
                    : T("Some");
            case SyntaxKind.BoundCasePattern:
                return BindingPatternDoc(node);
            case SyntaxKind.TypeCasePattern:
                return T(TypeText(node.ChildNode(SyntaxKind.TypeReference)!));
            case SyntaxKind.TernaryExpression:
                return BuildTernaryExpression(node);
            case SyntaxKind.SetExpression:
            {
                var fields = node.ChildNode(SyntaxKind.ConstructFieldList)!;
                var items = fields.ChildNodes().ToList();
                var body = HoldsLineComment(fields)
                    ? ItemLines(fields, items, Expr, separator: ",", trailingSeparator: true)
                    : DelimitedList("{", "}", items.Select(Expr).ToList(),
                        !_isFragment && HasTrailingComma(fields, TokenKind.RBrace), spaceWhenInline: true);
                return Doc.Concat(T(TypeText(node.ChildNode(SyntaxKind.TypeReference)!) + " "), body);
            }
            case SyntaxKind.ListExpression:
            case SyntaxKind.ListPattern:
            case SyntaxKind.VerifyFactSequence:
                var elements = node.ChildNodes().ToList();
                // A list of plain values, or of one element, does not break by itself.
                return IsKeptOverLines(node) || HoldsLineComment(node)
                    || elements.Count > 1 && elements.Any(HoldsBraces)
                        ? BracketList(node, elements)
                        : Doc.Concat(T("["), Doc.Join(T(", "), elements.Select(Expr).ToList()), T("]"));
            case SyntaxKind.LambdaExpression:
            {
                var lambda = (LambdaExpressionSyntax)SyntaxView.Of(node)!;
                var body = node.ChildNodes().Single();
                return Doc.Concat(
                    T(SyntaxSpelling.LambdaHead(lambda.Parameters) + " => "),
                    body.Kind == SyntaxKind.Block ? BuildBlock(body) : Expr(body));
            }
            case SyntaxKind.MatchExpression:
                return BuildMatch(node);
            case SyntaxKind.TableExpression:
                return BuildTable(node);
            case SyntaxKind.FieldAssignment:
            case SyntaxKind.FieldPattern:
            case SyntaxKind.MapEntry:
            case SyntaxKind.VerifyLabeledInput:
                return BuildFieldAssignment(node);
            case SyntaxKind.IndexedFieldAssignment:
                return BuildIndexedFieldAssignment(node);
            default:
                return T($"/* unsupported expr: {node.Kind} */");
        }
    }

    private static string Literal(SyntaxNode literal)
    {
        var tokens = literal.ChildTokens().ToList();
        var value = tokens[tokens.Count - 1];
        var text = value.Kind == TokenKind.StringLiteral ? Quote(value.Value) : value.Value;
        return tokens.Count > 1 ? "-" + text : text;
    }

    private static string NameText(SyntaxNode name)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var child in name.Children)
        {
            switch (child)
            {
                case SyntaxNode { Kind: SyntaxKind.TypeArgumentList } args:
                    sb.Append('<')
                        .Append(string.Join(", ", args.ChildNodes(SyntaxKind.TypeReference).Select(TypeText)))
                        .Append('>');
                    break;
                case SyntaxToken { Kind: TokenKind.Dot }:
                    sb.Append('.');
                    break;
                case SyntaxToken { Kind: TokenKind.Newline }:
                    break;
                case SyntaxToken token:
                    sb.Append(token.Value);
                    break;
            }
        }
        return sb.ToString();
    }

    private Doc BindingPatternDoc(SyntaxNode binding)
    {
        var head = Unwrap(binding.ChildNodes().First());
        var name = binding.ChildToken(TokenKind.Identifier)!.Value;
        if (binding.ChildNode(SyntaxKind.ArgumentList) is { } args)
            return Doc.Concat(Expr(head), T(" " + name), ArgList(args));
        if (binding.ChildNode(SyntaxKind.ConstructFieldList) is { } fields)
            return Doc.Concat(T(CaseTypeText(head) + " " + name + " "), ConstructFields(fields));
        if (head.Kind is SyntaxKind.CasePayloadPattern or SyntaxKind.CallExpression)
            return Doc.Concat(Expr(head.ChildNodes().First()), T(" " + name), ArgList(head.ChildNodes().Last()));
        if (head.Kind is SyntaxKind.RecordPattern or SyntaxKind.ConstructExpression
            && head.ChildNode(SyntaxKind.TypeReference) is { } type)
            return Doc.Concat(T(TypeText(type) + " " + name + " "), ConstructFields(head.ChildNode(SyntaxKind.ConstructFieldList)!));
        return Doc.Concat(Expr(head), T(" " + name));
    }

    // The type a case head names when a record payload follows its binder: a type case keeps its type
    // arguments, a dotted name does not.
    private static string CaseTypeText(SyntaxNode head) =>
        head.Kind == SyntaxKind.TypeCasePattern
            ? TypeText(head.ChildNode(SyntaxKind.TypeReference)!)
            : string.Join(".", head.ChildTokens().Where(t => t.Kind != TokenKind.Dot).Select(t => t.Value));

    private Doc ConstructFields(SyntaxNode list) => BraceFields(
        list, list.ChildNodes(), item => item.Kind == SyntaxKind.FieldExpectation ? BuildPatternItem(item) : BuildFieldAssignment(item));

    private Doc BuildTernaryExpression(SyntaxNode ternary)
    {
        var nodes = ternary.ChildNodes().ToList();
        return Doc.Concat(
            TernaryPart(nodes[0]),
            T(" ? "),
            TernaryPart(nodes[1]),
            T(" : "),
            TernaryPart(nodes[2]));
    }

    private Doc TernaryPart(SyntaxNode part) =>
        ParenIf(part, Unwrap(part).Kind is SyntaxKind.TernaryExpression or SyntaxKind.RoundedExpression or SyntaxKind.LambdaExpression);

    private Doc BuildBinary(SyntaxNode b)
    {
        // A comparison pattern in a field or payload position, `Width: > 3`.
        if (b.Kind == SyntaxKind.ComparisonPattern || _patternDepth > 0 && IsLeadingOperatorPattern(b))
            return BuildPattern(b);
        var (left, op, right) = BinaryParts(b);
        var p = OpPrec(op);
        var leftDoc = ParenIf(left!, Prec(left!) < p || IsBlockBodied(left!) || IsAdditiveRoundedOperand(op, left!));
        var rightDoc = ParenIf(right, Prec(right) <= p || IsBlockBodied(right) || IsAdditiveRoundedOperand(op, right));
        return Doc.Concat(leftDoc, T(" " + op + " "), rightDoc);
    }

    /// <summary>The operands and operator of a binary node; a comparison pattern, <c>&gt; 3</c>, has no left
    /// operand.</summary>
    private static (SyntaxNode? Left, string Op, SyntaxNode Right) BinaryParts(SyntaxNode b)
    {
        var nodes = b.ChildNodes().ToList();
        var op = b.ChildTokens().First(t => t.Kind != TokenKind.Newline).Value;
        return nodes.Count == 1 ? (null, op, nodes[0]) : (nodes[0], op, nodes[1]);
    }

    private static bool IsLeadingOperatorPattern(SyntaxNode node)
    {
        node = Unwrap(node);
        if (node.Kind == SyntaxKind.ComparisonPattern)
            return true;
        if (node.Kind is not (SyntaxKind.BinaryExpression or SyntaxKind.BinaryPattern))
            return false;
        var (left, op, _) = BinaryParts(node);
        return left is not null && IsRelationalOperator(op) && IsUnderscore(Unwrap(left));
    }

    private static bool IsUnderscore(SyntaxNode node) =>
        node.Kind is SyntaxKind.WildcardPattern or SyntaxKind.NameExpression or SyntaxKind.NamePattern
        && node.ChildTokens().Count() == 1 && node.ChildTokens().First().Kind == TokenKind.Underscore;

    private static bool IsRelationalOperator(string op) => op is "<" or "<=" or ">" or ">=";

    private Doc BuildRounded(SyntaxNode r)
    {
        var operand = r.ChildNodes().First();
        var operandDoc = ParenIf(operand, Prec(operand) < 6 || IsBlockBodied(operand));
        var mode = r.ChildTokens().Where(t => t.Kind != TokenKind.Newline).ElementAt(1).Value;
        Doc target;
        if (r.ChildToken(TokenKind.By) is not null)
        {
            target = Doc.Concat(T($" rounded {mode} by "), Expr(r.ChildNodes().Last()));
        }
        else
        {
            var places = int.Parse(r.ChildToken(TokenKind.IntegerLiteral)!.Value, System.Globalization.CultureInfo.InvariantCulture);
            target = T($" rounded {mode} to {places.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        }
        return Doc.Concat(operandDoc, target);
    }

    private Doc BuildMatch(SyntaxNode mt)
    {
        var header = Doc.Concat(T(mt.ChildToken(TokenKind.Fold) is null ? "match " : "fold "), Expr(mt.ChildNodes().First()));
        var arms = mt.ChildNodes(SyntaxKind.MatchArm).Select(a => Member(a, () => BuildMatchArm(a))).ToList();
        return BracedMembers(header, LineOf(mt), arms, Closing(mt));
    }

    /// <summary>The doc of a match arm; with <paramref name="elideBlock"/>, a block body shows as
    /// <c>{ … }</c>.</summary>
    private Doc BuildMatchArm(SyntaxNode arm, bool elideBlock = false)
    {
        var nodes = WithoutDecisions(arm).ToList();
        var guardClause = arm.ChildNode(SyntaxKind.GuardClause);
        var head = BuildArmPattern(nodes[0], hasGuard: guardClause is not null);
        Doc guard;
        if (guardClause is not null)
        {
            var guardExpr = guardClause.ChildNodes().Single();
            var wrapGuard = EndsWithUnpayloadedWhenBinder(nodes[0])
                && FirstEmittedToken(guardExpr)?.Kind is TokenKind.Minus or TokenKind.LBracket;
            guard = wrapGuard
                ? Doc.Concat(T(" when ("), Expr(guardExpr), T(")"))
                : Doc.Concat(T(" when "), Expr(guardExpr));
        }
        else
        {
            guard = Doc.Nil;
        }
        var body = nodes[nodes.Count - 1];
        var bodyDoc = body.Kind != SyntaxKind.Block ? Doc.Concat(T(" "), BuildStatement(body))
            : elideBlock ? T(" { … }")
            : Doc.Concat(T(" "), BuildBlock(body));
        return WithDecisions(arm, Doc.Concat(head, guard, T(" =>"), bodyDoc));
    }

    private Doc BuildArmPattern(SyntaxNode pattern, bool hasGuard)
    {
        if (IsRedacted(pattern))
            return T(DocRedaction.Placeholder);
        var unwrapped = Unwrap(pattern);
        if (IsRedacted(unwrapped))
            return T(DocRedaction.Placeholder);
        if (!hasGuard
            && unwrapped.Kind == SyntaxKind.BoundCasePattern
            && unwrapped.ChildToken(TokenKind.Identifier)?.Value == "when"
            && EmittedBindingPayload(unwrapped).Args is { } args
            && !ArgListHasPayloadMarker(args))
        {
            return Doc.Concat(T("("), BuildPattern(unwrapped), T(")"));
        }
        return BuildPattern(pattern);
    }

    private static (SyntaxNode? Args, SyntaxNode? Fields) EmittedBindingPayload(SyntaxNode binding)
    {
        if (binding.ChildNode(SyntaxKind.ArgumentList) is { } args)
            return (args, null);
        if (binding.ChildNode(SyntaxKind.ConstructFieldList) is { } fields)
            return (null, fields);
        var head = Unwrap(binding.ChildNodes().First());
        if (head.Kind is SyntaxKind.CasePayloadPattern or SyntaxKind.CallExpression)
            return (head.ChildNodes().Last(), null);
        if (head.Kind is SyntaxKind.RecordPattern or SyntaxKind.ConstructExpression
            && head.ChildNode(SyntaxKind.TypeReference) is not null)
            return (null, head.ChildNode(SyntaxKind.ConstructFieldList));
        return (null, null);
    }

    private static bool ArgListHasPayloadMarker(SyntaxNode argList)
    {
        var items = argList.ChildNodes().ToList();
        if (items.Count > 1)
            return true;
        if (items.Count == 0)
            return false;
        var single = Unwrap(items[0]);
        return single.Kind is SyntaxKind.ComparisonPattern or SyntaxKind.WildcardPattern or SyntaxKind.FieldAssignment
            || IsLeadingOperatorPattern(single);
    }

    private static bool EndsWithUnpayloadedWhenBinder(SyntaxNode pattern)
    {
        var unwrapped = Unwrap(pattern);
        if (unwrapped.Kind != SyntaxKind.BoundCasePattern
            || unwrapped.ChildToken(TokenKind.Identifier)?.Value != "when")
            return false;
        var (args, fields) = EmittedBindingPayload(unwrapped);
        return args is null && fields is null;
    }

    private SyntaxToken? FirstEmittedToken(SyntaxNode node)
    {
        while (true)
        {
            if (IsRedacted(node))
                return null;
            node = Unwrap(node);
            if (IsRedacted(node))
                return null;
            var first = node.Children.Count > 0 ? node.Children[0] : null;
            if (first is SyntaxToken tok)
                return tok;
            if (first is SyntaxNode child)
            {
                node = child;
                continue;
            }
            return null;
        }
    }

    private Doc BuildTable(SyntaxNode tb)
    {
        var inputs = tb.ChildNode(SyntaxKind.TableInputList)!.ChildNodes().Select(Expr).ToList();
        // The retired `table` keyword keeps its spelling; `trulic compile fix` rewrites it (TRULIC2225).
        var keyword = tb.FirstToken()?.Value ?? "match";
        var header = Doc.Concat(T(keyword + " ("), Doc.Join(T(", "), inputs), T(")"));
        var rows = tb.ChildNodes(SyntaxKind.TableRow).Select(r => Member(r, () => BuildTableRow(r))).ToList();
        return BracedMembers(header, LineOf(tb), rows, Closing(tb));
    }

    private Doc BuildTableRow(SyntaxNode row)
    {
        var patterns = row.ChildNode(SyntaxKind.TablePatternList)!.ChildNodes().Select(BuildPattern).ToList();
        var head = Doc.Concat(T("("), Doc.Join(T(", "), patterns), T(")"));
        var result = WithoutDecisions(row).Last();
        return WithDecisions(row, Doc.Concat(head, T(" => "), result.Kind == SyntaxKind.RejectStatement ? BuildStatement(result) : Expr(result)));
    }

    private Doc BuildPattern(SyntaxNode pattern)
    {
        if (IsRedacted(pattern))
            return T(DocRedaction.Placeholder);
        pattern = Unwrap(pattern);
        if (IsRedacted(pattern))
            return T(DocRedaction.Placeholder);
        if (IsLeadingOperatorPattern(pattern))
        {
            var (_, op, operand) = BinaryParts(pattern);
            return Doc.Concat(T(op + " "), ParenIf(operand, NeedsParenthesesAsComparisonOperand(operand)));
        }
        _patternDepth++;
        try
        {
            return Expr(pattern);
        }
        finally
        {
            _patternDepth--;
        }
    }

    private int _patternDepth;

    private static bool NeedsParenthesesAsComparisonOperand(SyntaxNode operand)
    {
        operand = Unwrap(operand);
        switch (operand.Kind)
        {
            case SyntaxKind.MemberAccessExpression or SyntaxKind.MemberAccessPattern:
                var obj = operand.ChildNodes().First();
                return !(NeedsParenthesesAsPostfixTarget(obj) || AbsorbsAFollowingDot(obj))
                    && NeedsParenthesesAsComparisonOperand(obj);
            case SyntaxKind.IndexExpression:
                var collection = operand.ChildNodes().First();
                return !NeedsParenthesesAsPostfixTarget(collection) && NeedsParenthesesAsComparisonOperand(collection);
            case SyntaxKind.CallExpression or SyntaxKind.CasePayloadPattern:
                var target = operand.ChildNodes().First();
                return !(Prec(target) < PostfixLevel) && NeedsParenthesesAsComparisonOperand(target);
            case SyntaxKind.LiteralExpression or SyntaxKind.LiteralPattern:
                return false;
            // `< -1`: a sign on a numeric literal reads as the operand.
            case SyntaxKind.UnaryExpression when operand.ChildToken(TokenKind.Minus) is not null
                && operand.ChildNodes().SingleOrDefault() is { Kind: SyntaxKind.LiteralExpression } literal
                && literal.FirstToken()?.Kind is TokenKind.IntegerLiteral or TokenKind.DecimalLiteral or TokenKind.HexLiteral:
                return false;
            case SyntaxKind.NameExpression or SyntaxKind.NamePattern or SyntaxKind.WildcardPattern
                or SyntaxKind.QualifiedNameExpression or SyntaxKind.CasePattern:
                return IsQualified(operand) ? false : !(operand.FirstToken() is { } first && Parser.ReadsAsAName(first.Kind));
            case SyntaxKind.ConstructExpression or SyntaxKind.BareConstructExpression or SyntaxKind.RecordPattern:
            case SyntaxKind.ItExpression:
                return false;
            default:
                return true;
        }
    }

    private Doc BuildFieldAssignment(SyntaxNode fa)
    {
        if (fa.Kind == SyntaxKind.MapEntry)
        {
            var nodes = fa.ChildNodes().ToList();
            return Doc.Concat(Expr(nodes[0]), T(": "), Expr(nodes[1]));
        }
        var path = fa.ChildNode(SyntaxKind.FieldPath) is { } written
            ? FieldPath(written)
            : fa.ChildTokens().First(t => t.Kind is TokenKind.Identifier or TokenKind.TypeIdentifier).Value;
        return Doc.Concat(T(path + ": "), Expr(fa.ChildNodes().Last()));
    }

    private Doc BuildIndexedFieldAssignment(SyntaxNode fa)
    {
        var segments = new List<Doc>();
        foreach (var s in fa.ChildNodes(SyntaxKind.PathSegment))
        {
            var seg = T(s.ChildTokens().First().Value);
            if (s.ChildNodes().FirstOrDefault() is { } index)
                seg = Doc.Concat(seg, T("["), Expr(index), T("]"));
            segments.Add(seg);
        }
        return Doc.Concat(Doc.Join(T("."), segments), T(": "), Expr(fa.ChildNodes().Last()));
    }

    private Doc ArgList(SyntaxNode list)
    {
        var args = list.ChildNodes().Where(a => a.Kind != SyntaxKind.HistoryState).ToList();
        if (args.Count == 0)
            return T("()");
        return Doc.Concat(T("("), Doc.Join(T(", "), args.Select(Expr).ToList()), T(")"));
    }

    /// <summary>Whether a comma-separated list ends with a comma before its <paramref name="closing"/>
    /// token.</summary>
    private static bool HasTrailingComma(SyntaxNode list, TokenKind closing)
    {
        var children = list.Children;
        var i = children.Count - 1;
        while (i >= 0 && !(children[i] is SyntaxToken token && token.Kind == closing))
            i--;
        for (i--; i >= 0; i--)
        {
            if (children[i] is SyntaxToken { Kind: TokenKind.Newline })
                continue;
            return children[i] is SyntaxToken { Kind: TokenKind.Comma };
        }
        return false;
    }

    /// <summary>Whether a braced list holds a line break between its braces: the formatter keeps such a list one
    /// item per line.</summary>
    private static bool IsWrittenMultiline(SyntaxNode list) =>
        list.Children.Any(child => child is SyntaxToken { Kind: TokenKind.Newline });

    /// <summary>A braced item list: commas between items on one line, a line break and no comma between items on
    /// separate lines.</summary>
    private static Doc BraceFields(IReadOnlyList<Doc> items, bool forceBreak) =>
        DelimitedList("{", "}", items, forceBreak, spaceWhenInline: true, commasWhenBroken: false);

    /// <summary>As <see cref="BraceFields(IReadOnlyList{Doc}, bool)"/> for the braced <paramref name="list"/>, whose
    /// <paramref name="items"/> are its nodes. A list written over lines keeps the comments on its own lines before
    /// an item or the closing brace, and a comment after an item.</summary>
    private Doc BraceFields(SyntaxNode list, IEnumerable<SyntaxNode> items, Func<SyntaxNode, Doc> build)
    {
        // A comment of the member that waits above the list goes to the member's end, so the list takes no comment
        // that would then stand before it.
        if (!IsWrittenMultiline(list) || CommentWaitsAbove(LineOf(list.FirstToken()!))
            || list.ChildToken(TokenKind.LBrace) is { } brace && OwnLineCommentWaitsBefore(brace))
            return BraceFields(items.Select(build).ToList(), forceBreak: IsWrittenMultiline(list));
        return ItemLines(list, items.ToList(), build, separator: "", trailingSeparator: false);
    }

    /// <summary>A bracketed item list: on one line, or one item per line with a comma after each. A trailing comma or a
    /// comment that ends a line inside the list keeps it over lines.</summary>
    private Doc BracketList(SyntaxNode list, IEnumerable<SyntaxNode> items) =>
        HoldsLineComment(list)
            ? ItemLines(list, items.ToList(), Expr, separator: ",", trailingSeparator: true)
            : DelimitedList("[", "]", items.Select(Expr).ToList(), IsKeptOverLines(list), spaceWhenInline: false);

    // A fragment is quoted, often on one line, so it takes neither its author's line breaks nor their comments.
    private bool IsKeptOverLines(SyntaxNode list) => !_isFragment && HasTrailingComma(list, TokenKind.RBracket);

    /// <summary>The items of <paramref name="list"/>, one per line, with the comments on lines of their own before an
    /// item or the closing token, and the comments after an item.</summary>
    private Doc ItemLines(
        SyntaxNode list, List<SyntaxNode> items, Func<SyntaxNode, Doc> build, string separator, bool trailingSeparator)
    {
        var (open, close) = Delimiters(list);
        var header = TrailingAtLineEnd(open);
        var opening = WithComment(T(open.Value), header);
        var entries = new List<Doc>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!CommentWaitsAbove(LineOf(First(item))))
                entries.AddRange(TakeLeading(First(item)).Where(line => !IsBlankEntry(line)));
            var doc = build(item);
            if (trailingSeparator || i < items.Count - 1)
                doc = Doc.Concat(doc, T(separator));
            entries.Add(WithComment(doc, TrailingAtLineEnd(item.LastToken()!)));
        }
        if (!CommentWaitsAbove(LineOf(close)))
            entries.AddRange(TakeLeading(close).Where(line => !IsBlankEntry(line)));
        if (entries.Count == 0)
            return header is null ? T(open.Value + " " + close.Value) : Doc.Concat(opening, Doc.Hardline, T(close.Value));
        return Doc.Concat(opening, Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, entries))), Doc.Hardline, T(close.Value));
    }

    private static (SyntaxToken Open, SyntaxToken Close) Delimiters(SyntaxNode list) => (
        list.ChildTokens().First(t => t.Kind is TokenKind.LBrace or TokenKind.LBracket or TokenKind.LParen),
        list.ChildTokens().Last(t => t.Kind is TokenKind.RBrace or TokenKind.RBracket or TokenKind.RParen));

    /// <summary>Whether a comment that this list can take stands at the end of a line, or on a line of its own, between
    /// the delimiters of <paramref name="list"/>.</summary>
    private bool HoldsLineComment(SyntaxNode list)
    {
        var (open, close) = Delimiters(list);
        if (_isFragment || LineOf(open) == LineOf(close) || CommentWaitsAbove(LineOf(open)) || OwnLineCommentWaitsBefore(open))
            return false;
        var direct = list.ChildNodes().Select(item => item.LastToken()).Append(open).ToList();
        for (var i = IndexOf(open); i < IndexOf(close); i++)
        {
            // The trivia after a comma belongs to the item before it.
            var owner = _tokens[i].Kind == TokenKind.Comma && i > 0 ? _tokens[i - 1] : _tokens[i];
            if (_tokens[i].TrailingTrivia.Any(piece => piece.IsComment) && direct.Contains(owner))
                return true;
        }
        return list.ChildNodes().Select(First).Append(close)
            .Any(token => token.LeadingTrivia.Any(piece => piece.IsComment));
    }

    /// <summary>Whether <paramref name="node"/> holds a part in braces, such as a construction, which can spread over
    /// lines.</summary>
    private static bool HoldsBraces(SyntaxNode node) =>
        node.DescendantNodesAndSelf().Any(n => n.Kind is SyntaxKind.ConstructFieldList or SyntaxKind.WithUpdateList
            or SyntaxKind.MatchExpression or SyntaxKind.TableExpression or SyntaxKind.Block);

    /// <summary>The comments on the line of <paramref name="token"/> that no member took, when a line break follows
    /// the token or its comma; null otherwise. A comment keeps its line and its order, so a block comment before code
    /// on the line moves to the end of the line.</summary>
    private Doc? TrailingAtLineEnd(SyntaxToken token)
    {
        var next = IndexOf(token) + 1;
        if (next < _tokens.Count && _tokens[next].Kind is TokenKind.Comma)
            next++;
        var line = LineOf(token);
        return next < _tokens.Count && _tokens[next].Kind is TokenKind.Newline && !CommentWaitsAbove(line)
            ? TakeTrailing(line)
            : null;
    }

    private static Doc DelimitedList(string open, string close, IReadOnlyList<Doc> items, bool forceBreak, bool spaceWhenInline,
        bool commasWhenBroken = true)
    {
        if (items.Count == 0)
            return T(spaceWhenInline ? open + " " + close : open + close);

        var brokenComma = commasWhenBroken ? T(",") : Doc.Nil;
        if (forceBreak)
        {
            return Doc.Concat(
                T(open),
                Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Concat(brokenComma, Doc.Hardline), items), brokenComma)),
                Doc.Hardline,
                T(close));
        }

        var gap = spaceWhenInline ? Doc.Line : Doc.Softline;
        var inner = Doc.Concat(
            T(open),
            Doc.Indent(Doc.Concat(gap, Doc.Join(Doc.Concat(Doc.IfBreak(brokenComma, T(",")), Doc.Line), items), Doc.IfBreak(brokenComma, Doc.Nil))),
            gap,
            T(close));
        return Doc.Group(inner);
    }

    private Doc ParenIf(SyntaxNode node, bool parenthesize) =>
        parenthesize ? Doc.Concat(T("("), Expr(node), T(")")) : Expr(node);

    private const int AdditiveLevel = 5;

    private const int LogicalOrLevel = 1;

    private const int PostfixLevel = 100;

    private static bool NeedsParenthesesAsPostfixTarget(SyntaxNode node) =>
        Prec(node) < PostfixLevel || IsBlockBodied(node);

    private static bool IsBlockBodied(SyntaxNode node) =>
        Unwrap(node).Kind is SyntaxKind.MatchExpression or SyntaxKind.TableExpression;

    private static bool IsQualified(SyntaxNode name) => name.ChildTokens().Count(t => t.Kind != TokenKind.Dot) > 1
        || name.ChildNode(SyntaxKind.TypeArgumentList) is not null;

    // The lexer already read the name's first token, so its kind decides; no name is lexed again.
    private static bool StartsAQualifiedName(SyntaxNode name) =>
        name.FirstToken() is { } first && Parser.StartsAQualifiedName(first.Kind);

    private static bool AbsorbsAFollowingDot(SyntaxNode node)
    {
        node = Unwrap(node);
        return node.Kind switch
        {
            SyntaxKind.QualifiedNameExpression => true,
            SyntaxKind.CasePattern => IsQualified(node) || StartsAQualifiedName(node),
            SyntaxKind.NameExpression or SyntaxKind.NamePattern or SyntaxKind.WildcardPattern => StartsAQualifiedName(node),
            _ => false,
        };
    }

    private static int Prec(SyntaxNode node)
    {
        node = Unwrap(node);
        return node.Kind switch
        {
            SyntaxKind.BinaryExpression or SyntaxKind.BinaryPattern or SyntaxKind.ComparisonPattern
                or SyntaxKind.FieldComparisonExpectation => OpPrec(BinaryParts(node).Op),
            SyntaxKind.UnaryExpression or SyntaxKind.UnaryPattern => 7,
            SyntaxKind.RoundedExpression => 5,
            SyntaxKind.WithExpression => 0,
            SyntaxKind.TernaryExpression => -1,
            SyntaxKind.LambdaExpression => -2,
            _ => PostfixLevel,
        };
    }

    private static bool IsAdditiveRoundedOperand(string op, SyntaxNode operand) =>
        Unwrap(operand).Kind == SyntaxKind.RoundedExpression && op is "+" or "-";

    private static int OpPrec(string op) => op switch
    {
        "||" => 1,
        "&&" => 2,
        "==" or "!=" => 3,
        "<" or "<=" or ">" or ">=" => 4,
        "+" or "-" => 5,
        _ => 6, // *, /
    };
}
