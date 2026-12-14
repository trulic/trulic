using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax;

public static class TrulicParser
{
    public static ModuleDecl Parse(string source)
    {
        var (module, diagnostics) = TryParse(source);
        if (module is not null)
            return module;

        var error = diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error is not null)
            throw new ParseException(error.Message, error.Location.Line, error.Location.Column);

        throw new ParseException("Parse error.");
    }

    public static ModuleDecl ParseModule(string source) => Parse(source);

    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics) TryParse(string source)
    {
        var (module, diagnostics, _) = TryParseWithLex(source);
        return (module, diagnostics);
    }

    /// <summary>The module of <paramref name="source"/>, as <see cref="TryParse"/>, without the rules the parser
    /// applies to how code is written (such as a rounded division by 1): only a lexer or grammar error fails it. The
    /// text of a mutation variant parses this way, since no author wrote it.</summary>
    internal static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics) TryParseByGrammar(string source)
    {
        var lexResult = Lexer.Tokenize(source);
        if (lexResult.Diagnostics.Count > 0)
            return (null, lexResult.Diagnostics);
        var (module, diagnostics, green) = Parsing.Parser.ParseModuleByGrammarWithTree(lexResult.Tokens, source);
        var parsed = HasErrors(diagnostics) ? null : module;
        if (parsed is not null)
            parsed.SyntaxTree = new SyntaxTree(source, green, diagnostics) { Module = parsed };
        return (parsed, diagnostics);
    }

    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics, LexResult Lex) TryParseWithLex(string source)
    {
        var lexResult = Lexer.Tokenize(source);
        if (lexResult.Diagnostics.Count > 0)
            return (null, lexResult.Diagnostics, lexResult);

        var (module, diagnostics, green) = Parsing.Parser.ParseModuleWithTree(lexResult.Tokens, source);
        var parsed = HasErrors(diagnostics) ? null : module;
        if (parsed is not null)
            parsed.SyntaxTree = new SyntaxTree(source, green, diagnostics) { Module = parsed };

        return (parsed, diagnostics, lexResult);
    }

    /// <summary>The lossless tree of <paramref name="source"/>, which exists for every input. The tokens
    /// that recovery skips after a parse error go into an <see cref="SyntaxKind.Error"/> node. A recovery
    /// that skips no token leaves no node. Its parse diagnostic is in <see cref="SyntaxTree.Diagnostics"/>
    /// only when the source has no lexer error, because lexer errors replace parse diagnostics.</summary>
    public static SyntaxTree ParseSyntaxTree(string source) => ParseWithTree(source, keepModule: false).Tree;

    /// <summary>The module of <paramref name="source"/>, as <see cref="TryParse"/>, and the lossless tree of
    /// the same parse. The tree keeps the module for <see cref="SyntaxTree.AstMap"/>.</summary>
    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics, SyntaxTree Tree) TryParseWithTree(string source) =>
        ParseWithTree(source, keepModule: true);

    private static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics, SyntaxTree Tree) ParseWithTree(
        string source, bool keepModule)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        var lexResult = Lexer.Tokenize(source);
        var (module, diagnostics, green) = Parsing.Parser.ParseModuleWithTree(lexResult.Tokens, source);
        if (lexResult.Diagnostics.Count > 0)
            return (null, lexResult.Diagnostics, new SyntaxTree(source, green, lexResult.Diagnostics));

        var parsed = HasErrors(diagnostics) ? null : module;
        var tree = new SyntaxTree(source, green, diagnostics) { Module = keepModule ? parsed : null };
        if (keepModule && parsed is not null)
            parsed.SyntaxTree = tree;
        return (parsed, diagnostics, tree);
    }

    private static bool HasErrors(IReadOnlyList<Diagnostic> diagnostics)
    {
        for (var i = 0; i < diagnostics.Count; i++)
        {
            if (diagnostics[i].Severity == DiagnosticSeverity.Error)
                return true;
        }
        return false;
    }

    public static AstNode ParseExpression(string source) =>
        Parsing.Parser.ParseExpression(Tokenize(source));

    public static AstNode ParseStatement(string source) =>
        Parsing.Parser.ParseStatement(Tokenize(source));

    public static AstNode ParsePattern(string source) =>
        Parsing.Parser.ParsePattern(Tokenize(source));

    public static Block ParseBlock(string source) =>
        Parsing.Parser.ParseBlock(Tokenize(source));

    public static TypeRef ParseTypeRef(string source) =>
        Parsing.Parser.ParseTypeRef(Tokenize(source));

    public static IReadOnlyList<string> ParseQualifiedName(string source) =>
        Parsing.Parser.ParseQualifiedName(Tokenize(source));

    public static FieldDecl ParseFieldDecl(string source) =>
        Parsing.Parser.ParseFieldDecl(Tokenize(source));

    public static ParamDecl ParseParamDecl(string source) =>
        Parsing.Parser.ParseParamDecl(Tokenize(source));

    public static IReadOnlyList<ParamDecl> ParseParamList(string source) =>
        Parsing.Parser.ParseParamList(Tokenize(source));

    public static FieldAssignment ParseFieldAssignment(string source) =>
        Parsing.Parser.ParseFieldAssignment(Tokenize(source));

    private static IReadOnlyList<Token> Tokenize(string source)
    {
        var lexResult = Lexer.Tokenize(source);
        if (lexResult.Diagnostics.Count > 0)
        {
            var d = lexResult.Diagnostics[0];
            throw new ParseException(d.Message, d.Location.Line, d.Location.Column);
        }
        return lexResult.Tokens;
    }
}
