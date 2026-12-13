using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Analysis;

public static class IfRejectRewriter
{
    public sealed record RewriteResult(string? Output, int Applied, IReadOnlyList<Diagnostic> Diagnostics)
    {
        public bool Changed => Output is not null && Applied > 0;
    }

    public sealed record SourceEdit(int StartLine, int StartColumn, int EndLine, int EndColumn, string NewText);

    public sealed record EditResult(
        IReadOnlyList<SourceEdit>? Edits,
        int Applied,
        IReadOnlyList<Diagnostic> Diagnostics,
        bool WholeDocument)
    {
        public bool Changed => Edits is { Count: > 0 } && Applied > 0;
    }

    public static RewriteResult Rewrite(string source, FormattingOptions? options = null, int? onlyGuardLine = null, IReadOnlyList<ModuleDecl>? scopeModules = null)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));

        return ApplyPlan(source, PlanEdits(source, options, onlyGuardLine, scopeModules));
    }

    internal static RewriteResult Rewrite(string source, IReadOnlyList<PreconditionRewrite> rewrites, FormattingOptions options) =>
        ApplyPlan(source, PlanEdits(source, rewrites, options));

    private static RewriteResult ApplyPlan(string source, EditResult plan)
    {
        if (plan.Edits is null)
            return new RewriteResult(null, 0, plan.Diagnostics);
        if (plan.Applied == 0)
            return new RewriteResult(source, 0, Array.Empty<Diagnostic>());

        return new RewriteResult(ApplyEdits(source, plan.Edits), plan.Applied, plan.Diagnostics);
    }

    public static EditResult PlanEdits(string source, FormattingOptions? options = null, int? onlyGuardLine = null, IReadOnlyList<ModuleDecl>? scopeModules = null)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        options ??= FormattingOptions.Default;

        var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
        if (module is null)
            return new EditResult(null, 0, diagnostics, false);

        var rewrites = IfRejectPreconditionAnalyzer.Collect(module, scopeModules)
            .Where(f => f.Rewrite is not null)
            .Select(f => f.Rewrite!)
            .Where(r => onlyGuardLine is null || r.Guard.Location.Line == onlyGuardLine)
            .ToList();

        return PlanEdits(source, rewrites, options, tree);
    }

    internal static EditResult PlanEdits(
        string source, IReadOnlyList<PreconditionRewrite> rewrites, FormattingOptions options, SyntaxTree? tree = null)
    {
        if (rewrites.Count == 0)
            return new EditResult(Array.Empty<SourceEdit>(), 0, Array.Empty<Diagnostic>(), false);
        tree ??= SyntaxTree.Parse(source);

        // Preferred path: surgical, comment-safe minimal edits.
        if (TryPlanMinimal(source, tree, rewrites, options, out var edits))
            return new EditResult(edits, rewrites.Count, Array.Empty<Diagnostic>(), false);

        return PlanReformat(source, tree, rewrites, options);
    }

    /// <summary>
    /// Removes the guard statements from the text and adds the check clauses after the function's last
    /// check (or before its first block), then formats the edited text. The plan has no edits when a comment
    /// is in a removed statement or when the formatter refuses the edited text.
    /// </summary>
    private static EditResult PlanReformat(
        string source, SyntaxTree tree, IReadOnlyList<PreconditionRewrite> rewrites, FormattingOptions options)
    {
        var statements = tree.Root.DescendantNodes().Where(n => n.Parent?.Kind == SyntaxKind.Block).ToList();
        var newline = DetectNewline(source);
        var textEdits = new List<(int Start, int End, string Text)>();
        foreach (var group in GroupByFunction(rewrites))
        {
            SyntaxNode? function = null;
            foreach (var removed in group.Rewrites.SelectMany(r => r.StatementsToRemove).Distinct())
            {
                if (statements.FirstOrDefault(s => s.Location == removed.Location) is not { } statement)
                    return new EditResult(null, 0, Array.Empty<Diagnostic>(), false);
                if (CommentInside(statement) is { } comment)
                    return new EditResult(null, 0, new[]
                    {
                        new Diagnostic(
                            DiagnosticCodes.FormatterWouldDropComment,
                            $"Rewrite would drop a comment ('{comment.Text.Trim()}'); refusing to write lossy output.",
                            DiagnosticSeverity.Error,
                            tree.GetLocation(comment.Position)),
                    }, false);
                textEdits.Add((statement.Span.Start, statement.Span.End, string.Empty));
                function ??= Ancestor(statement, SyntaxKind.FunctionDeclaration);
            }
            if (function is null || CheckAnchor(function) is not { } anchor)
                return new EditResult(null, 0, Array.Empty<Diagnostic>(), false);
            var checks = string.Concat(group.Rewrites.Select(r => newline + RenderCheckLine(r.NewCheck, options)));
            // A clause after the anchor on the same line goes to the next line.
            var next = tree.Root.DescendantTokens().First(t => t.Span.Start >= anchor.Span.End);
            if (next.Kind is not (TokenKind.Newline or TokenKind.Eof))
                checks += newline;
            textEdits.Add((anchor.FullSpan.End, anchor.FullSpan.End, checks));
        }

        var edited = new System.Text.StringBuilder(source);
        foreach (var (start, end, text) in textEdits.OrderByDescending(e => e.Start).ThenByDescending(e => e.End))
        {
            edited.Remove(start, end - start);
            edited.Insert(start, text);
        }
        var formatted = Formatter.Format(edited.ToString(), options);
        if (formatted.Output is null)
            return new EditResult(null, 0, formatted.Diagnostics, false); // comment-drop guard

        var whole = new SourceEdit(1, 1, LineCount(source) + 1, 1, formatted.Output);
        return new EditResult(new[] { whole }, rewrites.Count, formatted.Diagnostics, true);
    }

    /// <summary>A comment between the first and the last token of <paramref name="node"/>, or null.</summary>
    private static SyntaxTrivia? CommentInside(SyntaxNode node)
    {
        var tokens = node.DescendantTokens().ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            var trivia = (i > 0 ? tokens[i].LeadingTrivia : Array.Empty<SyntaxTrivia>())
                .Concat(i < tokens.Count - 1 ? tokens[i].TrailingTrivia : Array.Empty<SyntaxTrivia>());
            if (trivia.FirstOrDefault(t => t.IsComment) is { } comment)
                return comment;
        }
        return null;
    }

    private static SyntaxNode? Ancestor(SyntaxNode node, SyntaxKind kind)
    {
        for (var current = node.Parent; current is not null; current = current.Parent)
            if (current.Kind == kind)
                return current;
        return null;
    }

    /// <summary>The token after which a new check clause goes: the last token of the function's last check,
    /// else the last token before its first verify block, forall block or body.</summary>
    private static SyntaxToken? CheckAnchor(SyntaxNode function)
    {
        if (function.ChildNodes(SyntaxKind.CheckClause).LastOrDefault() is { } lastCheck)
            return lastCheck.LastToken();
        var first = function.ChildNodes().FirstOrDefault(n =>
            n.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock or SyntaxKind.Block);
        if (first?.FirstToken() is not { } firstToken)
            return null;
        return function.DescendantTokens()
            .TakeWhile(t => t.Span.Start < firstToken.Span.Start)
            .LastOrDefault(t => t.Kind != TokenKind.Newline);
    }

    private static bool TryPlanMinimal(
        string source, SyntaxTree tree, IReadOnlyList<PreconditionRewrite> rewrites,
        FormattingOptions options, out IReadOnlyList<SourceEdit> edits)
    {
        edits = Array.Empty<SourceEdit>();
        var lines = SplitLines(source);

        var commentLines = new HashSet<int>();
        foreach (var token in tree.Root.DescendantTokens())
        {
            foreach (var t in token.LeadingTrivia.Concat(token.TrailingTrivia))
            {
                if (!t.IsComment)
                    continue;
                var lastLine = tree.GetLocation(t.Span.End - 1).Line;
                for (var line = tree.GetLocation(t.Position).Line; line <= lastLine; line++)
                    commentLines.Add(line);
            }
        }

        var planned = new List<SourceEdit>();

        // Group by the function each rewrite targets (reference identity).
        foreach (var group in GroupByFunction(rewrites))
        {
            var func = group.Function;
            var removed = group.Rewrites.SelectMany(r => r.StatementsToRemove).ToList();

            if (removed.Count == 0)
                return false;

            var spanStart = removed.Min(n => n.Location.Line);
            var spanEnd = removed.Max(EndLine);

            if (!IsCleanRemovalBlock(lines, commentLines, removed, spanStart, spanEnd))
                return false;

            if (!TryAnchorLine(func, lines, out var anchorLine))
                return false;

            var checkIndent = LeadingWhitespace(lines[spanStart - 1]);
            var newline = DetectNewline(source);
            var rendered = group.Rewrites.Select(r => RenderCheckLine(r.NewCheck, options)).ToList();

            if (rendered.Any(c => c.Contains('\n')))
                return false;

            var insertText = string.Concat(rendered.Select(c => checkIndent + c + newline));

            planned.Add(new SourceEdit(anchorLine, 1, anchorLine, 1, insertText));
            // Delete the whole guard span, including the line break after it.
            planned.Add(new SourceEdit(spanStart, 1, spanEnd + 1, 1, string.Empty));
        }

        edits = planned;
        return true;
    }

    private static bool IsCleanRemovalBlock(
        string[] lines, HashSet<int> commentLines,
        IReadOnlyList<AstNode> removed, int spanStart, int spanEnd)
    {
        if (spanStart < 1 || spanEnd > lines.Length)
            return false;

        for (var line = spanStart; line <= spanEnd; line++)
            if (commentLines.Contains(line))
                return false;

        // Every line in the span must be covered by a removed statement or be blank.
        var covered = new bool[spanEnd - spanStart + 1];
        foreach (var node in removed)
            for (var line = node.Location.Line; line <= EndLine(node); line++)
                if (line - spanStart >= 0 && line - spanStart < covered.Length)
                    covered[line - spanStart] = true;

        for (var line = spanStart; line <= spanEnd; line++)
            if (!covered[line - spanStart] && lines[line - 1].Trim().Length != 0)
                return false;

        var first = removed.Where(n => n.Location.Line == spanStart).OrderBy(n => n.Location.Column).First();
        var prefix = SafeSubstring(lines[spanStart - 1], 0, first.Location.Column - 1);
        if (prefix.Trim().Length != 0)
            return false;

        var last = removed.OrderByDescending(EndLine).First();
        var suffix = SafeSubstring(lines[EndLine(last) - 1], EndColumn(last) - 1, int.MaxValue).Trim();
        return suffix.Length == 0 || suffix == ";";
    }

    private static bool TryAnchorLine(FunctionDecl func, string[] lines, out int anchorLine)
    {
        anchorLine = 0;

        var candidates = new List<int>();
        foreach (var v in func.VerifyBlocks) candidates.Add(v.Location.Line);
        foreach (var p in func.ForallBlocks) candidates.Add(p.Location.Line);
        if (func.Body is { } body) candidates.Add(body.Location.Line);
        if (candidates.Count == 0)
            return false;
        var blockStart = candidates.Min();

        if (func.Checks.Count > 0)
        {
            var lastCheck = func.Checks[func.Checks.Count - 1];
            anchorLine = EndLine(lastCheck) + 1;
            return anchorLine >= 1 && anchorLine <= blockStart;
        }

        anchorLine = blockStart;

        var returnTypeEnd = EndLine(func.ReturnType);
        return anchorLine > returnTypeEnd;
    }

    private static string RenderCheckLine(CheckClause check, FormattingOptions options) =>
        $"check {Formatter.FormatExpression(check.Condition, options)} rejects {Formatter.FormatExpression(check.RejectsExpr, options)}";

    private sealed record FunctionGroup(FunctionDecl Function, List<PreconditionRewrite> Rewrites);

    private static List<FunctionGroup> GroupByFunction(IReadOnlyList<PreconditionRewrite> rewrites)
    {
        var groups = new List<FunctionGroup>();
        foreach (var rw in rewrites)
        {
            var idx = groups.FindIndex(g => ReferenceEquals(g.Function, rw.Function));
            if (idx < 0)
            {
                groups.Add(new FunctionGroup(rw.Function, new List<PreconditionRewrite> { rw }));
            }
            else
            {
                groups[idx].Rewrites.Add(rw);
            }
        }
        return groups;
    }

    private static int EndLine(AstNode node) => node.End?.Line ?? node.Location.Line;
    private static int EndColumn(AstNode node) => node.End?.Column ?? node.Location.Column;

    private static string LeadingWhitespace(string line)
    {
        var i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
            i++;
        return line.Substring(0, i);
    }

    private static string SafeSubstring(string s, int start, int length)
    {
        if (start < 0) start = 0;
        if (length <= 0 || start >= s.Length) return string.Empty;
        var available = s.Length - start;
        return s.Substring(start, Math.Min(length, available));
    }

    private static string[] SplitLines(string source) =>
        source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    private static int LineCount(string source) => SplitLines(source).Length;

    private static string DetectNewline(string source) =>
        source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static string ApplyEdits(string source, IReadOnlyList<SourceEdit> edits)
    {
        var lineStarts = LineStartOffsets(source);
        var ordered = edits
            .Select(e => (
                Start: Offset(lineStarts, source.Length, e.StartLine, e.StartColumn),
                End: Offset(lineStarts, source.Length, e.EndLine, e.EndColumn),
                e.NewText))
            .OrderByDescending(e => e.Start)
            .ThenByDescending(e => e.End)
            .ToList();

        var sb = new System.Text.StringBuilder(source);
        foreach (var (start, end, newText) in ordered)
        {
            var clampedEnd = Math.Min(end, sb.Length);
            sb.Remove(start, clampedEnd - start);
            sb.Insert(start, newText);
        }
        return sb.ToString();
    }

    private static int[] LineStartOffsets(string source)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                starts.Add(i + 1);
        return starts.ToArray();
    }

    private static int Offset(int[] lineStarts, int sourceLength, int line, int column)
    {
        if (line > lineStarts.Length)
            return sourceLength;
        var offset = lineStarts[line - 1] + (column - 1);
        return Math.Min(Math.Max(offset, 0), sourceLength);
    }
}
