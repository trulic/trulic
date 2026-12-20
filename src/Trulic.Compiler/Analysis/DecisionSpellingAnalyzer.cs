using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>The rules for how a <c>match</c> over several inputs is written: it is spelled <c>match</c>, not the
/// retired <c>table</c> (TRULIC2225), and each input is a name or a field path, so the inputs run once, left to right,
/// and a calculation or a call gets a name with <c>let</c> first (TRULIC2226). See ADR-0081.</summary>
internal static class DecisionSpellingAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(BoundModule hir)
    {
        foreach (var table in hir.Declarations.SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundTable>())
        {
            if (table.Synthesized || table.View is not TableExpressionSyntax written)
                continue;
            if (written.RetiredKeyword is { } keyword)
                yield return Retired(written, keyword);
            if (written.InputVars.Count < 2)
                continue;
            foreach (var input in written.InputVars)
            {
                if (!IsPath(input))
                    yield return new Diagnostic(
                        DiagnosticCodes.DecisionInputNotPath,
                        $"the input `{SyntaxSpelling.Spell(input)}` of a `match` over several inputs is not a name or a field path",
                        DiagnosticSeverity.Error,
                        input.Location)
                    {
                        Length = input.Node.Span.Length,
                        Label = "a calculation, a call or a literal",
                        Help = "name the value with `let` before the `match`, as in `let total = order.Subtotal + order.Tax`, "
                            + "then list the name; a field path such as `order.Zip` needs no `let`",
                    };
            }
        }
    }

    private static Diagnostic Retired(TableExpressionSyntax table, SyntaxToken keyword)
    {
        var plan = RetiredTableSpelling.Plan(table);
        var tree = table.Node.Tree;
        return new Diagnostic(
            DiagnosticCodes.RetiredTableKeyword,
            "`table` is retired: a decision over one or more inputs is a `match`",
            DiagnosticSeverity.Error,
            keyword.Location)
        {
            Length = keyword.Span.Length,
            Label = "write `match`",
            Help = plan is null
                ? "write `match x { pattern => result }` for one input and `match (a, b) { (p, q) => result }` for several; "
                    + "a decision with no input is its result"
                : "`trulic compile fix` writes `match x { … }` for one input and `match (a, b) { … }` for several",
            Fix = plan is null
                ? null
                : new SourceFix(
                    "Write `match`",
                    [.. plan.Select(change => new SourceChange(
                        tree.GetLocation(change.Span.Start), tree.GetLocation(change.Span.End), change.NewText))]),
        };
    }

    /// <summary>A name, or a name followed by field names: <c>zip</c>, <c>order.Zip</c>, <c>self.Limit</c>.</summary>
    private static bool IsPath(SyntaxView input) => input switch
    {
        NameExpressionSyntax or QualifiedNameExpressionSyntax => true,
        ParenthesizedExpressionSyntax { Expression: { } inner } => IsPath(inner),
        MemberAccessExpressionSyntax { Object: { } target } => IsPath(target),
        _ => false,
    };
}
