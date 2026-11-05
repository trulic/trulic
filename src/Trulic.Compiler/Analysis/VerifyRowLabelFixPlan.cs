using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Analysis;

/// <summary>The labels a row advisory adds, taken from the typing pass's
/// parameter-or-capability identity for each written input.</summary>
internal static class VerifyRowLabelFixPlan
{
    internal sealed record Edit(AstNode Input, string Label)
    {
        internal SourceLocation Location => Input.WrittenLocation ?? Input.Location;
    }

    internal static IReadOnlyList<Edit> Suffix(
        VerifyAssertion row, AstNode first, TypedModule typed)
    {
        var edits = new List<Edit>();
        var started = false;
        foreach (var input in row.Inputs)
        {
            if (input is FieldAssignment)
                continue;
            if (ReferenceEquals(input, first)
                || (input.Location == first.Location && input.GetType() == first.GetType()))
                started = true;
            if (started && typed.RowSlotOf(row, input) is { } slot)
                edits.Add(new Edit(input, slot.Name));
        }
        return edits;
    }

    internal static string Render(VerifyAssertion row, AstNode first, TypedModule typed)
    {
        var labels = Suffix(row, first, typed);
        var rendered = new List<string>(row.Inputs.Count);
        foreach (var input in row.Inputs)
        {
            var value = TrulicExpressionFormatter.Format(input);
            var edit = labels.FirstOrDefault(candidate => ReferenceEquals(candidate.Input, input));
            rendered.Add(edit is null ? value : $"{edit.Label}: {value}");
        }
        return "(" + string.Join(", ", rendered) + ")";
    }
}
