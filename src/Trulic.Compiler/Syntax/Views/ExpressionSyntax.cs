using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>A literal: a string, a number, or <c>true</c> / <c>false</c>. The Ast record is
/// <see cref="LiteralExpr"/>.</summary>
internal sealed class LiteralExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxToken LiteralToken => Node.FirstToken() ?? throw Missing("token");

    public LiteralKind LiteralKind => Literals.KindOf(LiteralToken);

    /// <inheritdoc cref="Literals.RawValueOf"/>
    public string RawValue => Literals.RawValueOf(LiteralToken);
}

/// <summary>A name such as <c>total</c> or <c>Money</c>. The Ast record is <see cref="IdentifierExpr"/>.</summary>
internal sealed class NameExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxToken NameToken => Node.FirstToken() ?? throw Missing("name");

    /// <summary>The name in canonical form.</summary>
    public string Name => NameToken.Value;
}

/// <summary>A dotted name such as <c>Status.Open</c> or <c>Option&lt;Money&gt;.Some</c>. The Ast record is
/// <see cref="QualifiedIdentifierExpr"/>.</summary>
internal sealed class QualifiedNameExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public IReadOnlyList<SyntaxToken> PartTokens => QualifiedNames.PartTokens(Node);

    public IReadOnlyList<string> Parts => [.. PartTokens.Select(t => t.Value)];

    /// <summary>The type arguments written after the head, as in <c>Option&lt;Money&gt;.Some</c>.</summary>
    public IReadOnlyList<TypeReferenceSyntax> HeadTypeArguments => QualifiedNames.HeadTypeArguments(Node);
}

/// <summary>The subject <c>it</c> of a <c>verify</c> row. The Ast record is <see cref="ItExpr"/>.</summary>
internal sealed class ItExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node);

/// <summary>An expression in parentheses. The Ast has no record for it: an accessor of a parent view
/// gives the inner expression.</summary>
internal sealed class ParenthesizedExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxView Expression => RequiredValueAt(0);
}

/// <summary><c>-x</c> or <c>!x</c>. The Ast record is <see cref="UnaryExpr"/>.</summary>
internal sealed class UnaryExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxToken OperatorToken => Node.FirstToken() ?? throw Missing("operator");

    public string Operator => OperatorToken.Value;

    public SyntaxView Operand => RequiredValueAt(0);
}

/// <summary><c>a op b</c>. The Ast record is <see cref="BinaryExpr"/>.</summary>
internal sealed class BinaryExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxView Left => RequiredValueAt(0);

    public SyntaxToken OperatorToken => Node.ChildTokens().FirstOrDefault() ?? throw Missing("operator");

    public string Operator => OperatorToken.Value;

    public SyntaxView Right => RequiredValueAt(1);
}

/// <summary><c>x rounded HalfUp to 2</c> or <c>x rounded HalfUp by 0.05</c>. The Ast record is
/// <see cref="RoundedExpr"/>.</summary>
internal sealed class RoundedExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxView Operand => RequiredValueAt(0);

    public SyntaxToken RoundingModeToken =>
        Node.ChildTokens().SkipWhile(t => t.Kind != TokenKind.Rounded).Skip(1).FirstOrDefault() ?? throw Missing("rounding mode");

    public string RoundingMode => RoundingModeToken.Value;

    /// <summary>The places after <c>to</c>; 0 for the <c>by</c> form.</summary>
    public int DecimalPlaces =>
        Token(TokenKind.IntegerLiteral) is { } places && int.TryParse(places.Value, out var value) ? value : 0;

    /// <summary>The grid after <c>by</c>, or null for the <c>to</c> form.</summary>
    public SyntaxView? Increment => ValueAfter(TokenKind.By);
}

/// <summary><c>base with { F: v }</c>. The Ast record is <see cref="WithExpr"/>.</summary>
internal sealed class WithExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxView Base => RequiredValueAt(0);

    /// <summary>The updates: <see cref="FieldAssignmentSyntax"/> and
    /// <see cref="IndexedFieldAssignmentSyntax"/>.</summary>
    public IReadOnlyList<SyntaxView> Assignments => ItemsOf(SyntaxKind.WithUpdateList);

    public bool TrailingComma => Child(SyntaxKind.WithUpdateList) is { } list && TrailingCommaBefore(list, TokenKind.RBrace);
}

/// <summary><c>x.Member</c>. The Ast record is <see cref="MemberAccessExpr"/>.</summary>
internal sealed class MemberAccessExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxView Object => RequiredValueAt(0);

    public SyntaxToken MemberToken => Node.ChildTokens().LastOrDefault() ?? throw Missing("member");

    public string MemberName => MemberToken.Value;
}

/// <summary><c>xs[i]</c>. The Ast record is <see cref="IndexExpr"/>.</summary>
internal sealed class IndexExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxView Collection => RequiredValueAt(0);

    public SyntaxView Index => RequiredValueAt(1);
}

/// <summary><c>F(a, b)</c>, or the transition call that starts a <c>verify</c> row of a transitions block.
/// The Ast record is <see cref="CallExpr"/>.</summary>
internal sealed class CallExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxView Target => RequiredValueAt(0);

    /// <summary>The arguments; a labeled input of a <c>verify</c> row is a
    /// <see cref="FieldAssignmentSyntax"/>.</summary>
    public IReadOnlyList<SyntaxView> Arguments =>
        Child(SyntaxKind.ArgumentList) is { } list ? ListItems(list) : ItemsOf(SyntaxKind.VerifyInputList);
}

/// <summary><c>x =&gt; body</c>. The Ast record is <see cref="LambdaExpr"/>.</summary>
internal sealed class LambdaExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxToken ParameterToken => Node.FirstToken() ?? throw Missing("parameter");

    public string Parameter => ParameterToken.Value;

    public SyntaxView Body => RequiredValueAt(0);
}

/// <summary><c>Some(v)</c>. The Ast record is <see cref="SomeExpr"/>.</summary>
internal sealed class SomeExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxView Value => RequiredValueAt(0);
}

/// <summary><c>None</c>. The Ast record is <see cref="NoneExpr"/>.</summary>
internal sealed class NoneExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node);

/// <summary><c>[a, b]</c>. The Ast record is <see cref="ListExpr"/>.</summary>
internal sealed class ListExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public IReadOnlyList<SyntaxView> Elements => ListItems(Node);

    public bool TrailingComma => TrailingCommaBefore(Node, TokenKind.RBracket);
}

/// <summary><c>Type { F: v }</c>, a map <c>Map&lt;K, V&gt; { "k": v }</c>, or a bare <c>{ F: v }</c>. The
/// Ast record is <see cref="ConstructExpr"/>.</summary>
internal sealed class ConstructExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    /// <summary>The written type, or null for a bare construction; the Ast makes up an empty type for
    /// it.</summary>
    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public IReadOnlyList<FieldAssignmentSyntax> Assignments => [.. ItemsOf(SyntaxKind.ConstructFieldList).OfType<FieldAssignmentSyntax>()];

    public bool TrailingComma => Child(SyntaxKind.ConstructFieldList) is { } list && TrailingCommaBefore(list, TokenKind.RBrace);

    public bool Bare => Kind == SyntaxKind.BareConstructExpression;
}

/// <summary>One <c>Path: value</c> item: a field of a construction, a record pattern, a <c>with</c>
/// update, a tag argument or an example; a map entry <c>"k": v</c>; or a labeled input <c>name: v</c> of a
/// <c>verify</c> row. The Ast record is <see cref="FieldAssignment"/>.</summary>
internal sealed class FieldAssignmentSyntax(SyntaxNode node) : SyntaxView(node)
{
    /// <summary>The name tokens of the path, without the dots; empty for a map entry.</summary>
    public IReadOnlyList<SyntaxToken> PathTokens => Kind switch
    {
        SyntaxKind.MapEntry => [],
        SyntaxKind.VerifyLabeledInput => Node.FirstToken() is { } label ? [label] : [],
        _ => Child(SyntaxKind.FieldPath) is { } path ? [.. path.ChildTokens().Where(t => t.Kind != TokenKind.Dot)] : [],
    };

    public IReadOnlyList<string> Path => [.. PathTokens.Select(t => t.Value)];

    /// <summary>The key of a map entry, or null.</summary>
    public SyntaxView? Key => IsMapEntry ? ValueAt(0) : null;

    public SyntaxView Value => RequiredValueAt(IsMapEntry ? 1 : 0);

    public bool IsMapEntry => Kind == SyntaxKind.MapEntry;
}

/// <summary><c>Items[0].Qty: v</c> in a <c>with</c> update. The Ast record is
/// <see cref="IndexedFieldAssignment"/>.</summary>
internal sealed class IndexedFieldAssignmentSyntax(SyntaxNode node) : SyntaxView(node)
{
    public IReadOnlyList<PathSegmentSyntax> Segments => Children<PathSegmentSyntax>(SyntaxKind.PathSegment);

    public SyntaxView Value => RequiredValueAt(0);
}

/// <summary>One segment <c>Items[0]</c> of an indexed path. The Ast record is <see cref="PathSegment"/>.</summary>
internal sealed class PathSegmentSyntax(SyntaxNode node) : SyntaxView(node)
{
    public SyntaxToken FieldNameToken => Node.FirstToken() ?? throw Missing("field name");

    public string FieldName => FieldNameToken.Value;

    public SyntaxView? Index => ValueAt(0);
}

/// <summary><c>if (c) { a } else { b }</c>. The Ast record is <see cref="IfExpr"/>.</summary>
internal sealed class IfExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxView Condition => RequiredValueAt(0);

    public SyntaxView ThenBranch => RequiredValueAt(1);

    /// <summary>The value of the <c>else</c> branch; for <c>else if</c>, the inner
    /// <see cref="IfExpressionSyntax"/>.</summary>
    public SyntaxView ElseBranch =>
        Child(SyntaxKind.ElseExpressionClause) is { } clause && ValueNodes(clause).FirstOrDefault() is { } value
            ? Unwrapped(value)
            : throw Missing("else branch");

    public bool IsElseIf =>
        Child(SyntaxKind.ElseExpressionClause) is { } clause && clause.ChildToken(TokenKind.LBrace) is null;
}

/// <summary><c>match subject { arms }</c>. The Ast record is <see cref="MatchExpr"/>.</summary>
internal sealed class MatchExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    public SyntaxView Subject => RequiredValueAt(0);

    public IReadOnlyList<MatchArmSyntax> Arms => Children<MatchArmSyntax>(SyntaxKind.MatchArm);
}

/// <summary><c>pattern when guard =&gt; body</c>. The Ast record is <see cref="MatchArm"/>.</summary>
internal sealed class MatchArmSyntax(SyntaxNode node) : SyntaxView(node)
{
    /// <summary>The pattern as written. For a bare lowercase name, the Ast holds a
    /// <see cref="BindingPattern"/> of a made-up <c>_</c> case and that name.</summary>
    public SyntaxView Pattern => RequiredValueAt(0);

    public SyntaxView? Guard => Child(SyntaxKind.GuardClause) is { } guard ? ValueNodes(guard).Select(Unwrapped).FirstOrDefault() : null;

    /// <summary>A statement view or a <see cref="BlockSyntax"/>.</summary>
    public SyntaxView Body =>
        Node.ChildNodes().LastOrDefault(n => n.Kind != SyntaxKind.GuardClause && !SyntaxViews.IsValue(n.Kind)) is { } body
            ? Of(body) ?? throw Missing("body")
            : throw Missing("body");
}

/// <summary><c>table (a, b) { rows }</c>. The Ast record is <see cref="TableExpr"/>.</summary>
internal sealed class TableExpressionSyntax(SyntaxNode node) : ExpressionSyntax(node)
{
    /// <summary>The input columns, each a <see cref="NameExpressionSyntax"/>.</summary>
    public IReadOnlyList<SyntaxView> InputVars => ItemsOf(SyntaxKind.TableInputList);

    public IReadOnlyList<TableRowSyntax> Rows => Children<TableRowSyntax>(SyntaxKind.TableRow);
}

/// <summary><c>(p, q) =&gt; result</c>. The Ast record is <see cref="TableRow"/>.</summary>
internal sealed class TableRowSyntax(SyntaxNode node) : SyntaxView(node)
{
    /// <summary>The patterns as written. For a bare lowercase name, the Ast holds a
    /// <see cref="BindingPattern"/> of a made-up <c>_</c> case and that name.</summary>
    public IReadOnlyList<SyntaxView> Patterns => ItemsOf(SyntaxKind.TablePatternList);

    public SyntaxView Result => RequiredValueAt(0);
}

/// <summary>A type such as <c>Money</c>, <c>List&lt;Order&gt;</c>, or <c>Billing.Invoice</c>. The Ast record
/// is <see cref="TypeRef"/>.</summary>
internal sealed class TypeReferenceSyntax(SyntaxNode node) : SyntaxView(node)
{
    /// <summary>The name with its dots, without the type arguments.</summary>
    public string Name =>
        string.Concat(Node.Children.TakeWhile(c => c is not SyntaxNode { Kind: SyntaxKind.TypeArgumentList })
            .SelectMany(c => c is SyntaxNode n ? n.DescendantTokens() : [(SyntaxToken)c])
            .Select(t => t.Value));

    public IReadOnlyList<TypeReferenceSyntax> TypeArgs =>
        Child(SyntaxKind.TypeArgumentList) is { } list
            ? [.. list.ChildNodes(SyntaxKind.TypeReference).Select(n => new TypeReferenceSyntax(n))]
            : [];
}

/// <summary>Reads a literal token.</summary>
internal static class Literals
{
    public static LiteralKind KindOf(SyntaxToken token) => token.Kind switch
    {
        TokenKind.StringLiteral => LiteralKind.String,
        TokenKind.IntegerLiteral => LiteralKind.Integer,
        TokenKind.DecimalLiteral => LiteralKind.Decimal,
        TokenKind.HexLiteral => LiteralKind.HexByte,
        TokenKind.True or TokenKind.False => LiteralKind.Boolean,
        _ => LiteralKind.None,
    };

    /// <summary>The literal's value as the Ast holds it: a string's characters after escapes, a number
    /// without digit separators, <c>true</c> or <c>false</c>.</summary>
    public static string RawValueOf(SyntaxToken token) => token.Kind switch
    {
        TokenKind.True => "true",
        TokenKind.False => "false",
        _ => token.Value,
    };
}

/// <summary>Reads a dotted name, in an expression or in a case pattern.</summary>
internal static class QualifiedNames
{
    public static IReadOnlyList<SyntaxToken> PartTokens(SyntaxNode node) =>
        [.. node.ChildTokens().Where(t => t.Kind != TokenKind.Dot)];

    public static IReadOnlyList<TypeReferenceSyntax> HeadTypeArguments(SyntaxNode node) =>
        node.ChildNode(SyntaxKind.TypeArgumentList) is { } list
            ? [.. list.ChildNodes(SyntaxKind.TypeReference).Select(n => new TypeReferenceSyntax(n))]
            : [];
}
