using System.Text.Json;
using System.Text.Json.Nodes;
using Trulic.Cli.Inspection;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Verification;

namespace Trulic.Cli.Compare;

internal sealed record RevisionReview(string Decision, string? Status, string[] Reasons);
internal sealed record RevisionApproval(string Decision, string Status, string? Expectation, string[] Reasons);
internal sealed record RevisionInfo(string Source, string Signature, string[] DirectCallers, string Records,
    RevisionReview[] Reviews, RevisionApproval[] Approvals);
internal sealed record EvidenceChange(string Finding, string Title, IReadOnlyList<string> Details);
internal sealed record RevisionComparison(int Version, string Target, RevisionInfo Baseline, RevisionInfo Candidate,
    RevisionReplay Replay, string[] StructuralChanges, string[] WordingChanges, EvidenceChange[]? ProjectEvidence)
{
    internal static RevisionComparison Read(string baseline, string candidate, string target, CancellationToken token)
    {
        var before = Side.Load("baseline", baseline, target, token);
        var after = Side.Load("candidate", candidate, target, token);
        if (before.Item.Target != after.Item.Target)
            throw new InvalidDataException("Choose the same qualified rule in both projects.");
        var replay = RevisionReplay.Compare(before.Rule, after.Rule, token);
        var changes = new List<string>();
        var wording = new List<string>();
        if (before.Item.Signature != after.Item.Signature) changes.Add("Signature changed");
        if (before.Module.Rationale != after.Module.Rationale) wording.Add("Module rationale changed");
        if (before.Current.Contract.Description != after.Current.Contract.Description) wording.Add("Rule description changed");
        var old = before.Code();
        var now = after.Code();
        foreach (var name in old.Keys.Union(now.Keys).Order(StringComparer.Ordinal))
        {
            if (!old.TryGetValue(name, out var previous)) changes.Add("Added " + name);
            else if (!now.TryGetValue(name, out var next)) changes.Add("Removed " + name);
            else if (!previous.SequenceEqual(next)) changes.Add("Changed " + name);
        }
        EvidenceChange[]? evidence = null;
        if (before.Evidence is { } first && after.Evidence is { } second)
        {
            var comparison = DocsComparison.Of(first, second);
            evidence = [.. comparison.Entries.Select(e =>
                new EvidenceChange(e.Group == ComparisonGroup.Changed ? "changed claim" : DocJson.NameOf(e.Group), e.Title, e.Details))];
        }
        return new(1, before.Item.Target.Name, before.RecordsFor(after), after.RecordsFor(before), replay, [.. changes], [.. wording], evidence);
    }

    private sealed record Side(Declaration Item, DocModule Module, CurrentRule Current, SourceMap Map, RevisionRule Rule,
        RevisionInfo Info, DocsEvidence? Evidence, HashSet<string> Attached, List<RevisionApproval> Lost)
    {
        private bool HasOtherTargets(string decision) => Map.Docs.Decisions.Any(d =>
            d.Id == decision && d.Targets.Any(t => !Current.Matches(Item.Target, t)));

        internal RevisionInfo RecordsFor(Side other)
        {
            // A removed example can be the last link to a decision that still applies elsewhere.
            var prior = other.Info.Approvals.Where(a => a.Status != "notApproved" && a.Expectation is not null)
                .Select(a => (a.Decision, a.Expectation)).ToHashSet();
            var losses = Lost.Where(a => prior.Contains((a.Decision, a.Expectation)) ||
                Attached.Contains(a.Decision) && !HasOtherTargets(a.Decision) && !other.HasOtherTargets(a.Decision)).ToArray();
            var relevant = Attached.Union(losses.Select(a => a.Decision)).ToHashSet(StringComparer.Ordinal);
            return Info with
            {
                Reviews = [.. Info.Reviews.Where(r => relevant.Contains(r.Decision))],
                Approvals = [.. Info.Approvals, .. losses],
            };
        }

        internal Dictionary<string, string[]> Code() => Map.Docs.Code.GroupBy(c => c.Name)
            .ToDictionary(g => g.Key, g => g.Select(c => $"{c.Kind}:{c.Digest}:{string.Join(',', c.Uses)}:{string.Join(',', c.Signature)}").ToArray());

        internal static Side Load(string side, string directory, string target, CancellationToken token)
        {
            var path = Path.Combine(Path.GetFullPath(directory, CommandInput.StartDirectory), TrulicProjectConfigLoader.FileName);
            if (!File.Exists(path)) throw new InvalidDataException($"No trulic.json in the {side} directory.");
            var root = TrulicRoot.Open(path);
            var runs = new List<VerifyRun>();
            var map = SourceMap.Read(root, true, token, runs);
            var item = map.Select(target);
            var selected = item.Target;
            if (selected.Kind is not ("function" or "transition")) throw new InvalidDataException("Choose a pure function or transition.");
            var run = runs.Single(r => r.ModuleFiles.ContainsKey(selected.Module));
            var module = map.Docs.Modules.Single(m => m.Name == selected.Module);
            var current = new CurrentRule(item, module, map.Declarations);
            var links = map.Docs.Decisions.Where(d => !d.Restricted && d.Id is not null)
                .SelectMany(d => d.Targets.Where(t => current.Matches(selected, t)).Select(t => (d.Id, t.Location))).ToHashSet();
            var guide = GuideEvidence.Read(root, map.Docs);
            var records = guide.State;
            var reviews = new List<RevisionReview>();
            var approvals = new List<RevisionApproval>();
            var losses = new List<RevisionApproval>();
            var approved = new Dictionary<DocDecisionLocation, string[]>();
            DocsEvidence? evidence = null;
            if (guide.Artifact is { } artifact)
            {
                try
                {
                    evidence = DocsEvidence.Read(Path.Combine(guide.Folder, "docs.json"), JsonSerializer.SerializeToElement(artifact));
                    foreach (var decision in (artifact["decisions"] as JsonArray ?? []).OfType<JsonObject>())
                    {
                        if (decision["id"]?.GetValue<string>() is not { } id) continue;
                        var targets = (decision["targets"] as JsonArray ?? []).OfType<JsonObject>().Where(t =>
                            t["location"]?.Deserialize<DocDecisionLocation>(DocJson.Options) is { } loc &&
                            links.Contains((id, loc)));
                        var review = decision["review"];
                        reviews.Add(new(id, (string?)review?["status"], review?["reasons"]?.Deserialize<string[]>() ?? []));
                        foreach (var t in targets)
                        {
                            if (t["example"]?["approval"] is not { } a || (string?)a["status"] is not { } status) continue;
                            var text = (string?)a["text"] ?? (string?)t["example"]?["text"];
                            approvals.Add(new(id, status, text, a["reasons"]?.Deserialize<string[]>() ?? []));
                            if (status != "approved") continue;
                            var location = t["location"]!.Deserialize<DocDecisionLocation>(DocJson.Options)!;
                            approved[location] = [.. approved.GetValueOrDefault(location) ?? [], id];
                        }
                        foreach (var lost in (decision["lostApprovals"] as JsonArray ?? []).OfType<JsonObject>())
                            losses.Add(new(id, "lost", (string?)lost["text"], [(string)lost["reason"]!]));
                    }
                }
                catch (Exception ex) when (ex is UnusableDocsException or JsonException or InvalidOperationException or ArgumentException or FormatException)
                {
                    evidence = null;
                    records = "unavailable";
                    reviews.Clear();
                    approvals.Clear();
                    losses.Clear();
                    approved.Clear();
                }
            }
            var info = new RevisionInfo(map.Docs.Revision!.SourceDigest, item.Signature,
                [.. map.Index.Callers(selected).Select(c => c.Name)], records, [.. reviews], [.. approvals]);
            return new(item, module, current, map, new(side, run, selected.Module, selected.Owner, selected.Key, approved), info, evidence,
                links.Select(t => t.Id!).ToHashSet(StringComparer.Ordinal), losses);
        }
    }
}
