using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

public sealed class DecisionGroupSyntax : SyntaxView
{
    internal DecisionGroupSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<DecisionMarkerSyntax> Markers => Children<DecisionMarkerSyntax>(SyntaxKind.DecisionMarker);
}

public sealed class DecisionMarkerSyntax : SyntaxView
{
    internal DecisionMarkerSyntax(SyntaxNode node) : base(node) { }

    public string? Question => Token(TokenKind.StringLiteral)?.Value;
    public string? Number => Token(TokenKind.IntegerLiteral)?.Value;
    public string? Name => Number ?? Node.ChildTokens(TokenKind.TypeIdentifier).LastOrDefault()?.Value;
    public string? Qualifier => Token(TokenKind.Dot) is null ? null
        : string.Join(".", Node.ChildTokens().Where(t => t.Kind is TokenKind.Identifier or TokenKind.TypeIdentifier)
            .Select(t => t.Value).Take(Node.ChildTokens(TokenKind.Dot).Count()));
}

public sealed class DecisionDefinitionSyntax : SyntaxView
{
    internal DecisionDefinitionSyntax(SyntaxNode node) : base(node) { }

    public DecisionMarkerSyntax? Marker => Child<DecisionMarkerSyntax>(SyntaxKind.DecisionMarker);
    public string? Question => Token(TokenKind.StringLiteral)?.Value;
    public TagApplicationSyntax? Tag => Child<TagApplicationSyntax>(SyntaxKind.TagApplication);
    public IReadOnlyList<DecisionFieldSyntax> Details => Children<DecisionFieldSyntax>(SyntaxKind.DecisionField);
}

public sealed class DecisionFieldSyntax : SyntaxView
{
    internal DecisionFieldSyntax(SyntaxNode node) : base(node) { }

    public string? Key => Token(TokenKind.Identifier)?.Value;
    public string? Text => Token(TokenKind.StringLiteral)?.Value;
    public string? Reason => Node.ChildTokens(TokenKind.StringLiteral).Skip(1).FirstOrDefault()?.Value;
    public DecisionMarkerSyntax? Reference => Child<DecisionMarkerSyntax>(SyntaxKind.DecisionMarker);
}
