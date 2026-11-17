using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Formatting;

/// <summary>
/// The public formatter facade: <c>source → canonical source</c>. Lexes and
/// parses the input, builds a <see cref="Doc"/> from the AST (re-attaching the
/// lexer's side-channel comment trivia), and prints it under the given
/// <see cref="FormattingOptions"/>.
///
/// The formatter is fully reflowing — author line breaks are ignored and layout
/// is decided from content and line width. Parse errors bail: no partial
/// formatting, no token-stream fallback (#216, #217).
/// </summary>
public static class Formatter
{
    /// <summary>
    /// Formats <paramref name="source"/>. On success <see cref="FormatResult.Output"/>
    /// holds the canonical text; on a lex/parse failure it is null and
    /// <see cref="FormatResult.Diagnostics"/> explains why.
    /// </summary>
    public static FormatResult Format(string source, FormattingOptions? options = null)
    {
        if (source == null) throw new System.ArgumentNullException(nameof(source));
        options ??= FormattingOptions.Default;

        var lex = Lexer.Tokenize(source);
        if (lex.Diagnostics.Count > 0)
            return new FormatResult(null, lex.Diagnostics);

        var (module, parseDiagnostics) = Syntax.Parsing.Parser.ParseModule(lex.Tokens);
        if (module is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return new FormatResult(null, parseDiagnostics);

        return Render(source, lex, module, parseDiagnostics, options);
    }

    /// <summary>
    /// Formats a module that has already been lexed and parsed, reusing the
    /// supplied <see cref="LexResult"/> (for its comment trivia) and
    /// <see cref="Ast.ModuleDecl"/> rather than repeating the lex+parse. Callers
    /// pass a successfully parsed, error-free module; <paramref name="source"/>
    /// is still needed to preserve its original line ending.
    /// </summary>
    public static FormatResult FormatParsed(string source, LexResult lex, Ast.ModuleDecl module, FormattingOptions? options = null)
    {
        if (source == null) throw new System.ArgumentNullException(nameof(source));
        if (lex == null) throw new System.ArgumentNullException(nameof(lex));
        if (module == null) throw new System.ArgumentNullException(nameof(module));
        options ??= FormattingOptions.Default;
        return Render(source, lex, module, System.Array.Empty<Diagnostic>(), options);
    }

    private static FormatResult Render(
        string source, LexResult lex, Ast.ModuleDecl module,
        IReadOnlyList<Diagnostic> parseDiagnostics, FormattingOptions options)
    {
        var cursor = new TriviaCursor(lex.Trivia, lex.Tokens);
        var doc = new DocBuilder(cursor).BuildModule(module);
        var printed = DocPrinter.Print(doc, options);

        // Collapse to LF with exactly one trailing newline at EOF, then restore
        // the source's own line ending (#216 mandates the trailing newline but
        // not LF; rewriting CRLF→LF would be a churn beyond formatting). Files
        // with no newline at all default to LF.
        var newline = DetectNewline(source);
        var body = printed.Replace("\r\n", "\n").TrimEnd('\n');
        var output = (newline == "\n" ? body : body.Replace("\n", newline)) + newline;

        // A formatter must never silently drop a comment (#216). If the
        // re-lexed output is missing any comment the input carried, refuse
        // rather than ship lossy output.
        var dropped = DroppedComments(lex, output);
        if (dropped is not null)
            return new FormatResult(null, new[] { dropped });

        return new FormatResult(output, parseDiagnostics);
    }

    /// <summary>
    /// Convenience wrapper returning just the formatted text, throwing on a
    /// parse failure. Used by callers that have already validated the source.
    /// </summary>
    public static string FormatOrThrow(string source, FormattingOptions? options = null)
    {
        if (source == null) throw new System.ArgumentNullException(nameof(source));
        var result = Format(source, options);
        if (result.Output is null)
        {
            var first = result.Diagnostics.Count > 0 ? result.Diagnostics[0].Message : "unknown error";
            throw new System.InvalidOperationException($"Cannot format source: {first}");
        }
        return result.Output;
    }

    /// <summary>
    /// Renders a single expression node to canonical one-line source text
    /// (e.g. <c>order.Items.Length &lt; 10</c>), independent of any surrounding
    /// document. Used to surface and apply the <c>if</c>-reject → <c>check</c>
    /// rewrite (#209): the analyzer embeds the result in its diagnostic and the
    /// rewriter inlines it into the new <c>check</c> clause. The expression
    /// grammar has no newline tolerance, so the output is always a single line.
    /// </summary>
    public static string FormatExpression(Ast.AstNode expr, FormattingOptions? options = null)
    {
        if (expr == null) throw new System.ArgumentNullException(nameof(expr));
        options ??= FormattingOptions.Default;
        var cursor = new TriviaCursor(System.Array.Empty<TriviaToken>(), System.Array.Empty<Token>());
        var doc = new DocBuilder(cursor).BuildExpr(expr);
        return DocPrinter.Print(doc, options).Replace("\r\n", "\n").TrimEnd('\n');
    }

    /// <summary>A table row's or a match arm's pattern as canonical source
    /// (<c>&gt;= 100.00</c>), at the default options.</summary>
    internal static string FormatPattern(Ast.AstNode pattern) => FormatDefault(builder => builder.BuildPatternDoc(pattern));

    /// <summary>A block as canonical source, braces included, at the default options.</summary>
    internal static string FormatBlock(Ast.Block block) => FormatDefault(builder => builder.BuildBlockDoc(block));

    /// <summary>A match arm's whole body as canonical source: its block, or
    /// its expression or statement without a semicolon. <see cref="FormatMatchArm"/>
    /// abbreviates a block; this does not.</summary>
    internal static string FormatArmBody(Ast.AstNode body) => FormatDefault(builder => builder.BuildArmBodyDoc(body));

    private static string FormatDefault(System.Func<DocBuilder, Doc> build)
    {
        var cursor = new TriviaCursor(System.Array.Empty<TriviaToken>(), System.Array.Empty<Token>());
        return DocPrinter.Print(build(new DocBuilder(cursor)), FormattingOptions.Default).Replace("\r\n", "\n").TrimEnd('\n');
    }

    /// <summary>A match arm as one line of canonical source
    /// (<c>&gt;= 0 =&gt; "small"</c>); a block body reads <c>{ … }</c>.</summary>
    public static string FormatMatchArm(Ast.MatchArm arm) => FormatLine(builder => builder.BuildArmLine(arm));

    /// <summary>A table row as one line of canonical source.</summary>
    public static string FormatTableRow(Ast.TableRow row) => FormatLine(builder => builder.BuildTableRow(row));

    /// <summary>A verify row as one line of canonical source
    /// (<c>(3) == 30</c>); a transition's row with <paramref name="function"/>
    /// false.</summary>
    public static string FormatVerifyRow(Ast.VerifyAssertion row, bool function = true) =>
        FormatLine(builder => builder.BuildRowLine(row, function));

    private static string FormatLine(System.Func<DocBuilder, Doc> build)
    {
        var cursor = new TriviaCursor(System.Array.Empty<TriviaToken>(), System.Array.Empty<Token>());
        var doc = build(new DocBuilder(cursor));
        var options = FormattingOptions.Default with { LineWidth = int.MaxValue / 2 };
        return DocPrinter.Print(doc, options).Replace("\r\n", "\n").TrimEnd('\n');
    }

    /// <summary>
    /// The line ending to emit: the source's first line terminator (<c>\r\n</c>
    /// or <c>\n</c>), defaulting to <c>\n</c> for a file with no newline.
    /// </summary>
    internal static string DetectNewline(string source)
    {
        var i = source.IndexOf('\n');
        if (i < 0)
            return "\n";
        return i > 0 && source[i - 1] == '\r' ? "\r\n" : "\n";
    }

    private static Diagnostic? DroppedComments(LexResult input, string output)
    {
        var before = CommentMultiset(input.Trivia);
        if (before.Count == 0)
            return null;

        var outLex = Lexer.Tokenize(output);
        var after = CommentMultiset(outLex.Trivia);

        foreach (var pair in before)
        {
            after.TryGetValue(pair.Key, out var got);
            if (got < pair.Value)
            {
                return new Diagnostic(
                    DiagnosticCodes.FormatterWouldDropComment,
                    $"Formatter would drop a comment ('{pair.Key.Trim()}'); refusing to write lossy output.",
                    DiagnosticSeverity.Error,
                    new Ast.SourceLocation(1, 1));
            }
        }

        return null;
    }

    private static Dictionary<string, int> CommentMultiset(IReadOnlyList<TriviaToken> trivia)
    {
        var map = new Dictionary<string, int>();
        foreach (var t in trivia)
        {
            if (t.Kind == TriviaKind.BlankLine)
                continue;
            var key = t.Value.Trim();
            map.TryGetValue(key, out var n);
            map[key] = n + 1;
        }
        return map;
    }
}

/// <summary>The outcome of a <see cref="Formatter.Format(string, FormattingOptions?)"/> call.</summary>
public sealed record FormatResult(string? Output, IReadOnlyList<Diagnostic> Diagnostics)
{
    /// <summary>True when formatting produced canonical output.</summary>
    public bool Success => Output is not null;
}
