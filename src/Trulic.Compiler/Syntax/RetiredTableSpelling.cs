using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax;

/// <summary>Rewrites the retired <c>table</c> keyword as <c>match</c> (TRULIC2225). Several inputs keep their list and
/// rows: <c>table (a, b)</c> becomes <c>match (a, b)</c>. One input becomes the subject of a <c>match</c>: the
/// parentheses around the input and around each row's pattern go, so <c>table (kg) { (&lt; 20) => 5 }</c> becomes
/// <c>match kg { &lt; 20 => 5 }</c>. The edits touch only the keyword and those parentheses, so patterns, results and
/// comments stay as written.</summary>
public static class RetiredTableSpelling
{
    /// <summary>The source with each retired decision rewritten, and the number rewritten. A source that does not
    /// parse is returned unchanged.</summary>
    public static (string Output, int Applied) Rewrite(string source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var tree = SyntaxTree.Parse(source);
        if (tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || ModuleSyntax.Of(tree) is not { } module)
            return (source, 0);
        var plans = Decisions(module.Node).Select(Plan).OfType<IReadOnlyList<TextChange>>().ToList();
        return plans.Count == 0 ? (source, 0) : (TextChange.Apply(source, [.. plans.SelectMany(plan => plan)]), plans.Count);
    }

    internal static IEnumerable<TableExpressionSyntax> Decisions(SyntaxNode root) =>
        root.DescendantNodesAndSelf().Where(node => node.Kind == SyntaxKind.TableExpression)
            .Select(SyntaxView.Of).OfType<TableExpressionSyntax>();

    /// <summary>The changes that spell <paramref name="table"/> with <c>match</c>, or null when it is not written with
    /// <c>table</c> or no <c>match</c> keeps its meaning: it has no input, or a row's width differs from the inputs.</summary>
    internal static IReadOnlyList<TextChange>? Plan(TableExpressionSyntax table)
    {
        if (table.RetiredKeyword is not { } keyword)
            return null;
        var width = table.InputVars.Count;
        if (width == 0 || table.Rows.Any(row => row.Patterns.Count != width))
            return null;
        var changes = new List<TextChange> { new(keyword.Span, "match") };
        if (width > 1)
            return changes;
        Unwrap(table.Node.ChildNode(SyntaxKind.TableInputList), changes);
        foreach (var row in table.Rows)
            Unwrap(row.Node.ChildNode(SyntaxKind.TablePatternList), changes);
        return changes;
    }

    private static void Unwrap(SyntaxNode? list, List<TextChange> changes)
    {
        if (list?.ChildToken(TokenKind.LParen) is { } open)
            changes.Add(new TextChange(open.Span, ""));
        if (list?.ChildToken(TokenKind.RParen) is { } close)
            changes.Add(new TextChange(close.Span, ""));
    }
}
