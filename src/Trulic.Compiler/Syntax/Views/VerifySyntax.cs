using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary><c>verify "name" fulfills ("ref") { rows }</c>.</summary>
public sealed class VerifyBlockSyntax : SyntaxView
{
    private IReadOnlyList<VerifyRowSyntax>? _assertions;
    private IReadOnlyList<string>? _fulfills;

    internal VerifyBlockSyntax(SyntaxNode node) : base(node) { }

    public string? Name => Token(TokenKind.StringLiteral)?.Value;

    public string? Because => FunctionDeclarationSyntax.BecauseText(Child(SyntaxKind.BecauseClause));

    public IReadOnlyList<VerifyRowSyntax> Assertions => _assertions ??= Children<VerifyRowSyntax>(SyntaxKind.VerifyRow);

    public IReadOnlyList<string> Fulfills => _fulfills ??= FunctionDeclarationSyntax.FulfillsReferences(Child(SyntaxKind.FulfillsClause));

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);
}

/// <summary><c>verify "name" forall (x: T) where c { rows }</c>.</summary>
public sealed class ForallBlockSyntax : SyntaxView
{
    private IReadOnlyList<ForallBindingSyntax>? _bindings;
    private IReadOnlyList<VerifyRowSyntax>? _assertions;
    private IReadOnlyList<string>? _fulfills;

    internal ForallBlockSyntax(SyntaxNode node) : base(node) { }

    public string? Name => Token(TokenKind.StringLiteral)?.Value;

    public string? Because => FunctionDeclarationSyntax.BecauseText(Child(SyntaxKind.BecauseClause));

    public IReadOnlyList<ForallBindingSyntax> Bindings =>
        _bindings ??= Child(SyntaxKind.ForallBindingList) is { } list ? ChildrenOf<ForallBindingSyntax>(list, SyntaxKind.ForallBinding) : [];

    public SyntaxView? Where => Child(SyntaxKind.WhereClause) is { } clause ? ValueAt(clause, 0) : null;

    public IReadOnlyList<VerifyRowSyntax> Assertions => _assertions ??= Children<VerifyRowSyntax>(SyntaxKind.VerifyRow);

    public IReadOnlyList<string> Fulfills => _fulfills ??= FunctionDeclarationSyntax.FulfillsReferences(Child(SyntaxKind.FulfillsClause));

    public SourceLocation? OpeningBraceLocation => Token(TokenKind.LBrace)?.Location;

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);
}

/// <summary><c>n: Type</c> in <c>forall (…)</c>.</summary>
public sealed class ForallBindingSyntax : SyntaxView
{
    internal ForallBindingSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => AsName(Node.FirstToken());

    public string? Name => NameToken?.Value;

    public SourceLocation? NameEnd => NameToken?.EndLocation;

    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);
}

/// <summary>One row of a verify block: inputs, then an expectation.</summary>
public sealed class VerifyRowSyntax : SyntaxView
{
    private IReadOnlyList<SyntaxView>? _inputs;

    internal VerifyRowSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The inputs <c>(a, label: b)</c> of a function row, a labeled input as a
    /// <see cref="FieldAssignmentSyntax"/>; the transition call of a transitions row; or the sequence of
    /// facts, then the state after <c>from</c>.</summary>
    public IReadOnlyList<SyntaxView> Inputs
    {
        get
        {
            if (_inputs is not null)
                return _inputs;
            if (Child(SyntaxKind.VerifyInputList) is { } list)
                return _inputs = ListItems(list);
            if (IsLaw)
                return _inputs = [];
            var inputs = new List<SyntaxView>();
            if (Child<VerifyFactSequenceSyntax>(SyntaxKind.VerifyFactSequence) is { } sequence)
                inputs.Add(sequence);
            else if (ValueAt(0) is { } call)
                inputs.Add(call);
            if (Child(SyntaxKind.VerifyFromClause) is { } from && ValueAt(from, 0) is { } state)
                inputs.Add(state);
            return _inputs = inputs;
        }
    }

    public VerifyExpectationSyntax? Expected
    {
        get
        {
            var children = Node.ChildrenArray;
            for (var i = 0; i < children.Length; i++)
                if (children[i] is SyntaxNode child && Of(child) is VerifyExpectationSyntax expectation)
                    return expectation;
            return null;
        }
    }

    /// <summary>Whether the row is an <c>assert</c> law of a <c>verify … forall</c> block: it has no inputs, and its
    /// expectation is the Boolean condition.</summary>
    public bool IsLaw => Child(SyntaxKind.AssertExpectation) is not null;

    /// <summary>The <c>it</c> token that leads the inputs, as in <c>it(…)</c>, or null.</summary>
    public SyntaxToken? LeadingSubject => Child(SyntaxKind.VerifyInputList)?.ChildToken(TokenKind.It);

    /// <summary>Whether the inputs start with <c>it(</c>.</summary>
    public bool SubjectExplicit => Child(SyntaxKind.VerifyInputList)?.ChildToken(TokenKind.It) is not null;

    /// <summary>Whether a sequence of facts starts <c>from</c> a state.</summary>
    public bool StartsFromState => Child(SyntaxKind.VerifyFromClause) is not null;

    public IReadOnlyList<SyntaxView>? Given => Child(SyntaxKind.FlowGiven) is { } given ? ListItems(given) : null;
    public IReadOnlyList<SyntaxView>? Results => Child(SyntaxKind.FlowExpect) is { } results ? ListItems(results) : null;

    public bool ContinuesHistory => Token(TokenKind.Then) is not null || Token(TokenKind.And) is not null;

    public SyntaxToken? QueryToken => Token(TokenKind.And) is not null ? Token(TokenKind.TypeIdentifier) : null;

    public string? Query => QueryToken?.Value;

    public CallExpressionSyntax? TransitionHead() =>
        Inputs.Count > 0 && Inputs[0] is CallExpressionSyntax { Target: NameExpressionSyntax } call ? call : null;
}

/// <summary><c>[fact, fact]</c>: the facts a row of a transitions or projection verify block folds.</summary>
public sealed class VerifyFactSequenceSyntax : SyntaxView
{
    private IReadOnlyList<SyntaxView>? _elements;

    internal VerifyFactSequenceSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<SyntaxView> Elements => _elements ??= ListItems(Node);

    public bool TrailingComma => TrailingCommaBefore(Node, TokenKind.RBracket);
}

/// <summary>The expectation of a verify row: <c>== v</c>, <c>&gt;= v</c>, <c>is { items }</c> or <c>rejects e</c>, a success
/// expectation optionally followed by <c>emits [...]</c>. The retired <c>is v</c> and <c>is not v</c> (TRULIC2220) and
/// the tag claims (TRULIC2221) still parse, so the analyzer can name what replaces them.</summary>
public sealed class VerifyExpectationSyntax : SyntaxView
{
    private IReadOnlyList<FieldExpectationSyntax>? _patternItems;
    private IReadOnlyList<SyntaxView>? _emitsValues;

    internal VerifyExpectationSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The value compared with: after <c>==</c>, <c>is</c>, <c>is not</c> or a comparison.</summary>
    public SyntaxView? EqualityValue =>
        Kind is SyntaxKind.RejectsExpectation or SyntaxKind.IsPatternExpectation or SyntaxKind.AssertExpectation ? null : ValueAt(0);

    /// <summary>The Boolean condition after <c>assert</c>, or null.</summary>
    public SyntaxView? Law => Kind == SyntaxKind.AssertExpectation ? ValueAt(0) : null;

    /// <summary>The items of <c>is { … }</c>, or null. A nested block <c>F: { G: v }</c> stands as its own items, each
    /// at its whole <see cref="FieldExpectationSyntax.Path"/>.</summary>
    public IReadOnlyList<FieldExpectationSyntax>? PatternItems => _patternItems ??= Kind == SyntaxKind.IsPatternExpectation
        ? FieldExpectationSyntax.Flattened(Children<FieldExpectationSyntax>(SyntaxKind.FieldExpectation))
        : null;

    public bool NeverRejects => Kind == SyntaxKind.RejectsExpectation && Token(TokenKind.Never) is not null;

    public SyntaxView? RejectsValue => Kind == SyntaxKind.RejectsExpectation ? ValueAt(0) : null;

    /// <summary>The events after <c>emits</c>, or null.</summary>
    public IReadOnlyList<SyntaxView>? EmitsValues =>
        _emitsValues ??= Child(SyntaxKind.EmitsClause) is { } emits ? ListItems(emits) : null;

    /// <summary>The expected event or rejection constructions whose braces hold <c>is { … }</c> items.</summary>
    public IEnumerable<ConstructExpressionSyntax> PayloadExpectations
    {
        get
        {
            if (RejectsValue is ConstructExpressionSyntax { ExpectationItems.Count: > 0 } rejected)
                yield return rejected;
            foreach (var emitted in EmitsValues ?? [])
                if (emitted is ConstructExpressionSyntax { ExpectationItems.Count: > 0 } construct)
                    yield return construct;
        }
    }

    public string ComparisonOp => Kind switch
    {
        SyntaxKind.IsNotExpectation => "!=",
        SyntaxKind.ComparisonExpectation => Node.FirstToken()?.Value ?? "==",
        _ => "==",
    };

    /// <summary>A trailing comma in <c>is { … }</c> or in the list after <c>emits</c>.</summary>
    public bool TrailingComma =>
        Kind == SyntaxKind.IsPatternExpectation ? TrailingCommaBefore(Node, TokenKind.RBrace)
        : Child(SyntaxKind.EmitsClause) is { } emits && TrailingCommaBefore(emits, TokenKind.RBracket);

    /// <summary>The retired <c>tagged [...]</c> or <c>not tagged [...]</c> clause (TRULIC2221), or null.</summary>
    public SyntaxNode? Tagged => Child(SyntaxKind.TaggedClause);
}

/// <summary>One item of an <c>is { … }</c> expectation: <c>F: v</c>, <c>F: &gt; 0 &amp;&amp; &lt; 9</c>,
/// <c>F: { G: v }</c>, or a bare predicate.</summary>
public sealed class FieldExpectationSyntax : SyntaxView
{
    private IReadOnlyList<SyntaxToken>? _pathTokens;
    private string[]? _path;

    internal FieldExpectationSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The items with each nested block replaced by its own items.</summary>
    internal static IReadOnlyList<FieldExpectationSyntax> Flattened(IReadOnlyList<FieldExpectationSyntax> items) =>
        items.Any(item => item.Nested is not null)
            ? [.. items.SelectMany(item => item.Nested is { } nested ? Flattened(nested.Items) : [item])]
            : items;

    /// <summary>The name tokens of <see cref="Path"/>; empty for a bare predicate.</summary>
    public IReadOnlyList<SyntaxToken> PathTokens => _pathTokens ??= EnclosingItem is { } outer
        ? [.. outer.PathTokens, .. NameTokens(Child(SyntaxKind.FieldPath))]
        : NameTokens(Child(SyntaxKind.FieldPath));

    /// <summary>The path of the field the item reads, or null for a bare predicate: <c>F.G</c> for <c>F.G: v</c> and for
    /// the inner item of <c>F: { G: v }</c>.</summary>
    public IReadOnlyList<string>? Path => Child(SyntaxKind.FieldPath) is null ? null : (_path ??= QualifiedNames.PartValues(PathTokens));

    /// <summary>The part of <see cref="Path"/> written in this item, or null for a bare predicate.</summary>
    public IReadOnlyList<string>? OwnPath =>
        Child(SyntaxKind.FieldPath) is { } written ? QualifiedNames.PartValues(NameTokens(written)) : null;

    /// <summary>The item whose comparison chain holds <paramref name="comparison"/>.</summary>
    internal static FieldExpectationSyntax? ItemOf(SyntaxView comparison)
    {
        var node = comparison.Node.Parent;
        while (node?.Kind is SyntaxKind.BinaryPattern or SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern)
            node = node.Parent;
        return Of(node) as FieldExpectationSyntax;
    }

    private FieldExpectationSyntax? EnclosingItem =>
        Node.Parent is { Kind: SyntaxKind.NestedFieldExpectation, Parent: { } outer } ? Of(outer) as FieldExpectationSyntax : null;

    /// <summary>The span of path segment <paramref name="index"/>, or null when out of range.</summary>
    public NameSpan? PathSpan(int index) => QualifiedNames.PartSpan(PathTokens, index);

    public bool ColonBound => Child(SyntaxKind.FieldPath) is not null;

    /// <summary>The value after the colon, for <c>F: v</c>; null for every other form.</summary>
    public SyntaxView? Value => Classify(out var part) == Form.Value ? Unwrapped(part!) : null;

    /// <summary>A bare predicate, a <see cref="FieldComparisonExpectationSyntax"/>, a
    /// <see cref="BinaryPatternSyntax"/> chain of them, or a <see cref="NestedFieldExpectationSyntax"/>; null
    /// for <c>F: v</c>.</summary>
    public SyntaxView? Predicate => Classify(out var part) is Form.Bare or Form.Comparison or Form.Nested ? Unwrapped(part!) : null;

    /// <summary>The nested block for <c>F: { … }</c>, or null.</summary>
    public NestedFieldExpectationSyntax? Nested => Predicate as NestedFieldExpectationSyntax;

    /// <summary>The path of a comparison chain, or null for other forms.</summary>
    public IReadOnlyList<string>? BoundPath => Classify(out _) == Form.Comparison ? Path : null;

    /// <summary>The spans of <see cref="BoundPath"/>.</summary>
    public IReadOnlyList<NameSpan>? BoundPathSpans => Classify(out _) == Form.Comparison ? QualifiedNames.PartSpans(PathTokens) : null;

    private enum Form
    {
        Missing,
        Bare,
        Value,
        Comparison,
        Nested,
    }

    // Each item has one written form, which the parser decides by the token after the colon: a comparison
    // operator starts a chain, `{` starts a nested item, and anything else is a value. A value can itself be
    // a pattern operation such as `a && b`, so the form comes from the start of the chain, not the kind.
    private Form Classify(out SyntaxNode? part)
    {
        var colonBound = false;
        var children = Node.ChildrenArray;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is not SyntaxNode node)
                continue;
            if (node.Kind == SyntaxKind.FieldPath)
            {
                colonBound = true;
                continue;
            }
            part = node;
            if (node.Kind == SyntaxKind.NestedFieldExpectation)
                return Form.Nested;
            if (StartsWithComparison(node))
                return Form.Comparison;
            if (SyntaxViews.IsValue(node.Kind))
                return colonBound ? Form.Value : Form.Bare;
        }
        part = null;
        return Form.Missing;
    }

    private static bool StartsWithComparison(SyntaxNode node)
    {
        while (node.Kind == SyntaxKind.BinaryPattern && node.ChildNodes().FirstOrDefault() is { } left)
            node = left;
        return node.Kind == SyntaxKind.FieldComparisonExpectation;
    }
}

/// <summary><c>&gt; 0</c> after a field in an <c>is { … }</c> expectation.</summary>
public sealed class FieldComparisonExpectationSyntax : SyntaxView
{
    internal FieldComparisonExpectationSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? OperatorToken => Node.FirstToken();

    public string? Operator => OperatorToken?.Value;

    public SyntaxView? Right => ValueAt(0);
}

/// <summary><c>{ G: v, H: &gt; 0 }</c> after a field in an <c>is { … }</c> expectation.</summary>
public sealed class NestedFieldExpectationSyntax : SyntaxView
{
    private IReadOnlyList<FieldExpectationSyntax>? _items;

    internal NestedFieldExpectationSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<FieldExpectationSyntax> Items => _items ??= Children<FieldExpectationSyntax>(SyntaxKind.FieldExpectation);

    public bool TrailingComma => TrailingCommaBefore(Node, TokenKind.RBrace);
}
