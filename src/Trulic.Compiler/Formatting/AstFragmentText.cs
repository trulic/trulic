using Trulic.Compiler.Ast;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax.Parsing;

namespace Trulic.Compiler.Formatting;

/// <summary>Source text of an Ast fragment that the parser reads back as the same fragment, for a caller that
/// holds an Ast node and not its syntax. The text has no layout: a <c>Formatter</c> fragment entry such as
/// <see cref="Formatter.FormatExpression(string, FormattingOptions?)"/> lays it out. It keeps each trailing
/// comma, which forces a list to break, and puts an operand in parentheses where the operators need them or
/// more often; the layout writes only the parentheses that the operators need.</summary>
internal static class AstFragmentText
{
    public static string Expression(AstNode node, ISet<AstNode>? redacted = null) => Expr(node, pattern: false, redacted);

    public static string Pattern(AstNode node, ISet<AstNode>? redacted = null) => PatternText(node, redacted);

    public static string Block(Block block, ISet<AstNode>? redacted = null) => BlockText(block, redacted);

    public static string ArmBody(AstNode body, ISet<AstNode>? redacted = null) =>
        IsRedacted(body, redacted) ? DocRedaction.Placeholder
        : body is Block block ? BlockText(block, redacted) : Statement(body, semicolon: false, redacted);

    public static string MatchArm(MatchArm arm, ISet<AstNode>? redacted = null)
    {
        var guard = arm.Guard is null ? "" : " when " + Expr(arm.Guard, pattern: false, redacted);
        return PatternText(arm.Pattern, redacted) + guard + " => " + ArmBody(arm.Body, redacted);
    }

    public static string TableRow(TableRow row, ISet<AstNode>? redacted = null) =>
        "(" + string.Join(", ", row.Patterns.Select(p => PatternText(p, redacted))) + ") => " + Expr(row.Result, pattern: false, redacted);

    /// <summary>A verify row as the verify block of <paramref name="owner"/> writes it.</summary>
    public static string VerifyRow(VerifyAssertion row, VerifyRowOwner owner, ISet<AstNode>? redacted = null)
    {
        string inputs;
        if (owner != VerifyRowOwner.Transitions)
        {
            inputs = (row.SubjectExplicit ? "it(" : "(") + string.Join(", ", row.Inputs.Select(i => Expression(i, redacted))) + ")";
        }
        else
        {
            inputs = row.Inputs.Count > 0 ? Expression(row.Inputs[0], redacted) : "()";
            if (Analysis.TransitionFacts.FromStateOf(row) is { } from)
                inputs += " from " + Expression(from, redacted);
        }
        return inputs + " " + Expectation(row.Expected, redacted);
    }

    private static bool IsRedacted(AstNode node, ISet<AstNode>? redacted) =>
        redacted is not null && redacted.Contains(node);

    private static string Expectation(VerifyExpectation e, ISet<AstNode>? redacted)
    {
        if (e.PatternItems is not null)
            return "is " + Delimited("{ ", " }", e.PatternItems.Select(item => PatternItem(item, redacted)), e.TrailingComma);
        if (e.TaggedWith is not null)
            return "is " + Expression(e.EqualityValue!, redacted) + (e.NotTagged ? " not" : "") + " tagged ["
                + string.Join(", ", e.TaggedWith.Select(t => "@" + t.Name)) + "]";
        if (e.RejectsValue is not null)
            return "rejects " + Expression(e.RejectsValue, redacted);
        if (e.EmitsValues is not null)
            return "== " + Expression(e.EqualityValue!, redacted) + " emits " + Delimited("[", "]", e.EmitsValues.Select(v => Expression(v, redacted)), e.TrailingComma);
        return Syntax.VerifyExpectationFormatter.Keyword(e) + " " + Expression(e.EqualityValue!, redacted);
    }

    // An entry of an `is { … }` expectation in the form the parser lowered it from.
    private static string PatternItem(VerifyPatternItem item, ISet<AstNode>? redacted)
    {
        if (item.Field is not null)
            return Expression(item.Field, redacted);
        if (item.Predicate is not null && IsRedacted(item.Predicate, redacted))
            return DocRedaction.Placeholder;
        if (item.BoundPath is not null
            && ComparisonPatterns.FieldExpectationEntries(item.Predicate!, item.BoundPath) is { } entries)
            return string.Join(".", item.BoundPath) + ": " + FieldRelative(entries, redacted);
        if (item is { ColonBound: true, BoundPath: null }
            && ComparisonPatterns.AsNestedExpectation(item.Predicate!) is { } nested)
            return string.Join(".", nested.Path) + ": "
                + Delimited("{ ", " }", nested.Entries.Select(entry => NestedEntry(entry, redacted)), trailingComma: false);
        return Expression(item.Predicate!, redacted);
    }

    private static string NestedEntry(ComparisonPatterns.NestedEntry entry, ISet<AstNode>? redacted) =>
        string.Join(".", entry.Path) + ": " + (entry.Expectation is [{ Connector: "", Comparison: { Operator: "==" } only }]
            ? Expression(only.Operand, redacted)
            : FieldRelative(entry.Expectation, redacted));

    private static string FieldRelative(IReadOnlyList<ComparisonPatterns.FieldExpectationEntry> entries, ISet<AstNode>? redacted) =>
        string.Join("", entries.Select((entry, i) => (i > 0 ? " " + entry.Connector + " " : "")
            + (entry.Comparison is { } cmp ? cmp.Operator + " " + Operand(cmp.Operand, pattern: false, redacted) : Expression(entry.Whole, redacted))));

    private static string BlockText(Block block, ISet<AstNode>? redacted)
    {
        if (IsRedacted(block, redacted))
            return DocRedaction.Placeholder;
        var lines = block.Statements.Select(s => Statement(s, semicolon: true, redacted)).ToList();
        if (block.TrailingExpr is not null)
            lines.Add(Expr(block.TrailingExpr, pattern: false, redacted) + ";");
        return lines.Count == 0 ? "{ }" : "{\n" + string.Join("\n", lines) + "\n}";
    }

    private static string Statement(AstNode node, bool semicolon, ISet<AstNode>? redacted)
    {
        var semi = semicolon ? ";" : "";
        if (IsRedacted(node, redacted))
            return DocRedaction.Placeholder + semi;
        return node switch
        {
            LetStatement let => "let " + let.Name + (let.TypeAnnotation is null ? "" : ": " + let.TypeAnnotation.Format())
                + " = " + Expression(let.Value, redacted) + semi,
            ReturnStatement ret => "return " + Expression(ret.Value, redacted) + semi,
            RejectStatement rej => "reject " + Expression(rej.Error, redacted) + semi,
            EmitStatement emit => "emit " + Expression(emit.Event, redacted) + semi,
            IfStatement ifs => IfStatement(ifs, redacted),
            ExprStatement es => Expression(es.Expression, redacted) + semi,
            _ => Expression(node, redacted) + semi,
        };
    }

    private static string IfStatement(IfStatement ifs, ISet<AstNode>? redacted)
    {
        var text = "if (" + Expression(ifs.Condition, redacted) + ") " + BlockText(ifs.ThenBlock, redacted);
        if (ifs.ElseBlock is { } otherwise)
            text += " else " + (otherwise.IsElseIf ? IfStatement((IfStatement)otherwise.Statements[0], redacted) : BlockText(otherwise, redacted));
        return text;
    }

    private static string PatternText(AstNode pattern, ISet<AstNode>? redacted) =>
        IsRedacted(pattern, redacted)
            ? DocRedaction.Placeholder
            : ComparisonPatterns.AsLeadingOperatorPattern(pattern) is { } leading
                ? leading.Operator + " " + ComparisonOperand(leading.Operand, redacted)
                : Expr(pattern, pattern: true, redacted);

    private static string Expr(AstNode node, bool pattern, ISet<AstNode>? redacted)
    {
        if (IsRedacted(node, redacted))
            return DocRedaction.Placeholder;
        return node switch
        {
            LiteralExpr l => l.Kind switch
            {
                Syntax.LiteralKind.String => TreeDocBuilder.Quote(l.RawValue),
                Syntax.LiteralKind.None => "None",
                _ => l.RawValue,
            },
            IdentifierExpr id => id.Name,
            ItExpr => "it",
            QualifiedIdentifierExpr q => q.Spelling(),
            BinaryExpr b when pattern && ComparisonPatterns.IsLeadingOperatorPattern(b) => PatternText(b, redacted),
            BinaryExpr b => Binary(b, pattern, redacted),
            UnaryExpr u => u.Operator + Operand(u.Operand, pattern, redacted),
            RoundedExpr r => Operand(r.Operand, pattern, redacted) + " rounded " + r.RoundingMode
                + (r.Increment is not null ? " by " + Expr(r.Increment, pattern, redacted) : " to " + r.DecimalPlaces.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            CallExpr c => Operand(c.Target, pattern, redacted) + Arguments(c.Arguments, pattern, redacted),
            // `Shape.Area` would read as one qualified name, so such an object takes parentheses.
            MemberAccessExpr m => (!IsRedacted(m.Object, redacted)
                && (m.Object is IdentifierExpr id && Parser.StartsAQualifiedName(id.Name) || m.Object is QualifiedIdentifierExpr)
                ? "(" + Expr(m.Object, pattern, redacted) + ")"
                : Operand(m.Object, pattern, redacted)) + "." + m.MemberName,
            IndexExpr ix => Operand(ix.Collection, pattern, redacted) + "[" + Expr(ix.Index, pattern, redacted) + "]",
            WithExpr w => Operand(w.Base, pattern, redacted) + " with " + Delimited("{ ", " }", w.Assignments.Select(a => Expr(a, pattern, redacted)), w.TrailingComma),
            ConstructExpr ce => (ce.Type.Name.Length == 0 ? "" : ce.Type.Format() + " ") + Fields(ce, pattern, redacted),
            SomeExpr { NoPayload: true } => "Some",
            SomeExpr s => "Some(" + Expr(s.Value, pattern, redacted) + ")",
            BindingPattern binding => binding.Case switch
            {
                IdentifierExpr { Name: "_" } => binding.Name.Name,
                CallExpr call => Expr(call.Target, pattern, redacted) + " " + binding.Name.Name + Arguments(call.Arguments, pattern, redacted),
                ConstructExpr { Bare: false } ce => ce.Type.Format() + " " + binding.Name.Name + " " + Fields(ce, pattern, redacted),
                _ => Expr(binding.Case, pattern, redacted) + " " + binding.Name.Name,
            },
            TypeCasePattern typeCase => typeCase.Type.Format(),
            NoneExpr => "None",
            IfExpr ife => "if (" + Expr(ife.Condition, pattern, redacted) + ") { " + Expr(ife.ThenBranch, pattern, redacted)
                + (ife.IsElseIf ? " } else " + Expr(ife.ElseBranch, pattern, redacted) : " } else { " + Expr(ife.ElseBranch, pattern, redacted) + " }"),
            ListExpr list => Delimited("[", "]", list.Elements.Select(e => Expr(e, pattern, redacted)), list.TrailingComma),
            LambdaExpr lambda => lambda.Parameter + " => " + Expr(lambda.Body, pattern, redacted),
            MatchExpr match => "match " + Expr(match.Subject, pattern, redacted) + " {\n" + string.Join("\n", match.Arms.Select(a => MatchArm(a, redacted))) + "\n}",
            TableExpr table => "table (" + string.Join(", ", table.InputVars.Select(i => i is IdentifierExpr id ? id.Name : ""))
                + ") {\n" + string.Join("\n", table.Rows.Select(r => TableRow(r, redacted))) + "\n}",
            FieldAssignment fa => (fa.Key is { } key ? Expr(key, pattern, redacted) : string.Join(".", fa.Path)) + ": " + Expr(fa.Value, pattern, redacted),
            IndexedFieldAssignment ifa => string.Join(".", ifa.Segments.Select(s =>
                s.Index is null ? s.FieldName : s.FieldName + "[" + Expr(s.Index, pattern, redacted) + "]")) + ": " + Expr(ifa.Value, pattern, redacted),
            _ => $"/* unsupported expr: {node.GetType().Name} */",
        };
    }

    private static string Fields(ConstructExpr ce, bool pattern, ISet<AstNode>? redacted) =>
        Delimited("{ ", " }", (ce.WrittenAssignments ?? ce.Assignments).Select(a => Expr(a, pattern, redacted)), ce.TrailingComma);

    private static string Arguments(IReadOnlyList<AstNode> arguments, bool pattern, ISet<AstNode>? redacted) =>
        "(" + string.Join(", ", arguments.Select(a => Expr(a, pattern, redacted))) + ")";

    private static string Delimited(string open, string close, IEnumerable<string> items, bool trailingComma) =>
        open + string.Join(", ", items) + (trailingComma ? "," : "") + close;

    private static string Binary(BinaryExpr b, bool pattern, ISet<AstNode>? redacted)
    {
        var p = Precedence(b.Operator);
        var leftRedacted = IsRedacted(b.Left, redacted);
        var rightRedacted = IsRedacted(b.Right, redacted);
        var left = !leftRedacted && (Prec(b.Left) < p || IsBlockBodied(b.Left) || b.Left is RoundedExpr && b.Operator is "+" or "-");
        var right = !rightRedacted && (Prec(b.Right) <= p || IsBlockBodied(b.Right) || b.Right is RoundedExpr && b.Operator is "+" or "-");
        return Parenthesized(b.Left, left, pattern, redacted) + " " + b.Operator + " " + Parenthesized(b.Right, right, pattern, redacted);
    }

    // An operand of a postfix or prefix operator, in parentheses unless it is an atom.
    private static string Operand(AstNode node, bool pattern, ISet<AstNode>? redacted) =>
        IsRedacted(node, redacted)
            ? DocRedaction.Placeholder
            : Parenthesized(node, Prec(node) < PostfixLevel || IsBlockBodied(node), pattern, redacted);

    // The operand of a leading comparison, `> 3`, which the parser reads as an atom.
    private static string ComparisonOperand(AstNode node, ISet<AstNode>? redacted) =>
        IsRedacted(node, redacted)
            ? DocRedaction.Placeholder
            : Parenthesized(node, node is not (IdentifierExpr or QualifiedIdentifierExpr or ConstructExpr or ItExpr
                or LiteralExpr { Kind: not Syntax.LiteralKind.None }), pattern: false, redacted);

    private static string Parenthesized(AstNode node, bool parenthesize, bool pattern, ISet<AstNode>? redacted) =>
        parenthesize ? "(" + Expr(node, pattern, redacted) + ")" : Expr(node, pattern, redacted);

    private const int PostfixLevel = 100;

    private static bool IsBlockBodied(AstNode node) => node is IfExpr or MatchExpr or TableExpr;

    private static int Prec(AstNode node) => node switch
    {
        BinaryExpr b => Precedence(b.Operator),
        UnaryExpr => 7,
        RoundedExpr => 5,
        WithExpr or LambdaExpr => 0,
        _ => PostfixLevel,
    };

    private static int Precedence(string op) => op switch
    {
        "||" => 1,
        "&&" => 2,
        "==" or "!=" => 3,
        "<" or "<=" or ">" or ">=" => 4,
        "+" or "-" => 5,
        _ => 6,
    };
}
