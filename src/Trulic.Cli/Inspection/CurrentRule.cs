using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;

namespace Trulic.Cli.Inspection;

internal sealed record SourceExample(string Name, int Block, int Row, string Input, string Expected);
internal sealed record Assertion(string Text, string[] ExcludesRejectionsFrom);
internal sealed record SourceClaim(int Index, string Name, string Scope, Assertion[] Assertions);
internal sealed record Fact(string Name, string Arrow, Check[] Checks);
internal sealed record Check(string Condition, string Rejects);
internal sealed record Route(string From, string To, string? When, Check[] Checks, string[] Emits);
internal sealed record Contract(string Signature, string? Description, string[] Body, Fact[] Facts, Check[] Checks, Route[] Routes, string[] Otherwise, string[] Members);

internal sealed class CurrentRule
{
    internal Contract Contract { get; }
    internal List<SourceExample> Examples { get; } = [];
    internal List<SourceClaim> Claims { get; } = [];
    internal HashSet<DocDecisionLocation> Locations { get; } = [];
    internal DocObligations? Obligations { get; }
    internal string? Section { get; }
    internal string? CommandAnchor { get; }
    internal string[] Required { get; } = [];
    internal int? ProtectedClaims { get; }

    internal string? Anchor(Target target, DocModule module) => target.Kind == "module" ? "" : target.Owner is not null
        ? CommandAnchor ?? $"/{Section}/{target.Owner}/command/{ReaderPage.CommandId(target.Key)}"
        : module.DeclarationLinks.FirstOrDefault(l => l.Target.Kind == target.Kind && l.Target.Name == target.Key)?.Target.Anchor;

    internal bool Matches(Target target, DocDecisionTarget link) =>
        Locations.Contains(link.Location) || target.Owner is null && link.Location.Module == target.Module &&
        (target.Kind == "module" || link.Declaration == target.Key && link.OnValue == (target.Kind is "function" or "const"));

    internal CurrentRule(Declaration item, DocModule module, List<Declaration> all)
    {
        var target = item.Target;
        var name = target.Owner ?? target.Key;
        var function = target.Kind == "function" ? module.Functions.Single(f => f.Name == name) : null;
        var alias = target.Kind == "alias" ? module.Types.Single(t => t.Name == name) : null;
        var entity = target.Kind is "entity" or "transition" ? module.Entities.FirstOrDefault(e => e.Name == name) : null;
        var shape = target.Kind is "shape" or "transition" ? module.Shapes.FirstOrDefault(e => e.Name == name) : null;
        var union = target.Kind is "union" or "transition" ? module.Unions.FirstOrDefault(e => e.Name == name) : null;
        Section = entity is not null ? "entities" : shape is not null ? "shapes" : union is not null ? "unions"
            : function is not null ? "functions" : alias is not null ? "types" : null;
        var graph = entity?.TransitionGraph ?? shape?.TransitionGraph ?? union?.TransitionGraph;
        Obligations = function?.Obligations;
        ProtectedClaims = function?.Protected?.ForallClaims.Sum(c => c.Count);
        var routes = new List<Route>();
        string? description = function?.Docs ?? alias?.Docs ?? entity?.Docs ?? shape?.Docs ?? union?.Docs;
        var otherwise = new List<string>();
        if (graph is not null && target.Owner is not null)
        {
            description = graph.Notes.FirstOrDefault(n => n.Command == target.Key)?.Docs;
            foreach (var edge in graph.Transitions.Where(e => e.Name == target.Key && e.Destination is not null))
            {
                Locations.UnionWith(edge.DecisionTargets);
                routes.Add(new(edge.Pattern ?? edge.From, edge.Destination!, edge.When, Checks(edge.Checks), [.. edge.Emits.Select(e => e.Expression)]));
            }
            foreach (var (command, index) in graph.Commands.Select((c, i) => (c, i)).Where(x => x.c.Key == target.Key))
            {
                CommandAnchor = command.Anchor($"/{Section}/{name}", index);
                description = command.Docs;
                foreach (var arrow in command.Arrows)
                {
                    Locations.UnionWith(arrow.DecisionTargets);
                    var destination = arrow.Unchanged ? "unchanged" :
                        "with { " + string.Join(", ", arrow.With.Select(v => $"{v.Path}: {v.Value}")) + " }";
                    routes.Add(new(arrow.Any ? "_" : string.Join(", ", arrow.From), destination, arrow.When, Checks(arrow.Checks), [.. arrow.Emits.Select(e => e.Expression)]));
                }
                if (command.Otherwise is { } rejection) otherwise.Add($"otherwise rejects {rejection}");
            }
            if (!graph.WholeRecord)
                otherwise.AddRange(graph.Otherwise.Where(o => o.Name == target.Key).Select(o => $"{o.From} rejects {o.Rejects}"));
            var coverage = entity?.TransitionCoverage ?? shape?.TransitionCoverage ?? union?.TransitionCoverage;
            var cells = coverage?.Cells.Where(c => c.Command == target.Key).ToArray() ?? [];
            Required = [.. cells.SelectMany(c => c.Arrows.Where(a => a.RequiresEvidence)
                .Select(a => $"{c.State} => {a.To}" + (a.When is null ? "" : $" when {a.When}")))];
            if (cells.Any(c => !c.Allowed || c.Otherwise is null && c.Arrows.All(a => a.When is not null)) ||
                graph.WholeRecord && otherwise.Count == 0 && routes.All(r => r.When is not null))
                otherwise.Add("NotAllowed when no arrow applies");
        }
        var members = all.Where(d => d.Target.Module == module.Name &&
            (target.Kind == "module" || (target.Kind is "entity" or "shape" or "union" && d.Target.Owner == name)));
        var facts = graph is not null && target.Owner is null
            ? graph.Handles.SelectMany(group => group.Members.SelectMany(fact =>
                fact.Arrows.Select(arrow => new Fact($"{group.Union}.{fact.Text}", arrow.Text, Checks(arrow.Checks))))).ToArray()
            : [];
        Contract = new(item.Signature, description, Body(function?.Rule), facts,
            target.Owner is null ? Checks(function?.Checks ?? alias?.Checks ?? entity?.Checks ?? shape?.Checks ?? []) : [],
            [.. routes], [.. otherwise], [.. members.Select(d => d.Signature)]);
        var blocks = graph?.Verifications ?? function?.Verifications ?? alias?.Verifications ?? [];
        for (var b = 0; b < blocks.Count; b++)
        {
            var block = blocks[b];
            for (var r = 0; r < block.Assertions.Count; r++)
            {
                var row = block.Assertions[r];
                if (target.Owner is not null && row.CommandKey != target.Key) continue;
                if (block.DecisionTarget is { } claimLocation) Locations.Add(claimLocation);
                if (row.DecisionTarget is { } location) Locations.Add(location);
                Examples.Add(new(block.Name, b + 1, r + 1, DocumentationMarkdownEmitter.InputBlock(row),
                    DocumentationMarkdownEmitter.FormatExpected(row.Expected)));
            }
        }

        var claims = graph?.ForallClaims ?? function?.ForallClaims ?? [];
        for (var index = 0; index < claims.Count; index++)
        {
            var claim = claims[index];
            var assertions = new List<Assertion>();
            for (var r = 0; r < claim.Assertions.Count; r++)
            {
                var row = claim.Assertions[r];
                if (target.Owner is not null && row.CommandKey != target.Key) continue;
                if (row.DecisionTarget is { } location) Locations.Add(location);
                var input = row.Expected is DocExpected.Law ? "" : DocumentationMarkdownEmitter.InputBlock(row) + " ";
                assertions.Add(new(input + DocumentationMarkdownEmitter.FormatExpected(row.Expected),
                    [.. claim.NarrowedBy.Where(c => c.Row == r + 1).Select(c => c.Target).Distinct(StringComparer.Ordinal)]));
            }
            if (assertions.Count == 0) continue;
            if (claim.DecisionTarget is { } at) Locations.Add(at);
            Claims.Add(new(index, claim.Name, claim.Scope, [.. assertions]));
        }

        Check[] Checks(IReadOnlyList<DocCheck> checks)
        {
            foreach (var check in checks)
                if (check.DecisionTarget is { } location) Locations.Add(location);
            return [.. checks.Select(c => new Check(c.Condition, c.Rejects))];
        }
    }

    private static string[] Body(DocRule? rule)
    {
        if (rule is null) return [];
        static string Text(DocValue value) => DocumentationMarkdownEmitter.ValueText(value);
        IEnumerable<string> lines = rule switch
        {
            DocRule.Formula f => [Text(f.Text)],
            DocRule.Source s => [Text(s.Body)],
            DocRule.Conditional c => [$"if {Text(c.Condition)} then {Text(c.Then)} else {Text(c.Else)}"],
            DocRule.Table t => [string.Join(", ", t.Columns.Select(Text)),
                .. t.Rows.Select(r => $"{string.Join(", ", r.Cells.Select(Text))} => {Text(r.Result)}")],
            DocRule.Cases c => [c.IsFold ? "fold " + Text(c.Subject) : Text(c.Subject), .. c.Arms.Select(a => Text(a.Pattern) +
                (a.Guard is null ? "" : $" when {Text(a.Guard)}") + $" => {Text(a.Result)}")],
            _ => [],
        };
        return [.. rule.Steps.Select(s => $"{s.Name} = {Text(s.Value)}"), .. lines];
    }
}
