using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

internal static class VerifyRowLabelFixPlan
{
    internal sealed record Edit(AstNode Input, string Label)
    {
        internal SourceLocation Location => Input.WrittenLocation ?? Input.Location;
    }

    internal static IReadOnlyList<Edit> Suffix(VerifyAssertion row, AstNode first, BoundFacts typed) =>
        Suffix(row, first, input => typed.RowSlotOf(row, input)?.Name);

    /// <summary>The label edits from <paramref name="first"/> on, each the name of the slot the input binds into.</summary>
    internal static IReadOnlyList<Edit> Suffix(VerifyAssertion row, AstNode first, Func<AstNode, string?> slotName)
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
            if (started && slotName(input) is { } name)
                edits.Add(new Edit(input, name));
        }
        return edits;
    }

    /// <summary>The label edits of <paramref name="row"/> from its unlabelled input that starts at
    /// <paramref name="first"/> on; none when no unlabelled input starts there.</summary>
    internal static IReadOnlyList<Edit> Suffix(BoundVerifyRow row, SourceLocation first)
    {
        var written = row.Written;
        var input = written.Inputs.FirstOrDefault(candidate => candidate is not FieldAssignment && candidate.Location == first);
        return input is null ? [] : Suffix(written, input, candidate => row.SlotOf(candidate)?.Name);
    }

    internal static string Render(VerifyAssertion row, AstNode first, Func<AstNode, string?> slotName)
    {
        var labels = Suffix(row, first, slotName);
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
