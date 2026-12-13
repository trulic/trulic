using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Formatting;

public static class Formatter
{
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

    /// <summary>The canonical text of <paramref name="tree"/>'s module, built from the tree alone; null
    /// output, with the tree's diagnostics, when the source has an error.</summary>
    public static FormatResult Format(SyntaxTree tree, FormattingOptions? options = null)
    {
        if (tree == null) throw new System.ArgumentNullException(nameof(tree));
        options ??= FormattingOptions.Default;
        if (tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return new FormatResult(null, tree.Diagnostics);

        var builder = new TreeDocBuilder(tree);
        var printed = DocPrinter.Print(builder.BuildModule(), options);
        if (builder.MissingComments().FirstOrDefault() is { } missing)
        {
            return new FormatResult(null, new[]
            {
                new Diagnostic(
                    DiagnosticCodes.FormatterWouldDropComment,
                    $"Formatter would drop a comment ('{CommentBody(missing.Text).Trim()}'); refusing to write lossy output.",
                    DiagnosticSeverity.Error,
                    tree.GetLocation(missing.Position)),
            });
        }

        var newline = DetectNewline(tree.Text);
        var body = printed.Replace("\r\n", "\n").TrimEnd('\n');
        var output = (newline == "\n" ? body : body.Replace("\n", newline)) + newline;
        return new FormatResult(output, tree.Diagnostics);
    }

    private static string CommentBody(string comment) =>
        comment.StartsWith("/*", System.StringComparison.Ordinal)
            ? comment.Substring(2, System.Math.Max(0, comment.Length - (comment.EndsWith("*/", System.StringComparison.Ordinal) ? 4 : 2)))
            : comment.Substring(2);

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

        var newline = DetectNewline(source);
        var body = printed.Replace("\r\n", "\n").TrimEnd('\n');
        var output = (newline == "\n" ? body : body.Replace("\n", newline)) + newline;

        var dropped = DroppedComments(lex, output);
        if (dropped is not null)
            return new FormatResult(null, new[] { dropped });

        return new FormatResult(output, parseDiagnostics);
    }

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

    public static string FormatExpression(Ast.AstNode expr, FormattingOptions? options = null)
    {
        if (expr == null) throw new System.ArgumentNullException(nameof(expr));
        options ??= FormattingOptions.Default;
        var cursor = new TriviaCursor(System.Array.Empty<TriviaToken>(), System.Array.Empty<Token>());
        var doc = new DocBuilder(cursor).BuildExpr(expr);
        return DocPrinter.Print(doc, options).Replace("\r\n", "\n").TrimEnd('\n');
    }

    internal static string FormatPattern(Ast.AstNode pattern) => FormatDefault(builder => builder.BuildPatternDoc(pattern));

    internal static string FormatBlock(Ast.Block block) => FormatDefault(builder => builder.BuildBlockDoc(block));

    internal static string FormatArmBody(Ast.AstNode body) => FormatDefault(builder => builder.BuildArmBodyDoc(body));

    private static string FormatDefault(System.Func<DocBuilder, Doc> build)
    {
        var cursor = new TriviaCursor(System.Array.Empty<TriviaToken>(), System.Array.Empty<Token>());
        return DocPrinter.Print(build(new DocBuilder(cursor)), FormattingOptions.Default).Replace("\r\n", "\n").TrimEnd('\n');
    }

    public static string FormatMatchArm(Ast.MatchArm arm) => FormatLine(builder => builder.BuildArmLine(arm));

    public static string FormatTableRow(Ast.TableRow row) => FormatLine(builder => builder.BuildTableRow(row));

    public static string FormatVerifyRow(Ast.VerifyAssertion row, bool function = true) =>
        FormatLine(builder => builder.BuildRowLine(row, function));

    private static string FormatLine(System.Func<DocBuilder, Doc> build)
    {
        var cursor = new TriviaCursor(System.Array.Empty<TriviaToken>(), System.Array.Empty<Token>());
        var doc = build(new DocBuilder(cursor));
        var options = FormattingOptions.Default with { LineWidth = int.MaxValue / 2 };
        return DocPrinter.Print(doc, options).Replace("\r\n", "\n").TrimEnd('\n');
    }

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

public sealed record FormatResult(string? Output, IReadOnlyList<Diagnostic> Diagnostics)
{
    public bool Success => Output is not null;
}
