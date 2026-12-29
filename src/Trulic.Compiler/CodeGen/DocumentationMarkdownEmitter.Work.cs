using System.Text;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

public static partial class DocumentationMarkdownEmitter
{
    private const int ListedWeakRules = 10;

    private static void WriteWeakEvidence(StringBuilder sb, DocSystem docs, bool hasJson)
    {
        if (docs.WeakEvidence is not { } weak) return;
        sb.Append("\n## Weakest evidence\n\n")
          .Append("The build checked these rules least. Start with the first.\n\n");
        if (weak.Rules.Count > 0)
            sb.Append("| Rule | What is weak | Next step |\n| --- | --- | --- |\n");
        foreach (var rule in weak.Rules.Take(ListedWeakRules))
        {
            sb.Append("| ").Append(RuleLink(docs, rule)).Append(" | ").Append(EscapeInline(rule.Detail));
            if (rule.Edit is { } edit) sb.Append(" · ").Append(InlineCode(TableCell(edit)));
            sb.Append(" | ").Append(rule.NextStep);
            if (rule.Row is { } row) sb.Append(" · ").Append(InlineCode(TableCell(row)));
            sb.Append(" |\n");
        }
        var more = weak.Rules.Count - ListedWeakRules;
        if (more > 0)
            sb.Append($"\n{more} more {(more == 1 ? "rule" : "rules")}{(hasJson ? " in [docs.json](docs.json)" : "")}. ")
              .Append("The **Verification work** section of each module page gives the details.\n");
        if (weak.Protected > 0)
            sb.Append($"\nThe list leaves out {weak.Protected} protected {(weak.Protected == 1 ? "rule" : "rules")}.\n");
    }

    private static string RuleLink(DocSystem docs, DocWeakRule rule)
    {
        var name = rule.Rule[(rule.Module.Length + 1)..].Split('.')[0];
        var target = docs.Modules.First(m => m.Name == rule.Module).DeclarationLinks.Select(links => links.Target)
            .FirstOrDefault(t => t.Name == name);
        return target is null ? InlineCode(rule.Rule) : $"[{InlineCode(rule.Rule)}]({target.Module}.md#{target.Anchor})";
    }

    private static void WriteWorkTotals(StringBuilder sb, DocWorkTotals work, StringBuilder details)
    {
        if (work.Searches > 0)
        {
            sb.Append($"- Exploration · questions {work.Searches}, failures {work.Failures}, unresolved {work.Unresolved}"
                + (work.Unchecked == 0 ? "." : $", of which {work.Unchecked} checked no input."));
            if (work.HiddenSearches > 0)
                sb.Append($" Protected questions {work.HiddenSearches}.");
            sb.Append('\n');
            if (work.Searches > work.HiddenSearches)
            {
                if (work.HiddenSearches > 0)
                    details.Append("- These exploration counts cover disclosed questions only.\n");
                details.Append($"- Inputs from the budget {work.Spent}. Evaluator calls {work.Evaluations}, emitted calls {work.Emitted}, reused observations {work.Reused}.\n");
                details.Append($"- Engine agreements {work.Agreements}, shared defects {work.SharedDefects}, disagreements {work.Disagreements}. Lost inputs {work.Lost}.\n");
            }
        }
        else sb.Append("- No exploration results.\n");
        if (work.Samples > 0)
            details.Append($"- Claim samples {work.Samples} · evaluator calls {work.SampleExecutions}, reused observations {work.SampleReuses}.\n");
    }

    private static void WriteWork(Page page, DocVerificationWork work)
    {
        if (work.Claims.Count == 0 && work.Totals.Searches == 0) return;
        var sb = page.Builder;
        var details = page.Reader is null ? sb : new StringBuilder();
        sb.Append("## Verification work\n\n");
        var start = sb.Length;
        foreach (var search in work.Searches.Where(s => s.Failed)) WriteSearch(sb, details, search);
        if (work.HiddenFailures > 0) sb.Append($"- Protected questions with confirmed failures {work.HiddenFailures}.\n");
        foreach (var claim in work.Claims.OrderBy(c => c.Verdict is ClaimResult.Proven && c.IndependentCheck == "Confirmed"))
        {
            sb.Append($"- {InlineCode(claim.Target)} at {claim.Line}:{claim.Column} · {claim.Verdict.Label()}.");
            if (claim.IndependentCheck is { } check)
                sb.Append(" Independent check ").Append(check switch
                {
                    "NotRun" => "could not confirm an input",
                    "EmptyDomain" => "found an empty domain",
                    "Disputed" => "disputes the solver result",
                    _ => "confirms the solver result on the inputs it checked",
                }).Append('.');
            else if (claim.Sample is not null) sb.Append(" The solver declined this claim.");
            if (claim.Withheld) sb.Append(" Check details withheld.");
            if (claim.SolverInputs is { } replayed)
                foreach (var assertion in replayed)
                    sb.Append($" The evaluator confirmed a solver input for assertion {assertion}.");
            if (claim.Limitation is { } limitation) sb.Append(' ').Append(EscapeInline(limitation)).Append('.');
            if (claim.Reason is { } reason)
                sb.Append(' ').Append(reason switch
                {
                    "OutOfModuleCall" => "The solver cannot see the called rule in this module",
                    "ExternTaint" => "The result depends on host code",
                    "SolverIncomplete" => "The solver could not decide the claim",
                    "RefusedOperator" => "The solver does not support an operation in this claim",
                    "OperationalResourceFailure" => "The check reached a resource limit",
                    "ToolchainDisagreement" => "The evaluator and solver disagree",
                    _ => InlineCode(reason),
                }).Append('.');
            if (claim.Sample is { } sample)
            {
                sb.Append($" Sample attempts {sample.Attempts}, excluded {sample.Excluded}, lost {sample.Lost}.");
                sb.Append(" Completed checks per assertion ").Append(string.Join(", ", sample.Accepted.Select((n, i) => $"#{i + 1} = {n}"))).Append('.');
                if (details != sb) details.Append($"- {InlineCode(claim.Target)} at {claim.Line}:{claim.Column}.");
                details.Append($" Evaluator calls {sample.Executions}, reused observations {sample.Reused}.");
                if (details != sb) details.Append('\n');
            }
            sb.Append('\n');
        }
        foreach (var search in work.Searches.Where(s => !s.Failed).OrderByDescending(s => s.Unresolved))
            WriteSearch(sb, details, search);
        WriteWorkTotals(sb, work.Totals, details);
        if (work.Searches.Count > 0)
            sb.Append("\nExploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.\n");
        sb.Append('\n');
        page.Part(start, "verification-work");
        if (details != sb && details.Length > 0)
        {
            var measurements = sb.Length;
            sb.Append(details).Append('\n');
            page.Reader!.Fold(measurements, sb.Length, "How Trulic checked the inputs", "evidence");
        }
    }

    private static void WriteSearch(StringBuilder sb, StringBuilder details, DocSearch s)
    {
        var start = sb.Length;
        sb.Append("- ").Append(InlineCode(s.Target));
        if (s.Assertion is { } row) sb.Append($" claim at {s.Line}:{s.Column}, assertion {row} bindings");
        else sb.Append(" arguments");
        if (details != sb) details.Append(sb.ToString(start, sb.Length - start)).Append('.');
        if (s.Finding is { } finding) sb.Append(" · **").Append(finding).Append("**");
        if (s.Failure is { } failure) sb.Append(" · ").Append(EscapeInline(failure));
        if (s.Input is { Length: > 0 } input) sb.Append(" · ").Append(InlineCode(input));
        foreach (var step in s.OriginalHistory)
            sb.Append(" · ").Append(InlineCode(step.Input + " · " + RouteText.Description(step.Observation, null)));
        if (s.ProofControl) sb.Append(" · proof control on prior inputs only");
        else if (s.Stop != "Unavailable") sb.Append(" · ").Append(s.Focus switch
        {
            "SolverGap" => "unresolved claim",
            "MissedOutcome" => "missed outcome",
            "Survivor" => "surviving variant",
            "Changed" => "changed rule",
            "History" => "multi-step history",
            "Disagreement" => "prior disagreement",
            _ => "routine check",
        });
        sb.Append(" · ").Append(s.Stop switch
        {
            "Exhausted" => "checked the full admitted domain",
            "Empty" => "no input in the domain passed admission",
            "Budget" when s.ProofControl => "checked only the available bindings",
            "Budget" => "reached the input budget",
            "Incomplete" => "incomplete search",
            _ => "search unavailable",
        }).Append('.');
        if (s.Reason is not null) sb.Append(" Reason · ").Append(EscapeInline(s.Reason)).Append('.');
        if (s.Checked == 0 && s.Assertion is not null) sb.Append(" No assertion check completed.");
        if (s.Population is { } population) sb.Append($" Population {population} before admission.");
        sb.Append($" Distinct inputs {s.Inputs} of {s.Budget}, checked {s.Checked}, excluded {s.Excluded}, lost {s.Lost}.");
        if (s.FilterDefects > 0) sb.Append($" Filter defects {s.FilterDefects}.");
        if (s.Withheld) sb.Append(" Input details withheld.");
        if (details != sb) sb.Append('\n');
        details.Append($" Evaluator calls {s.Evaluations}.");
        if (s.Engines == "both")
            details.Append($" Emitted calls {s.Emitted}, agreements {s.Agreements}, shared defects {s.SharedDefects}, disagreements {s.Disagreements}.");
        else details.Append(" Evaluator only.");
        if (s.Reused > 0) details.Append($" Reused observations {s.Reused}.");
        if (s.Sources.Count > 0)
            details.Append(" Sources ").Append(string.Join(", ", s.Sources.Select(p => $"{p.Key} {p.Value}"))).Append('.');
        details.Append($" Independent draws {s.Independent}. Generator {s.Generator}, seed ").Append(s.Seed?.ToString() ?? "withheld").Append('.');
        details.Append('\n');
    }
}
