using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Syntax;

/// <summary>
/// Top-level parser facade. Tokenizes and parses a Trulic source file into a
/// ModuleDecl using the hand-written recursive-descent parser (#263).
/// </summary>
public static class TrulicParser
{
    /// <summary>
    /// Parses a complete Trulic source file and returns the module declaration.
    /// Throws <see cref="ParseException"/> on failure.
    /// </summary>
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

    /// <summary>
    /// Parses a complete Trulic source file using the alternate entry point name.
    /// Throws <see cref="ParseException"/> on failure.
    /// </summary>
    public static ModuleDecl ParseModule(string source) => Parse(source);

    /// <summary>
    /// Tries to parse a Trulic source file. Returns the module and any diagnostics.
    /// The module is null when any error diagnostic was produced; with error
    /// recovery a single parse can report several independent errors.
    /// </summary>
    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics) TryParse(string source)
    {
        var (module, diagnostics, _) = TryParseWithLex(source);
        return (module, diagnostics);
    }

    /// <summary>
    /// Like <see cref="TryParse"/> but also returns the <see cref="LexResult"/>,
    /// so a caller that also needs the token stream or comment trivia (e.g. the
    /// formatter via <see cref="Formatting.Formatter.FormatParsed"/>) can reuse a
    /// single lex+parse instead of repeating it.
    /// </summary>
    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics, LexResult Lex) TryParseWithLex(string source)
    {
        var lexResult = Lexer.Tokenize(source);
        if (lexResult.Diagnostics.Count > 0)
            return (null, lexResult.Diagnostics, lexResult);

        var (module, diagnostics) = Parsing.Parser.ParseModule(lexResult.Tokens);

        var hasErrors = false;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Severity == DiagnosticSeverity.Error)
            {
                hasErrors = true;
                break;
            }
        }

        return (hasErrors ? null : module, diagnostics, lexResult);
    }

    // -------------------------------------------------------------------------
    // Single-construct entry points (tests, tooling)
    // -------------------------------------------------------------------------

    /// <summary>Parses a single expression. Throws <see cref="ParseException"/> on failure.</summary>
    public static AstNode ParseExpression(string source) =>
        Parsing.Parser.ParseExpression(Tokenize(source));

    /// <summary>Parses a single statement. Throws <see cref="ParseException"/> on failure.</summary>
    public static AstNode ParseStatement(string source) =>
        Parsing.Parser.ParseStatement(Tokenize(source));

    /// <summary>
    /// Parses a single pattern expression (leading-operator comparison patterns
    /// such as <c>&gt;= 5</c> are accepted). Throws <see cref="ParseException"/> on failure.
    /// </summary>
    public static AstNode ParsePattern(string source) =>
        Parsing.Parser.ParsePattern(Tokenize(source));

    /// <summary>Parses a braced statement block. Throws <see cref="ParseException"/> on failure.</summary>
    public static Block ParseBlock(string source) =>
        Parsing.Parser.ParseBlock(Tokenize(source));

    /// <summary>Parses a type reference. Throws <see cref="ParseException"/> on failure.</summary>
    public static TypeRef ParseTypeRef(string source) =>
        Parsing.Parser.ParseTypeRef(Tokenize(source));

    /// <summary>Parses a dotted qualified name. Throws <see cref="ParseException"/> on failure.</summary>
    public static IReadOnlyList<string> ParseQualifiedName(string source) =>
        Parsing.Parser.ParseQualifiedName(Tokenize(source));

    /// <summary>Parses a field declaration (<c>Name: Type</c>). Throws <see cref="ParseException"/> on failure.</summary>
    public static FieldDecl ParseFieldDecl(string source) =>
        Parsing.Parser.ParseFieldDecl(Tokenize(source));

    /// <summary>Parses a function parameter (<c>name: Type</c>). Throws <see cref="ParseException"/> on failure.</summary>
    public static ParamDecl ParseParamDecl(string source) =>
        Parsing.Parser.ParseParamDecl(Tokenize(source));

    /// <summary>Parses a parenthesized parameter list. Throws <see cref="ParseException"/> on failure.</summary>
    public static IReadOnlyList<ParamDecl> ParseParamList(string source) =>
        Parsing.Parser.ParseParamList(Tokenize(source));

    /// <summary>Parses a field assignment (<c>Name: expr</c>). Throws <see cref="ParseException"/> on failure.</summary>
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
