using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax;

/// <summary>Moves the verify and <c>forall</c> blocks written between a function's signature and its body
/// (TRULIC2212) to the end of the body, after its statements and before any verification already there. Each
/// block keeps its comments and its rows, so it keeps its subject.</summary>
public static class VerificationLayout
{
    /// <summary>The source with each function's verification moved into its body, and the number of functions
    /// moved. A source that does not parse is returned unchanged.</summary>
    public static (string Output, int Applied) Rewrite(string source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var tree = SyntaxTree.Parse(source);
        if (tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || ModuleSyntax.Of(tree) is not { } module)
            return (source, 0);
        var changes = new List<TextChange>();
        var applied = 0;
        foreach (var function in module.Declarations.OfType<FunctionDeclarationSyntax>())
        {
            var plan = Plan(function);
            if (plan.Count == 0) continue;
            changes.AddRange(plan);
            applied++;
        }
        return applied == 0 ? (source, 0) : (TextChange.Apply(source, changes), applied);
    }

    /// <summary>The changes that move <paramref name="function"/>'s verification into its body, or none.</summary>
    public static IReadOnlyList<TextChange> Plan(FunctionDeclarationSyntax function)
    {
        if (function is null) throw new ArgumentNullException(nameof(function));
        var blocks = function.VerificationBeforeBody;
        if (blocks.Count == 0
            || function.Body?.Node is not { } body
            || body.FirstToken() is not { Kind: TokenKind.LBrace } open
            || body.LastToken() is not { Kind: TokenKind.RBrace } close)
            return [];

        var tree = function.Node.Tree;
        var chunks = new List<Chunk>(blocks.Count);
        foreach (var block in blocks)
        {
            if (WholeLines(tree, block) is not { } chunk)
                return Inline(function, blocks, body, open, close);
            chunks.Add(chunk);
        }

        var lines = tree.Lines;
        var newline = lines.LineBreak;
        var target = TargetIndentation(function, body, close, IndentationOf(LineText(tree, chunks[0].FirstLine)));
        var moved = Moved(tree, chunks, target, newline);

        var changes = new List<TextChange>();
        changes.AddRange(Removals(tree, chunks, open));
        changes.Add(Insertion(tree, body, open, close, moved, target, newline));
        return changes;
    }

    /// <summary>The insertion that adds a new block, <paramref name="lines"/> without indentation, last in the body of
    /// <paramref name="function"/>. A body on one line opens onto its own lines. Null without a body, or when its
    /// closing brace shares a later line with code.</summary>
    public static TextChange? AppendBlock(FunctionDeclarationSyntax function, IReadOnlyList<string> lines, string unit)
    {
        if (function is null) throw new ArgumentNullException(nameof(function));
        if (lines is null) throw new ArgumentNullException(nameof(lines));
        if (function.Body?.Node is not { } body
            || body.LastToken() is not { Kind: TokenKind.RBrace } close)
            return null;
        var tree = function.Node.Tree;
        var newline = tree.Lines.LineBreak;
        var indent = SyntaxEdits.Indentation(close) + unit;
        if (!SyntaxEdits.StartsLine(close))
        {
            if (body.FirstToken() is not { Kind: TokenKind.LBrace } open || open.Location.Line != close.Location.Line)
                return null;
            var written = tree.Text.Substring(open.Span.End, close.Span.Start - open.Span.End).Trim();
            var opened = new StringBuilder(newline);
            if (written.Length > 0)
                opened.Append(indent).Append(written).Append(newline).Append(newline);
            foreach (var line in lines)
                opened.Append(line.Length == 0 ? "" : indent + line).Append(newline);
            opened.Append(SyntaxEdits.Indentation(close)).Append('}');
            return new TextChange(new SourceSpan(open.Span.End, close.Span.End - open.Span.End), opened.ToString());
        }
        var closeLine = close.Location.Line;
        var separated = body.ChildNodes().Any(IsVerification)
            || !body.ChildNodes().Any()
            || closeLine > 1 && IsBlankLine(tree, closeLine - 1);
        var text = new StringBuilder(separated ? "" : newline);
        foreach (var line in lines)
            text.Append(line.Length == 0 ? "" : indent + line).Append(newline);
        return TextChange.Insert(tree.Lines.LineStart(closeLine), text.ToString());
    }

    /// <summary>The move for blocks that share a line with other code, such as a function written on one line:
    /// each block's text leaves the header with the whitespace before it. A comment before a block on the block's
    /// line moves with it, and a comment on an earlier line stays with the code before it. None when one block
    /// comment spans both, since its owner would be unclear.</summary>
    private static List<TextChange> Inline(
        FunctionDeclarationSyntax function, IReadOnlyList<SyntaxNode> blocks, SyntaxNode body, SyntaxToken open, SyntaxToken close)
    {
        var tree = function.Node.Tree;
        var newline = tree.Lines.LineBreak;
        var first = blocks[0].FirstToken()!;
        var target = TargetIndentation(function, body, close,
            SyntaxEdits.StartsLine(first) ? SyntaxEdits.Indentation(first) : null);
        var changes = new List<TextChange>();
        var moved = new StringBuilder();
        foreach (var block in blocks)
        {
            var start = block.FirstToken()!;
            var end = block.LastToken()!.Span.End;
            var from = Previous(start)?.Span.End ?? 0;
            var text = start.Span.Start;
            if (SyntaxEdits.CommentIn(tree, from, start.Span.Start) is not null)
            {
                from = Math.Max(from, tree.Lines.LineStart(start.Location.Line));
                if (SyntaxEdits.CommentIn(tree, from, start.Span.Start) is { } comment)
                {
                    if (comment.Span.Start < from)
                        return [];
                    text = comment.Span.Start;
                }
            }
            changes.Add(new TextChange(new SourceSpan(from, end - from), ""));
            if (moved.Length > 0) moved.Append(newline);
            AppendLines(moved, tree, text, end, IndentationOf(LineText(tree, tree.Lines.GetLocation(text).Line)), target);
        }
        changes.Add(Insertion(tree, body, open, close, moved.ToString(), target, newline));
        return changes;
    }

    /// <summary>The token before <paramref name="token"/> that is not a line break.</summary>
    private static SyntaxToken? Previous(SyntaxToken token)
    {
        var previous = token.PreviousToken();
        while (previous is { Kind: TokenKind.Newline }) previous = previous.PreviousToken();
        return previous;
    }

    private static bool IsVerification(SyntaxNode node) =>
        node.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock;

    /// <summary>A block with the comment lines right above it, as whole lines.</summary>
    private sealed record Chunk(int FirstLine, int LastLine);

    private static Chunk? WholeLines(SyntaxTree tree, SyntaxNode block)
    {
        var first = block.FirstToken()!;
        var last = block.LastToken()!;
        if (!SyntaxEdits.StartsLine(first) || !SyntaxEdits.EndsLine(last))
            return null;
        var lines = tree.Lines;
        var firstLine = first.Location.Line;
        var floor = Previous(first) is { } previous ? lines.GetLocation(previous.Span.End).Line : 0;
        while (firstLine - 1 > floor && IsCommentLine(tree, firstLine - 1))
            firstLine--;
        // A comment that starts after code on an earlier line stays with that code.
        while (firstLine < first.Location.Line && ContinuesComment(tree, firstLine))
            firstLine++;
        return new Chunk(firstLine, lines.GetLocation(last.Span.End).Line);
    }

    private static string LineText(SyntaxTree tree, int line) =>
        tree.Text.Substring(tree.Lines.LineStart(line), tree.Lines.LineEnd(line) - tree.Lines.LineStart(line));

    /// <summary>Whether the line holds only comments, such as a <c>//</c> line or a block comment.</summary>
    private static bool IsCommentLine(SyntaxTree tree, int line)
    {
        var text = LineText(tree, line);
        var content = text.Trim();
        if (content.Length == 0)
            return false;
        if (content.StartsWith("//", StringComparison.Ordinal))
            return true;
        var position = tree.Lines.LineStart(line) + (text.Length - text.TrimStart().Length);
        var end = position + content.Length;
        while (position < end)
        {
            if (char.IsWhiteSpace(tree.Text[position]))
            {
                position++;
                continue;
            }
            if (SyntaxEdits.CommentIn(tree, position, position + 1) is not { } comment)
                return false;
            position = comment.Span.End;
        }
        return true;
    }

    private static bool IsBlankLine(SyntaxTree tree, int line) => LineText(tree, line).Trim().Length == 0;

    private static string IndentationOf(string line) =>
        line.Substring(0, line.Length - line.TrimStart(' ', '\t').Length);

    /// <summary>The indentation of the body's statements: that of the first statement on its own line, else one
    /// level inside the closing brace, the level the blocks had inside the signature.</summary>
    private static string TargetIndentation(FunctionDeclarationSyntax function, SyntaxNode body, SyntaxToken close, string? blockIndent)
    {
        foreach (var child in body.ChildNodes())
        {
            if (child.FirstToken() is { } token && SyntaxEdits.StartsLine(token))
                return SyntaxEdits.Indentation(token);
        }
        var outer = SyntaxEdits.StartsLine(close) ? SyntaxEdits.Indentation(close) : SyntaxEdits.Indentation(function.Node.FirstToken()!);
        var signature = SyntaxEdits.Indentation(function.Node.FirstToken()!);
        var unit = blockIndent is not null && blockIndent.Length > signature.Length && blockIndent.StartsWith(signature, StringComparison.Ordinal)
            ? blockIndent.Substring(signature.Length)
            : "  ";
        return outer + unit;
    }

    /// <summary>The blocks' lines at <paramref name="target"/> indentation, one blank line between two blocks that
    /// a blank line separated before.</summary>
    private static string Moved(SyntaxTree tree, List<Chunk> chunks, string target, string newline)
    {
        var all = chunks.SelectMany(c => Enumerable.Range(c.FirstLine, c.LastLine - c.FirstLine + 1)).ToList();
        var common = all.Where(line => !IsBlankLine(tree, line) && !ContinuesComment(tree, line))
            .Select(line => IndentationOf(LineText(tree, line)))
            .Aggregate((a, b) => a.Length <= b.Length && b.StartsWith(a, StringComparison.Ordinal) ? a
                : b.Length < a.Length && a.StartsWith(b, StringComparison.Ordinal) ? b
                : CommonPrefix(a, b));
        var text = new StringBuilder();
        for (var i = 0; i < chunks.Count; i++)
        {
            if (i > 0)
            {
                text.Append(newline);
                if (Enumerable.Range(chunks[i - 1].LastLine + 1, chunks[i].FirstLine - chunks[i - 1].LastLine - 1).Any(line => IsBlankLine(tree, line)))
                    text.Append(newline);
            }
            AppendLines(text, tree, tree.Lines.LineStart(chunks[i].FirstLine), tree.Lines.LineEnd(chunks[i].LastLine), common, target);
        }
        return text.ToString();
    }

    /// <summary>Appends the source in <c>[from, to)</c> line by line at <paramref name="target"/> indentation, in
    /// place of <paramref name="common"/>. A line inside a block comment keeps its text and its line break.</summary>
    private static void AppendLines(StringBuilder text, SyntaxTree tree, int from, int to, string common, string target)
    {
        var lines = tree.Lines;
        var source = tree.Text;
        var first = lines.GetLocation(from).Line;
        var last = lines.GetLocation(to).Line;
        for (var line = first; line <= last; line++)
        {
            var start = Math.Max(from, lines.LineStart(line));
            var end = Math.Min(to, lines.LineEnd(line));
            if (line > first)
                text.Append(source, lines.LineEnd(line - 1), lines.LineStart(line) - lines.LineEnd(line - 1));
            var written = source.Substring(start, end - start);
            if (line > first && ContinuesComment(tree, line))
            {
                text.Append(written);
                continue;
            }
            if (SyntaxEdits.CommentIn(tree, Math.Max(start, end - 1), end) is not { } trailing || trailing.Span.End <= end)
                written = written.TrimEnd();
            if (written.Trim().Length == 0) continue;
            text.Append(target).Append(written.StartsWith(common, StringComparison.Ordinal)
                ? written.Substring(common.Length)
                : written.TrimStart());
        }
    }

    private static bool ContinuesComment(SyntaxTree tree, int line)
    {
        var start = tree.Lines.LineStart(line);
        return SyntaxEdits.CommentIn(tree, start, start + 1) is { } comment && comment.Span.Start < start;
    }

    private static string CommonPrefix(string a, string b)
    {
        var n = 0;
        while (n < a.Length && n < b.Length && a[n] == b[n]) n++;
        return a.Substring(0, n);
    }

    /// <summary>Removes the blocks' lines, and the blank lines between two removed blocks or between the last
    /// one and the body.</summary>
    private static IEnumerable<TextChange> Removals(SyntaxTree tree, List<Chunk> chunks, SyntaxToken open)
    {
        var lines = tree.Lines;
        var removed = new SortedSet<int>(chunks.SelectMany(c => Enumerable.Range(c.FirstLine, c.LastLine - c.FirstLine + 1)));
        var openLine = open.Location.Line;
        var lastRemoved = removed.Max;
        for (var line = chunks[0].FirstLine; line < openLine; line++)
        {
            if (removed.Contains(line) || !IsBlankLine(tree, line)) continue;
            var next = line + 1;
            while (next < openLine && IsBlankLine(tree, next) && !removed.Contains(next)) next++;
            var below = next >= openLine || removed.Contains(next);
            if (below && (line > lastRemoved || removed.Contains(next)))
                removed.Add(line);
        }

        int? runStart = null;
        var previous = -1;
        foreach (var line in removed.Append(int.MaxValue))
        {
            if (runStart is { } start && line != previous + 1)
            {
                var from = lines.LineStart(start);
                var to = previous < lines.LineCount ? lines.LineStart(previous + 1) : tree.Text.Length;
                yield return new TextChange(new SourceSpan(from, to - from), "");
                runStart = null;
            }
            if (line == int.MaxValue) break;
            runStart ??= line;
            previous = line;
        }
    }

    /// <summary>The blocks go before the verification already in the body, else before its closing brace, after a
    /// blank line. A body on one line opens onto its own lines.</summary>
    private static TextChange Insertion(SyntaxTree tree, SyntaxNode body, SyntaxToken open, SyntaxToken close, string moved, string target, string newline)
    {
        var text = tree.Text;
        var lines = tree.Lines;
        var existing = body.ChildNodes().FirstOrDefault(IsVerification);
        if (existing is not null && WholeLines(tree, existing) is { } anchor)
            return TextChange.Insert(lines.LineStart(anchor.FirstLine), moved + newline + newline);
        if (existing?.FirstToken() is { } first)
            return TextChange.Insert(first.Span.Start, moved.TrimStart() + newline + newline + target);

        var hasContent = body.ChildNodes().Any() || SyntaxEdits.CommentIn(tree, open.Span.End, close.Span.Start) is not null;
        if (SyntaxEdits.StartsLine(close))
        {
            var closeLine = close.Location.Line;
            var blankAbove = closeLine > 1 && IsBlankLine(tree, closeLine - 1);
            return TextChange.Insert(lines.LineStart(closeLine), (hasContent && !blankAbove ? newline : "") + moved + newline);
        }

        var closeIndent = SyntaxEdits.Indentation(body.Parent!.FirstToken()!);
        if (open.Location.Line == close.Location.Line)
        {
            var inner = text.Substring(open.Span.End, close.Span.Start - open.Span.End).Trim();
            var opened = inner.Length == 0 ? "" : newline + target + inner + newline;
            return new TextChange(
                new SourceSpan(open.Span.End, close.Span.Start - open.Span.End),
                opened + newline + moved + newline + closeIndent);
        }

        var start = close.Span.Start;
        while (start > 0 && text[start - 1] is ' ' or '\t') start--;
        return new TextChange(new SourceSpan(start, close.Span.Start - start), newline + newline + moved + newline + closeIndent);
    }
}
