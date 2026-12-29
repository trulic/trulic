using System.Text.Json;
using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;

namespace Trulic.Cli.Inspection;

internal sealed record Guide(string State, string? Reason, string? Link);
internal sealed record Example(string Name, int Row, string Input, string Expected, string? Result, string? Execution, string? Observed);
internal sealed record Question(string QuestionText, string Input, string Execution, string Observed, string? Link);
internal sealed record Expectation(string? Text, string? Execution, string? Observed, string? Approval, string? ApprovedText);
internal sealed record Decision(string? Id, string? Question, string Status, string? Answer, string? Review,
    string[] Reasons, Expectation[] Expectations, DocLostApproval[] LostApprovals, bool? MissingExpectation);
internal sealed record Obligations(DocObligations? Authored, string[] Required, string[]? Missing, DocCoverageCounts? Coverage);

internal sealed record RuleView(int Version, Target Target, BuildStamp Revision, Contract Contract, Guide Guide,
    Target[]? Callers, HostScope? Host, RulePaths? Paths, Example[]? Examples, int? ProtectedExamples,
    Obligations? Obligations, DocMutationCounts? Mutation, Decision[]? Decisions, Question[]? Questions)
{
    internal static RuleView Read(TrulicRoot root, SourceMap map, Declaration item, ShowOptions options, HostScope? host)
    {
        var target = item.Target;
        var module = map.Docs.Modules.Single(m => m.Name == target.Module);
        var source = new CurrentRule(item, module, map.Declarations);
        var guide = GuideEvidence.Read(root, map.Docs);
        try { return Project(guide); }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or FormatException or ArgumentException or IndexOutOfRangeException)
        {
            return Project(new("unavailable", "Cannot read the guide evidence. Run 'trulic compile'.", null, guide.Folder));
        }

        RuleView Project(GuideEvidence evidence)
        {
            var artifact = evidence.Artifact;
            var page = Items(artifact, "modules").SingleOrDefault(m => (string?)m["name"] == module.Name);
            if (artifact is not null && page is null) throw new JsonException();
            var outcome = map.Index.EvidenceTarget(target);
            var measured = outcome is null ? null : Items(page, "outcomeOwners")
                .SingleOrDefault(o => (string?)o["target"] == outcome)?["evidence"];
            JsonNode? section = source.Section is null ? null : Items(page, source.Section)
                .SingleOrDefault(s => (string?)s["name"] == (target.Owner ?? target.Key));
            if (target.Owner is not null) section = section?["transitionGraph"];
            var examples = source.Examples.Select(row =>
            {
                var result = section?["verifications"]?[row.Block - 1]?["assertions"]?[row.Row - 1]?["example"];
                return new Example(row.Name, row.Row, row.Input, row.Expected, (string?)result?["result"]?["kind"],
                    (string?)result?["execution"], (string?)result?["observed"]);
            }).ToArray();
            var view = options.Review;
            var callers = options.Callers || view || host is not null;
            Obligations? obligations = null;
            if (options.Obligations || view)
            {
                var outcomes = measured?["outcomes"]?.Deserialize<DocOutcomeEvidence[]>(DocJson.Options);
                if (outcomes?.Any(o => o?.Id is null) == true) throw new JsonException();
                obligations = new(source.Obligations, source.Required,
                    outcomes?.Where(o => o.Owed).Select(o => $"{o.Id.Kind} #{o.Id.Ordinal + 1} ({o.Obligation})").ToArray(),
                    measured?["coverage"]?.Deserialize<DocCoverageCounts>(DocJson.Options));
            }
            var link = target.Kind == "module" ? "" : source.CommandIndex is { } number
                ? $"/{source.Section}/{target.Owner}/command/{target.Key.Split('(')[0]}/{number}"
                : target.Owner is not null ? $"/{source.Section}/{target.Owner}/command/{ReaderPage.CommandId(target.Key)}"
                : module.DeclarationLinks.FirstOrDefault(l => l.Target.Kind == target.Kind && l.Target.Name == target.Key)?.Target.Anchor;
            string? Link(string? anchor) => anchor is null || item.Paths?.Production.Reason is not null ? null :
                evidence.Link(module.Name + ".md", anchor) ?? evidence.Link("index.html", "m-" + module.Name + anchor);
            var decisions = map.Docs.Decisions.Where(d => !d.Restricted && d.Targets.Any(t =>
                source.Locations.Contains(t.Location) || (target.Owner is null && t.Location.Module == target.Module &&
                    (target.Kind == "module" || t.Declaration == target.Key))));
            var questions = Items(page, "policyQuestions").Where(q =>
                (string?)q["rule"]?["kind"] == (target.Owner is null ? target.Kind : source.Section switch
                {
                    "entities" => "entity", "shapes" => "shape", "unions" => "union", _ => null,
                }) &&
                (string?)q["sourceDigest"] == item.Revision.SourceDigest &&
                (string?)q["rule"]?["name"] == (target.Owner ?? target.Key) &&
                (string?)q["command"] == (target.Owner is null ? null : target.Key) &&
                (string?)q["rule"]?["module"] == target.Module);
            return new(1, target, item.Revision, source.Contract, new(evidence.State, evidence.Reason, Link(link)),
                callers ? map.Index.Callers(target) : null, host, item.Paths,
                options.Examples || view ? examples : null, source.Protected ? item.VerificationExamples : null,
                obligations, options.Mutation || view ? measured?["mutation"]?.Deserialize<DocMutationCounts>(DocJson.Options) : null,
                view ? [.. decisions.Select(d => DecisionFor(d, artifact))] : null,
                view ? [.. questions.Select(q => new Question(Required(q, "question"), Required(q, "input"),
                    Required(q, "execution"), Required(q, "observed"), Link((string?)q["anchor"])))] : null);
        }
    }

    private static string Required(JsonNode obj, string key) => (string?)obj[key] ?? throw new JsonException();

    private static IEnumerable<JsonObject> Items(JsonNode? parent, string key) =>
        parent?[key] is JsonArray array ? array.OfType<JsonObject>() : [];

    private static Decision DecisionFor(DocDecision decision, JsonNode? artifact)
    {
        var saved = Items(artifact, "decisions").SingleOrDefault(d => (string?)d["id"] == decision.Id);
        var lost = saved?["lostApprovals"]?.Deserialize<DocLostApproval[]>(DocJson.Options) ?? [];
        if (lost.Any(item => item is null)) throw new JsonException();
        var examples = Items(saved, "targets").Select(t => t["example"]).OfType<JsonObject>();
        return new(decision.Id, decision.Question, DocJson.NameOf(decision.Status),
            decision.Fields.FirstOrDefault(f => f.Kind == "decision")?.Text, (string?)saved?["review"]?["status"],
            saved?["review"]?["reasons"]?.Deserialize<string[]>() ?? [],
            [.. examples.Select(e => new Expectation((string?)e["text"], (string?)e["execution"], (string?)e["observed"],
                (string?)e["approval"]?["status"], (string?)e["approval"]?["text"]))],
            lost,
            (bool?)saved?["missingExpectation"] ?? decision.MissingExpectation);
    }
}
