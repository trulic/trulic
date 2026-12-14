using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary><c>_</c>. The Ast record is an <see cref="IdentifierExpr"/> named <c>_</c>.</summary>
public sealed class WildcardPatternSyntax : PatternSyntax
{
    internal WildcardPatternSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => AsName(Node.FirstToken());

    public string? Name => NameToken?.Value;
}

/// <summary>A lowercase name that binds the matched value. The Ast record is an
/// <see cref="IdentifierExpr"/>; at the top of a match arm or a table row, the Ast wraps it in a
/// <see cref="BindingPattern"/> of a made-up <c>_</c> case.</summary>
public sealed class NamePatternSyntax : PatternSyntax
{
    internal NamePatternSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => AsName(Node.FirstToken());

    public string? Name => NameToken?.Value;
}

/// <summary>A case such as <c>Open</c> or <c>Status.Open</c>. The Ast record is an
/// <see cref="IdentifierExpr"/> or a <see cref="QualifiedIdentifierExpr"/>.</summary>
public sealed class CasePatternSyntax : PatternSyntax
{
    private IReadOnlyList<SyntaxToken>? _partTokens;
    private string[]? _parts;
    private IReadOnlyList<TypeReferenceSyntax>? _headTypeArguments;

    internal CasePatternSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<SyntaxToken> PartTokens => _partTokens ??= QualifiedNames.PartTokens(Node);

    public IReadOnlyList<string> Parts => _parts ??= QualifiedNames.PartValues(PartTokens);

    /// <summary>The span of part <paramref name="index"/>, or null when out of range.</summary>
    public NameSpan? PartSpan(int index) => QualifiedNames.PartSpan(PartTokens, index);

    public IReadOnlyList<NameSpan> PartSpans => QualifiedNames.PartSpans(PartTokens);

    /// <summary>The parts joined with dots, or null where a parse error left the name out.</summary>
    public string? Name => Parts.Count == 0 ? null : string.Join(".", Parts);

    public IReadOnlyList<TypeReferenceSyntax> HeadTypeArguments => _headTypeArguments ??= QualifiedNames.HeadTypeArguments(Node);

    public string Spelling() => QualifiedNames.Spelling(Parts, HeadTypeArguments);
}

/// <summary>A case with a payload, <c>Circle(r)</c>. The Ast record is <see cref="CallExpr"/>.</summary>
public sealed class CasePayloadPatternSyntax : PatternSyntax
{
    private IReadOnlyList<SyntaxView>? _arguments;

    internal CasePayloadPatternSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Target => ValueAt(0);

    public IReadOnlyList<SyntaxView> Arguments => _arguments ??= ItemsOf(SyntaxKind.ArgumentList);
}

/// <summary>A case with a binder, <c>Circle c</c>, <c>Circle c(r)</c> or <c>Box b { W: w }</c>. The Ast
/// record is <see cref="BindingPattern"/>. The Ast's binder is a made-up <see cref="IdentifierExpr"/>
/// for <see cref="NameToken"/>, and for a payload after the binder the Ast's case is a made-up
/// <see cref="CallExpr"/> or <see cref="ConstructExpr"/> around <see cref="Case"/>.</summary>
public sealed class BoundCasePatternSyntax : PatternSyntax
{
    private IReadOnlyList<SyntaxView>? _arguments;
    private FieldAssignmentSyntax[]? _fields;

    internal BoundCasePatternSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The case before the binder.</summary>
    public SyntaxView? Case => ValueAt(0);

    public SyntaxToken? NameToken => Token(TokenKind.Identifier);

    public string? Name => NameToken?.Value;

    public SourceLocation? NameLocation => NameToken?.Location;

    public NameSpan? NameSpan => NameToken is { } token ? new NameSpan(token.Location, token.EndLocation) : null;

    /// <summary>The payload <c>(r)</c> after the binder, or null.</summary>
    public IReadOnlyList<SyntaxView>? Arguments =>
        _arguments ??= Child(SyntaxKind.ArgumentList) is { } list ? ListItems(list) : null;

    /// <summary>The payload <c>{ W: w }</c> after the binder, or null.</summary>
    public IReadOnlyList<FieldAssignmentSyntax>? Fields =>
        _fields ??= Child(SyntaxKind.ConstructFieldList) is { } list ? [.. ListItems(list).OfType<FieldAssignmentSyntax>()] : null;

    public bool TrailingComma => Child(SyntaxKind.ConstructFieldList) is { } list && TrailingCommaBefore(list, TokenKind.RBrace);

    public bool HasPayload => Child(SyntaxKind.ArgumentList) is not null || Child(SyntaxKind.ConstructFieldList) is not null;
}

/// <summary><c>Customer { Home.City: c }</c> or a bare <c>{ F: p }</c>. The Ast record is
/// <see cref="ConstructExpr"/>. The view gives the fields as written
/// (<see cref="ConstructExpr.WrittenAssignments"/>); the Ast's <see cref="ConstructExpr.Assignments"/>
/// split a dotted field <c>Home.City: c</c> into <c>Home: { City: c }</c>.</summary>
public sealed class RecordPatternSyntax : PatternSyntax
{
    private IReadOnlyList<FieldAssignmentSyntax>? _fields;

    internal RecordPatternSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The written type, or null for a bare pattern; the Ast makes up an empty type for it.</summary>
    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public IReadOnlyList<FieldAssignmentSyntax> Fields =>
        _fields ??= [.. ItemsOf(SyntaxKind.ConstructFieldList).OfType<FieldAssignmentSyntax>()];

    public bool TrailingComma => Child(SyntaxKind.ConstructFieldList) is { } list && TrailingCommaBefore(list, TokenKind.RBrace);

    public bool Bare => Type is null;

    /// <summary>Whether any field uses a dotted path such as <c>Home.City: c</c>.</summary>
    public bool HasDottedFields
    {
        get
        {
            var fields = Fields;
            for (var i = 0; i < fields.Count; i++)
                if (fields[i].Path.Count > 1)
                    return true;
            return false;
        }
    }
}

/// <summary>A generic type as a case, <c>Box&lt;Money&gt;</c>. The Ast record is
/// <see cref="Ast.TypeCasePattern"/>.</summary>
public sealed class TypeCasePatternSyntax : PatternSyntax
{
    internal TypeCasePatternSyntax(SyntaxNode node) : base(node) { }

    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);
}

/// <summary>A literal, also a signed number such as <c>-1</c>. The Ast record is
/// <see cref="LiteralExpr"/>.</summary>
public sealed class LiteralPatternSyntax : PatternSyntax
{
    internal LiteralPatternSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? LiteralToken => Node.ChildTokens().LastOrDefault();

    public LiteralKind LiteralKind => LiteralToken is { } token ? Literals.KindOf(token) : LiteralKind.None;

    /// <summary><inheritdoc cref="Literals.RawValueOf"/> A sign is part of the value.</summary>
    public string? RawValue => LiteralToken is { } token ? (Token(TokenKind.Minus) is null ? "" : "-") + Literals.RawValueOf(token) : null;
}

/// <summary><c>&gt;= 5</c>. The Ast record is a <see cref="BinaryExpr"/> whose left operand is a made-up
/// <c>_</c> subject.</summary>
public sealed class ComparisonPatternSyntax : PatternSyntax
{
    internal ComparisonPatternSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? OperatorToken => Node.FirstToken();

    public string? Operator => OperatorToken?.Value;

    /// <summary>The value compared with, the Ast's <see cref="BinaryExpr.Right"/>.</summary>
    public SyntaxView? Right => ValueAt(0);
}

/// <summary><c>Some(p)</c>, or <c>Some</c> without a payload. The Ast record is <see cref="SomeExpr"/>;
/// without a payload, its value is a made-up <c>_</c>.</summary>
public sealed class SomePatternSyntax : PatternSyntax
{
    internal SomePatternSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The payload pattern, or null for <c>Some</c> without one.</summary>
    public SyntaxView? Value => ValueAt(0);

    public bool NoPayload => Token(TokenKind.LParen) is null;
}

/// <summary><c>None</c>. The Ast record is <see cref="NoneExpr"/>.</summary>
public sealed class NonePatternSyntax : PatternSyntax
{
    internal NonePatternSyntax(SyntaxNode node) : base(node) { }
}

/// <summary><c>p op q</c> in a pattern, or a chain <c>&gt; 0 &amp;&amp; &lt; 9</c> of field comparisons in an
/// <c>is { … }</c> expectation. The Ast record is <see cref="BinaryExpr"/>.</summary>
public sealed class BinaryPatternSyntax : PatternSyntax
{
    internal BinaryPatternSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Left => Operand(0);

    public SyntaxToken? OperatorToken => Node.ChildTokens().FirstOrDefault(t => t.Kind != TokenKind.Newline);

    public string? Operator => OperatorToken?.Value;

    public SyntaxView? Right => Operand(1);

    // A field comparison is an operand of a chain, though it is not a value elsewhere.
    private SyntaxView? Operand(int index)
    {
        var children = Node.ChildrenArray;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxNode node && (SyntaxViews.IsValue(node.Kind) || node.Kind == SyntaxKind.FieldComparisonExpectation)
                && index-- == 0)
                return Unwrapped(node);
        }
        return null;
    }
}

/// <summary><c>-p</c> or <c>!p</c> in a pattern. The Ast record is <see cref="UnaryExpr"/>, except for a
/// sign before a parenthesized number, <c>-(1)</c>: the Ast folds it into one <see cref="LiteralExpr"/>
/// <c>-1</c>.</summary>
public sealed class UnaryPatternSyntax : PatternSyntax
{
    internal UnaryPatternSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? OperatorToken => Node.FirstToken();

    public string? Operator => OperatorToken?.Value;

    public SyntaxView? Operand => ValueAt(0);

    /// <summary>When this pattern is <c>-</c> applied to a parenthesized unsigned numeric literal (such as
    /// <c>-(1)</c>), returns the folded literal kind and signed raw value, matching the Ast's folded
    /// <see cref="LiteralExpr"/>; otherwise null.</summary>
    public (LiteralKind Kind, string RawValue)? FoldedSignedLiteral =>
        Operator == "-"
        && Operand is LiteralPatternSyntax
        {
            LiteralKind: (LiteralKind.Integer or LiteralKind.Decimal or LiteralKind.HexByte) and var kind,
            RawValue: { Length: > 0 } raw,
        }
        && !raw.StartsWith("-", StringComparison.Ordinal)
            ? (kind, "-" + raw)
            : null;
}

/// <summary>A pattern in parentheses. The Ast has no record for it: an accessor of a parent view gives the
/// inner pattern.</summary>
public sealed class ParenthesizedPatternSyntax : PatternSyntax
{
    internal ParenthesizedPatternSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Pattern => ValueAt(0);
}

/// <summary><c>[p, q]</c> in a pattern. The Ast record is <see cref="ListExpr"/>.</summary>
public sealed class ListPatternSyntax : PatternSyntax
{
    private IReadOnlyList<SyntaxView>? _elements;

    internal ListPatternSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<SyntaxView> Elements => _elements ??= ListItems(Node);

    public bool TrailingComma => TrailingCommaBefore(Node, TokenKind.RBracket);
}

/// <summary><c>x.Member</c> in a pattern. The Ast record is <see cref="MemberAccessExpr"/>.</summary>
public sealed class MemberAccessPatternSyntax : PatternSyntax
{
    internal MemberAccessPatternSyntax(SyntaxNode node) : base(node) { }

    public SyntaxView? Object => ValueAt(0);

    /// <summary>The name after the dot, or null where a parse error left it out.</summary>
    public SyntaxToken? MemberToken => AsName(TokenAfter(TokenKind.Dot));

    public string? MemberName => MemberToken?.Value;

    public SourceLocation? MemberLocation => MemberToken?.Location;

    public NameSpan? MemberSpan => MemberToken is { } token ? new NameSpan(token.Location, token.EndLocation) : null;
}
