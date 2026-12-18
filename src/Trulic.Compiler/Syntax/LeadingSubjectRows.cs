using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax;

/// <summary>Removes the <c>it</c> that leads the inputs of a function's verify row (TRULIC2214): <c>it(a, b) == 3</c>
/// becomes <c>(a, b) == 3</c>. The edit deletes the keyword and the spaces after it, so the inputs, their labels and
/// comments, and every <c>it</c> inside the row stay as written.</summary>
public static class LeadingSubjectRows
{
    /// <summary>The source with each such <c>it</c> removed, and the number of rows changed. A source that does not
    /// parse is returned unchanged.</summary>
    public static (string Output, int Applied) Rewrite(string source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var tree = SyntaxTree.Parse(source);
        if (tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || ModuleSyntax.Of(tree) is not { } module)
            return (source, 0);
        var changes = Rows(module).Select(Plan).OfType<TextChange>().ToList();
        return changes.Count == 0 ? (source, 0) : (TextChange.Apply(source, changes), changes.Count);
    }

    /// <summary>The verify and <c>forall</c> rows of each function in <paramref name="module"/>.</summary>
    internal static IEnumerable<VerifyRowSyntax> Rows(ModuleSyntax module) =>
        module.Declarations.OfType<FunctionDeclarationSyntax>().SelectMany(Rows);

    internal static IEnumerable<VerifyRowSyntax> Rows(FunctionDeclarationSyntax function) =>
        function.VerifyBlocks.SelectMany(block => block.Assertions)
            .Concat(function.ForallBlocks.SelectMany(block => block.Assertions));

    /// <summary>The change that removes the <c>it</c> leading <paramref name="row"/>'s inputs, or null when no
    /// <c>it</c> leads them.</summary>
    internal static TextChange? Plan(VerifyRowSyntax row)
    {
        if (row.LeadingSubject is not { } keyword)
            return null;
        var text = row.Node.Tree.Text;
        var end = keyword.Span.Start + keyword.Span.Length;
        var after = end;
        while (after < text.Length && text[after] is ' ' or '\t')
            after++;
        // A comment or a line break between `it` and `(` stays where it is.
        if (after >= text.Length || text[after] != '(')
            after = end;
        return new TextChange(new SourceSpan(keyword.Span.Start, after - keyword.Span.Start), "");
    }
}
