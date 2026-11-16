using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The <c>compile fix</c> migrations for the verify-surface grammar
/// (ADR-0012 / ADR-0013):
/// <list type="bullet">
///   <item>positional construction of a ≥ 2-field variant →
///   named record (<c>TooManyItems(c, m)</c> → <c>TooManyItems { Count: c, Max: m }</c>),
///   using the declared field order;</item>
///   <item>a colon-less single-field <c>is { … }</c> comparison →
///   the colon binder (<c>Total &gt; 30.00</c> → <c>Total: &gt; 30.00</c>),
///   joined with <c>&amp;&amp;</c> to the item before it when that item
///   compares the same field;</item>
///   <item>a transition row that rejects the retired injected member, bare or
///   qualified, → the block's own <c>NotAllowed</c> (#744).</item>
/// </list>
/// Both are surgical text edits over the original source (formatting and
/// comments preserved). A parse/lex error bails; a variant call whose argument
/// count does not match the declared arity is left for the author (the
/// diagnostic still fires) rather than guessing a field mapping.
/// </summary>
public static class VerifyGrammarRewriter
{
    /// <summary>The outcome of migrating one file. <see cref="Output"/> is the
    /// rewritten text, or the unchanged input when nothing matched; null only on
    /// a lex/parse failure.</summary>
    public sealed record RewriteResult(string? Output, int Applied, IReadOnlyList<Diagnostic> Diagnostics)
    {
        public bool Changed => Output is not null && Applied > 0;
    }

    private readonly record struct Edit(int Start, int End, string NewText);

    public static RewriteResult Rewrite(string source, IReadOnlyList<Ast.ModuleDecl>? system = null)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));

        // Migrations can nest: a positional construction may hold another
        // positional construction (`Outer(Inner(1, 2), 3)`) or a colon-less
        // comparison in its arguments. A single back-to-front pass would slice
        // each edit's replacement text from the ORIGINAL source, so an outer
        // edit would overwrite an already-migrated inner one. Instead, iterate to
        // a fixpoint: each pass re-parses the current text and applies only the
        // innermost, non-overlapping edits (whose spans enclose no other edit),
        // whose replacement text therefore contains no un-migrated site. An outer
        // site becomes innermost — and is migrated — once its children are done.
        var current = source;
        var applied = 0;
        while (true)
        {
            var lex = Lexer.Tokenize(current);
            if (lex.Diagnostics.Count > 0)
                return new RewriteResult(null, applied, lex.Diagnostics);

            var (module, parseDiagnostics) = Syntax.Parsing.Parser.ParseModule(lex.Tokens);
            if (module is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                return new RewriteResult(null, applied, parseDiagnostics);

            var edits = CollectEdits(current, module, system);
            if (edits.Count == 0)
                break;

            // An edit is innermost when it encloses no other edit; its
            // replacement text is then sliced from a region with no pending site.
            var innermost = edits
                .Where(e => !edits.Any(o => !o.Equals(e) && e.Start <= o.Start && o.End <= e.End))
                .ToList();
            if (innermost.Count == 0)
                break; // defensive: no progress possible, avoid a spin

            current = Apply(current, innermost);
            applied += innermost.Count;
        }

        return applied == 0
            ? new RewriteResult(source, 0, Array.Empty<Diagnostic>())
            : new RewriteResult(current, applied, Array.Empty<Diagnostic>());
    }

    private static List<Edit> CollectEdits(string source, Ast.ModuleDecl module, IReadOnlyList<Ast.ModuleDecl>? system)
    {
        var lineStarts = LineStartOffsets(source);
        var edits = new List<Edit>();

        // ADR-0013: positional → named record.
        foreach (var site in VariantConstructionAnalyzer.CollectSites(module, system))
        {
            var edit = PositionalToNamed(site, source, lineStarts);
            if (edit is not null) edits.Add(edit.Value);
        }

        // ADR-0012: colon-less field comparison → colon binder. A comparison
        // on the field the item before it compares joins that item instead
        // (`Qty > 0, Qty < 10` → `Qty: > 0 && < 10`): an `is { … }` states one
        // condition per field (#1353).
        foreach (var site in VerifyExpectationAnalyzer.CollectColonlessSites(module))
        {
            if (site.FieldPath.End is not { } end) continue;
            var at = Offset(lineStarts, source.Length, end.Line, end.Column);
            // The join drops the text from the item before to this item's
            // operator, so it runs only when that text is the comma and the
            // field path: a comment there stays, and the item gets its colon.
            if (site.JoinsInto is { } before
                && before.End is { } beforeEnd
                && Offset(lineStarts, source.Length, beforeEnd.Line, beforeEnd.Column) is var from
                && Offset(lineStarts, source.Length, site.Item.Location.Line, site.Item.Location.Column) is var item
                && source[from..item].Trim() == ","
                && !source.AsSpan(item, at - item).Contains("//", StringComparison.Ordinal)
                && !source.AsSpan(item, at - item).Contains("/*", StringComparison.Ordinal))
            {
                edits.Add(new Edit(from, at, " &&"));
            }
            else
            {
                edits.Add(new Edit(at, at, ":"));
            }
        }

        // #744: the block owns its refusal, `NotAllowed`.
        foreach (var value in TransitionRejections.RetiredInvalidStateRows(module))
        {
            if (value.End is not { } end) continue;
            edits.Add(new Edit(
                Offset(lineStarts, source.Length, value.Location.Line, value.Location.Column),
                Offset(lineStarts, source.Length, end.Line, end.Column),
                TransitionRejections.NotAllowed));
        }

        return edits;
    }

    private static Edit? PositionalToNamed(
        VariantConstructionAnalyzer.Site site, string source, IReadOnlyList<int> lineStarts)
    {
        var call = site.Call;
        var fields = site.Variant.Fields;
        // Only rewrite when the positional argument count matches the declared
        // arity; a mismatch is a separate error the author must resolve first.
        if (call.Arguments.Count != fields.Count)
            return null;
        if (call.Target.End is not { } targetEnd || call.End is not { } callEnd)
            return null;

        // A site no spelling here names in braces is left to its author.
        if (site.NoRemedy)
            return null;
        var targetText = site.Head ?? Slice(source, lineStarts, call.Location, targetEnd);
        var parts = new List<string>(fields.Count);
        for (int i = 0; i < fields.Count; i++)
        {
            var arg = call.Arguments[i];
            if (arg.End is not { } argEnd)
                return null;
            parts.Add($"{fields[i].Name}: {Slice(source, lineStarts, arg.Location, argEnd)}");
        }

        var newText = $"{targetText} {{ {string.Join(", ", parts)} }}";
        var start = Offset(lineStarts, source.Length, call.Location.Line, call.Location.Column);
        var end = Offset(lineStarts, source.Length, callEnd.Line, callEnd.Column);
        return new Edit(start, end, newText);
    }

    private static string Apply(string source, IReadOnlyList<Edit> edits)
    {
        var ordered = edits
            .OrderByDescending(e => e.Start)
            .ThenByDescending(e => e.End)
            .ToList();
        var sb = new StringBuilder(source);
        foreach (var e in ordered)
        {
            var clampedEnd = Math.Min(e.End, sb.Length);
            sb.Remove(e.Start, clampedEnd - e.Start);
            sb.Insert(e.Start, e.NewText);
        }
        return sb.ToString();
    }

    private static string Slice(string source, IReadOnlyList<int> lineStarts, SourceLocation start, SourceLocation end)
    {
        var s = Offset(lineStarts, source.Length, start.Line, start.Column);
        var e = Offset(lineStarts, source.Length, end.Line, end.Column);
        return source.Substring(s, Math.Max(0, e - s));
    }

    private static int[] LineStartOffsets(string source)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < source.Length; i++)
            if (source[i] == '\n') starts.Add(i + 1);
        return starts.ToArray();
    }

    private static int Offset(IReadOnlyList<int> lineStarts, int length, int line, int column)
    {
        if (line < 1 || line > lineStarts.Count) return length;
        var offset = lineStarts[line - 1] + (column - 1);
        return Math.Min(Math.Max(offset, 0), length);
    }
}
