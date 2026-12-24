using System.Text;
using Trulic.Compiler.Docs;
using static Trulic.Compiler.CodeGen.DocumentationMarkdownEmitter;
using static Trulic.Compiler.CodeGen.MarkdownHtml;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ReaderPage
{
    internal static string ChangeCounts(DocMutationCounts? counts)
    {
        if (counts is null) return "Not measured";
        if (counts.Variants == 0) return "No changes tested";
        return (counts.Variants == 1 ? "1 change" : $"{counts.Variants} changes") + " · " +
            DocBuckets.Nonzero((counts.ByRow, "caught by examples"), (counts.ByDefect, "caused runtime errors"),
                (counts.ByAnalysis, "rejected by the compiler"), (counts.ByProof, "affected verified claims"),
                (counts.EquivalentZ3, "proved equivalent"), (counts.EquivalentExhaustive, "equivalent on all inputs"),
                (counts.Survivors, "missed"), (counts.NoIndependentOracle, "without independent examples"),
                (counts.Unassessed, "incomplete"));
    }

    private static string ResultOfChange(DocMutationVerdict verdict) => verdict switch
    {
        DocMutationVerdict.DistinguishedByRowFailure => "An example passed on the original rule and caught this change.",
        DocMutationVerdict.DistinguishedByDefect => "The changed rule caused a runtime error.",
        DocMutationVerdict.DistinguishedByAnalysis => "The compiler rejected the change.",
        DocMutationVerdict.DistinguishedByProof => "A claim lost its previous verification result.",
        DocMutationVerdict.Indistinguishable => "No independent example caught the change.",
        DocMutationVerdict.NoIndependentOracle => "Every candidate example depended on the edited rule.",
        DocMutationVerdict.Unassessed => "Trulic could not finish this check.",
        DocMutationVerdict.EquivalentProved => "The solver proved the same behavior in the modeled domain.",
        DocMutationVerdict.EquivalentByExhaustion => "Both versions agreed on every input in the finite domain.",
        _ => throw new ArgumentOutOfRangeException(nameof(verdict)),
    };

    private static string ChangeName(DocMutationVariant variant) => variant.Op switch
    {
        "RelationalSwap" => variant.Edit switch
        {
            "> -> >=" or "< -> <=" => "Include the boundary",
            ">= -> >" or "<= -> <" => "Exclude the boundary",
            "== -> !=" => "Test for different values",
            "!= -> ==" => "Test for equal values",
            _ => "Change the comparison",
        },
        "ArithmeticSwap" => "Change the arithmetic",
        "BooleanConnectiveSwap" => variant.Edit switch
        {
            "&& -> ||" => "Require either condition instead of both",
            "|| -> &&" => "Require both conditions",
            _ => "Combine the conditions differently",
        },
        "CheckOperandDrop" => "Remove part of a check",
        "ConditionNegation" => "Reverse the condition",
        "NegationRemoval" => "Remove the negation",
        "EventDeletion" => "Remove an event",
        "EventReorder" => "Swap two events",
        "GuardDeletion" => "Remove a condition",
        "ParameterTransposition" or "ArgumentTransposition" => "Swap two inputs",
        "VariantValueStep" or "MatchArmResultStep" => "Choose a different value",
        "TableCellFlip" => "Change a table entry",
        "RoundingDigitStep" => "Change the rounding precision",
        "RoundingModeFlip" => "Change the rounding method",
        "RejectionKindSwap" => "Change the reason for rejection",
        "ArrowTargetSwap" => "Change the next state",
        "ArrowReorder" => "Change the order of transitions",
        "ArmReorder" => "Change the order of the cases",
        "CheckReorder" => "Swap two checks",
        "UpdateDeletion" => "Keep the previous value of a field",
        "UpdateLiteralStep" => "Write a different value",
        "ArrowGuardEdit" => "Change when the transition applies",
        "CollationCapabilityElision" => "Sort without the supplied text order",
        _ => "Change the rule",
    };

    // With no checks and two literal branches, the condition is the only possible comparison site.
    private static string? BoundaryEffect(DocFunction? function, DocMutationVariant variant)
    {
        if (function is not { Params.Count: 1, Checks.Count: 0, Rule: DocRule.Conditional
            { Steps.Count: 0, HasLiteralBranches: true, Test: { } test, Then: DocValue.Shown yes, Else: DocValue.Shown no } }
            || variant is not { Op: "RelationalSwap", Occurrence: 1 } || yes.Text == no.Text) return null;
        var n = Text(test.Literal);
        var changed = (test.Operator, variant.Edit) switch
        {
            (DocComparison.Greater, "> -> >=" or "< -> <=") => $"{n} or more",
            (DocComparison.Less, "< -> <=" or "> -> >=") => $"{n} or less",
            (DocComparison.GreaterOrEqual, ">= -> >" or "<= -> <") => $"over {n}",
            (DocComparison.LessOrEqual, "<= -> <" or ">= -> >") => $"under {n}",
            _ => null,
        };
        if (changed is null) return null;
        var inclusive = test.Operator is DocComparison.LessOrEqual or DocComparison.GreaterOrEqual;
        var (before, after) = inclusive ? (yes.Text, no.Text) : (no.Text, yes.Text);
        return $"With “{changed}”, the result at {n} would change from <strong>{Text(before)}</strong> to <strong>{Text(after)}</strong>.";
    }

    public void Mutations(int at, IReadOnlyList<DocOutcomeOwner> owners, DocFunction? function)
    {
        var gaps = owners.SelectMany(o => o.Evidence!.Outcomes).Count(o => o.Owed);
        if (gaps > 0)
            Block(at, at, $"<p class=\"gap uncovered\">{(gaps == 1 ? "One outcome lacks" : gaps + " outcomes lack")} verified evidence.</p>");

        var variants = owners.SelectMany(o => o.Evidence!.Variants ?? []).Distinct().ToList();
        if (function?.Protected is not null && owners.Any(o => o.Evidence!.Mutation is { Survivors: > 0 }))
            Block(at, at, "<p class=\"gap missed\"><strong>The checks missed a deliberate change.</strong></p>");
        if (variants.Count == 0) return;
        foreach (var missed in variants.Where(v => v.Verdict == DocMutationVerdict.Indistinguishable))
        {
            Block(at, at, $"<p class=\"gap missed\"><strong>The checks missed a deliberate change</strong> · {BoundaryEffect(function, missed) ?? Edit(missed)}</p>");
            if (missed.Row is { } proposal && !proposal.Contains(DocRedaction.Placeholder))
                Block(at, at, $"<p class=\"suggestion\">Proposed example · <code>{Text(proposal)}</code><br>This check would catch the change.</p>");
        }

        var html = new StringBuilder("<section class=\"catches\"><h4>Which changes did the checks catch?</h4>")
            .Append("<p class=\"summary\">Trulic tests one deliberate change at a time on a copy of the rule.</p>");
        if (variants.Count > 1)
            html.Append("<p>").Append(ChangeCounts(DocMutationCounts.Of(variants))).Append("</p>");
        for (var i = 0; i < variants.Count; i++)
        {
            if (i == 1 && variants.Count > 2)
                html.Append("<details class=\"fold more-changes\"><summary>Show ").Append(variants.Count - 1).Append(" more changes</summary>");
            var variant = variants[i];
            html.Append("<article class=\"change\"><strong>").Append(Edit(variant)).Append("</strong>")
                .Append("<p class=\"change-result\">").Append(ResultOfChange(variant.Verdict)).Append("</p>");
            if (variant.Verdict == DocMutationVerdict.EquivalentByExhaustion && variant.Sampling is { } sample)
                html.Append("<p>").Append(sample.Compared).Append(" inputs compared.</p>");
            WriteExamples(html, variant);
            html.Append("</article>");
        }
        if (variants.Count > 2) html.Append("</details>");
        Block(at, at, html.Append("</section>").ToString());
    }

    private static string Edit(DocMutationVariant variant)
    {
        if (variant.Edit.Contains(DocRedaction.Placeholder)) return "Change details withheld";
        var occurrence = variant.Occurrence == 1 ? "" : $" · occurrence {variant.Occurrence}";
        return $"{ChangeName(variant)} <code>{Text(variant.Edit)}</code>{occurrence}";
    }

    private void WriteExamples(StringBuilder html, DocMutationVariant variant)
    {
        if (variant.CaughtBy is not { Count: > 0 } rows) return;
        var count = 0;
        foreach (var reference in rows)
        {
            if (links.Find(reference) is not { Row: { Example.Result: ClaimResult.Verified } row } destination) continue;
            if (count == 0) html.Append("<ul class=\"caught-examples\">");
            if (++count == 4) html.Append("<li><details class=\"fold more-catches\"><summary>More examples</summary><ul>");
            var input = InputBlock(row);
            var caller = reference.Target == variant.Subject ? "" : reference.Target + " · ";
            html.Append("<li>Input ").Append(Link(destination, caller + input));
            if (row.Expected is DocExpected.Compares { Op: DocComparison.Equal, Emits: null } comparison
                && comparison.Value is DocValue.Shown expected)
                html.Append(" · expected <strong>").Append(Text(expected.Text)).Append("</strong>");
            html.Append("</li>");
        }
        if (count > 3) html.Append("</ul></details></li>");
        if (count > 0) html.Append("</ul>");
    }
}
