using System.Collections.Generic;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class VerifyRowLabelFixPlan
{
    internal sealed record Edit(SyntaxNode Input, string Label)
    {
        internal SourceLocation Location => SyntaxView.Of(Input)?.WrittenLocation ?? SyntaxView.Of(Input)?.Location ?? Input.Location;
    }

    /// <summary>The label edits of <paramref name="row"/> from its unlabelled input that starts at
    /// <paramref name="first"/> on; none when no unlabelled input starts there.</summary>
    internal static IReadOnlyList<Edit> Suffix(BoundVerifyRow row, SourceLocation first)
    {
        var edits = new List<Edit>();
        var started = false;
        foreach (var input in row.Inputs)
        {
            if (HirBinder.Unwrap(input.Value) is BoundFieldInit)
                continue;
            if (input.Location == first)
                started = true;
            if (started && input.Slot?.Name is { } name)
                edits.Add(new Edit(input.Syntax, name));
        }
        return edits;
    }
}
