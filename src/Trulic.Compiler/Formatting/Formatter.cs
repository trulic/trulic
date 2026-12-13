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
        return Format(SyntaxTree.Parse(source), options);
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
        // The printer writes the file's line break for each line break of the layout, and each comment as it
        // is in the source: no text of the output is changed after it is printed.
        var newline = DetectNewline(tree.Text);
        var printed = DocPrinter.Print(builder.BuildModule(), options, newline);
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

        var output = printed.TrimEnd('\r', '\n') + newline;
        return new FormatResult(output, tree.Diagnostics);
    }

    /// <summary>The canonical text of the verify block <paramref name="block"/> of <paramref name="tree"/>, from
    /// its <c>verify</c> keyword on, as it stands one level in; its first line has no indent. A doc comment
    /// above the block is not part of the text. Null when the tree has an error or when the text would not
    /// hold each comment between the keyword and the last token of the block. Each line break of the layout
    /// is <paramref name="newline"/>.</summary>
    internal static string? FormatVerifyBlock(SyntaxTree tree, SyntaxNode block, FormattingOptions? options = null, string newline = "\n")
    {
        if (tree == null) throw new System.ArgumentNullException(nameof(tree));
        if (block == null) throw new System.ArgumentNullException(nameof(block));
        if (block.Kind != SyntaxKind.VerifyBlock || tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return null;
        var builder = new TreeDocBuilder(tree);
        var printed = DocPrinter.Print(builder.BuildVerifyBlockAlone(block), options ?? FormattingOptions.Default, newline);
        return builder.MissingComments(TreeDocBuilder.VerifyBlockSpan(block)).Any() ? null : printed.TrimEnd('\r', '\n');
    }

    private static string CommentBody(string comment) =>
        comment.StartsWith("/*", System.StringComparison.Ordinal)
            ? comment.Substring(2, System.Math.Max(0, comment.Length - (comment.EndsWith("*/", System.StringComparison.Ordinal) ? 4 : 2)))
            : comment.Substring(2);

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

    /// <summary>The canonical layout of the expression <paramref name="text"/>, from column 0, by the rules
    /// that lay out a module. Text that does not parse as one expression comes back as it is.</summary>
    public static string FormatExpression(string text, FormattingOptions? options = null) =>
        FormatFragment(FragmentKind.Expression, text, options);

    /// <summary>The canonical layout of the match or table pattern <paramref name="text"/>.</summary>
    internal static string FormatPattern(string text) => FormatFragment(FragmentKind.Pattern, text);

    /// <summary>The canonical layout of the block <paramref name="text"/>, braces included.</summary>
    internal static string FormatBlock(string text) => FormatFragment(FragmentKind.Block, text);

    /// <summary>The canonical layout of the match arm body <paramref name="text"/>: a block, or a statement
    /// without its semicolon.</summary>
    internal static string FormatArmBody(string text) => FormatFragment(FragmentKind.ArmBody, text);

    /// <summary>The match arm <paramref name="text"/> on one line, with a block body shown as
    /// <c>{ … }</c>.</summary>
    public static string FormatMatchArm(string text) => FormatFragment(FragmentKind.MatchArm, text, OneLine);

    /// <summary>The table row <paramref name="text"/> on one line.</summary>
    public static string FormatTableRow(string text) => FormatFragment(FragmentKind.TableRow, text, OneLine);

    /// <summary>The verify row <paramref name="text"/> on one line: a row of a function's verify block, or
    /// with <paramref name="function"/> false a row of a <c>transitions</c> block's.</summary>
    public static string FormatVerifyRow(string text, bool function = true) =>
        FormatFragment(function ? FragmentKind.FunctionVerifyRow : FragmentKind.TransitionVerifyRow, text, OneLine);

    private static readonly FormattingOptions OneLine = FormattingOptions.Default with { LineWidth = int.MaxValue / 2 };

    /// <summary>The canonical layout of the fragment <paramref name="text"/>. The parser reads the text in a
    /// small module that holds it where a fragment of <paramref name="kind"/> is written, and
    /// <see cref="TreeDocBuilder"/> lays out its node alone. Text that the parser does not read as one such
    /// node, or that holds a comment the layout would drop, comes back as it is.</summary>
    internal static string FormatFragment(FragmentKind kind, string text, FormattingOptions? options = null)
    {
        if (text == null) throw new System.ArgumentNullException(nameof(text));
        var tree = SyntaxTree.Parse(TreeDocBuilder.FragmentHost(kind, text));
        if (tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            || TreeDocBuilder.FragmentNode(tree, kind) is not { } node
            || node.Span.Length != text.Trim().Length)
            return text;
        var builder = new TreeDocBuilder(tree);
        var printed = DocPrinter.Print(builder.BuildFragment(node, kind), options ?? FormattingOptions.Default).TrimEnd('\n');
        return builder.MissingComments(node.Span).Any() ? text : printed;
    }

    public static string FormatExpression(Ast.AstNode expr, FormattingOptions? options = null)
    {
        if (expr == null) throw new System.ArgumentNullException(nameof(expr));
        options ??= FormattingOptions.Default;
        var doc = new AstFragmentDocBuilder().BuildExpr(expr);
        return DocPrinter.Print(doc, options).TrimEnd('\n');
    }

    internal static string FormatPattern(Ast.AstNode pattern) => FormatDefault(builder => builder.BuildPatternDoc(pattern));

    internal static string FormatBlock(Ast.Block block) => FormatDefault(builder => builder.BuildBlockDoc(block));

    internal static string FormatArmBody(Ast.AstNode body) => FormatDefault(builder => builder.BuildArmBodyDoc(body));

    private static string FormatDefault(System.Func<AstFragmentDocBuilder, Doc> build) =>
        DocPrinter.Print(build(new AstFragmentDocBuilder()), FormattingOptions.Default).TrimEnd('\n');

    public static string FormatMatchArm(Ast.MatchArm arm) => FormatLine(builder => builder.BuildArmLine(arm));

    public static string FormatTableRow(Ast.TableRow row) => FormatLine(builder => builder.BuildTableRow(row));

    public static string FormatVerifyRow(Ast.VerifyAssertion row, bool function = true) =>
        FormatLine(builder => builder.BuildRowLine(row, function));

    private static string FormatLine(System.Func<AstFragmentDocBuilder, Doc> build)
    {
        var doc = build(new AstFragmentDocBuilder());
        var options = FormattingOptions.Default with { LineWidth = int.MaxValue / 2 };
        return DocPrinter.Print(doc, options).TrimEnd('\n');
    }

    internal static string DetectNewline(string source)
    {
        var i = source.IndexOf('\n');
        if (i < 0)
            return "\n";
        return i > 0 && source[i - 1] == '\r' ? "\r\n" : "\n";
    }
}

public sealed record FormatResult(string? Output, IReadOnlyList<Diagnostic> Diagnostics)
{
    public bool Success => Output is not null;
}
