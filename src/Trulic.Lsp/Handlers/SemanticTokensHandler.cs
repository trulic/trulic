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
        ModuleDecl? module)
    {
        var result = new List<int>();
        var prevLine = 0;
        var prevCol = 0;
        var memberDeclLocations = module is not null ? CollectMemberDeclarationLocations(module) : null;
        var bareVariantNames = symbolTable is not null || module is not null
            ? CollectBareVariantNames(symbolTable, module)
            : null;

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
        ModuleDecl? module,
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

        if (symbolTable.ResolveFunction(token.Value) is not null)
            return TrulicSemanticTokenTypes.Function;

        if (symbolTable.ResolveType(token.Value) is { } typeEntry)
            return typeEntry.Declaration is EnumDecl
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
            var receiverType = symbolTable.ResolveType(receiver.Value)?.Declaration;
            switch (receiverType)
            {
                case EnumDecl:
                case ErrorDecl:
                    return TrulicSemanticTokenTypes.EnumMember;
                case UnionDecl union when union.Variants.Any(v => v.Name == token.Value):
                    return TrulicSemanticTokenTypes.EnumMember;
                case TypeAliasDecl alias when HasRejectionMember(alias.Checks, token.Value):
                case ShapeDecl shape when HasRejectionMember(shape.Checks, token.Value):
                case EntityDecl entity when HasRejectionMember(entity.Checks, token.Value):
                    return TrulicSemanticTokenTypes.EnumMember;
            }
        }

        var nextIsCall = index + 1 < tokens.Count && tokens[index + 1].Kind == TokenKind.LParen;
        return nextIsCall ? TrulicSemanticTokenTypes.Function : TrulicSemanticTokenTypes.Variable;
    }

    private static bool HasRejectionMember(IReadOnlyList<CheckClause> checks, string name) =>
        checks.Any(check => RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } form
            && string.Equals(form.Variant, name, StringComparison.Ordinal));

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

    private static HashSet<(int Line, int Column)> CollectMemberDeclarationLocations(ModuleDecl module)
    {
        var locations = new HashSet<(int Line, int Column)>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case EnumDecl en:
                    foreach (var member in en.Members)
                        locations.Add((member.Location.Line, member.Location.Column));
                    break;
                case UnionDecl union:
                    foreach (var variant in union.Variants)
                        locations.Add((variant.Location.Line, variant.Location.Column));
                    break;
                case ErrorDecl error:
                    foreach (var variant in error.Variants)
                        locations.Add((variant.Location.Line, variant.Location.Column));
                    break;
            }
        }
        return locations;
    }

    private static HashSet<string> CollectBareVariantNames(SymbolTable? symbolTable, ModuleDecl? module)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (symbolTable is not null)
        {
            foreach (var entry in symbolTable.AllTypes)
                AddDeclarationVariants(entry.Declaration, names);
        }
        else if (module is not null)
        {
            foreach (var decl in module.Declarations)
                AddDeclarationVariants(decl, names);
        }
        return names;
    }

    private static void AddDeclarationVariants(AstNode decl, HashSet<string> names)
    {
        switch (decl)
        {
            case EnumDecl en:
                foreach (var member in en.Members)
                    names.Add(member.Name);
                break;
            case UnionDecl union:
                foreach (var variant in union.Variants)
                    names.Add(variant.Name);
                break;
            case ErrorDecl error:
                foreach (var variant in error.Variants)
                    names.Add(variant.Name);
                break;
        }
    }
}
