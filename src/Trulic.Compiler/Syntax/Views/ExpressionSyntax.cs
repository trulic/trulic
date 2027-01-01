using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>A literal: a string, a number, or <c>true</c> / <c>false</c>.</summary>
public sealed class LiteralExpressionSyntax : ExpressionSyntax
{
    internal LiteralExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? LiteralToken => Node.FirstToken();

    public LiteralKind LiteralKind => LiteralToken is { } token ? Literals.KindOf(token) : LiteralKind.None;

    /// <inheritdoc cref="Literals.RawValueOf"/>
    public string? RawValue => LiteralToken is { } token ? Literals.RawValueOf(token) : null;
}

/// <summary>A name such as <c>total</c> or <c>Money</c>.</summary>
public sealed class NameExpressionSyntax : ExpressionSyntax
{
    internal NameExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => AsName(Node.FirstToken());

    /// <summary>The name in canonical form.</summary>
    public string? Name => Kind == SyntaxKind.HistoryState ? HistoryName : NameToken?.Value;

    internal const string HistoryName = "$state";
}

/// <summary>A dotted name such as <c>Status.Open</c> or <c>Option&lt;Money&gt;.Some</c>.</summary>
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

/// <summary>The subject <c>it</c> of a <c>verify</c> row.</summary>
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

/// <summary><c>-x</c> or <c>!x</c>.</summary>
public sealed class UnaryExpressionSyntax : ExpressionSyntax
{
    internal UnaryExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? OperatorToken => Node.FirstToken();

    public string? Operator => OperatorToken?.Value;

    public SyntaxView? Operand => ValueAt(0);
}

/// <summary><c>a op b</c>.</summary>
public sealed class BinaryExpressionSyntax : ExpressionSyntax
{
    internal BinaryExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Left => ValueAt(0);

    /// <summary>The operator; a line break before it, inside a statement, is a token of this node.</summary>
    public SyntaxToken? OperatorToken => Node.ChildTokens().FirstOrDefault(t => t.Kind != TokenKind.Newline);

    public string? Operator => OperatorToken?.Value;

    public SyntaxView? Right => ValueAt(1);
}

/// <summary><c>x rounded HalfUp to 2</c> or <c>x rounded HalfUp by 0.05</c>.</summary>
public sealed class RoundedExpressionSyntax : ExpressionSyntax
{
    internal RoundedExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Operand => ValueAt(0);

    public SyntaxToken? RoundingModeToken =>
        Node.ChildTokens().SkipWhile(t => t.Kind != TokenKind.Rounded).Skip(1).FirstOrDefault(t => t.Kind != TokenKind.Newline);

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

/// <summary><c>base with { F: v }</c>.</summary>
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

/// <summary><c>x.Member</c>.</summary>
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

/// <summary><c>xs[i]</c>.</summary>
public sealed class IndexExpressionSyntax : ExpressionSyntax
{
    internal IndexExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Collection => ValueAt(0);

    public SyntaxView? Index => ValueAt(1);
}

/// <summary><c>F(a, b)</c>, or the transition call that starts a <c>verify</c> row of a transitions block.</summary>
public sealed class CallExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<SyntaxView>? _arguments;

    internal CallExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Target => ValueAt(0);

    /// <summary>The arguments; a labelled argument is a
    /// <see cref="FieldAssignmentSyntax"/>.</summary>
    public IReadOnlyList<SyntaxView> Arguments =>
        _arguments ??= Child(SyntaxKind.ArgumentList) is { } list ? ListItems(list) : ItemsOf(SyntaxKind.VerifyInputList);

    internal SyntaxView ArgumentValue(int index) =>
        Arguments[index] is FieldAssignmentSyntax { Value: { } value } ? value : Arguments[index];
}

/// <summary><c>x =&gt; body</c>, <c>(a, b) =&gt; body</c>, or a lambda whose body is a statement block,
/// <c>x =&gt; { … }</c>.</summary>
public sealed class LambdaExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<SyntaxToken>? _parameterTokens;

    internal LambdaExpressionSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The parameter names as written, before the <c>=&gt;</c>.</summary>
    public IReadOnlyList<SyntaxToken> ParameterTokens
    {
        get
        {
            if (_parameterTokens is not null)
                return _parameterTokens;
            var children = Node.ChildrenArray;
            List<SyntaxToken>? tokens = null;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i] is not SyntaxToken token)
                    break;
                if (token.Kind == TokenKind.Arrow)
                    break;
                if (AsName(token) is not null)
                {
                    tokens ??= [];
                    tokens.Add(token);
                }
            }
            return _parameterTokens = tokens is null ? [] : tokens;
        }
    }

    /// <summary>The parameter names, in order.</summary>
    public IReadOnlyList<string> Parameters
    {
        get
        {
            var tokens = ParameterTokens;
            var names = new string[tokens.Count];
            for (var i = 0; i < names.Length; i++)
                names[i] = tokens[i].Value;
            return names;
        }
    }

    /// <summary>Whether the parameters are written in parentheses, <c>(x) =&gt; …</c>.</summary>
    public bool ParenthesizedParameters => Node.FirstToken() is { Kind: TokenKind.LParen };

    /// <summary>The body: an expression, or a <see cref="BlockSyntax"/>.</summary>
    public SyntaxView? Body => (SyntaxView?)Child<BlockSyntax>(SyntaxKind.Block) ?? ValueAt(0);

    /// <summary>The statement block of a lambda written <c>x =&gt; { … }</c>, or null.</summary>
    public BlockSyntax? BlockBody => Child<BlockSyntax>(SyntaxKind.Block);
}

/// <summary><c>Some(v)</c>.</summary>
public sealed class SomeExpressionSyntax : ExpressionSyntax
{
    internal SomeExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Value => ValueAt(0);
}

/// <summary><c>None</c>.</summary>
public sealed class NoneExpressionSyntax : ExpressionSyntax
{
    internal NoneExpressionSyntax(SyntaxNode node) : base(node) { }
}

/// <summary><c>[a, b]</c>.</summary>
public sealed class ListExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<SyntaxView>? _elements;

    internal ListExpressionSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<SyntaxView> Elements => _elements ??= ListItems(Node);

    public bool TrailingComma => TrailingCommaBefore(Node, TokenKind.RBracket);
}

public sealed class SetExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<SyntaxView>? _elements;

    internal SetExpressionSyntax(SyntaxNode node) : base(node) { }

    public TypeReferenceSyntax Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference)!;
    public IReadOnlyList<SyntaxView> Elements => _elements ??= ItemsOf(SyntaxKind.ConstructFieldList);
}

/// <summary><c>Type { F: v }</c>, a map <c>Map&lt;K, V&gt; { "k": v }</c>, or a bare <c>{ F: v }</c>.</summary>
public sealed class ConstructExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<FieldAssignmentSyntax>? _assignments;
    private IReadOnlyList<FieldExpectationSyntax>? _expectationItems;

    internal ConstructExpressionSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The written type, or null for a bare construction; the Ast makes up an empty type for
    /// it.</summary>
    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public IReadOnlyList<FieldAssignmentSyntax> Assignments =>
        _assignments ??= [.. ItemsOf(SyntaxKind.ConstructFieldList).OfType<FieldAssignmentSyntax>()];

    /// <summary>The <c>is { … }</c> items in the braces of an expected event or rejection, such as
    /// <c>Bill.Paid: false</c>; empty everywhere else. A plain <c>Field: value</c> stays in <see cref="Assignments"/>.
    /// A nested block stands as its own items, as in <see cref="VerifyExpectationSyntax.PatternItems"/>.</summary>
    public IReadOnlyList<FieldExpectationSyntax> ExpectationItems =>
        _expectationItems ??= FieldExpectationSyntax.Flattened(
            [.. ItemsOf(SyntaxKind.ConstructFieldList).OfType<FieldExpectationSyntax>()]);

    /// <summary>Every item in the braces, in written order.</summary>
    public IReadOnlyList<SyntaxView> Entries => ItemsOf(SyntaxKind.ConstructFieldList);

    public bool TrailingComma => Child(SyntaxKind.ConstructFieldList) is { } list && TrailingCommaBefore(list, TokenKind.RBrace);

    public bool Bare => Kind == SyntaxKind.BareConstructExpression;
}

/// <summary>One <c>Path: value</c> item: a field of a construction, a record pattern, a <c>with</c>
/// update, a tag argument or an example; a map entry <c>"k": v</c>; or a labeled input <c>name: v</c> of a
/// <c>verify</c> row.</summary>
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

/// <summary><c>Items[0].Qty: v</c> in a <c>with</c> update.</summary>
public sealed class IndexedFieldAssignmentSyntax : SyntaxView
{
    private IReadOnlyList<PathSegmentSyntax>? _segments;

    internal IndexedFieldAssignmentSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<PathSegmentSyntax> Segments => _segments ??= Children<PathSegmentSyntax>(SyntaxKind.PathSegment);

    public SyntaxView? Value => ValueAt(0);
}

/// <summary>One segment <c>Items[0]</c> of an indexed path.</summary>
public sealed class PathSegmentSyntax : SyntaxView
{
    internal PathSegmentSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? FieldNameToken => AsName(Node.FirstToken());

    public string? FieldName => FieldNameToken?.Value;

    public SyntaxView? Index => ValueAt(0);
}

/// <summary>The conditional value <c>condition ? whenTrue : whenFalse</c>.</summary>
public sealed class TernaryExpressionSyntax : ExpressionSyntax
{
    internal TernaryExpressionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Condition => ValueAt(0);

    public SyntaxView? ThenBranch => ValueAt(1);

    public SyntaxView? ElseBranch => ValueAt(2);

    /// <summary>The <c>?</c> token, which keys this conditional's decision site.</summary>
    public SourceLocation DecisionLocation =>
        Token(TokenKind.Question)?.Location ?? Location;
}

/// <summary><c>match subject { arms }</c>.</summary>
public sealed class MatchExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<MatchArmSyntax>? _arms;

    internal MatchExpressionSyntax(SyntaxNode node) : base(node) { }

    public bool IsFold => Token(TokenKind.Fold) is not null;

    public SyntaxView? Subject => ValueAt(0);

    public IReadOnlyList<MatchArmSyntax> Arms => _arms ??= Children<MatchArmSyntax>(SyntaxKind.MatchArm);
}

/// <summary><c>pattern when guard =&gt; body</c>.</summary>
public sealed class MatchArmSyntax : SyntaxView
{
    internal MatchArmSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The pattern as written.</summary>
    public SyntaxView? Pattern => ValueAt(0);

    public SyntaxView? Guard => Child(SyntaxKind.GuardClause) is { } guard ? ValueAt(guard, 0) : null;

    /// <summary>A statement view or a <see cref="BlockSyntax"/>.</summary>
    public SyntaxView? Body
    {
        get
        {
            var children = Node.ChildrenArray;
            for (var i = children.Length - 1; i >= 0; i--)
                if (children[i] is SyntaxNode child && child.Kind is not (SyntaxKind.GuardClause or SyntaxKind.DecisionGroup) && !SyntaxViews.IsValue(child.Kind))
                    return Of(child);
            return null;
        }
    }
}

/// <summary>A decision over a list of inputs, <c>match (a, b) { rows }</c>: a decision table. The retired spelling
/// <c>table (a, b) { rows }</c> has the same shape.</summary>
public sealed class TableExpressionSyntax : ExpressionSyntax
{
    private IReadOnlyList<SyntaxView>? _inputVars;
    private IReadOnlyList<TableRowSyntax>? _rows;

    internal TableExpressionSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The <c>table</c> keyword when the decision is written in the retired spelling (TRULIC2225).</summary>
    public SyntaxToken? RetiredKeyword => Token(TokenKind.Table);

    /// <summary>The inputs as written, in source order: a name or a field path each (TRULIC2226 refuses another
    /// expression).</summary>
    public IReadOnlyList<SyntaxView> InputVars => _inputVars ??= ItemsOf(SyntaxKind.TableInputList);

    public IReadOnlyList<TableRowSyntax> Rows => _rows ??= Children<TableRowSyntax>(SyntaxKind.TableRow);
}

/// <summary><c>(p, q) =&gt; result</c>.</summary>
public sealed class TableRowSyntax : SyntaxView
{
    private IReadOnlyList<SyntaxView>? _patterns;

    internal TableRowSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The patterns as written.</summary>
    public IReadOnlyList<SyntaxView> Patterns => _patterns ??= ItemsOf(SyntaxKind.TablePatternList);

    /// <summary>The result: a value, or a <see cref="RejectStatementSyntax"/>.</summary>
    public SyntaxView? Result => Child(SyntaxKind.RejectStatement) is { } reject ? Of(reject) : ValueAt(0);
}

/// <summary>A type such as <c>Money</c>, <c>List&lt;Order&gt;</c>, or <c>Billing.Invoice</c>.</summary>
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
            if (children[i] is SyntaxToken token && token.Kind is not (TokenKind.Dot or TokenKind.Newline))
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
