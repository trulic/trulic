using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>A literal: a string, a number, or <c>true</c> / <c>false</c>. The Ast record is
/// <see cref="LiteralExpr"/>.</summary>
public sealed class LiteralExpressionSyntax : ExpressionSyntax
{
    internal LiteralExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? LiteralToken => Node.FirstToken();

    public LiteralKind LiteralKind => LiteralToken is { } token ? Literals.KindOf(token) : LiteralKind.None;

    /// <inheritdoc cref="Literals.RawValueOf"/>
    public string? RawValue => LiteralToken is { } token ? Literals.RawValueOf(token) : null;
}

/// <summary>A name such as <c>total</c> or <c>Money</c>. The Ast record is <see cref="IdentifierExpr"/>.</summary>
public sealed class NameExpressionSyntax : ExpressionSyntax
{
    internal NameExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => AsName(Node.FirstToken());

    /// <summary>The name in canonical form.</summary>
    public string? Name => NameToken?.Value;
}

/// <summary>A dotted name such as <c>Status.Open</c> or <c>Option&lt;Money&gt;.Some</c>. The Ast record is
/// <see cref="QualifiedIdentifierExpr"/>.</summary>
public sealed class QualifiedNameExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<SyntaxToken>? _partTokens;
    private string[]? _parts;
    private IReadOnlyList<TypeReferenceSyntax>? _headTypeArguments;

    internal QualifiedNameExpressionSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<SyntaxToken> PartTokens => _partTokens ??= QualifiedNames.PartTokens(Node);

    public IReadOnlyList<string> Parts => _parts ??= QualifiedNames.PartValues(PartTokens);

    /// <summary>The span of part <paramref name="index"/>, or null when out of range.</summary>
    public NameSpan? PartSpan(int index) => QualifiedNames.PartSpan(PartTokens, index);

    public IReadOnlyList<NameSpan> PartSpans => QualifiedNames.PartSpans(PartTokens);

    /// <summary>The type arguments written after the head, as in <c>Option&lt;Money&gt;.Some</c>.</summary>
    public IReadOnlyList<TypeReferenceSyntax> HeadTypeArguments => _headTypeArguments ??= QualifiedNames.HeadTypeArguments(Node);

    public string Spelling() => QualifiedNames.Spelling(Parts, HeadTypeArguments);
}

/// <summary>The subject <c>it</c> of a <c>verify</c> row. The Ast record is <see cref="ItExpr"/>.</summary>
public sealed class ItExpressionSyntax : ExpressionSyntax
{
    internal ItExpressionSyntax(SyntaxNode node) : base(node) { }
}

/// <summary>An expression in parentheses. The Ast has no record for it: an accessor of a parent view
/// gives the inner expression.</summary>
public sealed class ParenthesizedExpressionSyntax : ExpressionSyntax
{
    internal ParenthesizedExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Expression => ValueAt(0);
}

/// <summary><c>-x</c> or <c>!x</c>. The Ast record is <see cref="UnaryExpr"/>.</summary>
public sealed class UnaryExpressionSyntax : ExpressionSyntax
{
    internal UnaryExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? OperatorToken => Node.FirstToken();

    public string? Operator => OperatorToken?.Value;

    public SyntaxView? Operand => ValueAt(0);
}

/// <summary><c>a op b</c>. The Ast record is <see cref="BinaryExpr"/>.</summary>
public sealed class BinaryExpressionSyntax : ExpressionSyntax
{
    internal BinaryExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Left => ValueAt(0);

    public SyntaxToken? OperatorToken => Node.ChildTokens().FirstOrDefault();

    public string? Operator => OperatorToken?.Value;

    public SyntaxView? Right => ValueAt(1);
}

/// <summary><c>x rounded HalfUp to 2</c> or <c>x rounded HalfUp by 0.05</c>. The Ast record is
/// <see cref="RoundedExpr"/>.</summary>
public sealed class RoundedExpressionSyntax : ExpressionSyntax
{
    internal RoundedExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Operand => ValueAt(0);

    public SyntaxToken? RoundingModeToken =>
        Node.ChildTokens().SkipWhile(t => t.Kind != TokenKind.Rounded).Skip(1).FirstOrDefault();

    public string? RoundingMode => RoundingModeToken?.Value;

    /// <summary>The places after <c>to</c>; 0 for the <c>by</c> form.</summary>
    public int DecimalPlaces =>
        Token(TokenKind.IntegerLiteral) is { } places
        && int.TryParse(places.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;

    /// <summary>The grid after <c>by</c>, or null for the <c>to</c> form.</summary>
    public SyntaxView? Increment => ValueAfter(TokenKind.By);
}

/// <summary><c>base with { F: v }</c>. The Ast record is <see cref="WithExpr"/>.</summary>
public sealed class WithExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<SyntaxView>? _assignments;

    internal WithExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Base => ValueAt(0);

    /// <summary>The updates: <see cref="FieldAssignmentSyntax"/> and
    /// <see cref="IndexedFieldAssignmentSyntax"/>.</summary>
    public IReadOnlyList<SyntaxView> Assignments => _assignments ??= ItemsOf(SyntaxKind.WithUpdateList);

    public bool TrailingComma => Child(SyntaxKind.WithUpdateList) is { } list && TrailingCommaBefore(list, TokenKind.RBrace);
}

/// <summary><c>x.Member</c>. The Ast record is <see cref="MemberAccessExpr"/>.</summary>
public sealed class MemberAccessExpressionSyntax : ExpressionSyntax
{
    internal MemberAccessExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Object => ValueAt(0);

    /// <summary>The name after the dot, or null where a parse error left it out.</summary>
    public SyntaxToken? MemberToken => AsName(TokenAfter(TokenKind.Dot));

    public string? MemberName => MemberToken?.Value;

    public SourceLocation? MemberLocation => MemberToken?.Location;

    public NameSpan? MemberSpan => MemberToken is { } token ? new NameSpan(token.Location, token.EndLocation) : null;
}

/// <summary><c>xs[i]</c>. The Ast record is <see cref="IndexExpr"/>.</summary>
public sealed class IndexExpressionSyntax : ExpressionSyntax
{
    internal IndexExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Collection => ValueAt(0);

    public SyntaxView? Index => ValueAt(1);
}

/// <summary><c>F(a, b)</c>, or the transition call that starts a <c>verify</c> row of a transitions block.
/// The Ast record is <see cref="CallExpr"/>.</summary>
public sealed class CallExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<SyntaxView>? _arguments;

    internal CallExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Target => ValueAt(0);

    /// <summary>The arguments; a labeled input of a <c>verify</c> row is a
    /// <see cref="FieldAssignmentSyntax"/>.</summary>
    public IReadOnlyList<SyntaxView> Arguments =>
        _arguments ??= Child(SyntaxKind.ArgumentList) is { } list ? ListItems(list) : ItemsOf(SyntaxKind.VerifyInputList);
}

/// <summary><c>x =&gt; body</c>. The Ast record is <see cref="LambdaExpr"/>.</summary>
public sealed class LambdaExpressionSyntax : ExpressionSyntax
{
    internal LambdaExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? ParameterToken => AsName(Node.FirstToken());

    public string? Parameter => ParameterToken?.Value;

    public SyntaxView? Body => ValueAt(0);
}

/// <summary><c>Some(v)</c>. The Ast record is <see cref="SomeExpr"/>.</summary>
public sealed class SomeExpressionSyntax : ExpressionSyntax
{
    internal SomeExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Value => ValueAt(0);
}

/// <summary><c>None</c>. The Ast record is <see cref="NoneExpr"/>.</summary>
public sealed class NoneExpressionSyntax : ExpressionSyntax
{
    internal NoneExpressionSyntax(SyntaxNode node) : base(node) { }
}

/// <summary><c>[a, b]</c>. The Ast record is <see cref="ListExpr"/>.</summary>
public sealed class ListExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<SyntaxView>? _elements;

    internal ListExpressionSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<SyntaxView> Elements => _elements ??= ListItems(Node);

    public bool TrailingComma => TrailingCommaBefore(Node, TokenKind.RBracket);
}

/// <summary><c>Type { F: v }</c>, a map <c>Map&lt;K, V&gt; { "k": v }</c>, or a bare <c>{ F: v }</c>. The
/// Ast record is <see cref="ConstructExpr"/>.</summary>
public sealed class ConstructExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<FieldAssignmentSyntax>? _assignments;

    internal ConstructExpressionSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The written type, or null for a bare construction; the Ast makes up an empty type for
    /// it.</summary>
    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public IReadOnlyList<FieldAssignmentSyntax> Assignments =>
        _assignments ??= [.. ItemsOf(SyntaxKind.ConstructFieldList).OfType<FieldAssignmentSyntax>()];

    public bool TrailingComma => Child(SyntaxKind.ConstructFieldList) is { } list && TrailingCommaBefore(list, TokenKind.RBrace);

    public bool Bare => Kind == SyntaxKind.BareConstructExpression;
}

/// <summary>One <c>Path: value</c> item: a field of a construction, a record pattern, a <c>with</c>
/// update, a tag argument or an example; a map entry <c>"k": v</c>; or a labeled input <c>name: v</c> of a
/// <c>verify</c> row. The Ast record is <see cref="FieldAssignment"/>.</summary>
public sealed class FieldAssignmentSyntax : SyntaxView
{
    private IReadOnlyList<SyntaxToken>? _pathTokens;
    private string[]? _path;

    internal FieldAssignmentSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The name tokens of the path, without the dots; empty for a map entry.</summary>
    public IReadOnlyList<SyntaxToken> PathTokens => _pathTokens ??= Kind switch
    {
        SyntaxKind.MapEntry => [],
        SyntaxKind.VerifyLabeledInput => AsName(Node.FirstToken()) is { } label ? [label] : [],
        _ => NameTokens(Child(SyntaxKind.FieldPath)),
    };

    public IReadOnlyList<string> Path => _path ??= QualifiedNames.PartValues(PathTokens);

    /// <summary>The span of path segment <paramref name="index"/>, or null when out of range.</summary>
    public NameSpan? PartSpan(int index) => QualifiedNames.PartSpan(PathTokens, index);

    public IReadOnlyList<NameSpan> PartSpans => QualifiedNames.PartSpans(PathTokens);

    /// <summary>The key of a map entry, or null.</summary>
    public SyntaxView? Key => IsMapEntry ? ValueAt(0) : null;

    public SyntaxView? Value => ValueAt(IsMapEntry ? 1 : 0);

    public bool IsMapEntry => Kind == SyntaxKind.MapEntry;

    public bool IsLabeledInput => Kind == SyntaxKind.VerifyLabeledInput;

    public bool IsFieldPattern => Kind == SyntaxKind.FieldPattern;
}

/// <summary><c>Items[0].Qty: v</c> in a <c>with</c> update. The Ast record is
/// <see cref="IndexedFieldAssignment"/>.</summary>
public sealed class IndexedFieldAssignmentSyntax : SyntaxView
{
    private IReadOnlyList<PathSegmentSyntax>? _segments;

    internal IndexedFieldAssignmentSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<PathSegmentSyntax> Segments => _segments ??= Children<PathSegmentSyntax>(SyntaxKind.PathSegment);

    public SyntaxView? Value => ValueAt(0);
}

/// <summary>One segment <c>Items[0]</c> of an indexed path. The Ast record is <see cref="PathSegment"/>.</summary>
public sealed class PathSegmentSyntax : SyntaxView
{
    internal PathSegmentSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? FieldNameToken => AsName(Node.FirstToken());

    public string? FieldName => FieldNameToken?.Value;

    public SyntaxView? Index => ValueAt(0);
}

/// <summary><c>if (c) { a } else { b }</c>. The Ast record is <see cref="IfExpr"/>.</summary>
public sealed class IfExpressionSyntax : ExpressionSyntax
{
    internal IfExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Condition => ValueAt(0);

    public SyntaxView? ThenBranch => ValueAt(1);

    /// <summary>The value of the <c>else</c> branch; for <c>else if</c>, the inner
    /// <see cref="IfExpressionSyntax"/>.</summary>
    public SyntaxView? ElseBranch => Child(SyntaxKind.ElseExpressionClause) is { } clause ? ValueAt(clause, 0) : null;

    public bool IsElseIf =>
        Child(SyntaxKind.ElseExpressionClause) is { } clause && clause.ChildToken(TokenKind.LBrace) is null;
}

/// <summary><c>match subject { arms }</c>. The Ast record is <see cref="MatchExpr"/>.</summary>
public sealed class MatchExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<MatchArmSyntax>? _arms;

    internal MatchExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Subject => ValueAt(0);

    public IReadOnlyList<MatchArmSyntax> Arms => _arms ??= Children<MatchArmSyntax>(SyntaxKind.MatchArm);
}

/// <summary><c>pattern when guard =&gt; body</c>. The Ast record is <see cref="MatchArm"/>.</summary>
public sealed class MatchArmSyntax : SyntaxView
{
    internal MatchArmSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The pattern as written. For a bare lowercase name, the Ast holds a
    /// <see cref="BindingPattern"/> of a made-up <c>_</c> case and that name.</summary>
    public SyntaxView? Pattern => ValueAt(0);

    public SyntaxView? Guard => Child(SyntaxKind.GuardClause) is { } guard ? ValueAt(guard, 0) : null;

    /// <summary>A statement view or a <see cref="BlockSyntax"/>.</summary>
    public SyntaxView? Body
    {
        get
        {
            var children = Node.ChildrenArray;
            for (var i = children.Length - 1; i >= 0; i--)
                if (children[i] is SyntaxNode child && child.Kind != SyntaxKind.GuardClause && !SyntaxViews.IsValue(child.Kind))
                    return Of(child);
            return null;
        }
    }
}

/// <summary><c>table (a, b) { rows }</c>. The Ast record is <see cref="TableExpr"/>.</summary>
public sealed class TableExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<SyntaxView>? _inputVars;
    private IReadOnlyList<TableRowSyntax>? _rows;

    internal TableExpressionSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The input columns, each a <see cref="NameExpressionSyntax"/>.</summary>
    public IReadOnlyList<SyntaxView> InputVars => _inputVars ??= ItemsOf(SyntaxKind.TableInputList);

    public IReadOnlyList<TableRowSyntax> Rows => _rows ??= Children<TableRowSyntax>(SyntaxKind.TableRow);
}

/// <summary><c>(p, q) =&gt; result</c>. The Ast record is <see cref="TableRow"/>.</summary>
public sealed class TableRowSyntax : SyntaxView
{
    private IReadOnlyList<SyntaxView>? _patterns;

    internal TableRowSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The patterns as written. For a bare lowercase name, the Ast holds a
    /// <see cref="BindingPattern"/> of a made-up <c>_</c> case and that name.</summary>
    public IReadOnlyList<SyntaxView> Patterns => _patterns ??= ItemsOf(SyntaxKind.TablePatternList);

    public SyntaxView? Result => ValueAt(0);
}

/// <summary>A type such as <c>Money</c>, <c>List&lt;Order&gt;</c>, or <c>Billing.Invoice</c>. The Ast record
/// is <see cref="TypeRef"/>.</summary>
public sealed class TypeReferenceSyntax : SyntaxView
{
    private string? _name;
    private bool _nameComputed;
    private IReadOnlyList<TypeReferenceSyntax>? _typeArgs;

    internal TypeReferenceSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The name with its dots, without the type arguments; null where a parse error left the
    /// name out.</summary>
    public string? Name
    {
        get
        {
            if (_nameComputed)
                return _name;
            var children = Node.ChildrenArray;
            if (children.Length > 0 && children[0] is SyntaxToken first
                && (children.Length == 1 || children[1] is SyntaxNode { Kind: SyntaxKind.TypeArgumentList }))
            {
                _name = first.Value.Length == 0 ? null : first.Value;
                _nameComputed = true;
                return _name;
            }
            var sb = new System.Text.StringBuilder();
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i] is SyntaxNode { Kind: SyntaxKind.TypeArgumentList })
                    break;
                if (children[i] is SyntaxToken token)
                    sb.Append(token.Value);
                else if (children[i] is SyntaxNode child)
                    foreach (var t in child.DescendantTokens())
                        sb.Append(t.Value);
            }
            _name = sb.Length == 0 ? null : sb.ToString();
            _nameComputed = true;
            return _name;
        }
    }

    public IReadOnlyList<TypeReferenceSyntax> TypeArgs =>
        _typeArgs ??= Child(SyntaxKind.TypeArgumentList) is { } list
            ? ChildrenOf<TypeReferenceSyntax>(list, SyntaxKind.TypeReference)
            : [];

    public string Format()
    {
        var name = Name ?? "";
        var args = TypeArgs;
        if (args.Count == 0)
            return name;
        var formatted = new string[args.Count];
        for (var i = 0; i < args.Count; i++)
            formatted[i] = args[i].Format();
        return $"{name}<{string.Join(", ", formatted)}>";
    }

    internal Analysis.TypeName ToTypeName() => Analysis.TypeName.Of(this);

    /// <summary>The spelling with the module qualifier removed from the head and from each argument,
    /// matching <c>UnionCases.NameOf</c>.</summary>
    internal string UnqualifiedName()
    {
        var raw = Name ?? "";
        var dot = raw.LastIndexOf('.');
        var head = dot >= 0 ? raw.Substring(dot + 1) : raw;
        var args = TypeArgs;
        if (args.Count == 0)
            return head;
        var formatted = new string[args.Count];
        for (var i = 0; i < args.Count; i++)
            formatted[i] = args[i].UnqualifiedName();
        return $"{head}<{string.Join(", ", formatted)}>";
    }

    public static bool StructurallyEquals(TypeReferenceSyntax left, TypeReferenceSyntax right)
    {
        if (!string.Equals(left.Name, right.Name, StringComparison.Ordinal))
            return false;
        var leftArgs = left.TypeArgs;
        var rightArgs = right.TypeArgs;
        if (leftArgs.Count != rightArgs.Count)
            return false;
        for (var i = 0; i < leftArgs.Count; i++)
            if (!StructurallyEquals(leftArgs[i], rightArgs[i]))
                return false;
        return true;
    }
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
    public static IReadOnlyList<SyntaxToken> PartTokens(SyntaxNode node)
    {
        var children = node.ChildrenArray;
        List<SyntaxToken>? tokens = null;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxToken token && token.Kind != TokenKind.Dot)
            {
                tokens ??= [];
                tokens.Add(token);
            }
        }
        return tokens is null ? [] : tokens;
    }

    public static string[] PartValues(IReadOnlyList<SyntaxToken> tokens)
    {
        if (tokens.Count == 0)
            return [];
        var values = new string[tokens.Count];
        for (var i = 0; i < tokens.Count; i++)
            values[i] = tokens[i].Value;
        return values;
    }

    public static NameSpan? PartSpan(IReadOnlyList<SyntaxToken> tokens, int index) =>
        (uint)index < (uint)tokens.Count
            ? new NameSpan(tokens[index].Location, tokens[index].EndLocation)
            : null;

    public static NameSpan[] PartSpans(IReadOnlyList<SyntaxToken> tokens)
    {
        if (tokens.Count == 0)
            return [];
        var spans = new NameSpan[tokens.Count];
        for (var i = 0; i < tokens.Count; i++)
            spans[i] = new NameSpan(tokens[i].Location, tokens[i].EndLocation);
        return spans;
    }

    public static IReadOnlyList<TypeReferenceSyntax> HeadTypeArguments(SyntaxNode node)
    {
        if (node.ChildNode(SyntaxKind.TypeArgumentList) is not { } list)
            return [];
        var children = list.ChildrenArray;
        List<TypeReferenceSyntax>? args = null;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxNode child && child.Kind == SyntaxKind.TypeReference
                && SyntaxView.Of(child) is TypeReferenceSyntax typeArg)
            {
                args ??= [];
                args.Add(typeArg);
            }
        }
        return args is null ? [] : args;
    }

    public static string Spelling(IReadOnlyList<string> parts, IReadOnlyList<TypeReferenceSyntax> headTypeArguments)
    {
        if (parts.Count == 0)
            return "";
        if (headTypeArguments.Count == 0 || parts.Count < 2)
            return string.Join(".", parts);
        var head = new string[parts.Count - 1];
        for (var i = 0; i < head.Length; i++)
            head[i] = parts[i];
        var args = new string[headTypeArguments.Count];
        for (var i = 0; i < args.Length; i++)
            args[i] = headTypeArguments[i].Format();
        return $"{string.Join(".", head)}<{string.Join(", ", args)}>.{parts[parts.Count - 1]}";
    }
}
