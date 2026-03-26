using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Syntax;

/// <summary>
/// Top-level parser facade. Tokenizes and parses a Trulic source file into a ModuleDecl.
/// </summary>
public static class TrulicParser
{
    /// <summary>
    /// Parses a complete Trulic source file and returns the module declaration.
    /// Throws <see cref="ParseException"/> on failure.
    /// </summary>
    public static ModuleDecl Parse(string source)
    {
        var result = Lexer.Tokenize(source);

        if (result.Diagnostics.Count > 0)
        {
            var d = result.Diagnostics[0];
            throw new ParseException(d.Message, d.Location.Line, d.Location.Column);
        }

        return TokenParser.Parse(Parsers.ModuleParser.Module, result.Tokens);
    }

    /// <summary>
    /// Parses a complete Trulic source file using the alternate entry point name.
    /// Throws <see cref="ParseException"/> on failure.
    /// </summary>
    public static ModuleDecl ParseModule(string source) => Parse(source);

    /// <summary>
    /// Tries to parse a Trulic source file. Returns the module and any diagnostics.
    /// </summary>
    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics) TryParse(string source)
    {
        var diagnostics = new List<Diagnostic>();
        var lexResult = Lexer.Tokenize(source);
        diagnostics.AddRange(lexResult.Diagnostics);

        if (lexResult.Diagnostics.Count > 0)
            return (null, diagnostics);

        try
        {
            var module = TokenParser.Parse(Parsers.ModuleParser.Module, lexResult.Tokens);
            return (module, diagnostics);
        }
        catch (ParseException ex)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnexpectedToken,
                ex.Message,
                DiagnosticSeverity.Error,
                new SourceLocation(ex.Line, ex.Column)));
            return (null, diagnostics);
        }
    }
}
