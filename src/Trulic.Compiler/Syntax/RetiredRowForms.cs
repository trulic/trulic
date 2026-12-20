using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax;

/// <summary>The retired expectations of a verify row. <c>is v</c> and <c>is not v</c> are spellings of <c>== v</c> and
/// <c>!= v</c> (TRULIC2220), which <c>trulic compile fix</c> rewrites. A <c>tagged [...]</c> or <c>not tagged [...]</c>
/// claim states where a tag flows, which a run cannot observe (TRULIC2221). Its fix removes a claim, so only the
/// editor offers it, one row at a time.</summary>
public static class RetiredRowForms
{
    /// <summary>The source with each <c>is v</c> and <c>is not v</c> rewritten, and the number of rows changed. A row
    /// with a tag claim stays as written. A source that does not parse is returned unchanged.</summary>
    public static (string Output, int Applied) Rewrite(string source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var tree = SyntaxTree.Parse(source);
        if (tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || ModuleSyntax.Of(tree) is not { } module)
            return (source, 0);
        var changes = Expectations(module).Where(e => e.Tagged is null).Select(Comparison).OfType<TextChange>().ToList();
        return changes.Count == 0 ? (source, 0) : (TextChange.Apply(source, changes), changes.Count);
    }

    /// <param name="hides">Whether a page hides a written value; the diagnostics write such a value as the guide does.</param>
    internal static IEnumerable<Diagnostic> Analyze(ModuleSyntax module, Func<SyntaxNode, bool>? hides = null)
    {
        foreach (var expected in Expectations(module))
        {
            var tree = expected.Node.Tree;
            var change = Comparison(expected);
            var value = expected.EqualityValue is not { } written ? null
                : hides?.Invoke(written.Node) == true ? Docs.DocRedaction.Placeholder
                : SyntaxSpelling.Spell(written.Node);
            if (expected.Tagged is { } tagged)
            {
                // The fix keeps the value check: `is v tagged [...]` becomes `== v`, and another form loses the claim.
                var start = tagged.Span.Start;
                while (start > 0 && char.IsWhiteSpace(tree.Text[start - 1]))
                    start--;
                var changes = new List<SourceChange>();
                if (change is { } comparison)
                    changes.Add(new SourceChange(tree.GetLocation(comparison.Span.Start), tree.GetLocation(comparison.Span.End), comparison.NewText));
                changes.Add(new SourceChange(tree.GetLocation(start), tree.GetLocation(tagged.Span.End), ""));
                var rewritten = change is { } c && value is not null ? $"`{c.NewText} {value}`" : "the row without it";
                yield return new Diagnostic(
                    DiagnosticCodes.RowTagClaim,
                    $"a verify row checks the value its call returns; `{tree.Text.Substring(tagged.Span.Start, tagged.Span.Length)}` states where a tag "
                    + "flows, which the run cannot observe, so the row checks nothing about it",
                    DiagnosticSeverity.Error,
                    tagged.Location)
                {
                    Length = tagged.Span.Length,
                    Label = "a tag claim",
                    Help = "the guide lists each tag's static flow; to have the compiler check a result, give the function "
                    + $"a return tag, as in `: @Public String` (TRULIC2046). Write {rewritten}",
                    Fix = new SourceFix("Remove the tag claim and keep only the value check", changes, OptIn: true),
                };
                continue;
            }
            if (change is null)
                continue;
            var at = tree.GetLocation(change.Value.Span.Start);
            var shown = value ?? "the value";
            yield return new Diagnostic(
                DiagnosticCodes.RetiredIsComparison,
                $"`{tree.Text.Substring(change.Value.Span.Start, change.Value.Span.Length)} {shown}` is a retired spelling; "
                + $"write `{change.Value.NewText} {shown}`",
                DiagnosticSeverity.Error,
                at)
            {
                Length = change.Value.Span.Length,
                Label = $"write `{change.Value.NewText}`",
                Help = $"`trulic compile fix` writes `{change.Value.NewText}`; `is` starts a pattern, as in `is {{ Total: 10 }}`",
                Fix = new SourceFix(
                    $"Write `{change.Value.NewText}`",
                    [new SourceChange(at, tree.GetLocation(change.Value.Span.End), change.Value.NewText)]),
            };
        }
    }

    private static IEnumerable<VerifyExpectationSyntax> Expectations(ModuleSyntax module) =>
        module.Node.DescendantNodes()
            .Where(node => node.Kind == SyntaxKind.VerifyRow)
            .Select(node => (SyntaxView.Of(node) as VerifyRowSyntax)?.Expected)
            .OfType<VerifyExpectationSyntax>();

    /// <summary>The change that writes <c>==</c> for <c>is</c>, or <c>!=</c> for <c>is not</c>; null for every other
    /// expectation.</summary>
    private static TextChange? Comparison(VerifyExpectationSyntax expected)
    {
        if (expected.Kind is not (SyntaxKind.IsExpectation or SyntaxKind.IsNotExpectation))
            return null;
        var tokens = expected.Node.ChildTokens().ToList();
        if (tokens.FirstOrDefault(token => token.Kind == TokenKind.Is) is not { } keyword)
            return null;
        if (expected.Kind == SyntaxKind.IsExpectation)
            return new TextChange(keyword.Span, "==");
        var not = tokens.First(token => token.Kind == TokenKind.Not);
        return new TextChange(new SourceSpan(keyword.Span.Start, not.Span.End - keyword.Span.Start), "!=");
    }
}
