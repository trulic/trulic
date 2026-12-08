using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Formatting;

internal sealed partial class DocBuilder
{

    private Doc BuildBlock(Block block)
    {
        var items = new List<MemberItem>();
        foreach (var s in block.Statements)
            items.Add(new MemberItem(s.Location.Line, s.Location.Line, () => BuildStatement(s, semicolon: true)));
        if (block.TrailingExpr is not null)
        {
            var trailing = block.TrailingExpr;
            items.Add(new MemberItem(trailing.Location.Line, trailing.Location.Line,
                () => Doc.Concat(Expr(trailing), T(";"))));
        }
        return BracedMembers(
            Doc.Nil, block.Location.Line, items, block.End?.Line ?? block.Location.Line, spaceBeforeBrace: false);
    }

    private Doc BuildStatement(AstNode node, bool semicolon)
    {
        var semi = semicolon ? ";" : string.Empty;
        switch (node)
        {
            case LetStatement let:
                var typeAnno = let.TypeAnnotation is null ? string.Empty : ": " + let.TypeAnnotation.Format();
                return Doc.Concat(T("let " + let.Name + typeAnno + " = "), Expr(let.Value), T(semi));
            case ReturnStatement ret:
                return Doc.Concat(T("return "), Expr(ret.Value), T(semi));
            case RejectStatement rej:
                return Doc.Concat(T("reject "), Expr(rej.Error), T(semi));
            case EmitStatement emit:
                return Doc.Concat(T("emit "), Expr(emit.Event), T(semi));
            case IfStatement ifs:
                return BuildIfStatement(ifs); // never takes a semicolon
            case ExprStatement es:
                return Doc.Concat(Expr(es.Expression), T(semi));
            default:
                return Doc.Concat(Expr(node), T(semi));
        }
    }

    private Doc BuildIfStatement(IfStatement ifs)
    {
        var doc = Doc.Concat(T("if ("), Expr(ifs.Condition), T(") "), BuildBlock(ifs.ThenBlock));
        if (ifs.ElseBlock is not null)
            doc = Doc.Concat(doc, T(" else "), ifs.ElseBlock.IsElseIf
                ? BuildIfStatement((IfStatement)ifs.ElseBlock.Statements[0])
                : BuildBlock(ifs.ElseBlock));
        return doc;
    }

    private Doc Expr(AstNode node) => node switch
    {
        LiteralExpr l => T(Literal(l)),
        IdentifierExpr id => T(id.Name),
        ItExpr => T("it"),
        QualifiedIdentifierExpr q => T(q.Spelling()),
        BinaryExpr b => BuildBinary(b),
        UnaryExpr u => Doc.Concat(T(u.Operator), ParenIf(u.Operand, NeedsParenthesesAsPostfixTarget(u.Operand))),
        RoundedExpr r => BuildRounded(r),
        CallExpr c => Doc.Concat(ParenIf(c.Target, Prec(c.Target) < PostfixLevel), ArgList(c.Arguments)),
        MemberAccessExpr m => Doc.Concat(ParenIf(m.Object, NeedsParenthesesAsPostfixTarget(m.Object) || AbsorbsAFollowingDot(m.Object)), T("." + m.MemberName)),
        IndexExpr ix => Doc.Concat(ParenIf(ix.Collection, NeedsParenthesesAsPostfixTarget(ix.Collection)), T("["), Expr(ix.Index), T("]")),
        WithExpr w => Doc.Concat(ParenIf(w.Base, Prec(w.Base) < LogicalOrLevel), T(" with "), BraceFields(w.Assignments.Select(Expr).ToList(), w.TrailingComma)),
        ConstructExpr ce => Doc.Concat(T(ce.Type.Name.Length == 0 ? "" : ce.Type.Format() + " "), BraceFields((ce.WrittenAssignments ?? ce.Assignments).Select(BuildFieldAssignment).ToList(), ce.TrailingComma)),
        SomeExpr { NoPayload: true } => T("Some"),
        SomeExpr s => Doc.Concat(T("Some("), Expr(s.Value), T(")")),
        BindingPattern binding => BindingPatternDoc(binding),
        TypeCasePattern typeCase => T(typeCase.Type.Format()),
        NoneExpr => T("None"),
        IfExpr ife => Doc.Concat(T("if ("), Expr(ife.Condition), T(") { "), Expr(ife.ThenBranch), T(ife.IsElseIf ? " } else " : " } else { "), Expr(ife.ElseBranch), T(ife.IsElseIf ? "" : " }")),
        ListExpr list => BuildList(list),
        LambdaExpr lam => Doc.Concat(T(lam.Parameter + " => "), Expr(lam.Body)),
        MatchExpr mt => BuildMatch(mt),
        TableExpr tb => BuildTable(tb),
        FieldAssignment fa => BuildFieldAssignment(fa),
        IndexedFieldAssignment ifa => BuildIndexedFieldAssignment(ifa),
        _ => T($"/* unsupported expr: {node.GetType().Name} */"),
    };

    private Doc BindingPatternDoc(BindingPattern binding) => binding.Case switch
    {
        IdentifierExpr { Name: "_" } => T(binding.Name.Name),
        CallExpr call => Doc.Concat(Expr(call.Target), T(" " + binding.Name.Name), ArgList(call.Arguments)),
        ConstructExpr { Bare: false } ce => Doc.Concat(
            T(ce.Type.Format() + " " + binding.Name.Name + " "),
            BraceFields((ce.WrittenAssignments ?? ce.Assignments).Select(BuildFieldAssignment).ToList(), ce.TrailingComma)),
        _ => Doc.Concat(Expr(binding.Case), T(" " + binding.Name.Name)),
    };

    private static string Literal(LiteralExpr l) => l.Kind switch
    {
        LiteralKind.String => Quote(l.RawValue),
        LiteralKind.None => "None",
        _ => l.RawValue,
    };

    private Doc BuildBinary(BinaryExpr b)
    {
        // A comparison pattern in a field or payload position, `Width: > 3`.
        if (_patternDepth > 0 && ComparisonPatterns.IsLeadingOperatorPattern(b))
            return BuildPattern(b);
        var p = OpPrec(b.Operator);
        var left = ParenIf(b.Left, Prec(b.Left) < p || IsBlockBodied(b.Left) || IsAdditiveRoundedOperand(b, b.Left));
        var right = ParenIf(b.Right, Prec(b.Right) <= p || IsBlockBodied(b.Right) || IsAdditiveRoundedOperand(b, b.Right));
        return Doc.Concat(left, T(" " + b.Operator + " "), right);
    }

    private Doc BuildRounded(RoundedExpr r)
    {
        var operand = ParenIf(r.Operand, Prec(r.Operand) < 6 || IsBlockBodied(r.Operand));
        var target = r.Increment is not null
            ? Doc.Concat(T($" rounded {r.RoundingMode} by "), Expr(r.Increment))
            : T($" rounded {r.RoundingMode} to {r.DecimalPlaces}");
        return Doc.Concat(operand, target);
    }

    private Doc BuildList(ListExpr list)
    {
        var items = list.Elements.Select(Expr).ToList();
        if (list.TrailingComma)
            return DelimitedList("[", "]", items, forceBreak: true, spaceWhenInline: false);
        if (items.Count == 0)
            return T("[]");
        return Doc.Concat(T("["), Doc.Join(T(", "), items), T("]"));
    }

    private Doc BuildMatch(MatchExpr mt)
    {
        var header = Doc.Concat(T("match "), Expr(mt.Subject));
        var arms = mt.Arms
            .Select(a => new MemberItem(a.Location.Line, a.Location.Line, () => BuildMatchArm(a)))
            .ToList();
        return BracedMembers(header, mt.Location.Line, arms, mt.End?.Line ?? mt.Location.Line);
    }

    private Doc BuildMatchArm(MatchArm arm)
    {
        var head = BuildPattern(arm.Pattern);
        var guard = arm.Guard is null ? Doc.Nil : Doc.Concat(T(" when "), Expr(arm.Guard));
        var body = arm.Body is Block block
            ? Doc.Concat(T(" "), BuildBlock(block))
            : Doc.Concat(T(" "), BuildStatement(arm.Body, semicolon: false));
        return Doc.Concat(head, guard, T(" =>"), body);
    }

    private Doc BuildTable(TableExpr tb)
    {
        var inputs = string.Join(", ", tb.InputVars.Select(i => i is IdentifierExpr id ? id.Name : ""));
        var header = T("table (" + inputs + ")");
        var rows = tb.Rows
            .Select(r => new MemberItem(r.Location.Line, r.Location.Line, () => BuildTableRow(r)))
            .ToList();
        return BracedMembers(header, tb.Location.Line, rows, tb.End?.Line ?? tb.Location.Line);
    }

    internal Doc BuildTableRow(TableRow row)
    {
        var patterns = row.Patterns.Select(BuildPattern).ToList();
        var head = Doc.Concat(T("("), Doc.Join(T(", "), patterns), T(")"));
        return Doc.Concat(head, T(" => "), Expr(row.Result));
    }

    private Doc BuildPattern(AstNode pattern)
    {
        if (ComparisonPatterns.AsLeadingOperatorPattern(pattern) is { } leading)
            return Doc.Concat(
                T(leading.Operator + " "),
                ParenIf(leading.Operand, NeedsParenthesesAsComparisonOperand(leading.Operand)));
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

    private static bool NeedsParenthesesAsComparisonOperand(AstNode operand) => operand switch
    {
        MemberAccessExpr m =>
            !(NeedsParenthesesAsPostfixTarget(m.Object) || AbsorbsAFollowingDot(m.Object))
            && NeedsParenthesesAsComparisonOperand(m.Object),
        IndexExpr ix =>
            !NeedsParenthesesAsPostfixTarget(ix.Collection)
            && NeedsParenthesesAsComparisonOperand(ix.Collection),
        CallExpr c =>
            !(Prec(c.Target) < PostfixLevel)
            && NeedsParenthesesAsComparisonOperand(c.Target),
        // `None` prints as a word `ParsePrimaryAtom` has no case for.
        LiteralExpr l => l.Kind is LiteralKind.None,
        IdentifierExpr id => !ReadsAsAPlainOrTypeName(id.Name),
        QualifiedIdentifierExpr => false,
        ConstructExpr => false,
        ItExpr => false,
        _ => true,
    };

    private Doc BuildFieldAssignment(FieldAssignment fa) =>
        fa.Key is { } key
            ? Doc.Concat(Expr(key), T(": "), Expr(fa.Value))
            : Doc.Concat(T(string.Join(".", fa.Path) + ": "), Expr(fa.Value));

    private Doc BuildIndexedFieldAssignment(IndexedFieldAssignment fa)
    {
        var segments = new List<Doc>(fa.Segments.Count);
        foreach (var s in fa.Segments)
        {
            var seg = T(s.FieldName);
            if (s.Index is not null)
                seg = Doc.Concat(seg, T("["), Expr(s.Index), T("]"));
            segments.Add(seg);
        }
        return Doc.Concat(Doc.Join(T("."), segments), T(": "), Expr(fa.Value));
    }

    private Doc ArgList(IReadOnlyList<AstNode> args)
    {
        if (args.Count == 0)
            return T("()");
        var items = args.Select(Expr).ToList();
        return Doc.Concat(T("("), Doc.Join(T(", "), items), T(")"));
    }

    private static Doc BraceFields(IReadOnlyList<Doc> items, bool forceBreak) =>
        DelimitedList("{", "}", items, forceBreak, spaceWhenInline: true);

    private static Doc DelimitedList(string open, string close, IReadOnlyList<Doc> items, bool forceBreak, bool spaceWhenInline)
    {
        if (items.Count == 0)
            return T(spaceWhenInline ? open + " " + close : open + close);

        if (forceBreak)
        {
            var hsep = Doc.Concat(T(","), Doc.Hardline);
            return Doc.Concat(
                T(open),
                Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(hsep, items), T(","))),
                Doc.Hardline,
                T(close));
        }

        var gap = spaceWhenInline ? Doc.Line : Doc.Softline;
        var inner = Doc.Concat(
            T(open),
            Doc.Indent(Doc.Concat(gap, Doc.Join(Doc.Concat(T(","), Doc.Line), items), Doc.IfBreak(T(","), Doc.Nil))),
            gap,
            T(close));
        return Doc.Group(inner);
    }

    private Doc ParenIf(AstNode node, bool parenthesize) =>
        parenthesize ? Doc.Concat(T("("), Expr(node), T(")")) : Expr(node);

    private const int AdditiveLevel = 5;

    private const int LogicalOrLevel = 1;

    private const int PostfixLevel = 100;

    private static bool NeedsParenthesesAsPostfixTarget(AstNode node) =>
        Prec(node) < PostfixLevel || IsBlockBodied(node);

    private static bool IsBlockBodied(AstNode node) => node is IfExpr or MatchExpr or TableExpr;

    private static bool AbsorbsAFollowingDot(AstNode node) => node switch
    {
        QualifiedIdentifierExpr => true,
        IdentifierExpr id => StartsAQualifiedName(id.Name),
        _ => false,
    };

    private static bool StartsAQualifiedName(string name) =>
        name.Length > 0
        && !char.IsLower(name[0]) && name[0] != '_'
        && FirstTokenKind(name) is TokenKind.TypeIdentifier or TokenKind.Option
            or TokenKind.Result or TokenKind.List or TokenKind.Map;

    private static bool ReadsAsAPlainOrTypeName(string name) =>
        FirstTokenKind(name) is TokenKind.Identifier or TokenKind.TypeIdentifier
            or TokenKind.Option or TokenKind.Result or TokenKind.List or TokenKind.Map;

    private static TokenKind FirstTokenKind(string name)
    {
        var lexed = Lexer.Tokenize(name);
        return lexed.Diagnostics.Count == 0 && lexed.Tokens.Count > 0
            ? lexed.Tokens[0].Kind
            : TokenKind.Eof;
    }

    internal static int Prec(AstNode node) => node switch
    {
        BinaryExpr b => OpPrec(b.Operator),
        UnaryExpr => 7,
        RoundedExpr => 5,
        WithExpr or LambdaExpr => 0,
        _ => PostfixLevel,
    };

    private static bool IsAdditiveRoundedOperand(BinaryExpr parent, AstNode operand) =>
        operand is RoundedExpr && parent.Operator is "+" or "-";

    private static int OpPrec(string op) => op switch
    {
        "||" => 1,
        "&&" => 2,
        "==" or "!=" => 3,
        "<" or "<=" or ">" or ">=" => 4,
        "+" or "-" => 5,
        _ => 6, // *, /
    };

    private static string TypeRefText(TypeRef t) => t.Format();
}
