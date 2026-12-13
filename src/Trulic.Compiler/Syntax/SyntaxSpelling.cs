using System.Globalization;
using System.Text;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax;

/// <summary>The canonical one-line spelling of a node of the lossless tree, which a diagnostic, a hover or
/// the docs quote (ADR 0051). For an expression, a pattern, a field item, a type or a tag it writes what
/// <see cref="TrulicExpressionFormatter"/> writes for the Ast node of the same syntax, and a type as
/// <see cref="Ast.TypeRef.Format"/> writes it. It reads only the tokens: it drops trivia and parentheses,
/// writes the formatter's spaces and parentheses, and writes each literal by its value.
/// <para>Where the parser desugars, the printer writes what the Ast node holds: a comparison pattern
/// <c>&gt; 0</c> as <c>_ &gt; 0</c>, a field comparison <c>Zip: &gt; "0"</c> as <c>Zip &gt; "0"</c>, a sign before a
/// parenthesized number <c>-(1)</c> as <c>-1</c>, a bound case <c>Circle(r) c</c> as <c>Circle c(r)</c>, and an
/// <c>if</c>, a <c>match</c> or a <c>table</c> as the formatter's placeholder. A part that the parser made up,
/// such as the binder of <c>Circle c</c>, has no node of its own, so a reader that holds one keeps the
/// formatter.</para></summary>
internal static class SyntaxSpelling
{
    /// <summary>The spelling of <paramref name="node"/>, or an empty string for null. A missing part of a tree
    /// with parse errors spells as an empty string.</summary>
    public static string Spell(SyntaxNode? node)
    {
        if (node is null)
            return "";
        var writer = new Writer(new StringBuilder(node.Span.Length));
        writer.Write(node);
        return writer.ToString();
    }

    /// <inheritdoc cref="Spell(SyntaxNode?)"/>
    public static string Spell(SyntaxView? view) => Spell(view?.Node);

    /// <summary>Whether <see cref="Spell(SyntaxNode?)"/> writes a node of <paramref name="kind"/>; it writes any
    /// other kind as <c>&lt;Kind&gt;</c>.</summary>
    public static bool Spells(SyntaxKind kind) => SyntaxViews.IsValue(kind) || kind is
        SyntaxKind.FieldAssignment or SyntaxKind.FieldPattern or SyntaxKind.MapEntry or SyntaxKind.VerifyLabeledInput
        or SyntaxKind.IndexedFieldAssignment or SyntaxKind.VerifyFactSequence or SyntaxKind.FieldComparisonExpectation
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

    private static readonly int AdditivePrecedence = Precedence("+");
    private static readonly int MultiplicativePrecedence = Precedence("*");

    private sealed class Writer(StringBuilder text)
    {
        public override string ToString() => text.ToString();

        public void Write(SyntaxNode? syntax)
        {
            var node = Through(syntax);
            if (node is null)
                return;
            switch (SyntaxView.Of(node))
            {
                case LiteralExpressionSyntax literal:
                    Literal(literal.LiteralToken, signed: false);
                    break;
                case LiteralPatternSyntax literal:
                    Literal(literal.LiteralToken, signed: node.ChildToken(TokenKind.Minus) is not null);
                    break;
                case NameExpressionSyntax name:
                    text.Append(name.Name);
                    break;
                case NamePatternSyntax name:
                    text.Append(name.Name);
                    break;
                case WildcardPatternSyntax wildcard:
                    text.Append(wildcard.Name);
                    break;
                case QualifiedNameExpressionSyntax qualified:
                    Qualified(qualified.PartTokens, qualified.HeadTypeArguments);
                    break;
                case CasePatternSyntax casePattern:
                    Qualified(casePattern.PartTokens, casePattern.HeadTypeArguments);
                    break;
                case ItExpressionSyntax:
                    text.Append("it");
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
                case FieldComparisonExpectationSyntax comparison:
                    // The Ast compares a made-up read of the field the expectation names.
                    Binary(null, comparison.Operator, comparison.Right?.Node, leftText: FieldPathOf(node));
                    break;
                case UnaryExpressionSyntax unary:
                    Unary(unary.Operator, unary.Operand?.Node);
                    break;
                case UnaryPatternSyntax when FoldedLiteral(node) is { } literal:
                    Literal(literal, signed: true);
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
                    Write(index.Collection?.Node);
                    text.Append('[');
                    Write(index.Index?.Node);
                    text.Append(']');
                    break;
                case WithExpressionSyntax with:
                    Write(with.Base?.Node);
                    text.Append(" with { ");
                    Items(with.Assignments);
                    text.Append(" }");
                    break;
                case ConstructExpressionSyntax construct:
                    Construct(construct.Type, construct.Assignments);
                    break;
                case RecordPatternSyntax record:
                    Construct(record.Type, record.Fields);
                    break;
                case SomeExpressionSyntax some:
                    Some(some.Value?.Node);
                    break;
                case SomePatternSyntax { NoPayload: true }:
                    text.Append("Some");
                    break;
                case SomePatternSyntax some:
                    Some(some.Value?.Node);
                    break;
                case NoneExpressionSyntax or NonePatternSyntax:
                    text.Append("None");
                    break;
                case BoundCasePatternSyntax bound:
                    BoundCase(bound);
                    break;
                case TypeCasePatternSyntax typeCase:
                    Type(typeCase.Type);
                    break;
                case LambdaExpressionSyntax lambda:
                    text.Append(lambda.Parameter).Append(" => ");
                    Write(lambda.Body?.Node);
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
                    Write(entry.Key?.Node);
                    text.Append(": ");
                    Write(entry.Value?.Node);
                    break;
                case FieldAssignmentSyntax field:
                    Dotted(field.Path);
                    text.Append(": ");
                    Write(field.Value?.Node);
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
                case IfExpressionSyntax:
                    text.Append("<IfExpr>");
                    break;
                case MatchExpressionSyntax:
                    text.Append("<MatchExpr>");
                    break;
                case TableExpressionSyntax:
                    text.Append("<TableExpr>");
                    break;
                default:
                    text.Append('<').Append(node.Kind).Append('>');
                    break;
            }
        }

        private void Literal(SyntaxToken? token, bool signed)
        {
            if (token is null)
                return;
            if (signed)
                text.Append('-');
            switch (token.Kind)
            {
                case TokenKind.StringLiteral:
                    text.Append('"').Append(CSharpSpelling.EscapeStringLiteral(token.Value)).Append('"');
                    break;
                case TokenKind.True:
                    text.Append("true");
                    break;
                case TokenKind.False:
                    text.Append("false");
                    break;
                default:
                    text.Append(token.Value);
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
                    text.Append('.');
                text.Append(parts[i].Value);
            }
        }

        private void Binary(SyntaxNode? left, string? op, SyntaxNode? right, string? leftText = null)
        {
            var precedence = Precedence(op);
            if (leftText is not null)
                text.Append(leftText);
            else
                Operand(left, precedence, isRight: false);
            text.Append(' ').Append(op).Append(' ');
            Operand(right, precedence, isRight: true);
        }

        private void Operand(SyntaxNode? syntax, int parentPrecedence, bool isRight)
        {
            var node = Through(syntax);
            var parenthesized = node is { Kind: SyntaxKind.RoundedExpression }
                // A `rounded` term parses beside `+` and `-` only in parentheses (TRULIC1012).
                ? parentPrecedence >= AdditivePrecedence
                : BinaryOperator(node) is { } op
                  && (isRight ? Precedence(op) <= parentPrecedence : Precedence(op) < parentPrecedence);
            Parenthesized(node, parenthesized);
        }

        private void Unary(string? op, SyntaxNode? operand)
        {
            text.Append(op);
            var node = Through(operand);
            Parenthesized(node, BinaryOperator(node) is not null || IsRounded(node) || IsUnary(node));
        }

        private void Rounded(RoundedExpressionSyntax rounded)
        {
            var operand = Through(rounded.Operand?.Node);
            Parenthesized(operand,
                BinaryOperator(operand) is { } op && Precedence(op) < MultiplicativePrecedence || IsRounded(operand));
            text.Append(" rounded ").Append(rounded.RoundingMode).Append(' ');
            if (rounded.Increment is { } increment)
            {
                text.Append("by ");
                Write(increment.Node);
            }
            else
            {
                text.Append("to ").Append(rounded.DecimalPlaces.ToString(CultureInfo.InvariantCulture));
            }
        }

        private void Call(SyntaxNode? target, IReadOnlyList<SyntaxView> arguments)
        {
            Write(target);
            text.Append('(');
            Items(arguments);
            text.Append(')');
        }

        private void MemberAccess(SyntaxNode? obj, string? member)
        {
            var node = Through(obj);
            Parenthesized(node, BinaryOperator(node) is not null || IsUnary(node) || node?.Kind is
                SyntaxKind.RoundedExpression or SyntaxKind.WithExpression or SyntaxKind.LambdaExpression);
            text.Append('.').Append(member);
        }

        private void Some(SyntaxNode? value)
        {
            text.Append("Some(");
            Write(value);
            text.Append(')');
        }

        private void Construct(TypeReferenceSyntax? type, IReadOnlyList<SyntaxView> fields)
        {
            // A bare `{ … }` names no type; the slot it fills gives it one.
            if (type is { Name: not null })
            {
                Type(type);
                text.Append(' ');
            }
            BareFields(fields);
        }

        private void BareFields(IReadOnlyList<SyntaxView> fields)
        {
            if (fields.Count == 0)
            {
                text.Append("{}");
                return;
            }
            text.Append("{ ");
            Items(fields);
            text.Append(" }");
        }

        // The formatter writes `Case binder(payload)` and `Case binder { fields }` whether the payload comes
        // before or after the binder.
        private void BoundCase(BoundCasePatternSyntax bound)
        {
            var head = Through(bound.Case?.Node);
            if (bound.Arguments is { } arguments)
            {
                Write(head);
                text.Append(' ').Append(bound.Name);
                text.Append('(');
                Items(arguments);
                text.Append(')');
            }
            else if (bound.Fields is { } fields)
            {
                CaseType(head);
                text.Append(' ').Append(bound.Name).Append(' ');
                BareFields(fields);
            }
            else if (SyntaxView.Of(head) is CasePayloadPatternSyntax payload)
            {
                Write(payload.Target?.Node);
                text.Append(' ').Append(bound.Name);
                text.Append('(');
                Items(payload.Arguments);
                text.Append(')');
            }
            else if (SyntaxView.Of(head) is RecordPatternSyntax { Bare: false } record)
            {
                Type(record.Type);
                text.Append(' ').Append(bound.Name).Append(' ');
                BareFields(record.Fields);
            }
            else
            {
                Write(head);
                text.Append(' ').Append(bound.Name);
            }
        }

        // The type the Ast makes up for a case with fields after its binder: its dotted name, or the type of
        // a generic case.
        private void CaseType(SyntaxNode? head)
        {
            switch (SyntaxView.Of(head))
            {
                case TypeCasePatternSyntax typeCase:
                    Type(typeCase.Type);
                    break;
                case CasePatternSyntax casePattern:
                    Dotted(casePattern.Parts);
                    break;
                default:
                    Write(head);
                    break;
            }
        }

        private void List(IReadOnlyList<SyntaxView> elements)
        {
            text.Append('[');
            Items(elements);
            text.Append(']');
        }

        private void IndexedField(IndexedFieldAssignmentSyntax indexed)
        {
            var segments = indexed.Segments;
            for (var i = 0; i < segments.Count; i++)
            {
                if (i > 0)
                    text.Append('.');
                text.Append(segments[i].FieldName);
                if (segments[i].Index is { } index)
                {
                    text.Append('[');
                    Write(index.Node);
                    text.Append(']');
                }
            }
            text.Append(": ");
            Write(indexed.Value?.Node);
        }

        private void Type(TypeReferenceSyntax? type)
        {
            if (type is null)
                return;
            text.Append(type.Name);
            if (type.TypeArgs is { Count: > 0 } arguments)
                TypeArguments(arguments);
        }

        private void TypeArguments(IReadOnlyList<TypeReferenceSyntax> arguments)
        {
            text.Append('<');
            for (var i = 0; i < arguments.Count; i++)
            {
                if (i > 0)
                    text.Append(", ");
                Type(arguments[i]);
            }
            text.Append('>');
        }

        private void Tag(TagApplicationSyntax tag)
        {
            text.Append('@').Append(tag.Name);
            if (tag.Args is { Count: > 0 } arguments)
            {
                text.Append('(');
                Items(arguments);
                text.Append(')');
            }
        }

        private void Items(IReadOnlyList<SyntaxView> items)
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (i > 0)
                    text.Append(", ");
                Write(items[i].Node);
            }
        }

        private void Dotted(IReadOnlyList<string> names)
        {
            for (var i = 0; i < names.Count; i++)
            {
                if (i > 0)
                    text.Append('.');
                text.Append(names[i]);
            }
        }

        private void Parenthesized(SyntaxNode? node, bool parenthesized)
        {
            if (parenthesized)
                text.Append('(');
            Write(node);
            if (parenthesized)
                text.Append(')');
        }
    }

    // The operator of a node the Ast holds as a binary operation, or null.
    private static string? BinaryOperator(SyntaxNode? node) => SyntaxView.Of(node) switch
    {
        BinaryExpressionSyntax binary => binary.Operator ?? "",
        BinaryPatternSyntax binary => binary.Operator ?? "",
        ComparisonPatternSyntax comparison => comparison.Operator ?? "",
        FieldComparisonExpectationSyntax comparison => comparison.Operator ?? "",
        _ => null,
    };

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

    // The field a comparison of an `is { … }` expectation reads: the paths of the field expectations around
    // it, outermost first.
    private static string FieldPathOf(SyntaxNode comparison)
    {
        var parts = new List<IReadOnlyList<string>>();
        for (var node = comparison.Parent; node?.Kind is SyntaxKind.BinaryPattern or SyntaxKind.ParenthesizedPattern
                 or SyntaxKind.FieldExpectation or SyntaxKind.NestedFieldExpectation; node = node.Parent)
        {
            if (SyntaxView.Of(node) is FieldExpectationSyntax { Path: { } path })
                parts.Add(path);
        }
        parts.Reverse();
        return string.Join(".", parts.SelectMany(p => p));
    }

    // The node inside any parentheses around it.
    private static SyntaxNode? Through(SyntaxNode? node)
    {
        while (node?.Kind is SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern)
            node = node.ChildNodes().FirstOrDefault();
        return node;
    }
}
