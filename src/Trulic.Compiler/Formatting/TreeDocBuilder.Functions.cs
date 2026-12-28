using System.Text;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsing;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Formatting;

internal sealed partial class TreeDocBuilder
{
    private enum FunctionSpecCategory
    {
        Because,
        Rejects,
        Capabilities,
        Fulfills,
        Check,
        Verify,
        Forall,
    }

    private static FunctionSpecCategory? SpecCategory(SyntaxKind kind) => kind switch
    {
        SyntaxKind.BecauseClause => FunctionSpecCategory.Because,
        SyntaxKind.RejectsClause => FunctionSpecCategory.Rejects,
        SyntaxKind.UsingClause => FunctionSpecCategory.Capabilities,
        SyntaxKind.FulfillsClause => FunctionSpecCategory.Fulfills,
        SyntaxKind.CheckClause => FunctionSpecCategory.Check,
        SyntaxKind.VerifyBlock => FunctionSpecCategory.Verify,
        SyntaxKind.VerifyForallBlock => FunctionSpecCategory.Forall,
        _ => null,
    };

    private Doc BuildFunction(SyntaxNode f)
    {
        var kind = f.ChildToken(TokenKind.Pure) is not null ? "pure "
            : f.ChildToken(TokenKind.Contextual) is not null ? "contextual "
            : f.ChildToken(TokenKind.Public) is not null ? "public extern "
            : "extern ";
        var prefix = PrivatePrefix(f) + kind;

        var children = f.ChildNodes().ToList();
        var parameters = f.ChildNode(SyntaxKind.ParameterList)!;
        var function = new FunctionDeclarationSyntax(f);
        var tags = TagLines(function.Tags.Select(tag => tag.Node));
        var returnTags = string.Concat(function.ReturnTags
            .Select(t => SyntaxSpelling.Spell(t.Node) + " "));
        var returnType = f.ChildNode(SyntaxKind.TypeReference)!;
        var header = Doc.Concat(
            T(prefix + NameOf(f)),
            ParamList(parameters),
            T(": " + returnTags + TypeText(returnType)));
        var headerComment = TrailingAtLineEnd(returnType.LastToken()!);

        var pending = children
            .Select((node, index) => (Node: node, Index: index, Category: SpecCategory(node.Kind)))
            .Where(item => item.Category is not null && !IsEmptyUsing(item.Node))
            .Select(item => (item.Node, Category: item.Category!.Value, item.Index, Line: LineOf(First(item.Node))))
            .OrderBy(item => item.Line).ThenBy(item => item.Category).ThenBy(item => item.Index)
            .ToList();

        var captured = new List<(FunctionSpecCategory Category, int Index, List<Doc> Leading, Doc Content, List<int> Comments)>();
        foreach (var item in pending)
        {
            var mark = _taken.Count;
            var leading = TakeLeading(First(item.Node));
            var outer = _memberStart;
            _memberStart = item.Node.Span.Start;
            var content = BuildFunctionSpec(item.Node);
            _memberStart = outer;
            var trailing = Joined(
                TakeTrailing(SelfLine(item.Node)),
                TakeTrailingAtEnd(item.Node.LastToken()!, SelfLine(item.Node)));
            captured.Add((item.Category, item.Index, leading, WithComment(content, trailing), _taken.GetRange(mark, _taken.Count - mark)));
        }

        var written = captured.OrderBy(item => item.Category).ThenBy(item => item.Index).ToList();
        RecordOrder(written.Select(item => item.Comments).ToList());

        var spec = new List<Doc>();
        foreach (var item in written)
        {
            AppendMemberLeading(spec, item.Leading, isFirst: spec.Count == 0);
            spec.Add(item.Content);
        }

        var body = f.ChildNode(SyntaxKind.Block);
        var doc = body is null ? WithDecisions(f, header) : header;
        if (spec.Count > 0 || body is null)
            doc = WithComment(doc, headerComment);
        if (spec.Count > 0)
            doc = Doc.Concat(doc, Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, spec))));
        // A body opens on the signature's line, unless clauses come between them.
        if (body is not null)
            doc = spec.Count > 0
                ? Doc.Concat(doc, Doc.Hardline, WithDecisions(f, Doc.Nil), BuildBlock(body))
                : Doc.Concat(WithDecisions(f, doc), T(" "), BuildBlock(body, headerComment: headerComment));

        return WithDocAndTags(f, doc, tags);
    }

    private Doc BuildFunctionSpec(SyntaxNode node) => node.Kind switch
    {
        SyntaxKind.BecauseClause => T("because " + Quote(node.ChildToken(TokenKind.StringLiteral)!.Value)),
        SyntaxKind.RejectsClause => T("rejects " + string.Join(" | ", node.ChildNodes(SyntaxKind.TypeReference).Select(TypeText))),
        SyntaxKind.UsingClause => T(UsingText(node)),
        SyntaxKind.FulfillsClause => FulfillsClause(node),
        SyntaxKind.CheckClause => BuildCheckClause(node),
        SyntaxKind.VerifyBlock => BuildVerifyBlock(node),
        _ => BuildForall(node),
    };

    // `using []` names no capability, and the formatter leaves it out.
    private static bool IsEmptyUsing(SyntaxNode node) =>
        node.Kind == SyntaxKind.UsingClause && !node.ChildTokens(TokenKind.TypeIdentifier).Any();

    private static string UsingText(SyntaxNode clause) =>
        "using [" + string.Join(", ", clause.ChildTokens(TokenKind.TypeIdentifier).Select(t => t.Value)) + "]";

    private Doc ParamList(SyntaxNode list)
    {
        var parameters = list.ChildNodes(SyntaxKind.Parameter).ToList();
        if (parameters.Count == 0)
            return T("()");
        if (HoldsLineComment(list))
            return ItemLines(list, parameters, BuildParam, separator: ",", trailingSeparator: false);
        var items = parameters.Select(BuildParam).ToList();
        var inner = Doc.Concat(
            T("("),
            Doc.Indent(Doc.Concat(Doc.Softline, Doc.Join(Doc.Concat(T(","), Doc.Line), items))),
            Doc.Softline,
            T(")"));
        return Doc.Group(inner);
    }

    private static Doc BuildParam(SyntaxNode p)
    {
        var name = p.ChildTokens().First(t => t.Kind is TokenKind.Identifier or TokenKind.TypeIdentifier).Value;
        var tags = string.Concat(p.ChildNodes(SyntaxKind.TagApplication)
            .Select(t => SyntaxSpelling.Spell(t) + " "));
        return T(name + ": " + tags + TypeText(p.ChildNode(SyntaxKind.TypeReference)!));
    }

    private static Doc FulfillsClause(SyntaxNode clause) =>
        T("fulfills(" + string.Join(", ", clause.ChildTokens(TokenKind.StringLiteral).Select(r => Quote(r.Value))) + ")");

    private Doc BuildCheckClause(SyntaxNode c) => WithDecisions(c, CheckText(c));

    private Doc CheckText(SyntaxNode c)
    {
        var expressions = c.ChildNodes().Where(n => n.Kind != SyntaxKind.BecauseClause).ToList();
        var condition = expressions[0];
        var error = expressions[1];
        var label = c.ChildTokens(TokenKind.StringLiteral).FirstOrDefault();
        var head = label is null ? T("check ") : T("check " + Quote(label.Value) + " ");
        var conditionDoc = label is not null && ContinuesTheLabel(condition)
            ? Doc.Concat(T("("), Expr(condition), T(")"))
            : Expr(condition);
        var conditionComment = TrailingAtLineEnd(condition.LastToken()!);
        var main = Doc.Group(Doc.Concat(
            head,
            WithComment(conditionDoc, conditionComment),
            Doc.Indent(Doc.Concat(conditionComment is null ? Doc.Line : Doc.Hardline, T("rejects "), Expr(error)))));

        if (c.ChildNode(SyntaxKind.BecauseClause) is not { } because)
            return main;

        return Doc.Concat(WithComment(main, TrailingAtLineEnd(error.LastToken()!)), Doc.Indent(Doc.Concat(Doc.Hardline,
            T("because " + Quote(because.ChildToken(TokenKind.StringLiteral)!.Value)))));
    }

    private TreeDocBuilder? _scratch;

    // Whether the condition, as printed, would read as part of the label before it.
    private bool ContinuesTheLabel(SyntaxNode condition)
    {
        _scratch ??= new TreeDocBuilder(_tree);
        var printed = DocPrinter.Print(_scratch.Expr(condition), FormattingOptions.Default).TrimEnd('\n');
        var lexed = Lexer.Tokenize(printed);
        return lexed.Diagnostics.Count > 0
            || lexed.Tokens.Count == 0
            || Parser.StringContinuesAsCondition(lexed.Tokens[0]);
    }

    private Doc BuildVerifyBlock(SyntaxNode v) => WithDocAndTags(v, BuildVerifyBlockBody(v));

    private Doc BuildVerifyBlockBody(SyntaxNode v)
    {
        var header = T("verify " + Quote(v.ChildToken(TokenKind.StringLiteral)!.Value));
        if (v.ChildNode(SyntaxKind.FulfillsClause) is { } fulfills)
            header = Doc.Concat(header, T(" "), FulfillsClause(fulfills));
        if (v.ChildNode(SyntaxKind.BecauseClause) is { } reason)
            header = Doc.Concat(header, T(" because " + Quote(reason.ChildToken(TokenKind.StringLiteral)!.Value)));
        header = WithDecisions(v, header);
        var assertions = v.ChildNodes(SyntaxKind.VerifyRow).ToList();
        // A block of one row and no comment stays on one line when it fits.
        if (assertions is [var only]
            && v.ChildToken(TokenKind.LBrace) is { } open
            && Closing(v) is { } close
            && SyntaxEdits.CommentIn(_tree, open.Span.End, close.Span.Start) is null)
            return Doc.Group(Doc.Concat(
                header, T(" {"), Doc.Indent(Doc.Concat(Doc.Line, BuildAssertion(only))), Doc.Line, T("}")));
        var rows = assertions.Select(a => Member(a, () => BuildAssertion(a))).ToList();
        return BracedMembers(header, SelfLine(v), rows, Closing(v));
    }

    /// <summary>The doc of a verify row; with <paramref name="bareInput"/>, a row of inputs shows its first
    /// input without the parentheses, as a type alias's row is quoted.</summary>
    private Doc BuildAssertion(SyntaxNode row, bool bareInput = false) => WithDecisions(row, AssertionText(row, bareInput));

    private Doc AssertionText(SyntaxNode row, bool bareInput)
    {
        if (row.ChildNode(SyntaxKind.AssertExpectation) is { } law)
            return Doc.Concat(T("assert "), Expr(law.ChildNodes().Single()));
        Doc inputs;
        if (bareInput && row.ChildNode(SyntaxKind.VerifyInputList) is { } values)
        {
            inputs = VerifyInputs(values).FirstOrDefault() is { } value ? Expr(value) : T("()");
        }
        else if (row.ChildNode(SyntaxKind.VerifyInputList) is { } list)
        {
            var items = VerifyInputs(list).Where(a => a.Kind != SyntaxKind.HistoryState).Select(Expr).ToList();
            var head = list.ChildToken(TokenKind.It) is not null ? T("it(") : T("(");
            inputs = Doc.Concat(head, Doc.Join(T(", "), items), T(")"));
        }
        else
        {
            var first = row.ChildNodes().First();
            inputs = Expr(first);
            if (row.ChildNode(SyntaxKind.VerifyFromClause) is { } from)
            {
                var seed = from.ChildNodes().Single();
                inputs = Doc.Concat(inputs, T(" from "), ParenIf(seed, Prec(seed) < PostfixLevel));
            }
        }

        if (row.FirstToken() is { Kind: TokenKind.Then or TokenKind.And } step)
        {
            var prefix = step.Kind == TokenKind.And ? "and " + row.ChildToken(TokenKind.TypeIdentifier)!.Value : "then ";
            inputs = Doc.Concat(T(prefix), inputs);
        }
        var expectation = row.ChildNodes().Last(node => node.Kind is not (SyntaxKind.FlowGiven or SyntaxKind.FlowExpect or SyntaxKind.DecisionGroup));
        var result = Doc.Concat(inputs, T(" "), BuildExpectation(expectation));
        return WithClauses(result, row, withUpdates: false);
    }

    private static IEnumerable<SyntaxNode> VerifyInputs(SyntaxNode list) => list.ChildNodes();

    private Doc BuildExpectation(SyntaxNode e)
    {
        var result = BuildResultExpectation(e);
        // A retired tag claim (TRULIC2221) stays until its author removes it, so the formatter keeps it on every form.
        if (e.ChildNode(SyntaxKind.TaggedClause) is { } tagged)
        {
            var not = tagged.ChildToken(TokenKind.Not) is not null ? " not" : string.Empty;
            var tags = "[" + string.Join(", ", tagged.ChildNodes(SyntaxKind.TagApplication).Select(SyntaxSpelling.Spell)) + "]";
            result = Doc.Concat(result, T(not + " tagged " + tags));
        }
        if (e.ChildNode(SyntaxKind.EmitsClause) is not { } emits)
            return result;
        return Doc.Concat(result, T(" emits "), BracketList(emits, emits.ChildNodes()));
    }

    private Doc BuildResultExpectation(SyntaxNode e)
    {
        switch (e.Kind)
        {
            case SyntaxKind.IsPatternExpectation:
                return Doc.Concat(T("is "), BraceFields(e, e.ChildNodes(SyntaxKind.FieldExpectation), BuildPatternItem));

            case SyntaxKind.RejectsExpectation when e.ChildToken(TokenKind.Never) is not null:
                return T("never rejects");
            case SyntaxKind.RejectsExpectation:
                return Doc.Concat(T("rejects "), Expr(e.ChildNodes().Single()));

            default:
                var keyword = e.Kind switch
                {
                    SyntaxKind.IsExpectation => "is",
                    SyntaxKind.IsNotExpectation => "is not",
                    SyntaxKind.ComparisonExpectation => e.ChildTokens().First().Value,
                    _ => "==",
                };
                var expected = e.ChildNodes().First();
                var expectedDoc = e.Kind == SyntaxKind.IsExpectation
                    ? FormatIsExpectedExpr(expected)
                    : Expr(expected);
                return Doc.Concat(T(keyword + " "), expectedDoc);
        }
    }

    private Doc FormatIsExpectedExpr(SyntaxNode expr)
    {
        var first = FirstEmittedToken(expr);
        var needsParens = first is { Kind: TokenKind.LBrace }
            || first is { Kind: TokenKind.Identifier, Value: "not" };
        return ParenIf(expr, needsParens);
    }

    private Doc BuildForall(SyntaxNode block)
    {
        var sb = new StringBuilder("verify " + Quote(block.ChildToken(TokenKind.StringLiteral)!.Value) + " ");
        if (block.ChildNode(SyntaxKind.FulfillsClause) is { } fulfills)
            sb.Append("fulfills(").Append(string.Join(", ", fulfills.ChildTokens(TokenKind.StringLiteral).Select(r => Quote(r.Value)))).Append(") ");
        if (block.ChildNode(SyntaxKind.BecauseClause) is { } reason)
            sb.Append("because ").Append(Quote(reason.ChildToken(TokenKind.StringLiteral)!.Value)).Append(' ');
        sb.Append("forall (");
        var bindings = block.ChildNode(SyntaxKind.ForallBindingList)!.ChildNodes(SyntaxKind.ForallBinding).Select(b =>
        {
            var name = b.ChildTokens().First(t => t.Kind is TokenKind.Identifier or TokenKind.TypeIdentifier).Value;
            return b.ChildNode(SyntaxKind.TypeReference) is { } type ? name + ": " + TypeText(type) : name;
        });
        sb.Append(string.Join(", ", bindings));
        sb.Append(')');

        Doc header = T(sb.ToString());
        if (block.ChildNode(SyntaxKind.WhereClause) is { } where)
            header = Doc.Concat(header, T(" where "), Expr(where.ChildNodes().Single()));

        var rows = block.ChildNodes(SyntaxKind.VerifyRow).Select(a => Member(a, () => BuildAssertion(a))).ToList();
        return WithDocAndTags(block, BracedMembers(WithDecisions(block, header), LineOf(block.ChildToken(TokenKind.LBrace)!), rows, Closing(block)));
    }

    private Doc BuildTransitions(SyntaxNode t)
    {
        var field = t.ChildToken(TokenKind.On) is not null ? t.ChildToken(TokenKind.TypeIdentifier) : null;
        var header = T(field is null ? "transitions" : "transitions on " + field.Value);
        var keyword = t.ChildToken(TokenKind.Transitions)!;

        var members = new List<(int TopLine, int Group, MemberItem Item)>();
        var takenHeaders = new HashSet<int>();
        foreach (var member in t.ChildNodes())
        {
            switch (member.Kind)
            {
                case SyntaxKind.UsingClause when !IsEmptyUsing(member):
                    members.Add((LineOf(member), 0, Member(member, () => T(UsingText(member)))));
                    break;
                case SyntaxKind.InitState:
                    members.Add((LineOf(member), 1, Member(member,
                        () => T("init " + member.ChildToken(TokenKind.TypeIdentifier)!.Value))));
                    break;
                case SyntaxKind.InitRecord:
                    members.Add((LineOf(member), 1, Member(member,
                        () => Doc.Concat(T("init "), BraceFields(member, member.ChildNodes(), BuildFieldAssignment)))));
                    break;
                case SyntaxKind.Transition:
                    members.Add((LineOf(member), 2, Member(member, () => BuildTransitionEntry(member))));
                    break;
                case SyntaxKind.FactGroup:
                    members.Add((LineOf(member), 3, Member(member, () => BuildHandlesGroup(member))));
                    break;
                case SyntaxKind.NeverClaim:
                    members.Add((LineOf(member), 4, Member(member, () => BuildNeverClaim(member))));
                    break;
                case SyntaxKind.NeverBlock:
                    // A retired `forbidden { … }` block: each claim is a member, and the first takes the comment
                    // after the block's opening line.
                    var headerLine = LineOf(First(member));
                    foreach (var claim in member.ChildNodes(SyntaxKind.NeverClaim))
                    {
                        var headerComment = headerLine != LineOf(claim) && takenHeaders.Add(headerLine)
                            ? TakeTrailing(headerLine)
                            : null;
                        members.Add((LineOf(claim), 4, Member(claim, () => headerComment is null
                            ? BuildNeverClaim(claim)
                            : Doc.Concat(BuildNeverClaim(claim), T("  "), headerComment))));
                    }
                    break;
                case SyntaxKind.VerifyBlock:
                    members.Add((LineOf(member), 5, Member(member, () => BuildVerifyBlock(member))));
                    break;
                case SyntaxKind.VerifyForallBlock:
                    members.Add((LineOf(member), 6, Member(member, () => BuildForall(member))));
                    break;
            }
        }
        var items = members.OrderBy(m => m.TopLine).ThenBy(m => m.Group).Select(m => m.Item).ToList();
        return WithDocAndTags(t, BracedMembers(WithDecisions(t, header), LineOf(keyword), items, Closing(t)));
    }

    private Doc BuildTransitionEntry(SyntaxNode e)
    {
        Doc header;
        if (e.Kind == SyntaxKind.Fact)
        {
            header = BuildPattern(e.ChildNodes().First(n => n.Kind != SyntaxKind.DocComment));
        }
        else
        {
            var parameters = e.ChildNode(SyntaxKind.ParameterList)?.ChildNodes(SyntaxKind.Parameter).Any() == true
                ? ParamList(e.ChildNode(SyntaxKind.ParameterList)!)
                : Doc.Nil;
            header = Doc.Concat(T(NameOf(e)), parameters);
        }
        var rationale = e.ChildNode(SyntaxKind.BecauseClause);
        if (rationale is not null)
            header = Doc.Concat(header, T(" because " + Quote(rationale.ChildToken(TokenKind.StringLiteral)!.Value)));

        var self = SelfToken(e);
        var arrows = e.ChildNodes(SyntaxKind.TransitionArrow).ToList();
        var otherwise = e.ChildNode(SyntaxKind.OtherwiseClause);
        Doc body;
        if (e.ChildNode(SyntaxKind.TransitionClauses) is { } clauses)
        {
            body = WithClauses(WithDecisions(e, header), clauses, withUpdates: true);
        }
        else if (arrows.Count == 1 && otherwise is null && rationale is null
            && (e.ChildToken(TokenKind.LBrace) is null || e.ChildNode(SyntaxKind.DecisionGroup) is null)
            && (e.ChildToken(TokenKind.LBrace) is null || LineOf(e.LastToken()!) == LineOf(self) || !HasCommentInside(e, self)))
        {
            body = WithDecisions(e, Doc.Concat(header, T(": "), BuildTransitionArrow(arrows[0])));
        }
        else
        {
            var members = arrows.Select(a => Member(a, () => BuildTransitionArrow(a))).ToList();
            if (otherwise is not null)
            {
                var error = otherwise.ChildNodes().Single();
                members.Add(new MemberItem(First(otherwise), otherwise.LastToken()!, LineOf(error), () => Doc.Concat(T("otherwise rejects "), Expr(error))));
            }
            var opening = e.ChildToken(TokenKind.LBrace) ?? self;
            body = BracedMembers(WithDecisions(e, header), LineOf(opening), members, Closing(e));
        }
        return WithDocAndTags(e, body);
    }

    // Whether a comment no member took sits on a line of the entry, from its own line to its last.
    private bool HasCommentInside(SyntaxNode entry, SyntaxToken self)
    {
        var first = LineOf(self);
        var last = LineOf(entry.LastToken()!);
        for (var i = IndexOf(self); i < _tokens.Count; i++)
        {
            var token = _tokens[i];
            if (LineOf(token) > last + 1)
                break;
            foreach (var piece in token.LeadingTrivia.Concat(token.TrailingTrivia))
            {
                if (!piece.IsComment || _emitted.Contains(piece.Position))
                    continue;
                var line = LineOf(piece.Position);
                if (line >= first && line <= last)
                    return true;
            }
        }
        return false;
    }

    private Doc BuildHandlesGroup(SyntaxNode group)
    {
        var key = group.ChildTokens().Where(t => t.Kind == TokenKind.TypeIdentifier).Select(t => t.Value).ToList();
        var header = T(TypeText(group.ChildNode(SyntaxKind.TypeReference)!) + (key.Count == 0 ? "" : " by " + string.Join(", ", key)));
        var facts = group.ChildNodes(SyntaxKind.Fact).Select(f => Member(f, () => BuildTransitionEntry(f))).ToList();
        return BracedMembers(header, LineOf(group), facts, Closing(group));
    }

    private Doc BuildTransitionArrow(SyntaxNode arrow)
    {
        var children = arrow.Children;
        var arrowIndex = children.ToList().FindIndex(c => c is SyntaxToken { Kind: TokenKind.Arrow });
        var source = SourceDoc(children.Take(arrowIndex));
        var afterArrow = children.Skip(arrowIndex + 1).OfType<SyntaxNode>().FirstOrDefault();
        var targetOmitted = afterArrow is { Kind: SyntaxKind.ArrowWithClause };

        Doc head;
        if (targetOmitted)
        {
            head = Doc.Concat(source, T(" => with "), WithUpdates(afterArrow!));
        }
        else
        {
            var target = afterArrow is null or { Kind: SyntaxKind.UnchangedTarget }
                ? T("unchanged")
                : ParenIf(afterArrow, Prec(afterArrow) < PostfixLevel
                    || FirstEmittedToken(afterArrow) is { Kind: TokenKind.Identifier, Value: "unchanged" or "with" });
            head = Doc.Concat(source, T(" => "), target);
        }
        if (arrow.ChildNode(SyntaxKind.GuardClause) is { } guard)
            head = Doc.Concat(head, T(" when "), Expr(guard.ChildNodes().Single()));

        return WithClauses(head, arrow, withUpdates: !targetOmitted);
    }

    private Doc WithUpdates(SyntaxNode with) => BraceFields(with, with.ChildNodes(), BuildFieldAssignment);

    /// <summary><paramref name="head"/>, then the clauses of <paramref name="node"/>, one per line. Each line keeps the
    /// comment at its end, and a clause keeps the comments on the lines before it.</summary>
    private Doc WithClauses(Doc head, SyntaxNode node, bool withUpdates)
    {
        var lines = new List<Doc>();
        foreach (var clause in node.ChildNodes())
        {
            Func<Doc>? build = clause.Kind switch
            {
                SyntaxKind.BecauseClause => () => T("because " + Quote(clause.ChildToken(TokenKind.StringLiteral)!.Value)),
                SyntaxKind.CheckClause => () => BuildCheckClause(clause),
                SyntaxKind.ArrowWithClause when withUpdates && clause.ChildNodes().Any() => () => Doc.Concat(T("with "), WithUpdates(clause)),
                SyntaxKind.EmitStatement => () => Doc.Concat(T("emits "), Expr(clause.ChildNodes().Single())),
                SyntaxKind.FulfillsClause => () => FulfillsClause(clause),
                SyntaxKind.FlowGiven => () => Doc.Concat(T("given "), BracketList(clause, clause.ChildNodes())),
                SyntaxKind.FlowExpect => () => Doc.Concat(T("expect "), BracketList(clause, clause.ChildNodes())),
                _ => null,
            };
            if (build is null)
                continue;
            if (lines.Count == 0 && IndexOf(First(clause)) > 0)
                head = WithComment(head, TrailingAtLineEnd(LastCodeBefore(First(clause))));
            if (!CommentWaitsAbove(LineOf(First(clause))))
                lines.AddRange(TakeLeading(First(clause)).Where(line => !IsBlankEntry(line)));
            lines.Add(WithComment(build(), TrailingAtLineEnd(clause.LastToken()!)));
        }
        return lines.Count == 0 ? head : Doc.Concat(head, Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, lines))));
    }

    private SyntaxToken LastCodeBefore(SyntaxToken token)
    {
        var index = IndexOf(token) - 1;
        while (index > 0 && _tokens[index].Kind == TokenKind.Newline)
            index--;
        return _tokens[index];
    }

    private Doc BuildNeverClaim(SyntaxNode claim)
    {
        var ever = claim.ChildTokens(TokenKind.Identifier).Any(t => t.Value == "ever") ? "never ever " : "never ";
        var arrowIndex = claim.Children.ToList().FindIndex(c => c is SyntaxToken { Kind: TokenKind.Arrow });
        var sources = SourceNames(claim.Children.Take(arrowIndex));
        var target = claim.Children.Skip(arrowIndex + 1).OfType<SyntaxToken>().First(t => t.Kind == TokenKind.TypeIdentifier).Value;
        var doc = T(ever + SourceList(sources) + " => " + target);
        if (claim.ChildToken(TokenKind.StringLiteral) is { } because)
            doc = Doc.Concat(doc, T(" because " + Quote(because.Value)));
        return WithDecisions(claim, doc);
    }

    // The source states of a `never` claim, `init` first.
    private static List<string> SourceNames(IEnumerable<SyntaxElement> sources)
    {
        var names = new List<string>();
        var fromInit = false;
        void Visit(SyntaxElement element)
        {
            switch (element)
            {
                case SyntaxNode { Kind: SyntaxKind.InitState }:
                    fromInit = true;
                    break;
                case SyntaxNode list:
                    foreach (var child in list.Children)
                        Visit(child);
                    break;
                case SyntaxToken { Kind: TokenKind.TypeIdentifier } name:
                    names.Add(name.Value);
                    break;
            }
        }
        foreach (var source in sources)
            Visit(source);
        if (fromInit)
            names.Insert(0, "init");
        return names;
    }

    private static string SourceList(List<string> names) =>
        names.Count == 1 ? names[0] : "[" + string.Join(", ", names) + "]";

    private Doc SourceDoc(IEnumerable<SyntaxElement> sources)
    {
        var parts = new List<Doc>();
        var fromInit = false;
        foreach (var source in sources)
        {
            switch (source)
            {
                case SyntaxToken { Kind: TokenKind.Underscore }:
                    return T("_");
                case SyntaxNode { Kind: SyntaxKind.TransitionSourceList } list:
                    foreach (var item in list.ChildNodes())
                    {
                        if (item.Kind == SyntaxKind.InitState)
                            fromInit = true;
                        else
                            parts.Add(BuildPattern(item));
                    }
                    break;
                case SyntaxNode { Kind: SyntaxKind.InitState }:
                    fromInit = true;
                    break;
                case SyntaxNode pattern:
                    parts.Add(BuildPattern(pattern));
                    break;
            }
        }
        if (fromInit)
            parts.Insert(0, T("init"));
        return parts.Count == 1
            ? parts[0]
            : Doc.Concat(T("["), Doc.Join(T(", "), parts), T("]"));
    }
}
