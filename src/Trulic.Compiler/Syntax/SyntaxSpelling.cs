using System.Globalization;
using System.Text;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax;

/// <summary>The canonical one-line spelling of a node of the lossless tree, which a diagnostic, a hover or
/// the docs quote (ADR 0051). It reads only the tokens: it drops trivia and parentheses, writes canonical
/// spaces and parentheses, and writes each literal by its value.
/// <para>Where the parser desugars, the printer writes what the Ast node holds: a comparison pattern
/// <c>&gt; 0</c> as <c>_ &gt; 0</c>, a sign before a parenthesized number <c>-(1)</c> as <c>-1</c>, a bound case
/// <c>Circle(r) c</c> as <c>Circle c(r)</c>, and an <c>if</c>, a <c>match</c> or a <c>table</c> as the formatter's
/// placeholder. An item of an <c>is { … }</c> expectation spells the predicate it checks: <c>Zip: &gt; "0"</c> as
/// <c>Zip &gt; "0"</c>, and <c>Home: { Zip: "0", City: "x" }</c> as <c>Home.Zip == "0" &amp;&amp; Home.City == "x"</c>;
/// <c>F: v</c> at the top of the expectation spells as itself. A part that the parser made up, such as the binder
/// of <c>Circle c</c>, has no node of its own, so a reader that holds one keeps the formatter.</para>
/// <para>The work is linear in the size of the node, and no chain of operands recurses.</para></summary>
internal static class SyntaxSpelling
{
    /// <summary>The spelling of <paramref name="node"/>, or an empty string for null. A missing part of a tree
    /// with parse errors spells as an empty string.</summary>
    public static string Spell(SyntaxNode? node) => node is null ? "" : new Writer(EnclosingFieldPath(node)).Write(node);

    /// <inheritdoc cref="Spell(SyntaxNode?)"/>
    public static string Spell(SyntaxView? view) => Spell(view?.Node);

    /// <summary>The canonical head of a lambda: <c>x</c> for one parameter, <c>(a, b)</c> for more.</summary>
    public static string LambdaHead(IReadOnlyList<string> parameters) =>
        parameters.Count == 1 ? parameters[0] : "(" + string.Join(", ", parameters) + ")";

    /// <summary>Whether <see cref="Spell(SyntaxNode?)"/> writes a node of <paramref name="kind"/>; it writes any
    /// other kind as <c>&lt;Kind&gt;</c>.</summary>
    public static bool Spells(SyntaxKind kind) => SyntaxViews.IsValue(kind) || kind is
        SyntaxKind.FieldAssignment or SyntaxKind.FieldPattern or SyntaxKind.MapEntry or SyntaxKind.VerifyLabeledInput
        or SyntaxKind.IndexedFieldAssignment or SyntaxKind.VerifyFactSequence or SyntaxKind.FieldExpectation
        or SyntaxKind.NestedFieldExpectation or SyntaxKind.FieldComparisonExpectation
        or SyntaxKind.TypeReference or SyntaxKind.TagApplication;

    private static int Precedence(string? op) => op switch
    {
        "||" => 1,
        "&&" => 2,
        "==" or "!=" => 3,
        "<" or "<=" or ">" or ">=" => 4,
        "+" or "-" => 5,
        "*" or "/" or "%" => 6,
        _ => 0,
    };

    private static readonly int ConjunctionPrecedence = Precedence("&&");
    private static readonly int AdditivePrecedence = Precedence("+");
    private static readonly int MultiplicativePrecedence = Precedence("*");

    /// <summary>Enters the field that the items and comparisons after it read, as in <c>Home: { … }</c>.</summary>
    private sealed record EnterField(IReadOnlyList<string> Names);

    /// <summary>Leaves the field that the matching <see cref="EnterField"/> entered.</summary>
    private sealed record LeaveField(int Count);

    /// <summary>Starts or ends an item that the writer spells as written, with its colon and braces.</summary>
    private sealed record AsWritten(bool Enter);

    /// <summary>Writes a node from an explicit stack of work: text to append, a node to expand, or a field to enter
    /// or leave. Expanding a node adds its parts to the stack in order, so a chain never recurses. The path of the
    /// field is one buffer of names, written out only where a comparison reads it.</summary>
    private sealed class Writer(List<string> fieldPath)
    {
        private readonly StringBuilder _text = new();
        private readonly Stack<object> _work = new();
        private readonly List<object> _parts = [];
        private readonly List<string> _fieldPath = fieldPath;
        private int _asWritten;

        public string Write(SyntaxNode root)
        {
            _work.Push(root);
            while (_work.Count > 0)
            {
                switch (_work.Pop())
                {
                    case string text:
                        _text.Append(text);
                        break;
                    case EnterField enter:
                        _fieldPath.AddRange(enter.Names);
                        break;
                    case LeaveField leave:
                        _fieldPath.RemoveRange(_fieldPath.Count - leave.Count, leave.Count);
                        break;
                    case AsWritten written:
                        _asWritten += written.Enter ? 1 : -1;
                        break;
                    case var node:
                        _parts.Clear();
                        Expand((SyntaxNode)node);
                        for (var i = _parts.Count - 1; i >= 0; i--)
                            _work.Push(_parts[i]);
                        break;
                }
            }
            return _text.ToString();
        }

        private void Add(string? text)
        {
            if (text is { Length: > 0 })
                _parts.Add(text);
        }

        private void Add(SyntaxNode? node)
        {
            if (node is not null)
                _parts.Add(node);
        }

        private void Add(SyntaxView? view) => Add(view?.Node);

        private void Expand(SyntaxNode syntax)
        {
            if (Through(syntax) is not { } node)
                return;
            switch (SyntaxView.Of(node))
            {
                case LiteralExpressionSyntax literal:
                    Add(LiteralText(literal.LiteralToken, signed: false));
                    break;
                case LiteralPatternSyntax literal:
                    Add(LiteralText(literal.LiteralToken, signed: node.ChildToken(TokenKind.Minus) is not null));
                    break;
                case NameExpressionSyntax name:
                    Add(name.Name);
                    break;
                case NamePatternSyntax name:
                    Add(name.Name);
                    break;
                case WildcardPatternSyntax wildcard:
                    Add(wildcard.Name);
                    break;
                case QualifiedNameExpressionSyntax qualified:
                    Qualified(qualified.PartTokens, qualified.HeadTypeArguments);
                    break;
                case CasePatternSyntax casePattern:
                    Qualified(casePattern.PartTokens, casePattern.HeadTypeArguments);
                    break;
                case ItExpressionSyntax:
                    Add("it");
                    break;
                case BinaryExpressionSyntax binary:
                    Binary(binary.Left?.Node, binary.Operator, binary.Right?.Node);
                    break;
                case BinaryPatternSyntax binary:
                    Binary(binary.Left?.Node, binary.Operator, binary.Right?.Node);
                    break;
                case ComparisonPatternSyntax comparison:
                    // The Ast compares a made-up `_` subject.
                    Binary(null, comparison.Operator, comparison.Right?.Node, leftText: "_");
                    break;
                case FieldComparisonExpectationSyntax comparison when _asWritten > 0:
                    Add(comparison.Operator + " ");
                    Add(comparison.Right);
                    break;
                case FieldComparisonExpectationSyntax comparison:
                    // The Ast compares a made-up read of the field the expectation names.
                    Binary(null, comparison.Operator, comparison.Right?.Node, leftText: FieldPath([]));
                    break;
                case FieldExpectationSyntax field when _asWritten > 0:
                    WrittenFieldExpectation(field, field.OwnPath);
                    break;
                case FieldExpectationSyntax field when IsPayloadItem(field):
                    WrittenFieldExpectation(field, field.Path);
                    break;
                case FieldExpectationSyntax field:
                    FieldExpectation(field);
                    break;
                case NestedFieldExpectationSyntax nested when _asWritten > 0:
                    Add("{ ");
                    for (var i = 0; i < nested.Items.Count; i++)
                    {
                        if (i > 0)
                            Add(", ");
                        Add(nested.Items[i]);
                    }
                    Add(" }");
                    break;
                case NestedFieldExpectationSyntax nested:
                    // The Ast keeps a sole item as it is, and joins more with made-up `&&`s, the first item
                    // innermost.
                    var items = nested.Items;
                    if (items.Count == 1)
                    {
                        Add(items[0]);
                        break;
                    }
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (i > 0)
                            Add(" && ");
                        Operand(items[i].Node, ConjunctionPrecedence, isRight: i > 0);
                    }
                    break;
                case UnaryExpressionSyntax unary:
                    Unary(unary.Operator, unary.Operand?.Node);
                    break;
                case UnaryPatternSyntax when FoldedLiteral(node) is { } literal:
                    Add(LiteralText(literal, signed: true));
                    break;
                case UnaryPatternSyntax unary:
                    Unary(unary.Operator, unary.Operand?.Node);
                    break;
                case RoundedExpressionSyntax rounded:
                    Rounded(rounded);
                    break;
                case CallExpressionSyntax call:
                    Call(call.Target?.Node, call.Arguments);
                    break;
                case CasePayloadPatternSyntax payload:
                    Call(payload.Target?.Node, payload.Arguments);
                    break;
                case MemberAccessExpressionSyntax member:
                    MemberAccess(member.Object?.Node, member.MemberName);
                    break;
                case MemberAccessPatternSyntax member:
                    MemberAccess(member.Object?.Node, member.MemberName);
                    break;
                case IndexExpressionSyntax index:
                    var collection = Through(index.Collection?.Node);
                    Parenthesized(collection, BinaryOperator(collection) is not null || IsUnary(collection) || collection?.Kind is
                        SyntaxKind.RoundedExpression or SyntaxKind.WithExpression or SyntaxKind.TernaryExpression or SyntaxKind.LambdaExpression);
                    Add("[");
                    Add(index.Index);
                    Add("]");
                    break;
                case WithExpressionSyntax with:
                    var withBase = Through(with.Base?.Node);
                    Parenthesized(withBase, withBase?.Kind is SyntaxKind.TernaryExpression or SyntaxKind.LambdaExpression);
                    Add(" with { ");
                    Items(with.Assignments);
                    Add(" }");
                    break;
                case ConstructExpressionSyntax construct:
                    Construct(construct.Type, construct.Entries);
                    break;
                case RecordPatternSyntax record:
                    Construct(record.Type, record.Fields);
                    break;
                case SomeExpressionSyntax some:
                    Some(some.Value?.Node);
                    break;
                case SomePatternSyntax { NoPayload: true }:
                    Add("Some");
                    break;
                case SomePatternSyntax some:
                    Some(some.Value?.Node);
                    break;
                case NoneExpressionSyntax or NonePatternSyntax:
                    Add("None");
                    break;
                case BoundCasePatternSyntax bound:
                    BoundCase(bound);
                    break;
                case TypeCasePatternSyntax typeCase:
                    Add(typeCase.Type);
                    break;
                case LambdaExpressionSyntax lambda:
                    Add(LambdaHead(lambda.Parameters));
                    Add(" => ");
                    if (lambda.BlockBody is not null)
                        Add("{ … }");
                    else
                        Add(lambda.Body);
                    break;
                case SetExpressionSyntax set:
                    Construct(set.Type, set.Elements);
                    break;
                case ListExpressionSyntax list:
                    List(list.Elements);
                    break;
                case ListPatternSyntax list:
                    List(list.Elements);
                    break;
                case VerifyFactSequenceSyntax sequence:
                    List(sequence.Elements);
                    break;
                case FieldAssignmentSyntax { IsMapEntry: true } entry:
                    Add(entry.Key);
                    Add(": ");
                    Add(entry.Value);
                    break;
                case FieldAssignmentSyntax field:
                    Add(string.Join(".", field.Path));
                    Add(": ");
                    Add(field.Value);
                    break;
                case IndexedFieldAssignmentSyntax indexed:
                    IndexedField(indexed);
                    break;
                case TypeReferenceSyntax type:
                    Type(type);
                    break;
                case TagApplicationSyntax tag:
                    Tag(tag);
                    break;
                case TernaryExpressionSyntax ternary:
                    Ternary(ternary);
                    break;
                case MatchExpressionSyntax match:
                    Add(match.IsFold ? "<FoldExpr>" : "<MatchExpr>");
                    break;
                case TableExpressionSyntax:
                    Add("<TableExpr>");
                    break;
                default:
                    Add($"<{node.Kind}>");
                    break;
            }
        }

        private void Qualified(IReadOnlyList<SyntaxToken> parts, IReadOnlyList<TypeReferenceSyntax> headTypeArguments)
        {
            for (var i = 0; i < parts.Count; i++)
            {
                // The type arguments come after the head, as in `Option<Money>.Some`.
                if (i > 0 && i == parts.Count - 1 && headTypeArguments.Count > 0)
                    TypeArguments(headTypeArguments);
                if (i > 0)
                    Add(".");
                Add(parts[i].Value);
            }
        }

        private void Binary(SyntaxNode? left, string? op, SyntaxNode? right, string? leftText = null)
        {
            var precedence = Precedence(op);
            if (leftText is not null)
                Add(leftText);
            else
                Operand(left, precedence, isRight: false);
            Add(" ");
            Add(op);
            Add(" ");
            Operand(right, precedence, isRight: true);
        }

        private void Operand(SyntaxNode? syntax, int parentPrecedence, bool isRight)
        {
            var node = Through(syntax);
            var parenthesized = node?.Kind switch
            {
                SyntaxKind.RoundedExpression =>
                    // A `rounded` term parses beside `+` and `-` only in parentheses (TRULIC1012).
                    parentPrecedence >= AdditivePrecedence,
                SyntaxKind.TernaryExpression or SyntaxKind.LambdaExpression or SyntaxKind.WithExpression => true,
                _ => BinaryOperator(node) is { } op
                    && (isRight ? Precedence(op) <= parentPrecedence : Precedence(op) < parentPrecedence),
            };
            Parenthesized(node, parenthesized);
        }

        private void Ternary(TernaryExpressionSyntax ternary)
        {
            TernaryPart(ternary.Condition?.Node);
            Add(" ? ");
            TernaryPart(ternary.ThenBranch?.Node);
            Add(" : ");
            TernaryPart(ternary.ElseBranch?.Node);
        }

        private void TernaryPart(SyntaxNode? syntax)
        {
            var node = Through(syntax);
            Parenthesized(node, node?.Kind is SyntaxKind.TernaryExpression or SyntaxKind.RoundedExpression or SyntaxKind.LambdaExpression);
        }

        // An item of an `is { … }` expectation: the predicate the Ast builds for it.
        private void FieldExpectation(FieldExpectationSyntax field)
        {
            var names = field.OwnPath;
            if (field.Value is { } value)
            {
                // At the top, `F: v` is a field assignment; inside `G: { … }` it compares the field.
                if (field.Node.Parent?.Kind == SyntaxKind.NestedFieldExpectation)
                    Binary(null, "==", value.Node, leftText: FieldPath(names ?? []));
                else
                {
                    Add(string.Join(".", names ?? []));
                    Add(": ");
                    Add(value);
                }
            }
            else if (field.Predicate is { } predicate)
            {
                if (names is null)
                {
                    Add(predicate);
                    return;
                }
                _parts.Add(new EnterField(names));
                Add(predicate);
                _parts.Add(new LeaveField(names.Count));
            }
        }

        // An item in the braces of an expected payload, spelled as the author writes it, so that the text compiles
        // back to the same item.
        private void WrittenFieldExpectation(FieldExpectationSyntax field, IReadOnlyList<string>? names)
        {
            _parts.Add(new AsWritten(Enter: true));
            if (names is not null)
            {
                Add(string.Join(".", names));
                Add(": ");
            }
            Add(field.Value);
            Add(field.Predicate);
            _parts.Add(new AsWritten(Enter: false));
        }

        private static bool IsPayloadItem(FieldExpectationSyntax field)
        {
            var list = field.Node.Parent;
            while (list?.Kind == SyntaxKind.NestedFieldExpectation)
                list = list.Parent?.Parent;
            return list?.Kind == SyntaxKind.ConstructFieldList;
        }

        // The field a comparison reads: the fields entered so far, then the names of its own item.
        private string FieldPath(IReadOnlyList<string> names) => string.Join(".", _fieldPath.Concat(names));

        private void Unary(string? op, SyntaxNode? operand)
        {
            Add(op);
            var node = Through(operand);
            Parenthesized(node, BinaryOperator(node) is not null || IsRounded(node) || IsUnary(node)
                || node?.Kind is SyntaxKind.TernaryExpression or SyntaxKind.WithExpression or SyntaxKind.LambdaExpression);
        }

        private void Rounded(RoundedExpressionSyntax rounded)
        {
            var operand = Through(rounded.Operand?.Node);
            Parenthesized(operand,
                BinaryOperator(operand) is { } op && Precedence(op) < MultiplicativePrecedence
                || IsRounded(operand)
                || operand?.Kind is SyntaxKind.TernaryExpression or SyntaxKind.WithExpression or SyntaxKind.LambdaExpression);
            Add(" rounded ");
            Add(rounded.RoundingMode);
            Add(" ");
            if (rounded.Increment is { } increment)
            {
                Add("by ");
                Add(increment);
            }
            else
            {
                Add("to " + rounded.DecimalPlaces.ToString(CultureInfo.InvariantCulture));
            }
        }

        private void Call(SyntaxNode? target, IReadOnlyList<SyntaxView> arguments)
        {
            Add(target);
            Add("(");
            Items(arguments);
            Add(")");
        }

        private void MemberAccess(SyntaxNode? obj, string? member)
        {
            var node = Through(obj);
            Parenthesized(node, BinaryOperator(node) is not null || IsUnary(node) || node?.Kind is
                SyntaxKind.RoundedExpression or SyntaxKind.WithExpression or SyntaxKind.TernaryExpression or SyntaxKind.LambdaExpression);
            Add(".");
            Add(member);
        }

        private void Some(SyntaxNode? value)
        {
            Add("Some(");
            Add(value);
            Add(")");
        }

        private void Construct(TypeReferenceSyntax? type, IReadOnlyList<SyntaxView> fields)
        {
            // A bare `{ … }` names no type; the slot it fills gives it one.
            if (type is { Name: not null })
            {
                Add(type);
                Add(" ");
            }
            BareFields(fields);
        }

        private void BareFields(IReadOnlyList<SyntaxView> fields)
        {
            if (fields.Count == 0)
            {
                Add("{}");
                return;
            }
            Add("{ ");
            Items(fields);
            Add(" }");
        }

        // The formatter writes `Case binder(payload)` and `Case binder { fields }` whether the payload comes
        // before or after the binder.
        private void BoundCase(BoundCasePatternSyntax bound)
        {
            var head = Through(bound.Case?.Node);
            if (bound.Arguments is { } arguments)
            {
                Add(head);
                Binder(bound.Name);
                Add("(");
                Items(arguments);
                Add(")");
            }
            else if (bound.Fields is { } fields)
            {
                CaseType(head);
                Binder(bound.Name);
                Add(" ");
                BareFields(fields);
            }
            else if (SyntaxView.Of(head) is CasePayloadPatternSyntax payload)
            {
                Add(payload.Target);
                Binder(bound.Name);
                Add("(");
                Items(payload.Arguments);
                Add(")");
            }
            else if (SyntaxView.Of(head) is RecordPatternSyntax { Bare: false } record)
            {
                Add(record.Type);
                Binder(bound.Name);
                Add(" ");
                BareFields(record.Fields);
            }
            else
            {
                Add(head);
                Binder(bound.Name);
            }
        }

        private void Binder(string? name) => Add(" " + name);

        // The type the Ast makes up for a case with fields after its binder: its dotted name without the type
        // arguments of its head, or the type of a generic case.
        private void CaseType(SyntaxNode? head)
        {
            switch (SyntaxView.Of(head))
            {
                case TypeCasePatternSyntax typeCase:
                    Add(typeCase.Type);
                    break;
                case CasePatternSyntax casePattern:
                    Add(string.Join(".", casePattern.Parts));
                    break;
                default:
                    Add(head);
                    break;
            }
        }

        private void List(IReadOnlyList<SyntaxView> elements)
        {
            Add("[");
            Items(elements);
            Add("]");
        }

        private void IndexedField(IndexedFieldAssignmentSyntax indexed)
        {
            var segments = indexed.Segments;
            for (var i = 0; i < segments.Count; i++)
            {
                if (i > 0)
                    Add(".");
                Add(segments[i].FieldName);
                if (segments[i].Index is { } index)
                {
                    Add("[");
                    Add(index);
                    Add("]");
                }
            }
            Add(": ");
            Add(indexed.Value);
        }

        private void Type(TypeReferenceSyntax type)
        {
            Add(type.Name);
            if (type.TypeArgs is { Count: > 0 } arguments)
                TypeArguments(arguments);
        }

        private void TypeArguments(IReadOnlyList<TypeReferenceSyntax> arguments)
        {
            Add("<");
            Items(arguments);
            Add(">");
        }

        private void Tag(TagApplicationSyntax tag)
        {
            Add("@" + tag.Name);
            if (tag.Args is { Count: > 0 } arguments)
            {
                Add("(");
                Items(arguments);
                Add(")");
            }
        }

        private void Items(IReadOnlyList<SyntaxView> items)
        {
            var first = items.Count > 0 && items[0].Kind == SyntaxKind.HistoryState ? 1 : 0;
            for (var i = first; i < items.Count; i++)
            {
                if (i > first)
                    Add(", ");
                Add(items[i]);
            }
        }

        private void Parenthesized(SyntaxNode? node, bool parenthesized)
        {
            if (parenthesized)
                Add("(");
            Add(node);
            if (parenthesized)
                Add(")");
        }
    }

    private static string? LiteralText(SyntaxToken? token, bool signed)
    {
        if (token is null)
            return null;
        var value = token.Kind switch
        {
            TokenKind.StringLiteral => "\"" + CSharpSpelling.EscapeStringLiteral(token.Value) + "\"",
            TokenKind.True => "true",
            TokenKind.False => "false",
            _ => token.Value,
        };
        return signed ? "-" + value : value;
    }

    // The operator of a node the Ast holds as a binary operation, or null. An item of a nested expectation is
    // the comparison or the conjunction the Ast builds for it.
    private static string? BinaryOperator(SyntaxNode? node)
    {
        while (true)
        {
            switch (SyntaxView.Of(node))
            {
                case BinaryExpressionSyntax binary:
                    return binary.Operator ?? "";
                case BinaryPatternSyntax binary:
                    return binary.Operator ?? "";
                case ComparisonPatternSyntax comparison:
                    return comparison.Operator ?? "";
                case FieldComparisonExpectationSyntax comparison:
                    return comparison.Operator ?? "";
                case NestedFieldExpectationSyntax nested:
                    var items = nested.Items;
                    if (items.Count != 1)
                        return items.Count > 1 ? "&&" : null;
                    node = items[0].Node;
                    break;
                case FieldExpectationSyntax field when node!.Parent?.Kind == SyntaxKind.NestedFieldExpectation:
                    if (field.Value is not null)
                        return "==";
                    node = Through(field.Predicate?.Node);
                    break;
                default:
                    return null;
            }
        }
    }

    private static bool IsRounded(SyntaxNode? node) => node?.Kind == SyntaxKind.RoundedExpression;

    private static bool IsUnary(SyntaxNode? node) =>
        node?.Kind == SyntaxKind.UnaryExpression || node?.Kind == SyntaxKind.UnaryPattern && FoldedLiteral(node) is null;

    /// <summary>The number of a sign before a parenthesized number in a pattern, such as <c>-(1)</c>, which the Ast
    /// folds into one literal <c>-1</c>; null for any other unary pattern.</summary>
    private static SyntaxToken? FoldedLiteral(SyntaxNode node) =>
        node.FirstToken() is { Kind: TokenKind.Minus }
        && SyntaxView.Of(Through(node.ChildNodes().FirstOrDefault())) is LiteralPatternSyntax literal
        && literal.Node.ChildToken(TokenKind.Minus) is null
        && literal.LiteralToken is { Kind: TokenKind.IntegerLiteral or TokenKind.DecimalLiteral or TokenKind.HexLiteral } number
            ? number
            : null;

    // The path of the field that the expectations around a node read, outermost first: empty outside an
    // `is { … }` item. The writer extends it as it enters a nested item, so it walks the ancestors once.
    private static List<string> EnclosingFieldPath(SyntaxNode node)
    {
        var paths = new List<IReadOnlyList<string>>();
        for (var ancestor = node.Parent; ancestor?.Kind is SyntaxKind.BinaryPattern or SyntaxKind.ParenthesizedPattern
                 or SyntaxKind.FieldExpectation or SyntaxKind.NestedFieldExpectation; ancestor = ancestor.Parent)
        {
            if (SyntaxView.Of(ancestor) is FieldExpectationSyntax { OwnPath: { } path })
                paths.Add(path);
        }
        paths.Reverse();
        return [.. paths.SelectMany(p => p)];
    }

    // The node inside any parentheses around it.
    private static SyntaxNode? Through(SyntaxNode? node)
    {
        while (node?.Kind is SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern)
            node = node.ChildNodes().FirstOrDefault();
        return node;
    }
}
