using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The <c>compile fix</c> for the retired <c>projection</c> (#744, D4 A): a
/// projection merges into the shape of its name in the same module, as that
/// shape's whole-record <c>transitions</c> block. Its <c>init</c> becomes the
/// block's record seed, each handler a fact of <c>handles E</c>, and its
/// verify blocks move with it. A handler becomes an arrow only when its
/// body is <c>return state;</c> (<c>_ =&gt; unchanged</c>) or
/// <c>return state with { … };</c> (<c>_ =&gt; with { … }</c>, each
/// <c>state.Field</c> read as <c>Field</c>).
/// <para>
/// A projection is left as written, and named in
/// <see cref="RewriteResult.Refused"/>, when the module declares no shape of
/// its name, when that shape already has a <c>transitions</c> block, when a
/// handler's body is anything else, or when a comment outside its verify
/// blocks would be lost. The analysis error on <c>projection</c> stays on it.
/// </para>
/// <para>
/// A surgical text edit, like <see cref="VerifyGrammarRewriter"/>: the
/// projection's text is removed and the block is written before the shape's
/// closing brace; the formatter that runs after it prints the result.
/// </para>
/// </summary>
public static class ProjectionMergeRewriter
{
    /// <summary>The outcome of one file: <see cref="Output"/> is null only on
    /// a lex or parse failure; <see cref="Refused"/> names each projection
    /// left as written, with the reason.</summary>
    public sealed record RewriteResult(
        string? Output, int Applied, IReadOnlyList<string> Refused, IReadOnlyList<Diagnostic> Diagnostics);

    private readonly record struct Edit(int Start, int End, string NewText);

    public static RewriteResult Rewrite(string source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var lex = Lexer.Tokenize(source);
        if (lex.Diagnostics.Count > 0)
            return new RewriteResult(null, 0, [], lex.Diagnostics);
        var (module, parseDiagnostics) = Syntax.Parsing.Parser.ParseModule(lex.Tokens);
        if (module is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return new RewriteResult(null, 0, [], parseDiagnostics);

        var lineStarts = LineStartOffsets(source);
        var edits = new List<Edit>();
        var refused = new List<string>();
        var shapes = module.Declarations.OfType<ShapeDecl>()
            .GroupBy(shape => shape.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var projection in module.Declarations.OfType<ProjectionDecl>())
        {
            if (!shapes.TryGetValue(projection.Name, out var shape))
            {
                refused.Add($"projection '{projection.Name}': this module declares no `shape {projection.Name}` to merge it into");
                continue;
            }
            if (shape.Transitions is not null)
            {
                refused.Add($"projection '{projection.Name}': `shape {projection.Name}` already has a `transitions` block");
                continue;
            }
            if (Merge(source, lineStarts, projection, out var block, out var reason) is not { } removal)
            {
                refused.Add($"projection '{projection.Name}': {reason}");
                continue;
            }
            if (shape.End is not { } shapeEnd)
            {
                refused.Add($"projection '{projection.Name}': the end of `shape {projection.Name}` is unknown");
                continue;
            }
            var close = Offset(lineStarts, source.Length, shapeEnd.Line, shapeEnd.Column) - 1;
            edits.Add(new Edit(close, close, block));
            edits.Add(removal);
        }

        if (edits.Count == 0)
            return new RewriteResult(source, 0, refused, []);
        var output = new StringBuilder(source);
        foreach (var edit in edits.OrderByDescending(e => e.Start).ThenByDescending(e => e.End))
        {
            output.Remove(edit.Start, edit.End - edit.Start);
            output.Insert(edit.Start, edit.NewText);
        }
        return new RewriteResult(output.ToString(), edits.Count / 2, refused, []);
    }

    /// <summary>The <c>transitions</c> block a projection becomes, and the
    /// edit that removes it; null, with the reason, when it cannot.</summary>
    private static Edit? Merge(
        string source, int[] lineStarts, ProjectionDecl projection, out string block, out string reason)
    {
        block = "";
        reason = "";
        if (projection.End is not { } end)
        {
            reason = "its end is unknown";
            return null;
        }
        var start = Offset(lineStarts, source.Length, projection.Location.Line, projection.Location.Column);
        var stop = Offset(lineStarts, source.Length, end.Line, end.Column);

        // The verify blocks move as written, comments and all, from the
        // first one's doc comment to the last one's brace.
        var verifyStart = stop;
        var verifyEnd = stop;
        var lastMember = projection.Handlers.Count > 0 ? projection.Handlers[^1].End : projection.InitBlock.End;
        if (projection.VerifyBlocks.Count > 0 && lastMember is { } memberEnd
            && projection.VerifyBlocks[^1].End is { } lastVerify)
        {
            verifyStart = Offset(lineStarts, source.Length, memberEnd.Line, memberEnd.Column);
            while (verifyStart < source.Length && char.IsWhiteSpace(source[verifyStart]))
                verifyStart++;
            verifyEnd = Offset(lineStarts, source.Length, lastVerify.Line, lastVerify.Column);
        }
        if (source.IndexOf("//", start, verifyStart - start, StringComparison.Ordinal) >= 0
            || source.IndexOf("//", verifyEnd, stop - verifyEnd, StringComparison.Ordinal) >= 0)
        {
            reason = "a comment outside its verify blocks would be lost; move it, then run `compile fix` again";
            return null;
        }

        var sb = new StringBuilder();
        sb.Append("\n  transitions {\n");
        if (projection.InitBlock.TrailingExpr is ConstructExpr { Assignments: var seed })
        {
            sb.Append("    init { ");
            sb.Append(string.Join(", ", seed.Select(field => Text(source, lineStarts, field))));
            sb.Append(" }\n");
        }
        sb.Append("    handles ").Append(projection.EventUnion.Format());
        if (projection.Rejects is { } rejects)
            sb.Append(" rejects ").Append(rejects.Format());
        sb.Append(" {\n");
        foreach (var handler in projection.Handlers)
        {
            if (Fact(source, lineStarts, handler) is not { } fact)
            {
                reason = $"the handler for '{handler.EventVariantName}' is not `return state;` or `return state with {{ ... }};`, " +
                    "so it has no arrow to become; write it as a fact by hand";
                return null;
            }
            sb.Append("      ").Append(fact).Append('\n');
        }
        sb.Append("    }\n");
        if (verifyStart < verifyEnd)
            sb.Append('\n').Append("    ").Append(source, verifyStart, verifyEnd - verifyStart).Append('\n');
        sb.Append("  }\n");
        block = sb.ToString();

        // The projection goes with the blank line after it.
        while (stop < source.Length && source[stop] is ' ' or '\t')
            stop++;
        if (stop < source.Length && source[stop] == '\n')
            stop++;
        if (stop < source.Length && source[stop] == '\n' && (start == 0 || source[start - 1] == '\n'))
            stop++;
        return new Edit(start, stop, "");
    }

    /// <summary>A handler as a fact line, or null when its body is not one
    /// of the two forms an arrow says.</summary>
    private static string? Fact(string source, int[] lineStarts, WhenHandler handler)
    {
        if (handler.Body is not { Statements: [ReturnStatement { Value: var value }], TrailingExpr: null })
            return null;
        var head = handler.EventVariantName;
        switch (value)
        {
            case IdentifierExpr { Name: "state" }:
                return $"{head}: _ => unchanged";
            case WithExpr { Base: IdentifierExpr { Name: "state" }, Assignments: var assignments }:
            {
                var reads = new List<MemberAccessExpr>();
                foreach (var assignment in assignments)
                    if (!StateReads(assignment, reads))
                        return null;
                var fields = assignments.Select(assignment => Text(source, lineStarts, assignment, reads));
                var bound = assignments.Any(assignment => Names(assignment, handler.BindingName));
                return $"{head}{(bound ? $"({handler.BindingName})" : "")}: _ => with {{ {string.Join(", ", fields)} }}";
            }
            default:
                return null;
        }
    }

    /// <summary>Collects each <c>state.Field</c> under <paramref name="node"/>;
    /// false when <c>state</c> is read any other way.</summary>
    private static bool StateReads(AstNode node, List<MemberAccessExpr> reads)
    {
        if (node is MemberAccessExpr { Object: IdentifierExpr { Name: "state" } } read)
        {
            reads.Add(read);
            return true;
        }
        if (node is IdentifierExpr { Name: "state" })
            return false;
        return AstWalk.Children(node).All(child => StateReads(child, reads));
    }

    private static bool Names(AstNode node, string name) =>
        node is IdentifierExpr id && string.Equals(id.Name, name, StringComparison.Ordinal)
        || AstWalk.Children(node).Any(child => Names(child, name));

    /// <summary>A node's text, with each <c>state.Field</c> in it written
    /// <c>Field</c>.</summary>
    private static string Text(string source, int[] lineStarts, AstNode node, IReadOnlyList<MemberAccessExpr>? reads = null)
    {
        var start = Offset(lineStarts, source.Length, node.Location.Line, node.Location.Column);
        var end = node.End is { } e ? Offset(lineStarts, source.Length, e.Line, e.Column) : start;
        var text = new StringBuilder(source, start, end - start, end - start);
        foreach (var read in (reads ?? []).OrderByDescending(r => (r.Location.Line, r.Location.Column)))
        {
            var at = Offset(lineStarts, source.Length, read.Location.Line, read.Location.Column);
            if (at < start || at >= end || read.End is not { } readEnd)
                continue;
            var to = Offset(lineStarts, source.Length, readEnd.Line, readEnd.Column);
            text.Remove(at - start, to - at);
            text.Insert(at - start, read.MemberName);
        }
        return text.ToString();
    }

    private static int[] LineStartOffsets(string source)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n') starts.Add(i + 1);
        return [.. starts];
    }

    private static int Offset(int[] lineStarts, int length, int line, int column)
    {
        if (line < 1 || line > lineStarts.Length) return length;
        return Math.Min(Math.Max(lineStarts[line - 1] + (column - 1), 0), length);
    }
}
