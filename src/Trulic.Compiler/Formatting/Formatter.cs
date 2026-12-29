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
    public static FormatResult Format(SyntaxTree tree, FormattingOptions? options = null) =>
        Format(tree, options, checkStable: true);

    /// <summary>As <see cref="Format(SyntaxTree, FormattingOptions?)"/>; with <paramref name="checkStable"/>, the
    /// output also has to come back unchanged when it is formatted again.</summary>
    private static FormatResult Format(SyntaxTree tree, FormattingOptions? options, bool checkStable)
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
        var missing = builder.MissingComments().ToList();
        if (missing.Count > 0)
        {
            return new FormatResult(null, new[]
            {
                new Diagnostic(
                    DiagnosticCodes.FormatterWouldDropComment,
                    $"Formatter would drop a comment ('{CommentBody(missing[0].Text).Trim()}'); refusing to write lossy output.",
                    DiagnosticSeverity.Error,
                    tree.GetLocation(missing[0].Position)),
            });
        }

        var output = printed.TrimEnd('\r', '\n') + newline;
        // Identical text guarantees the parsed tree, comment order, and a second format pass are unchanged (ADR-0059).
        if (string.Equals(output, tree.Text, System.StringComparison.Ordinal))
            return new FormatResult(output, tree.Diagnostics);
        var outputTree = SyntaxTree.Parse(output);
        if (FirstMovedComment(tree, builder, outputTree) is { } moved)
            return Moved(tree, moved, "out of its order or into another comment");
        if (checkStable && Format(outputTree, options, checkStable: false).Output is var again && again != output)
            return Moved(tree, FirstCommentOnFirstChangedLine(tree, builder, output, again), "again when the output is formatted");
        return new FormatResult(output, tree.Diagnostics);
    }

    private static FormatResult Moved(SyntaxTree tree, SyntaxTrivia? comment, string how) =>
        new(null, new[]
        {
            new Diagnostic(
                DiagnosticCodes.FormatterWouldDropComment,
                comment is null
                    ? $"Formatter would move a comment {how}; refusing to write lossy output."
                    : $"Formatter would move a comment ('{CommentBody(comment.Text).Trim()}') {how}; refusing to write lossy output.",
                DiagnosticSeverity.Error,
                tree.GetLocation(comment?.Position ?? 0)),
        });

    /// <summary>The comment of <paramref name="tree"/> that <paramref name="output"/> writes first on the first line
    /// where <paramref name="again"/> differs from it, or after it; null when no comment is there.</summary>
    private static SyntaxTrivia? FirstCommentOnFirstChangedLine(SyntaxTree tree, TreeDocBuilder builder, string output, string? again)
    {
        var outputLines = output.Split('\n');
        var againLines = (again ?? "").Split('\n');
        var changed = 0;
        while (changed < outputLines.Length && changed < againLines.Length && outputLines[changed] == againLines[changed])
            changed++;
        var before = Comments(SyntaxTree.Parse(string.Join("\n", outputLines.Take(changed)))).Count();
        return builder.CommentsInOutputOrder(Comments(tree)).Skip(before).FirstOrDefault();
    }

    /// <summary>The first comment of <paramref name="tree"/> that <paramref name="output"/> does not hold as the same
    /// comment at the same place in the order the builder writes them, or the last comment when the output holds
    /// more comments; null when the output holds each comment once.</summary>
    private static SyntaxTrivia? FirstMovedComment(SyntaxTree tree, TreeDocBuilder builder, SyntaxTree output)
    {
        var written = builder.CommentsInOutputOrder(Comments(tree)).ToList();
        var printed = Comments(output).Select(comment => WithoutTrailingSpaces(comment.Text)).ToList();
        for (var i = 0; i < written.Count; i++)
        {
            if (i >= printed.Count || printed[i] != WithoutTrailingSpaces(written[i].Text))
                return written[i];
        }
        return printed.Count > written.Count ? written.LastOrDefault() : null;
    }

    // The printer drops the spaces at the end of each line, also in a comment.
    private static string WithoutTrailingSpaces(string comment) =>
        string.Join("\n", comment.Split('\n').Select(line => line.TrimEnd(' ', '\t', '\r')));

    private static IEnumerable<SyntaxTrivia> Comments(SyntaxTree tree) =>
        tree.Root.DescendantTokens()
            .SelectMany(token => token.LeadingTrivia.Concat(token.TrailingTrivia))
            .Where(piece => piece.IsComment);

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
            : comment.TrimStart('/');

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

    /// <summary>The canonical layout of the match arm body <paramref name="text"/>: a block, or a
    /// statement.</summary>
    internal static string FormatArmBody(string text) => FormatFragment(FragmentKind.ArmBody, text);

    /// <summary>The match arm <paramref name="text"/> on one line, with a block body shown as
    /// <c>{ … }</c>.</summary>
    public static string FormatMatchArm(string text) => FormatFragment(FragmentKind.MatchArm, text, OneLine);

    /// <summary>The table row <paramref name="text"/> on one line.</summary>
    public static string FormatTableRow(string text) => FormatFragment(FragmentKind.TableRow, text, OneLine);

    /// <summary>The verify row <paramref name="text"/> of a verify block of <paramref name="owner"/>, on one
    /// line.</summary>
    public static string FormatVerifyRow(string text, VerifyRowOwner owner = VerifyRowOwner.Function) =>
        FormatFragment(owner switch
        {
            VerifyRowOwner.TypeAlias => FragmentKind.TypeAliasVerifyRow,
            VerifyRowOwner.Transitions => FragmentKind.TransitionVerifyRow,
            _ => FragmentKind.FunctionVerifyRow,
        }, text, OneLine);

    private static readonly FormattingOptions OneLine = FormattingOptions.Default with { LineWidth = int.MaxValue / 2 };

    /// <summary>The canonical layout of <paramref name="node"/> as a fragment of <paramref name="kind"/>,
    /// built directly from its lossless tree without re-parsing. Nodes in <paramref name="redacted"/> render
    /// as the redaction placeholder.</summary>
    internal static string FormatNode(
        SyntaxNode node, FragmentKind kind, FormattingOptions? options = null, ISet<SyntaxNode>? redacted = null,
        bool includeDecisions = true)
    {
        var builder = new TreeDocBuilder(node.Tree, node, redacted);
        return DocPrinter.Print(builder.BuildFragment(node, kind, includeDecisions), options ?? FormattingOptions.Default).TrimEnd('\n');
    }

    internal static string FormatQuote(
        SyntaxNode node, FragmentKind kind, FormattingOptions? options = null, ISet<SyntaxNode>? redacted = null) =>
        FormatNode(node, kind, options, redacted, includeDecisions: false);

    /// <summary>The canonical layout of the expression node <paramref name="node"/>.</summary>
    internal static string FormatExpressionNode(
        SyntaxNode node, FormattingOptions? options = null, ISet<SyntaxNode>? redacted = null) =>
        FormatQuote(node, FragmentKind.Expression, options, redacted);

    /// <summary>The canonical layout of the match or table pattern node <paramref name="node"/>.</summary>
    internal static string FormatPatternNode(SyntaxNode node, ISet<SyntaxNode>? redacted = null) =>
        FormatQuote(node, FragmentKind.Pattern, redacted: redacted);

    /// <summary>The canonical layout of the block node <paramref name="node"/>.</summary>
    internal static string FormatBlockNode(SyntaxNode node, ISet<SyntaxNode>? redacted = null) =>
        FormatQuote(node, FragmentKind.Block, redacted: redacted);

    /// <summary>The canonical layout of the match arm node <paramref name="node"/> on one line.</summary>
    internal static string FormatMatchArmNode(SyntaxNode node, ISet<SyntaxNode>? redacted = null) =>
        FormatQuote(node, FragmentKind.MatchArm, OneLine, redacted);

    /// <summary>The canonical layout of the table row node <paramref name="node"/> on one line.</summary>
    internal static string FormatTableRowNode(SyntaxNode node, ISet<SyntaxNode>? redacted = null) =>
        FormatQuote(node, FragmentKind.TableRow, OneLine, redacted);

    /// <summary>The canonical layout of the verify row node <paramref name="node"/> on one line.</summary>
    internal static string FormatVerifyRowNode(
        SyntaxNode node, VerifyRowOwner owner = VerifyRowOwner.Function, ISet<SyntaxNode>? redacted = null) =>
        FormatQuote(node, owner switch
        {
            VerifyRowOwner.TypeAlias => FragmentKind.TypeAliasVerifyRow,
            VerifyRowOwner.Transitions => FragmentKind.TransitionVerifyRow,
            _ => FragmentKind.FunctionVerifyRow,
        }, OneLine, redacted);

    /// <summary>The canonical layout of the fragment <paramref name="text"/>, or the text as it is when
    /// <see cref="TryFormatFragment"/> has none.</summary>
    internal static string FormatFragment(FragmentKind kind, string text, FormattingOptions? options = null) =>
        TryFormatFragment(kind, text, options) ?? text;

    /// <summary>The canonical layout of the fragment <paramref name="text"/>. The parser reads the text in a
    /// small module that holds it where a fragment of <paramref name="kind"/> is written, and
    /// <see cref="TreeDocBuilder"/> lays out its node alone. Null when the parser does not read the text as
    /// one such node, or when it holds a comment the layout would drop.</summary>
    internal static string? TryFormatFragment(FragmentKind kind, string text, FormattingOptions? options = null)
    {
        if (text == null) throw new System.ArgumentNullException(nameof(text));
        var tree = SyntaxTree.Parse(TreeDocBuilder.FragmentHost(kind, text));
        if (tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            || TreeDocBuilder.FragmentNode(tree, kind) is not { } node
            || node.Span.Length != text.Trim().Length)
            return null;
        var builder = new TreeDocBuilder(tree);
        var printed = DocPrinter.Print(builder.BuildFragment(node, kind), options ?? FormattingOptions.Default).TrimEnd('\n');
        return builder.MissingComments(node.Span).Any() ? null : printed;
    }

    /// <summary><paramref name="text"/>, a fragment in canonical layout, on one line. A line break between two
    /// statements becomes <c>; </c>, one between two items of a braced list becomes <c>, </c>, and any other
    /// becomes a space. Text that does not parse as a fragment gets a space for each line break.</summary>
    internal static string JoinLines(string text)
    {
        if (text == null) throw new System.ArgumentNullException(nameof(text));
        if (!text.Contains('\n'))
            return text;
        foreach (var kind in (FragmentKind[])[FragmentKind.Expression, FragmentKind.ArmBody, FragmentKind.Block, FragmentKind.Pattern])
        {
            var host = TreeDocBuilder.FragmentHost(kind, text);
            var tree = SyntaxTree.Parse(host);
            if (tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
                || TreeDocBuilder.FragmentNode(tree, kind) is not { } node
                || node.Span.Length != text.Trim().Length)
                continue;
            var joined = new System.Text.StringBuilder();
            var position = node.Span.Start;
            foreach (var newline in node.DescendantTokens().Where(t => t.Kind == TokenKind.Newline))
            {
                if (newline.Span.Start < position || newline.PreviousToken() is not { } before)
                    continue;
                var after = newline.NextToken();
                while (after is { Kind: TokenKind.Newline })
                    after = after.NextToken();
                if (after is null)
                    break;
                joined.Append(host, position, before.Span.End - position).Append(LineSeparator(newline, before, after));
                position = after.Span.Start;
            }
            return joined.Append(host, position, node.Span.End - position).ToString();
        }
        return System.Text.RegularExpressions.Regex.Replace(text, @"\s*\n\s*", " ");
    }

    private static string LineSeparator(SyntaxToken newline, SyntaxToken before, SyntaxToken after)
    {
        if (before.Kind is TokenKind.LParen or TokenKind.LBracket || after.Kind is TokenKind.RParen or TokenKind.RBracket)
            return "";
        if (before.Kind == TokenKind.LBrace || after.Kind == TokenKind.RBrace)
            return " ";
        if (newline.Parent is not { } list)
            return " ";
        if (list.Kind == SyntaxKind.Block)
            return "; ";
        return list.ChildToken(TokenKind.LBrace) is not null ? ", " : " ";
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
