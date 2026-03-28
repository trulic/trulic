namespace Trulic.Lsp.Handlers;

/// <summary>Semantic token type indices matching the LSP legend.</summary>
public static class TrulicSemanticTokenTypes
{
    public const int Keyword = 0;
    public const int Type = 1;
    public const int Function = 2;
    public const int Variable = 3;
    public const int String = 4;
    public const int Number = 5;
    public const int Comment = 6;
    public const int Operator = 7;
    public const int Parameter = 8;
    public const int Enum = 9;
    public const int EnumMember = 10;

    public static readonly string[] Legend =
    [
        "keyword", "type", "function", "variable", "string",
        "number", "comment", "operator", "parameter", "enum", "enumMember"
    ];
}

/// <summary>
/// Maps Trulic lexer tokens to LSP semantic token data (delta-encoded).
/// </summary>
public static class SemanticTokensEncoder
{
    /// <summary>
    /// Encodes tokens as a delta-encoded integer array per the LSP semantic tokens spec.
    /// Each token contributes 5 integers: [deltaLine, deltaStartChar, length, tokenType, tokenModifiers].
    /// </summary>
    public static IReadOnlyList<int> Encode(IReadOnlyList<Token> tokens)
    {
        var result = new List<int>();
        var prevLine = 0;
        var prevCol = 0;

        foreach (var token in tokens)
        {
            if (token.Kind is TokenKind.Newline or TokenKind.Eof)
                continue;

            // Skip punctuation that doesn't need semantic highlighting
            if (IsPunctuation(token.Kind))
                continue;

            var tokenType = MapTokenKind(token.Kind);
            var line = token.Line - 1; // LSP 0-based
            var col = token.Column - 1;

            var deltaLine = line - prevLine;
            var deltaCol = deltaLine == 0 ? col - prevCol : col;

            result.Add(deltaLine);
            result.Add(deltaCol);
            result.Add(token.Value.Length);
            result.Add(tokenType);
            result.Add(0); // no modifiers

            prevLine = line;
            prevCol = col;
        }

        return result;
    }

    /// <summary>Maps a Trulic TokenKind to a semantic token type index.</summary>
    public static int MapTokenKind(TokenKind kind) => kind switch
    {
        // Keywords
        TokenKind.Module or TokenKind.Import or TokenKind.As or
        TokenKind.Type or TokenKind.Shape or TokenKind.Union or
        TokenKind.Trait or TokenKind.Error or TokenKind.Pure or
        TokenKind.Contextual or TokenKind.Extern or TokenKind.Verify or
        TokenKind.Example or TokenKind.Tag or TokenKind.Projection or
        TokenKind.Transitions or TokenKind.Check or TokenKind.Rejects or
        TokenKind.Return or TokenKind.Reject or TokenKind.Emit or
        TokenKind.Emits or TokenKind.Match or TokenKind.If or
        TokenKind.Else or TokenKind.Let or TokenKind.Table or
        TokenKind.With or TokenKind.Using or TokenKind.Because or
        TokenKind.Rationale or TokenKind.Foreach or TokenKind.In or
        TokenKind.When or TokenKind.Init or TokenKind.Private or
        TokenKind.Some or TokenKind.None or TokenKind.True or
        TokenKind.False or TokenKind.Option or TokenKind.Result or
        TokenKind.List or TokenKind.Map or TokenKind.Handles or
        TokenKind.On or TokenKind.Propagates or TokenKind.Blocks or
        TokenKind.Is or TokenKind.Not or TokenKind.Tagged or
        TokenKind.Fulfills or TokenKind.Rounded or TokenKind.To or
        TokenKind.And or TokenKind.Or or TokenKind.Forall or
        TokenKind.Exists or TokenKind.Implement or TokenKind.Forbidden or
        TokenKind.Ceiling or TokenKind.Floor or TokenKind.HalfUp or
        TokenKind.HalfDown or TokenKind.HalfEven or TokenKind.Truncate or
        TokenKind.Away
            => TrulicSemanticTokenTypes.Keyword,

        // Type identifiers
        TokenKind.TypeIdentifier => TrulicSemanticTokenTypes.Type,

        // TODO: Identifiers are all classified as Variable. A future improvement should
        // look up each identifier in the SymbolTable to distinguish Function, Parameter,
        // EnumMember, etc. for richer semantic highlighting.
        TokenKind.Identifier => TrulicSemanticTokenTypes.Variable,

        // Literals
        TokenKind.StringLiteral => TrulicSemanticTokenTypes.String,
        TokenKind.IntegerLiteral or TokenKind.DecimalLiteral or TokenKind.HexLiteral
            => TrulicSemanticTokenTypes.Number,

        // Comments
        TokenKind.DocComment => TrulicSemanticTokenTypes.Comment,

        // Operators
        TokenKind.Plus or TokenKind.Minus or TokenKind.Star or
        TokenKind.Slash or TokenKind.EqualEqual or TokenKind.NotEqual or
        TokenKind.LessThan or TokenKind.GreaterThan or TokenKind.LessEqual or
        TokenKind.GreaterEqual or TokenKind.AndAnd or TokenKind.OrOr or
        TokenKind.Bang or TokenKind.Equals or TokenKind.Arrow
            => TrulicSemanticTokenTypes.Operator,

        // Default: treat as variable
        _ => TrulicSemanticTokenTypes.Variable,
    };

    private static bool IsPunctuation(TokenKind kind) => kind is
        TokenKind.LBrace or TokenKind.RBrace or
        TokenKind.LParen or TokenKind.RParen or
        TokenKind.LBracket or TokenKind.RBracket or
        TokenKind.Comma or TokenKind.Colon or
        TokenKind.Dot or TokenKind.At or
        TokenKind.Underscore or TokenKind.Semicolon;
}
