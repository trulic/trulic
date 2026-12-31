using System.Text;
using Trulic.Compiler.Docs;
using static Trulic.Compiler.CodeGen.MarkdownHtml;

namespace Trulic.Compiler.CodeGen;

internal static class RouteText
{
    internal static string Result(DocRouteResult result) => result switch
    {
        DocRouteResult.Verified => "✓ Verified transition",
        DocRouteResult.VerifiedRejection => "↩ Verified rejection",
        DocRouteResult.RolledBack => "↶ Rolled back",
        DocRouteResult.Failed => "! Failed check",
        DocRouteResult.Unverified => "? Unverified example",
        _ => throw new ArgumentOutOfRangeException(nameof(result)),
    };

    private static IEnumerable<string> Labels(DocTransitionEdge edge)
    {
        if (edge.ExplorationFailed) yield return "! Exploration failure";
        else if (edge.FailureSteps.Count > 0) yield return "◇ Observed in a history";
        foreach (var kind in edge.Examples.Select(e => e.Kind).Distinct().OrderByDescending(k => k == DocRouteResult.Failed))
            yield return Result(kind);
        if (edge.Explored) yield return "◇ Explored transition";
        if (edge.ExploredRejection) yield return "⤺ Explored rejection";
        if (!edge.Explored && !edge.ExploredRejection && edge.FailureSteps.Count == 0 && edge.Examples.Count == 0)
            yield return "○ Declared · no recorded evidence";
    }

    internal static string Evidence(DocTransitionEdge edge) => string.Join(" · ", Labels(edge));
    internal static string Symbols(DocTransitionEdge edge) => string.Concat(Labels(edge).Select(label => label[0]).Distinct());

    internal static string Description(DocStepObservation step, DocAssertion? row)
    {
        var parts = new List<string>();
        if (step.Mismatch is { } path)
        {
            var mismatch = (row is null ? "Exploration failure · " : "First mismatch · ") + path;
            if (row?.Expected is DocExpected.Matches matches &&
                matches.Items.OfType<DocPatternItem.Field>().FirstOrDefault(f => f.Path == path)?.Value is DocValue.Shown expected)
                mismatch += " · expected " + expected.Text;
            if (step.MismatchValue is { } observed) mismatch += " · observed " + observed;
            parts.Add(mismatch);
        }
        if (step.Before is { } before) parts.Add("Before " + before);
        if (step.After is { } after) parts.Add("After " + after);
        if (step.Outcome is { } value) parts.Add(value);
        foreach (var field in step.Changes) parts.Add(field.Path + " = " + field.Value);
        if (step.Events.Count > 0) parts.Add("Events in order · " + string.Join(" → ", step.Events));
        return string.Join(" · ", parts);
    }
}

internal sealed partial class ReaderPage
{
    internal bool HasHistories { get; private set; }

    public void Histories(int at, DocTransitionGraph graph, DocSearch? search, IReadOnlyList<DocDecision> decisions, IReadOnlyList<string> diagrams)
    {
        var html = new StringBuilder();
        var histories = new StringBuilder();
        var choices = new StringBuilder();
        var steps = new Dictionary<DocEvidenceReference, (int History, int Step)>();
        var number = 0;
        var edges = graph.Transitions;
        var routes = edges.SelectMany((edge, i) => edge.Examples.Select(e => (e.Reference, Index: i)))
            .ToLookup(pair => pair.Reference, pair => pair.Index);
        void Begin(string title)
        {
            choices.Append($"<option value=\"{number}\">").Append(Text(title)).Append("</option>");
            histories.Append($"<section hidden data-history=\"{number}\"><h5>").Append(Text(title)).Append("</h5>");
        }
        void Step(int index, string input, string verdict, bool failed, DocStepObservation observation, DocAssertion? row, IEnumerable<int> selected)
        {
            histories.Append($"<div hidden data-step=\"{index}\" data-routes=\"{string.Join(" ", selected)}\"")
                .Append(failed ? " data-failure" : "").Append(" data-state=\"").Append(Attribute(observation.After ?? "")).Append("\">")
                .Append("<strong>Step ").Append(index).Append(" · ").Append(Text(verdict)).Append("</strong>")
                .Append("<p><code>").Append(Text(input)).Append("</code></p>");
            if (row is not null)
                histories.Append("<p>Expectation · ").Append(Text(DocumentationMarkdownEmitter.FormatExpected(row.Expected))).Append("</p>");
            histories.Append("<p>").Append(Text(RouteText.Description(observation, row))).Append("</p></div>");
        }
        foreach (var block in graph.Verifications)
        foreach (var group in block.Assertions.Where(a => a.History is not null).GroupBy(a => a.History!.FirstRow))
        {
            var recorded = group.TakeWhile(a => a.History?.Observation is not null && a.Example is not null).ToList();
            if (recorded.Count == 0) continue;
            Begin($"{block.Name} · row {group.Key}" + (recorded[0].StartKind == "assumed" ? " · assumed start" : ""));
            foreach (var row in recorded)
            {
                var history = row.History!;
                var example = row.Example!;
                steps[example.Reference] = (number, history.Step);
                Step(history.Step, DocumentationMarkdownEmitter.InputBlock(row), example.Result.Label()
                    + (example.Execution switch
                    {
                        DocExecution.Rejected => " · rejected",
                        DocExecution.Threw => " · threw an exception",
                        _ => "",
                    }),
                    example.Result is ClaimResult.Failed, history.Observation!, row, routes[example.Reference]);
            }
            histories.Append("</section>");
            number++;
        }
        var original = number;
        if (search is { OriginalHistory.Count: > 0 })
        {
            Begin("Original exploration failure");
            if (search.Input is { } input) histories.Append("<p><code>").Append(Text(input)).Append("</code></p>");
            for (var i = 0; i < search.OriginalHistory.Count; i++)
            {
                var step = search.OriginalHistory[i];
                var failed = i + 1 == search.OriginalHistory.Count;
                Step(i + 1, step.Input, (failed ? "Exploration failure" : "Explored") + (step.Rejected ? " · rejected" : ""),
                    failed, step.Observation, null, Enumerable.Range(0, edges.Count).Where(n => edges[n].FailureSteps.Contains(i + 1)));
            }
            histories.Append("</section>");
            number++;
        }
        var states = new StringBuilder();
        foreach (var state in graph.Reach is { Search: not DocReachSearch.NotRun } reach ? reach.States : [])
        {
            states.Append("<tr><td>");
            if (state.Route.Count > 0)
            {
                states.Append($"<button type=\"button\" data-open=\"{number}\" data-at=\"{state.Route.Count}\" data-reached=\"").Append(Attribute(state.State))
                    .Append("\">").Append(Text(state.State)).Append("</button>");
                Begin($"How {state.State} occurs" + (state.Start is { } start ? " from " + start : ""));
                for (var i = 0; i < state.Route.Count; i++)
                    Step(i + 1, state.Route[i].Input, "Replayed", false, state.Route[i].Observation, null,
                        Enumerable.Range(0, edges.Count).Where(n => edges[n].ReachSteps.Contains((state.State, i + 1))));
                histories.Append("</section>");
                number++;
            }
            else states.Append(Text(state.State));
            states.Append("</td><td>").Append(string.Concat(state.Phrase().Select(part => part.Code ? "<code>" + Text(part.Text) + "</code>" : Text(part.Text)))).Append("</td></tr>");
        }
        if (diagrams.Count == 0 && choices.Length == 0) return;
        HasHistories = true;
        html.Append("<section class=\"journey\"><div class=\"journey-view\">");
        if (diagrams.Count > 1) html.Append("<div>");
        foreach (var diagram in diagrams) html.Append("<pre class=\"mermaid\">").Append(Text(diagram)).Append("</pre>");
        if (diagrams.Count > 1) html.Append("</div>");
        html.Append("<div class=\"inspect-route\">");
        if (edges.Count > 0) html.Append("<p class=\"choose-route\">Select an arrow or a route in the table.</p>");
        var table = new StringBuilder("<table><caption>Routes and evidence</caption><thead><tr><th>Command or fact</th><th>From → To</th><th>Evidence</th></tr></thead><tbody>");
        for (var i = 0; i < edges.Count; i++)
        {
            var edge = edges[i];
            var label = edge.Name + (edge.Pattern is null ? "" : " from " + edge.Pattern)
                + (edge.When is null ? "" : " when " + edge.When);
            var title = label + " · " + edge.From + " → " + edge.To;
            var verdict = edge.ExplorationFailed || edge.Examples.Any(e => e.Kind == DocRouteResult.Failed) ? "failed"
                : edge.Examples.Any(e => e.Kind is DocRouteResult.Verified or DocRouteResult.VerifiedRejection) ? "verified" : null;
            table.Append($"<tr><td><button type=\"button\" data-route=\"{i}\"")
                .Append(verdict is null ? "" : $" data-verdict=\"{verdict}\"").Append(" aria-label=\"").Append(Attribute(title)).Append("\">")
                .Append(Text(label)).Append("</button></td><td>").Append(Text(edge.From + " → " + edge.To))
                .Append("</td><td>").Append(Text(RouteText.Evidence(edge))).Append("</td></tr>");
            html.Append($"<section hidden data-detail=\"{i}\"><h5>").Append(Text(title)).Append("</h5><p>")
                .Append(Text(RouteText.Evidence(edge))).Append("</p>");
            if ((edge.Because ?? edge.TransitionBecause) is { } reason) html.Append("<p>").Append(Text(reason)).Append("</p>");
            var locations = new HashSet<DocDecisionLocation>(edge.DecisionTargets);
            foreach (var check in edge.Checks)
            {
                html.Append("<p>Requires ").Append(Text(check.Condition)).Append(" · otherwise rejects ").Append(Text(check.Rejects)).Append("</p>");
                if (check.DecisionTarget is { } checkAt) locations.Add(checkAt);
            }
            foreach (var item in edge.Examples.Select(e => (Example: e, Link: links.Find(e.Reference)))
                .Where(e => e.Link?.Row is not null).OrderBy(e => e.Link!.Block).ThenBy(e => e.Link!.Index))
            {
                var link = item.Link!;
                if (link.Row!.DecisionTarget is { } rowAt) locations.Add(rowAt);
                if (link.Block > 0 && link.Block <= graph.Verifications.Count
                    && graph.Verifications[link.Block - 1] is { DecisionTarget: { } blockAt } block
                    && block.Assertions.Contains(link.Row)) locations.Add(blockAt);
                html.Append("<p>");
                if (steps.TryGetValue(item.Example.Reference, out var step))
                {
                    html.Append($"<button type=\"button\" data-open=\"{step.History}\" data-at=\"{step.Step}\"")
                        .Append(item.Example.Kind == DocRouteResult.Failed ? " data-failed" : "").Append('>')
                        .Append(Text(RouteText.Result(item.Example.Kind))).Append(" · step ").Append(step.Step).Append("</button> ");
                }
                else
                    html.Append(Text(RouteText.Result(item.Example.Kind))).Append(" · ");
                html.Append("<a href=\"#").Append(Attribute("m-" + link.Module + link.Anchor)).Append("\">")
                    .Append(Text(link.Text)).Append("</a></p>");
            }
            if (edge.FailureSteps.Count > 0)
                html.Append($"<button type=\"button\" data-open=\"{original}\" data-at=\"{edge.FailureSteps[0]}\" {(edge.ExplorationFailed ? "data-failed" : "")}>Original exploration failure</button>");
            foreach (var decision in decisions.Where(d => !d.Restricted && d.Targets.Any(t => locations.Contains(t.Location))))
                html.Append("<p><a href=\"#decisions/decision/").Append(Attribute(decision.Id!)).Append("\">").Append(Text(decision.Question!)).Append("</a></p>");
            html.Append("</section>");
        }
        if (choices.Length > 0)
            html.Append("<label>History <select><option value=\"\">Choose a history</option>").Append(choices)
                .Append("</select></label><div class=\"walk\" hidden><div aria-live=\"polite\">").Append(histories)
                .Append("</div><div class=\"walk-controls\"><button type=\"button\" data-prev>Previous</button>")
                .Append("<button type=\"button\" data-next>Next</button><button type=\"button\" data-first>First failure</button></div></div>");
        html.Append("</div></div>");
        if (states.Length > 0)
            html.Append("<table><caption>States that can occur</caption><thead><tr><th>State</th><th>Shortest history</th></tr></thead><tbody>")
                .Append(states).Append("</tbody></table>");
        if (edges.Count > 0) html.Append(table).Append("</tbody></table>");
        Block(at, at, html.Append("</section>").ToString());
    }
}
