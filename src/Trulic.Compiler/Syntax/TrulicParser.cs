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
        var tokens = Lexer.Tokenize(source);
        return TokenParser.Parse(Parsers.ModuleParser.Module, tokens);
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

        try
        {
            var module = Parse(source);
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
