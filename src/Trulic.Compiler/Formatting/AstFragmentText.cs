using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Parsing;

namespace Trulic.Compiler.Formatting;

/// <summary>Source text of an Ast fragment that the parser reads back as the same fragment, for a caller that
/// holds an Ast node and not its syntax. The text has no layout: a <c>Formatter</c> fragment entry such as
/// <see cref="Formatter.FormatExpression(string, FormattingOptions?)"/> lays it out. It keeps each trailing
/// comma, which forces a list to break, and puts an operand in parentheses where the operators need them or
/// more often; the layout writes only the parentheses that the operators need.</summary>
internal static class AstFragmentText
{
    public static string Expression(AstNode node) => Expr(node, pattern: false);

    public static string Pattern(AstNode node) => PatternText(node);

    public static string Block(Block block) => BlockText(block);

    public static string ArmBody(AstNode body) => body is Block block ? BlockText(block) : Statement(body, semicolon: false);

    public static string MatchArm(MatchArm arm)
    {
        var guard = arm.Guard is null ? "" : " when " + Expr(arm.Guard, pattern: false);
        return PatternText(arm.Pattern) + guard + " => " + ArmBody(arm.Body);
    }

    public static string TableRow(TableRow row) =>
        "(" + string.Join(", ", row.Patterns.Select(PatternText)) + ") => " + Expr(row.Result, pattern: false);

    /// <summary>A verify row as the verify block of <paramref name="owner"/> writes it.</summary>
    public static string VerifyRow(VerifyAssertion row, VerifyRowOwner owner)
    {
        string inputs;
        if (owner != VerifyRowOwner.Transitions)
        {
            inputs = (row.SubjectExplicit ? "it(" : "(") + string.Join(", ", row.Inputs.Select(Expression)) + ")";
        }
        else
        {
            inputs = row.Inputs.Count > 0 ? Expression(row.Inputs[0]) : "()";
            if (Analysis.TransitionFacts.FromStateOf(row) is { } from)
                inputs += " from " + Expression(from);
        }
        return inputs + " " + Expectation(row.Expected);
    }

    private static string Expectation(VerifyExpectation e)
    {
        if (e.PatternItems is not null)
            return "is " + Delimited("{ ", " }", e.PatternItems.Select(PatternItem), e.TrailingComma);
        if (e.TaggedWith is not null)
            return "is " + Expression(e.EqualityValue!) + (e.NotTagged ? " not" : "") + " tagged ["
                + string.Join(", ", e.TaggedWith.Select(t => "@" + t.Name)) + "]";
        if (e.RejectsValue is not null)
            return "rejects " + Expression(e.RejectsValue);
        if (e.EmitsValues is not null)
            return "== " + Expression(e.EqualityValue!) + " emits " + Delimited("[", "]", e.EmitsValues.Select(Expression), e.TrailingComma);
        return Syntax.VerifyExpectationFormatter.Keyword(e) + " " + Expression(e.EqualityValue!);
    }

    // An entry of an `is { … }` expectation in the form the parser lowered it from.
    private static string PatternItem(VerifyPatternItem item)
    {
        if (item.Field is not null)
            return Expression(item.Field);
        if (item.BoundPath is not null
            && ComparisonPatterns.FieldExpectationEntries(item.Predicate!, item.BoundPath) is { } entries)
            return string.Join(".", item.BoundPath) + ": " + FieldRelative(entries);
        if (item is { ColonBound: true, BoundPath: null }
            && ComparisonPatterns.AsNestedExpectation(item.Predicate!) is { } nested)
            return string.Join(".", nested.Path) + ": "
                + Delimited("{ ", " }", nested.Entries.Select(NestedEntry), trailingComma: false);
        return Expression(item.Predicate!);
    }

    private static string NestedEntry(ComparisonPatterns.NestedEntry entry) =>
        string.Join(".", entry.Path) + ": " + (entry.Expectation is [{ Connector: "", Comparison: { Operator: "==" } only }]
            ? Expression(only.Operand)
            : FieldRelative(entry.Expectation));

    private static string FieldRelative(IReadOnlyList<ComparisonPatterns.FieldExpectationEntry> entries) =>
        string.Join("", entries.Select((entry, i) => (i > 0 ? " " + entry.Connector + " " : "")
            + (entry.Comparison is { } cmp ? cmp.Operator + " " + Operand(cmp.Operand) : Expression(entry.Whole))));

    private static string BlockText(Block block)
    {
        var lines = block.Statements.Select(s => Statement(s, semicolon: true)).ToList();
        if (block.TrailingExpr is not null)
            lines.Add(Expr(block.TrailingExpr, pattern: false) + ";");
        return lines.Count == 0 ? "{ }" : "{\n" + string.Join("\n", lines) + "\n}";
    }

    private static string Statement(AstNode node, bool semicolon)
    {
        var semi = semicolon ? ";" : "";
        return node switch
        {
            LetStatement let => "let " + let.Name + (let.TypeAnnotation is null ? "" : ": " + let.TypeAnnotation.Format())
                + " = " + Expression(let.Value) + semi,
            ReturnStatement ret => "return " + Expression(ret.Value) + semi,
            RejectStatement rej => "reject " + Expression(rej.Error) + semi,
            EmitStatement emit => "emit " + Expression(emit.Event) + semi,
            IfStatement ifs => IfStatement(ifs),
            ExprStatement es => Expression(es.Expression) + semi,
            _ => Expression(node) + semi,
        };
    }

    private static string IfStatement(IfStatement ifs)
    {
        var text = "if (" + Expression(ifs.Condition) + ") " + BlockText(ifs.ThenBlock);
        if (ifs.ElseBlock is { } otherwise)
            text += " else " + (otherwise.IsElseIf ? IfStatement((IfStatement)otherwise.Statements[0]) : BlockText(otherwise));
        return text;
    }

    private static string PatternText(AstNode pattern) =>
        ComparisonPatterns.AsLeadingOperatorPattern(pattern) is { } leading
            ? leading.Operator + " " + ComparisonOperand(leading.Operand)
            : Expr(pattern, pattern: true);

    private static string Expr(AstNode node, bool pattern) => node switch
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
        BinaryExpr b when pattern && ComparisonPatterns.IsLeadingOperatorPattern(b) => PatternText(b),
        BinaryExpr b => Binary(b, pattern),
        UnaryExpr u => u.Operator + Operand(u.Operand, pattern),
        RoundedExpr r => Operand(r.Operand, pattern) + " rounded " + r.RoundingMode
            + (r.Increment is not null ? " by " + Expr(r.Increment, pattern) : " to " + r.DecimalPlaces.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        CallExpr c => Operand(c.Target, pattern) + Arguments(c.Arguments, pattern),
        // `Shape.Area` would read as one qualified name, so such an object takes parentheses.
        MemberAccessExpr m => (m.Object is IdentifierExpr id && Parser.StartsAQualifiedName(id.Name) || m.Object is QualifiedIdentifierExpr
            ? "(" + Expr(m.Object, pattern) + ")"
            : Operand(m.Object, pattern)) + "." + m.MemberName,
        IndexExpr ix => Operand(ix.Collection, pattern) + "[" + Expr(ix.Index, pattern) + "]",
        WithExpr w => Operand(w.Base, pattern) + " with " + Delimited("{ ", " }", w.Assignments.Select(a => Expr(a, pattern)), w.TrailingComma),
        ConstructExpr ce => (ce.Type.Name.Length == 0 ? "" : ce.Type.Format() + " ") + Fields(ce, pattern),
        SomeExpr { NoPayload: true } => "Some",
        SomeExpr s => "Some(" + Expr(s.Value, pattern) + ")",
        BindingPattern binding => binding.Case switch
        {
            IdentifierExpr { Name: "_" } => binding.Name.Name,
            CallExpr call => Expr(call.Target, pattern) + " " + binding.Name.Name + Arguments(call.Arguments, pattern),
            ConstructExpr { Bare: false } ce => ce.Type.Format() + " " + binding.Name.Name + " " + Fields(ce, pattern),
            _ => Expr(binding.Case, pattern) + " " + binding.Name.Name,
        },
        TypeCasePattern typeCase => typeCase.Type.Format(),
        NoneExpr => "None",
        IfExpr ife => "if (" + Expr(ife.Condition, pattern) + ") { " + Expr(ife.ThenBranch, pattern)
            + (ife.IsElseIf ? " } else " + Expr(ife.ElseBranch, pattern) : " } else { " + Expr(ife.ElseBranch, pattern) + " }"),
        ListExpr list => Delimited("[", "]", list.Elements.Select(e => Expr(e, pattern)), list.TrailingComma),
        LambdaExpr lambda => lambda.Parameter + " => " + Expr(lambda.Body, pattern),
        MatchExpr match => "match " + Expr(match.Subject, pattern) + " {\n" + string.Join("\n", match.Arms.Select(MatchArm)) + "\n}",
        TableExpr table => "table (" + string.Join(", ", table.InputVars.Select(i => i is IdentifierExpr id ? id.Name : ""))
            + ") {\n" + string.Join("\n", table.Rows.Select(TableRow)) + "\n}",
        FieldAssignment fa => (fa.Key is { } key ? Expr(key, pattern) : string.Join(".", fa.Path)) + ": " + Expr(fa.Value, pattern),
        IndexedFieldAssignment ifa => string.Join(".", ifa.Segments.Select(s =>
            s.Index is null ? s.FieldName : s.FieldName + "[" + Expr(s.Index, pattern) + "]")) + ": " + Expr(ifa.Value, pattern),
        _ => $"/* unsupported expr: {node.GetType().Name} */",
    };

    private static string Fields(ConstructExpr ce, bool pattern) =>
        Delimited("{ ", " }", (ce.WrittenAssignments ?? ce.Assignments).Select(a => Expr(a, pattern)), ce.TrailingComma);

    private static string Arguments(IReadOnlyList<AstNode> arguments, bool pattern) =>
        "(" + string.Join(", ", arguments.Select(a => Expr(a, pattern))) + ")";

    private static string Delimited(string open, string close, IEnumerable<string> items, bool trailingComma) =>
        open + string.Join(", ", items) + (trailingComma ? "," : "") + close;

    private static string Binary(BinaryExpr b, bool pattern)
    {
        var p = Precedence(b.Operator);
        var left = Prec(b.Left) < p || IsBlockBodied(b.Left) || b.Left is RoundedExpr && b.Operator is "+" or "-";
        var right = Prec(b.Right) <= p || IsBlockBodied(b.Right) || b.Right is RoundedExpr && b.Operator is "+" or "-";
        return Parenthesized(b.Left, left, pattern) + " " + b.Operator + " " + Parenthesized(b.Right, right, pattern);
    }

    // An operand of a postfix or prefix operator, in parentheses unless it is an atom.
    private static string Operand(AstNode node, bool pattern = false) =>
        Parenthesized(node, Prec(node) < PostfixLevel || IsBlockBodied(node), pattern);

    // The operand of a leading comparison, `> 3`, which the parser reads as an atom.
    private static string ComparisonOperand(AstNode node) =>
        Parenthesized(node, node is not (IdentifierExpr or QualifiedIdentifierExpr or ConstructExpr or ItExpr
            or LiteralExpr { Kind: not Syntax.LiteralKind.None }), pattern: false);

    private static string Parenthesized(AstNode node, bool parenthesize, bool pattern) =>
        parenthesize ? "(" + Expr(node, pattern) + ")" : Expr(node, pattern);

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
