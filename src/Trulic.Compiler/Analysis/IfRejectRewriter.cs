using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Applies the auto-applicable <c>if</c>-reject → <c>check</c> rewrites found by
/// <see cref="IfRejectPreconditionAnalyzer"/> (#209). Each rewrite removes the
/// guard (and any leading <c>let</c>s it consumed) from the function body and
/// adds the synthesized <c>check</c> to the function header.
///
/// <para>
/// The apply path is a <em>minimal edit</em> (#335): it deletes only the guard's
/// line span and inserts the <c>check</c> line at the header, leaving every
/// untouched line byte-for-byte intact. Only when the layout is too irregular for
/// a surgical edit — an inline body, statements sharing a line, or a comment
/// inside the removed region — does it fall back to reprinting the whole file
/// through the canonical <see cref="Formatter"/>, which preserves comments or
/// refuses (TRULIC9002) rather than shipping lossy source.
/// </para>
///
/// <para>
/// Advisory-only findings (conjunctions, chains) carry no rewrite and are left
/// untouched.
/// </para>
/// </summary>
public static class IfRejectRewriter
{
    /// <summary>
    /// The outcome of rewriting one source file. <see cref="Output"/> is the
    /// rewritten text, or the unchanged input when nothing matched; it is null
    /// only when a lex/parse failure or the formatter's comment-drop guard
    /// prevented a safe rewrite.
    /// </summary>
    public sealed record RewriteResult(string? Output, int Applied, IReadOnlyList<Diagnostic> Diagnostics)
    {
        public bool Changed => Output is not null && Applied > 0;
    }

    /// <summary>A single text replacement: positions are 1-based, end-exclusive.</summary>
    public sealed record SourceEdit(int StartLine, int StartColumn, int EndLine, int EndColumn, string NewText);

    /// <summary>
    /// The edit plan for a rewrite. <see cref="Edits"/> are scoped text edits
    /// (minimal path) or a single whole-document replacement (fallback,
    /// <see cref="WholeDocument"/> = true); null when a lex/parse error or the
    /// comment-drop guard prevented a safe rewrite. <see cref="Applied"/> is the
    /// number of guards rewritten.
    /// </summary>
    public sealed record EditResult(
        IReadOnlyList<SourceEdit>? Edits,
        int Applied,
        IReadOnlyList<Diagnostic> Diagnostics,
        bool WholeDocument)
    {
        public bool Changed => Edits is { Count: > 0 } && Applied > 0;
    }

    /// <summary>
    /// Rewrites <paramref name="source"/>. When <paramref name="onlyGuardLine"/>
    /// is set, only the guard whose <c>if</c> starts on that 1-based line is
    /// rewritten — the entry point the LSP "Convert to precondition check" code
    /// action uses to scope a single-guard fix. When null, every auto-applicable
    /// guard in the file is rewritten (the <c>compile fix</c> path).
    /// </summary>
    public static RewriteResult Rewrite(string source, FormattingOptions? options = null, int? onlyGuardLine = null, IReadOnlyList<ModuleDecl>? scopeModules = null)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));

        return ApplyPlan(source, PlanEdits(source, options, onlyGuardLine, scopeModules));
    }

    internal static RewriteResult Rewrite(string source, ModuleDecl module, IReadOnlyList<PreconditionRewrite> rewrites, FormattingOptions options) =>
        ApplyPlan(source, PlanEdits(source, module, rewrites, options));

    private static RewriteResult ApplyPlan(string source, EditResult plan)
    {
        if (plan.Edits is null)
            return new RewriteResult(null, 0, plan.Diagnostics);
        if (plan.Applied == 0)
            return new RewriteResult(source, 0, Array.Empty<Diagnostic>());

        return new RewriteResult(ApplyEdits(source, plan.Edits), plan.Applied, plan.Diagnostics);
    }

    /// <summary>
    /// Plans the edits for the same rewrite <see cref="Rewrite"/> applies, but
    /// returns them as positioned <see cref="SourceEdit"/>s so a caller (the LSP)
    /// can emit scoped <c>TextEdit</c>s instead of replacing the whole document.
    /// </summary>
    public static EditResult PlanEdits(string source, FormattingOptions? options = null, int? onlyGuardLine = null, IReadOnlyList<ModuleDecl>? scopeModules = null)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        options ??= FormattingOptions.Default;

        var lex = Lexer.Tokenize(source);
        if (lex.Diagnostics.Count > 0)
            return new EditResult(null, 0, lex.Diagnostics, false);

        var (module, parseDiagnostics) = Syntax.Parsing.Parser.ParseModule(lex.Tokens);
        if (module is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return new EditResult(null, 0, parseDiagnostics, false);

        var rewrites = IfRejectPreconditionAnalyzer.Collect(module, scopeModules)
            .Where(f => f.Rewrite is not null)
            .Select(f => f.Rewrite!)
            .Where(r => onlyGuardLine is null || r.Guard.Location.Line == onlyGuardLine)
            .ToList();

        return PlanEdits(source, module, rewrites, options, lex);
    }

    internal static EditResult PlanEdits(
        string source, ModuleDecl module, IReadOnlyList<PreconditionRewrite> rewrites, FormattingOptions options, LexResult? lex = null)
    {
        if (rewrites.Count == 0)
            return new EditResult(Array.Empty<SourceEdit>(), 0, Array.Empty<Diagnostic>(), false);
        lex ??= Lexer.Tokenize(source);

        // Preferred path: surgical, comment-safe minimal edits.
        if (TryPlanMinimal(source, lex, rewrites, options, out var edits))
            return new EditResult(edits, rewrites.Count, Array.Empty<Diagnostic>(), false);

        // Fallback: reprint the whole file canonically (comment-preserving, or a
        // TRULIC9002 refusal). Used only for layouts too irregular to patch.
        var rewritten = ApplyAll(module, rewrites);
        var formatted = Formatter.FormatParsed(source, lex, rewritten, options);
        if (formatted.Output is null)
            return new EditResult(null, 0, formatted.Diagnostics, false); // comment-drop guard

        var whole = new SourceEdit(1, 1, LineCount(source) + 1, 1, formatted.Output);
        return new EditResult(new[] { whole }, rewrites.Count, formatted.Diagnostics, true);
    }

    // -------------------------------------------------------------------------
    // Minimal-edit planning
    // -------------------------------------------------------------------------

    private static bool TryPlanMinimal(
        string source, LexResult lex, IReadOnlyList<PreconditionRewrite> rewrites,
        FormattingOptions options, out IReadOnlyList<SourceEdit> edits)
    {
        edits = Array.Empty<SourceEdit>();
        var lines = SplitLines(source);

        // Lines carrying a comment can't be moved by a line delete; the guard's
        // span must be free of them (else fall back to the formatter). A block
        // comment spans every line from its start through the newlines in its
        // captured text, so record all of them — not just the start line — or a
        // multi-line `/* … */` straddling the guard would be silently dropped.
        var commentLines = new HashSet<int>();
        foreach (var t in lex.Trivia)
        {
            if (t.Kind is not (TriviaKind.LineComment or TriviaKind.BlockComment))
                continue;
            // Normalize CR / CRLF before counting line breaks so a block comment
            // in a CR-only or mixed-ending file isn't undercounted (which would let
            // its tail slip into a deleted span). ReplaceLineEndings isn't on
            // netstandard2.0, so normalize by hand.
            var lastLine = t.Kind == TriviaKind.BlockComment
                ? t.Line + t.Value.Replace("\r\n", "\n").Replace('\r', '\n').Count(c => c == '\n')
                : t.Line;
            for (var line = t.Line; line <= lastLine; line++)
                commentLines.Add(line);
        }

        var planned = new List<SourceEdit>();

        // Group by the function each rewrite targets (reference identity).
        foreach (var group in GroupByFunction(rewrites))
        {
            var func = group.Function;
            var removed = group.Rewrites.SelectMany(r => r.StatementsToRemove).ToList();

            // A rewrite always removes at least its `if`; guard against an empty
            // set rather than letting Min/Max throw — analyzers decline, never crash.
            if (removed.Count == 0)
                return false;

            var spanStart = removed.Min(n => n.Location.Line);
            var spanEnd = removed.Max(EndLine);

            if (!IsCleanRemovalBlock(lines, commentLines, removed, spanStart, spanEnd))
                return false;

            if (!TryAnchorLine(func, lines, out var anchorLine))
                return false;

            // The check's indent matches the guard's own (body-level) indent, so
            // the inserted line aligns with the existing spec clauses regardless
            // of the file's tab/space choice.
            var checkIndent = LeadingWhitespace(lines[spanStart - 1]);
            var newline = DetectNewline(source);
            var rendered = group.Rewrites.Select(r => RenderCheckLine(r.NewCheck, options)).ToList();

            // A check the formatter wraps across lines can't be placed by a flat
            // single-line insert (the continuation would be mis-indented) — leave
            // it to the canonical reprint.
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

    /// <summary>
    /// True when lines <paramref name="spanStart"/>..<paramref name="spanEnd"/>
    /// hold nothing but the removed statements (each on its own whole lines),
    /// blank lines, and an optional trailing <c>;</c> — and no comment. Anything
    /// else (interleaved code, a trailing comment, a shared line) means a line
    /// delete would corrupt or drop source, so the caller falls back.
    /// </summary>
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

        // The first statement must own the start of its line (only indentation
        // before it).
        var first = removed.Where(n => n.Location.Line == spanStart).OrderBy(n => n.Location.Column).First();
        var prefix = SafeSubstring(lines[spanStart - 1], 0, first.Location.Column - 1);
        if (prefix.Trim().Length != 0)
            return false;

        // The last statement must own the end of its line (only an optional `;`
        // and whitespace after it). LetStatement.End excludes its terminating `;`.
        var last = removed.OrderByDescending(EndLine).First();
        var suffix = SafeSubstring(lines[EndLine(last) - 1], EndColumn(last) - 1, int.MaxValue).Trim();
        return suffix.Length == 0 || suffix == ";";
    }

    /// <summary>
    /// The 1-based line before which the new <c>check</c> line(s) are inserted:
    /// after the last existing check, otherwise before the first
    /// verify block, otherwise before the body brace. Fails when
    /// that anchor isn't on its own line below the signature (an inline body),
    /// which the surgical path can't place a clause into.
    /// </summary>
    private static bool TryAnchorLine(FunctionDecl func, string[] lines, out int anchorLine)
    {
        anchorLine = 0;

        // The line the body brace / first verify-like block opens on — the new
        // check must land at or above it.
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
            // If the brace shares the last check's line, anchorLine falls inside
            // the body — bail to the whole-file reprint instead of inserting a
            // clause as the first statement.
            return anchorLine >= 1 && anchorLine <= blockStart;
        }

        anchorLine = blockStart;

        // The anchor must sit strictly below the return type's last line; if it
        // shares that line the body/clause is inline and there's no clean line to
        // insert before.
        var returnTypeEnd = EndLine(func.ReturnType);
        return anchorLine > returnTypeEnd;
    }

    /// <summary>The header form of a check: <c>check &lt;cond&gt; rejects &lt;error&gt;</c> (no indent, no newline).</summary>
    private static string RenderCheckLine(CheckClause check, FormattingOptions options) =>
        $"check {Formatter.FormatExpression(check.Condition, options)} rejects {Formatter.FormatExpression(check.RejectsExpr, options)}";

    // A reference record (not a struct): GroupByFunction mutates Rewrites in place
    // via groups[idx], which on a value type would mutate a copy's list reference —
    // technically works but a footgun. A reference type makes the intent plain.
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

    // -------------------------------------------------------------------------
    // Source / span helpers
    // -------------------------------------------------------------------------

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

    /// <summary>Splits into logical lines (terminators and any trailing CR stripped).</summary>
    private static string[] SplitLines(string source) =>
        source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    private static int LineCount(string source) => SplitLines(source).Length;

    private static string DetectNewline(string source) =>
        source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    /// <summary>
    /// Applies 1-based, end-exclusive <see cref="SourceEdit"/>s to
    /// <paramref name="source"/>. Edits must not overlap; they are applied from
    /// the end of the document backwards so earlier offsets stay valid.
    /// </summary>
    private static string ApplyEdits(string source, IReadOnlyList<SourceEdit> edits)
    {
        var lineStarts = LineStartOffsets(source);
        var ordered = edits
            .Select(e => (
                Start: Offset(lineStarts, source.Length, e.StartLine, e.StartColumn),
                End: Offset(lineStarts, source.Length, e.EndLine, e.EndColumn),
                e.NewText))
            .OrderByDescending(e => e.Start)
            // Tie-break by End descending so that at a shared Start a deletion
            // (End > Start) is applied before a zero-width insertion (End == Start)
            // and can't clobber the freshly inserted text.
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

    /// <summary>Offset of the first character of each 1-based line.</summary>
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

    // -------------------------------------------------------------------------
    // Whole-file fallback (AST rewrite + canonical reprint)
    // -------------------------------------------------------------------------

    internal static ModuleDecl ApplyAll(ModuleDecl module, IReadOnlyList<PreconditionRewrite> rewrites)
    {
        var byFunction = GroupByFunction(rewrites).ToList();

        var newDeclarations = module.Declarations
            .Select(d =>
            {
                if (d is FunctionDecl f)
                {
                    var bucket = byFunction.FirstOrDefault(b => ReferenceEquals(b.Function, f));
                    if (bucket is not null)
                        return ApplyToFunction(f, bucket.Rewrites);
                }
                return d;
            })
            .ToList();

        return module with { Declarations = newDeclarations };
    }

    private static FunctionDecl ApplyToFunction(FunctionDecl func, IReadOnlyList<PreconditionRewrite> rewrites)
    {
        var removed = rewrites.SelectMany(r => r.StatementsToRemove).ToList();

        var newStatements = func.Body!.Statements
            .Where(s => !removed.Any(r => ReferenceEquals(r, s)))
            .ToList();

        // Source order is preserved: the analyzer reports guards top-down, and
        // the new checks land after any existing ones, before the verify block.
        var newChecks = func.Checks.Concat(rewrites.Select(r => r.NewCheck)).ToList();

        return func with
        {
            Checks = newChecks,
            Body = func.Body with { Statements = newStatements },
        };
    }
}
