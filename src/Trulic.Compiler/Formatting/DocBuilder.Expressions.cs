using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Formatting;

internal sealed partial class DocBuilder
{
    // -------------------------------------------------------------------------
    // Blocks and statements
    // -------------------------------------------------------------------------

    private Doc BuildBlock(Block block)
    {
        var items = new List<Doc>();

        void Append(AstNode node, Doc doc)
        {
            // Re-attach comments that sit around this statement (#216): leading
            // comments on their own line above it, and a trailing comment on its
            // line. Without this the trivia would be pulled out of the block.
            var leading = _trivia.TakeLeadingBefore(node.Location.Line);
            AppendMemberLeading(items, leading, isFirst: items.Count == 0);
            var trailing = _trivia.TakeTrailing(node.Location.Line);
            items.Add(trailing is null ? doc : Doc.Concat(doc, T("  "), trailing));
        }

        foreach (var s in block.Statements)
            Append(s, BuildStatement(s, semicolon: true));
        if (block.TrailingExpr is not null)
            Append(block.TrailingExpr, Doc.Concat(Expr(block.TrailingExpr), T(";")));

        while (items.Count > 0 && IsBlankEntry(items[items.Count - 1]))
            items.RemoveAt(items.Count - 1);

        if (items.Count == 0)
            return T("{ }");

        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, items)));
        return Doc.Concat(T("{"), body, Doc.Hardline, T("}"));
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
            doc = Doc.Concat(doc, T(" else "), BuildBlock(ifs.ElseBlock));
        return doc;
    }

    // -------------------------------------------------------------------------
    // Expressions
    // -------------------------------------------------------------------------

    private Doc Expr(AstNode node) => node switch
    {
        LiteralExpr l => T(Literal(l)),
        IdentifierExpr id => T(id.Name),
        ItExpr => T("it"),
        QualifiedIdentifierExpr q => T(string.Join(".", q.Parts)),
        BinaryExpr b => BuildBinary(b),
        UnaryExpr u => Doc.Concat(T(u.Operator), ParenIf(u.Operand, NeedsParenthesesAsPostfixTarget(u.Operand))),
        RoundedDivisionExpr r => BuildRoundedDivision(r),
        CallExpr c => Doc.Concat(ParenIf(c.Target, Prec(c.Target) < PostfixLevel), ArgList(c.Arguments)),
        MemberAccessExpr m => Doc.Concat(ParenIf(m.Object, NeedsParenthesesAsPostfixTarget(m.Object) || AbsorbsAFollowingDot(m.Object)), T("." + m.MemberName)),
        IndexExpr ix => Doc.Concat(ParenIf(ix.Collection, NeedsParenthesesAsPostfixTarget(ix.Collection)), T("["), Expr(ix.Index), T("]")),
        WithExpr w => Doc.Concat(ParenIf(w.Base, Prec(w.Base) < LogicalOrLevel), T(" with "), BraceFields(w.Assignments.Select(Expr).ToList(), w.TrailingComma)),
        ConstructExpr ce => Doc.Concat(T(ce.Type.Format() + " "), BraceFields(ce.Assignments.Select(BuildFieldAssignment).ToList(), ce.TrailingComma)),
        SomeExpr s => Doc.Concat(T("Some("), Expr(s.Value), T(")")),
        NoneExpr => T("None"),
        IfExpr ife => Doc.Concat(T("if ("), Expr(ife.Condition), T(") { "), Expr(ife.ThenBranch), T(" } else { "), Expr(ife.ElseBranch), T(" }")),
        ListExpr list => BuildList(list),
        LambdaExpr lam => Doc.Concat(T(lam.Parameter + " => "), Expr(lam.Body)),
        MatchExpr mt => BuildMatch(mt),
        TableExpr tb => BuildTable(tb),
        FieldAssignment fa => BuildFieldAssignment(fa),
        IndexedFieldAssignment ifa => BuildIndexedFieldAssignment(ifa),
        _ => T($"/* unsupported expr: {node.GetType().Name} */"),
    };

    private static string Literal(LiteralExpr l) => l.Kind switch
    {
        LiteralKind.String => Quote(l.RawValue),
        LiteralKind.None => "None",
        _ => l.RawValue,
    };

    private Doc BuildBinary(BinaryExpr b)
    {
        var p = OpPrec(b.Operator);
        var left = ParenIf(b.Left, Prec(b.Left) < p || IsBlockBodied(b.Left));
        var right = ParenIf(b.Right, Prec(b.Right) <= p || IsBlockBodied(b.Right));
        return Doc.Concat(left, T(" " + b.Operator + " "), right);
    }

    private Doc BuildRoundedDivision(RoundedDivisionExpr r)
    {
        var left = ParenIf(r.Left, Prec(r.Left) < 6 || IsBlockBodied(r.Left));
        var right = ParenIf(r.Right, Prec(r.Right) <= 6 || IsBlockBodied(r.Right));
        var target = r.Increment is not null
            ? Doc.Concat(T($" rounded {r.RoundingMode} by "), Expr(r.Increment))
            : T($" rounded {r.RoundingMode} to {r.DecimalPlaces}");
        return Doc.Concat(left, T(" / "), right, target);
    }

    private Doc BuildList(ListExpr list)
    {
        var items = list.Elements.Select(Expr).ToList();
        // Only event/emit lists (parsed with a trailing-comma grammar) may break
        // across lines; a plain list literal's grammar has no newline tolerance,
        // so it stays inline.
        if (list.TrailingComma)
            return DelimitedList("[", "]", items, forceBreak: true, spaceWhenInline: false);
        if (items.Count == 0)
            return T("[]");
        return Doc.Concat(T("["), Doc.Join(T(", "), items), T("]"));
    }

    private Doc BuildMatch(MatchExpr mt)
    {
        var header = Doc.Concat(T("match "), Expr(mt.Subject));
        var arms = mt.Arms.Select(BuildMatchArm).ToList();
        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, arms)));
        return Doc.Concat(header, T(" {"), body, Doc.Hardline, T("}"));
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
        var rows = tb.Rows.Select(BuildTableRow).ToList();
        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, rows)));
        return Doc.Concat(header, T(" {"), body, Doc.Hardline, T("}"));
    }

    private Doc BuildTableRow(TableRow row)
    {
        var patterns = row.Patterns.Select(BuildPattern).ToList();
        var head = Doc.Concat(T("("), Doc.Join(T(", "), patterns), T(")"));
        return Doc.Concat(head, T(" => "), Expr(row.Result));
    }

    /// <summary>Renders a pattern shared by <c>table</c> rows and <c>match</c>
    /// arms (#289). A comparison pattern (<c>&gt;= 100.00</c>) parses to a binary
    /// with a synthetic <c>_</c> left operand; render it without the placeholder
    /// so <c>&gt;= 100.00</c> round-trips rather than leaking as <c>_ &gt;= 100.00</c>.</summary>
    private Doc BuildPattern(AstNode pattern) =>
        ComparisonPatterns.AsLeadingOperatorPattern(pattern) is { } leading
            ? Doc.Concat(
                T(leading.Operator + " "),
                ParenIf(leading.Operand, NeedsParenthesesAsComparisonOperand(leading.Operand)))
            : Expr(pattern);

    /// <summary>
    /// A comparison pattern's operand that needs parentheses.
    /// <c>ParseComparisonPattern</c> reads a postfix chain over the atoms
    /// <c>ParsePrimaryAtom</c> admits, which is tighter than every level
    /// <see cref="Prec"/> names, so a chain is spellable exactly when its own
    /// HEAD is. A head the printer already wraps needs nothing here:
    /// <c>(1 + 2).length</c> carries the pair <c>ParsePrimaryAtom</c> reads as
    /// its atom. <c>ComparisonPatternOperandTests</c> crosses head kind against
    /// chain kind; the parenthesis grid crosses each shape and atom.
    /// </summary>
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
        _ => true,
    };

    /// <summary>A constructor field, or a map entry whose key is an expression
    /// rather than a name (#729). Without the key branch the entry printed as
    /// <c>{ : 2 }</c> — a format that silently deletes the key.</summary>
    private Doc BuildFieldAssignment(FieldAssignment fa) =>
        fa.Key is { } key
            ? Doc.Concat(Expr(key), T(": "), Expr(fa.Value))
            : Doc.Concat(T(string.Join(".", fa.Path) + ": "), Expr(fa.Value));

    /// <summary>A deep-path assignment whose segments may carry an indexer,
    /// e.g. <c>Items[0].Qty: value</c> (v0.3). Segments join with <c>.</c> and
    /// an index renders as <c>[expr]</c> directly after its field name.</summary>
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

    // -------------------------------------------------------------------------
    // List / brace helpers
    // -------------------------------------------------------------------------

    /// <summary>
    /// A call argument list. The call grammar has no newline tolerance inside
    /// the parentheses. Arguments thus always render inline. A long call
    /// overflows the line width, and does not produce unparseable output.
    /// </summary>
    private Doc ArgList(IReadOnlyList<AstNode> args)
    {
        if (args.Count == 0)
            return T("()");
        var items = args.Select(Expr).ToList();
        return Doc.Concat(T("("), Doc.Join(T(", "), items), T(")"));
    }

    private static Doc BraceFields(IReadOnlyList<Doc> items, bool forceBreak) =>
        DelimitedList("{", "}", items, forceBreak, spaceWhenInline: true);

    /// <summary>
    /// A delimited comma list. With <paramref name="forceBreak"/> (a source
    /// trailing comma) it always breaks one-per-line with a trailing comma;
    /// otherwise it groups, staying inline when it fits.
    /// </summary>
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

    // -------------------------------------------------------------------------
    // Precedence (mirrors the parser's operator chain)
    // -------------------------------------------------------------------------

    private Doc ParenIf(AstNode node, bool parenthesize) =>
        parenthesize ? Doc.Concat(T("("), Expr(node), T(")")) : Expr(node);

    /// <summary>The level <c>ParseAddSub</c> reads. A colon-bound comparison in
    /// a <c>verify</c> expectation reads its operand there.</summary>
    private const int AdditiveLevel = 5;

    /// <summary>The level <c>ParseLogicalOr</c> reads, which is the level a
    /// <c>with</c> base holds. Only a <c>with</c> and a lambda sit below it.</summary>
    private const int LogicalOrLevel = 1;

    /// <summary>
    /// The level of a postfix target. Four positions hold one: a call target, a
    /// member-access object, an index collection, and a UNARY operand. The
    /// parser reads a unary operand with <c>ParsePostfixExpr</c>, not with
    /// <c>ParseUnaryOrPostfix</c>. Unary thus does not nest. The parentheses of
    /// <c>-(-a)</c> carry the program.
    /// </summary>
    private const int PostfixLevel = 100;

    /// <summary>
    /// A postfix target that needs parentheses. The grammar level answers most
    /// of it. <see cref="IsBlockBodied"/> answers the rest. The call target is
    /// the one postfix position that does not ask.
    /// </summary>
    private static bool NeedsParenthesesAsPostfixTarget(AstNode node) =>
        Prec(node) < PostfixLevel || IsBlockBodied(node);

    /// <summary>
    /// An atom whose body is a brace block: <c>if</c>, <c>match</c> and
    /// <c>table</c>. The grammar reads one bare in every operand position. These
    /// parentheses are thus a LAYOUT rule, not a precedence one. They keep the
    /// operator visible next to the closing brace. The grid pins each position,
    /// the call target included, where the printer writes none.
    /// </summary>
    private static bool IsBlockBodied(AstNode node) => node is IfExpr or MatchExpr or TableExpr;

    /// <summary>
    /// A node that prints as a bare name path. <c>ParseAtom</c> reads a type
    /// name and every dotted segment after it as ONE qualified name. A member
    /// access over such a path thus has exactly one spelling: <c>(S.X).A</c>.
    /// Without the parentheses the text re-parses to a
    /// <see cref="QualifiedIdentifierExpr"/>. That is a different node kind, and
    /// a different Logic Hash. The token kinds below mirror the parser's
    /// <c>IsTypeNameStart</c>. The grid's atom axis crosses one spelling of each
    /// token kind, so a kind added there fails the gate.
    /// </summary>
    private static bool AbsorbsAFollowingDot(AstNode node) => node switch
    {
        QualifiedIdentifierExpr => true,
        IdentifierExpr id => StartsAQualifiedName(id.Name),
        _ => false,
    };

    /// <summary>
    /// A name the parser reads as the head of a qualified name. A lower-case or
    /// <c>_</c> initial answers NO without the lexer: no type name and no
    /// type-name keyword starts that way. A caseless or titlecase initial is
    /// neither lower-case nor <c>_</c>, so the lexer answers for it.
    /// </summary>
    private static bool StartsAQualifiedName(string name) =>
        name.Length > 0
        && !char.IsLower(name[0]) && name[0] != '_'
        && FirstTokenKind(name) is TokenKind.TypeIdentifier or TokenKind.Option
            or TokenKind.Result or TokenKind.List or TokenKind.Map;

    /// <summary>
    /// A name <c>ParsePrimaryAtom</c> reads whole: a plain identifier, or a type
    /// name. It asks the lexer for both. A lower-case initial does NOT decide
    /// this one: every lower-case keyword also starts that way. And <c>_</c> is
    /// its own token kind, which <c>ParsePrimaryAtom</c> has no case for.
    /// </summary>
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

    /// <summary>
    /// The grammar level that produces a node, thus the tightest position that
    /// holds it without parentheses. A level BELOW the true one is safe: it
    /// keeps parentheses that the grammar does not need. A level above it drops
    /// parentheses the grammar does need.
    /// <c>FormatterPrecedenceGridTests</c> crosses each named shape with each
    /// position, itself included.
    /// </summary>
    internal static int Prec(AstNode node) => node switch
    {
        BinaryExpr b => OpPrec(b.Operator),
        UnaryExpr => 7,
        // `rounded` is a suffix the parser reads one level ABOVE `*` and `/`
        // (ParseMulDivRounded). A rounded division is thus legal
        // unparenthesized exactly where an additive operand is.
        // FormatterPrecedenceGridTests
        //   .ParenthesisGrid_MatchesGolden_AndEveryCellReParsesToTheSameTree
        // pins each position.
        RoundedDivisionExpr => 5,
        // `ParseExpr` reads the base of a `with` with `ParseLogicalOr`, and then
        // accepts ONE `with` suffix. A lambda is not in the chain at all:
        // `ParseCallArg` builds one. An `if`, `match` or `table` is an ATOM.
        WithExpr or LambdaExpr => 0,
        _ => PostfixLevel,
    };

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
