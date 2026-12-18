using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp.Handlers;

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
    public const int Modifier = 11;

    public static readonly string[] Legend =
    [
        "keyword", "type", "function", "variable", "string",
        "number", "comment", "operator", "parameter", "enum", "enumMember", "modifier"
    ];
}

public static class SemanticTokensEncoder
{
    public static IReadOnlyList<int> Encode(IReadOnlyList<Token> tokens) =>
        Encode(tokens, null, null);

    public static IReadOnlyList<int> Encode(
        IReadOnlyList<Token> tokens,
        SymbolTable? symbolTable,
        SyntaxTree? tree)
    {
        var module = tree is null ? null : ModuleSyntax.Of(tree);
        var result = new List<int>();
        var prevLine = 0;
        var prevCol = 0;
        var memberDeclLocations = module is not null ? CollectMemberDeclarationLocations(module) : null;
        var bareVariantNames = symbolTable is not null || module is not null
            ? CollectBareVariantNames(symbolTable, module)
            : null;
        var contextualKeywords = tree is not null ? CollectContextualKeywordLocations(tree) : null;

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind is TokenKind.Newline or TokenKind.Eof)
                continue;

            if (token.EndLine != token.Line)
                continue;
            var length = token.EndColumn - token.Column;
            if (length <= 0)
                continue;

            var inMemberPosition = index > 0 && tokens[index - 1].Kind == TokenKind.Dot;
            int? tokenType = token.Kind switch
            {
                TokenKind.Identifier or TokenKind.TypeIdentifier
                    when contextualKeywords is not null && contextualKeywords.Contains((token.Line, token.Column))
                    => TrulicSemanticTokenTypes.Keyword,
                TokenKind.Identifier or TokenKind.TypeIdentifier
                    => ClassifyIdentifier(tokens, index, inMemberPosition, symbolTable, module, memberDeclLocations, bareVariantNames),
                _ when inMemberPosition
                    && Compiler.Syntax.Parsing.Parser.KeywordMemberNames.Contains(token.Kind)
                    => TrulicSemanticTokenTypes.Function,
                _ => MapTokenKind(token.Kind),
            };

            if (tokenType is not { } typeIndex)
                continue;

            var line = token.Line - 1; // LSP 0-based
            var col = token.Column - 1;

            var deltaLine = line - prevLine;
            var deltaCol = deltaLine == 0 ? col - prevCol : col;

            result.Add(deltaLine);
            result.Add(deltaCol);
            result.Add(length);
            result.Add(typeIndex);
            result.Add(0); // no modifiers

            prevLine = line;
            prevCol = col;
        }

        return result;
    }

    // Only emit semantic tokens that add semantic or contextual distinctions over
    // the TextMate grammar; leave keywords, strings, numbers, comments, operators,
    // and rationale prose to trulic.tmLanguage.json.
    public static int? MapTokenKind(TokenKind kind) => kind switch
    {
        TokenKind.Private or TokenKind.Public => TrulicSemanticTokenTypes.Modifier,

        TokenKind.Option or TokenKind.Result or TokenKind.List or TokenKind.Map or TokenKind.TypeIdentifier
            => TrulicSemanticTokenTypes.Type,

        TokenKind.Identifier => TrulicSemanticTokenTypes.Variable,

        _ => null,
    };

    private static int? ClassifyIdentifier(
        IReadOnlyList<Token> tokens,
        int index,
        bool inMemberPosition,
        SymbolTable? symbolTable,
        ModuleSyntax? module,
        HashSet<(int Line, int Column)>? memberDeclLocations,
        HashSet<string>? bareVariantNames)
    {
        var token = tokens[index];

        if (IsInModuleOrImportPath(tokens, index))
            return null;

        if (inMemberPosition)
            return ClassifyMemberAccess(tokens, index, symbolTable);

        if (symbolTable is null)
            return token.Kind == TokenKind.TypeIdentifier
                ? TrulicSemanticTokenTypes.Type
                : TrulicSemanticTokenTypes.Variable;

        if (memberDeclLocations is not null && memberDeclLocations.Contains((token.Line, token.Column)))
            return TrulicSemanticTokenTypes.EnumMember;

        if (module is not null)
        {
            var enclosing = DeclarationFinder.FindEnclosingFunction(module, token.Line, token.Column);
            if (enclosing is not null)
            {
                foreach (var param in enclosing.Params)
                {
                    if (param.Name == token.Value)
                        return TrulicSemanticTokenTypes.Parameter;
                }
            }
        }

        if (symbolTable.ResolveFunction(token.Value) is { } function)
            return function.Syntax is ConstDeclarationSyntax ? TrulicSemanticTokenTypes.Variable : TrulicSemanticTokenTypes.Function;

        if (symbolTable.ResolveType(token.Value) is { } typeEntry)
            return typeEntry.IsEnum
                ? TrulicSemanticTokenTypes.Enum
                : TrulicSemanticTokenTypes.Type;

        if (token.Kind == TokenKind.TypeIdentifier
            && bareVariantNames is not null
            && bareVariantNames.Contains(token.Value))
            return TrulicSemanticTokenTypes.EnumMember;

        return token.Kind == TokenKind.TypeIdentifier
            ? TrulicSemanticTokenTypes.Type
            : TrulicSemanticTokenTypes.Variable;
    }

    private static int ClassifyMemberAccess(
        IReadOnlyList<Token> tokens,
        int index,
        SymbolTable? symbolTable)
    {
        var token = tokens[index];
        var receiver = index >= 2 ? tokens[index - 2] : null;
        if (symbolTable is not null && receiver is { Kind: TokenKind.TypeIdentifier })
        {
            if (symbolTable.ResolveType(receiver.Value)?.ReadsAsCase(token.Value) == true)
                return TrulicSemanticTokenTypes.EnumMember;
        }

        var nextIsCall = index + 1 < tokens.Count && tokens[index + 1].Kind == TokenKind.LParen;
        return nextIsCall ? TrulicSemanticTokenTypes.Function : TrulicSemanticTokenTypes.Variable;
    }

    private static bool IsInModuleOrImportPath(IReadOnlyList<Token> tokens, int index)
    {
        var cursor = index;
        while (cursor > 0 && tokens[cursor - 1].Kind == TokenKind.Dot)
        {
            cursor -= 2;
            if (cursor < 0)
                return false;
        }
        return cursor > 0 && tokens[cursor - 1].Kind is TokenKind.Module or TokenKind.Import;
    }

    private static HashSet<(int Line, int Column)> CollectContextualKeywordLocations(SyntaxTree tree)
    {
        var locations = new HashSet<(int Line, int Column)>();
        foreach (var token in tree.Root.DescendantTokens())
        {
            if (token.Kind is not (TokenKind.Identifier or TokenKind.TypeIdentifier)
                && Token.ContextualKeywords.TryGetValue(token.Value, out var contextualKind)
                && token.Kind == contextualKind)
            {
                locations.Add((token.Location.Line, token.Location.Column));
            }
        }
        return locations;
    }

    private static HashSet<(int Line, int Column)> CollectMemberDeclarationLocations(ModuleSyntax module)
    {
        var locations = new HashSet<(int Line, int Column)>();
        foreach (var case_ in Cases(module))
            locations.Add((case_.Location.Line, case_.Location.Column));
        return locations;
    }

    private static HashSet<string> CollectBareVariantNames(SymbolTable? symbolTable, ModuleSyntax? module)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (symbolTable is not null)
        {
            foreach (var entry in symbolTable.AllTypes)
                names.UnionWith(entry.CaseNames);
        }
        else if (module is not null)
        {
            foreach (var case_ in Cases(module))
            {
                if (case_.Name is { } name)
                    names.Add(name);
            }
        }
        return names;
    }

    /// <summary>The members of the enums and the variants of the unions and errors that <paramref name="module"/> declares.</summary>
    private static IEnumerable<(SourceLocation Location, string? Name)> Cases(ModuleSyntax module) =>
        module.Declarations.SelectMany(declaration => declaration switch
        {
            EnumDeclarationSyntax en => en.Members.Select(member => (member.Location, member.Name)),
            UnionDeclarationSyntax union => union.Variants.Select(variant => (variant.Location, variant.Name)),
            ErrorDeclarationSyntax error => error.Variants.Select(variant => (variant.Location, variant.Name)),
            _ => [],
        });
}
