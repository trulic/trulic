namespace Trulic.Lsp.Handlers;

/// <summary>A single completion suggestion.</summary>
public record CompletionItem(string Label, CompletionItemKind Kind, string? Detail = null);

/// <summary>Completion item categories.</summary>
public enum CompletionItemKind
{
    Keyword,
    Type,
    Function,
    Field,
    Variable,
    EnumMember
}

/// <summary>
/// Produces context-aware completion suggestions.
/// </summary>
public static class CompletionProvider
{
    private static readonly string[] BuiltInTypeNames =
    [
        "Integer", "Decimal", "String", "Boolean", "Byte",
        "Date", "Time", "DateTime", "Uuid", "Duration",
        "Money", "Quantity", "Sku", "Email", "Bytes",
        "Weight", "Length", "Volume",
        "List", "Map", "Option", "Result"
    ];

    private static readonly string[] TopLevelKeywords =
    [
        "module", "import", "type", "shape", "union", "trait", "error",
        "pure", "contextual", "extern", "tag", "projection", "verify",
        "example", "transitions", "rationale"
    ];

    private static readonly string[] BodyKeywords =
    [
        "let", "return", "reject", "emit", "if", "else", "match",
        "table", "with", "check", "rejects", "because",
        "foreach", "in", "when", "some", "none", "true", "false",
        "forall", "exists"
    ];

    public static IReadOnlyList<CompletionItem> GetCompletions(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var completions = new List<CompletionItem>();
        var tokens = workspace.GetTokens(uri);
        var symbolTable = workspace.GetSymbolTable(uri);
        var context = DetermineContext(tokens, line, column);

        switch (context)
        {
            case CompletionContext.TypePosition:
                AddTypeCompletions(completions, symbolTable);
                break;

            case CompletionContext.MemberAccess:
                AddMemberCompletions(completions, workspace, uri, tokens, line, column);
                break;

            case CompletionContext.FunctionBody:
                AddBodyKeywords(completions);
                AddFunctionCompletions(completions, symbolTable);
                AddTypeCompletions(completions, symbolTable);
                break;

            default: // TopLevel
                AddTopLevelKeywords(completions);
                AddTypeCompletions(completions, symbolTable);
                AddFunctionCompletions(completions, symbolTable);
                break;
        }

        return completions;
    }

    private static CompletionContext DetermineContext(
        IReadOnlyList<Token> tokens, int line, int column)
    {
        // Find the token immediately before the cursor
        Token? prevToken = null;
        foreach (var token in tokens)
        {
            if (token.Kind is TokenKind.Newline or TokenKind.Eof)
                continue;

            if (token.Line > line || (token.Line == line && token.Column >= column))
                break;

            prevToken = token;
        }

        if (prevToken is null)
            return CompletionContext.TopLevel;

        // TODO: Context determination uses only the preceding token, which can be ambiguous
        // (e.g., LBrace could be shape/union/trait body, not just function body). A future
        // improvement should traverse the AST to identify the containing declaration.
        return prevToken.Kind switch
        {
            TokenKind.Colon => CompletionContext.TypePosition,
            TokenKind.Dot => CompletionContext.MemberAccess,
            TokenKind.LBrace or TokenKind.Return or TokenKind.Let or
            TokenKind.If or TokenKind.Else or TokenKind.Emit or
            TokenKind.Reject or TokenKind.EqualEqual or TokenKind.NotEqual
                => CompletionContext.FunctionBody,
            _ => CompletionContext.TopLevel,
        };
    }

    private static void AddTopLevelKeywords(List<CompletionItem> completions)
    {
        foreach (var kw in TopLevelKeywords)
            completions.Add(new CompletionItem(kw, CompletionItemKind.Keyword));
    }

    private static void AddBodyKeywords(List<CompletionItem> completions)
    {
        foreach (var kw in BodyKeywords)
            completions.Add(new CompletionItem(kw, CompletionItemKind.Keyword));
    }

    private static void AddTypeCompletions(List<CompletionItem> completions, SymbolTable? symbolTable)
    {
        // Built-in types
        foreach (var name in BuiltInTypeNames)
            completions.Add(new CompletionItem(name, CompletionItemKind.Type, "built-in"));

        if (symbolTable is null)
            return;

        // User-defined types
        foreach (var entry in symbolTable.AllTypes)
        {
            if (entry.Declaration is not BuiltInMarker)
                completions.Add(new CompletionItem(entry.Name, CompletionItemKind.Type, entry.ModuleName));
        }
    }

    private static void AddFunctionCompletions(List<CompletionItem> completions, SymbolTable? symbolTable)
    {
        if (symbolTable is null)
            return;

        foreach (var entry in symbolTable.AllFunctions)
            completions.Add(new CompletionItem(entry.Name, CompletionItemKind.Function, entry.ModuleName));
    }

    private static void AddMemberCompletions(
        List<CompletionItem> completions,
        TrulicWorkspace workspace,
        string uri,
        IReadOnlyList<Token> tokens,
        int line,
        int column)
    {
        // Find the identifier before the dot to determine the type
        Token? identBeforeDot = null;
        Token? prevPrev = null;
        Token? prev = null;

        foreach (var token in tokens)
        {
            if (token.Kind is TokenKind.Newline or TokenKind.Eof)
                continue;

            if (token.Line > line || (token.Line == line && token.Column >= column))
                break;

            prevPrev = prev;
            prev = token;
        }

        // prev should be the Dot, prevPrev should be the identifier
        if (prev?.Kind == TokenKind.Dot && prevPrev is not null)
            identBeforeDot = prevPrev;

        if (identBeforeDot is null)
            return;

        var symbolTable = workspace.GetSymbolTable(uri);
        if (symbolTable is null)
            return;

        // Try to resolve the identifier's type
        var module = workspace.GetDocumentModule(uri);
        if (module is null)
            return;

        // TODO: Type resolution is not scope-aware — it searches all function parameters
        // globally rather than scoping to the enclosing function, and doesn't resolve local
        // `let` bindings. A future improvement should find the enclosing function at the
        // cursor position and walk its body for let bindings + parameters.
        string? typeName = null;

        foreach (var decl in module.Declarations)
        {
            if (decl is FunctionDecl func)
            {
                // Check parameters
                foreach (var param in func.Params)
                {
                    if (param.Name == identBeforeDot.Value)
                    {
                        typeName = param.Type.Name;
                        break;
                    }
                }
            }
        }

        // Also check if it's a union (for variant access like Status.Draft)
        var typeEntry = symbolTable.ResolveType(identBeforeDot.Value);
        if (typeEntry?.Declaration is UnionDecl union)
        {
            foreach (var variant in union.Variants)
                completions.Add(new CompletionItem(variant.Name, CompletionItemKind.EnumMember));
            return;
        }

        // Resolve shape fields
        if (typeName is not null)
        {
            var shapeEntry = symbolTable.ResolveType(typeName);
            if (shapeEntry?.Declaration is ShapeDecl shape)
            {
                foreach (var field in shape.Fields)
                    completions.Add(new CompletionItem(field.Name, CompletionItemKind.Field));
            }
        }
    }

    private enum CompletionContext
    {
        TopLevel,
        TypePosition,
        FunctionBody,
        MemberAccess,
    }
}
