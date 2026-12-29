using Trulic.Compiler.Config;

namespace Trulic.Compiler.Docs;

/// <summary>One workspace member's docs: its folder relative to the workspace, with <c>/</c> between segments, and
/// the docs its own run built, under its own settings.</summary>
public sealed record DocMemberBuild(string Project, DocBuild Build);

public static partial class DocSystemBuilder
{
    public static string WorkspaceSourceDigest(IEnumerable<string> memberDigests) => Digest.OfParts(memberDigests);

    /// <summary>The docs of a workspace (ADR-0050): every member's modules as the member's own build rendered them,
    /// each with the member that declares it, and the links one member's modules make to another's. A module name
    /// is unique in a workspace, so a module keys its links.</summary>
    public static DocSystem Merge(
        IReadOnlyList<DocMemberBuild> members,
        IReadOnlyDictionary<string, string> trackers,
        DocBuildStatus? buildStatus = null)
    {
        if (members is null) throw new ArgumentNullException(nameof(members));
        var inbound = members.SelectMany(member => member.Build.Linked).ToLookup(module => module.Name, StringComparer.Ordinal);
        var modules = new List<DocModule>();
        foreach (var member in members)
        {
            foreach (var module in member.Build.System.Modules)
            {
                var others = inbound[module.Name].ToList();
                var incoming = others.SelectMany(other => other.DeclarationLinks).ToLookup(links => links.Target);
                modules.Add(module with
                {
                    Project = member.Project,
                    UsedBy = Sorted(module.UsedBy.Concat(others.SelectMany(other => other.UsedBy))),
                    DeclarationLinks = [.. module.DeclarationLinks.Select(links =>
                    {
                        var more = incoming[links.Target].ToList();
                        return more.Count == 0 ? links : links with
                        {
                            UsedBy = Sorted(links.UsedBy.Concat(more.SelectMany(l => l.UsedBy))),
                            CalledBy = Ordered(links.CalledBy.Concat(more.SelectMany(l => l.CalledBy))),
                        };
                    })],
                });
            }
        }

        var systems = members.Select(member => member.Build.System).ToList();
        var revisions = systems.Select(s => s.Revision).Where(r => r is not null).ToList();
        DocRevision? mergedRevision = revisions.Count == 0
            ? null
            : new DocRevision(
                WorkspaceSourceDigest(revisions.Select(r => r!.SourceDigest)),
                Digest.OfParts(revisions.Select(r => r!.LogicDigest)),
                revisions[0]!.Toolchain,
                revisions.All(r => r!.EvidenceRevision is not null)
                    ? Digest.OfParts(revisions.Select(r => r!.EvidenceRevision!))
                    : null,
                revisions.Any(r => r!.StaleEvidence))
            {
                ReviewDigest = revisions.All(r => r!.ReviewDigest is not null)
                    ? Digest.OfParts(revisions.Select(r => r!.ReviewDigest!)) : null,
                Settings = [.. members.SelectMany(member => (member.Build.System.Revision?.Settings ?? [])
                    .Select(setting => setting with { Project = member.Project }))],
                Projects = [.. members.Where(member => member.Build.System.Revision is not null).Select(member => new DocProjectRevision(
                    member.Project, member.Build.System.Revision!.SourceDigest, member.Build.System.Revision.ImplDigest))],
            };

        return new DocSystem(
            DocSystem.ArtifactVersion,
            DocSystem.ExactNumericModel,
            systems.Count > 0 && systems.All(system => system.Evidence is not null)
                ? Total(systems.Select(system => system.Evidence!).ToList())
                : null,
            modules,
            ReferenceIndex(modules),
            [
                .. systems.SelectMany(system => system.Requirements).GroupBy(r => r.Id, StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => new DocRequirement(group.Key,
                        [.. group.SelectMany(r => r.FulfilledBy).OrderBy(anchor => anchor.Module, StringComparer.Ordinal)])),
            ],
            [
                .. systems.SelectMany(system => system.TagGovernance).GroupBy(t => t.Name, StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => new DocTagGovernance(
                        group.Key,
                        [.. group.SelectMany(t => t.DeclaredIn).Distinct().OrderBy(d => d.Module, StringComparer.Ordinal)],
                        [.. group.SelectMany(t => t.AppliedTo).Distinct().OrderBy(a => a.Module, StringComparer.Ordinal)],
                        [.. group.SelectMany(t => t.PropagatesThrough).Distinct(StringComparer.Ordinal)])),
            ],
            trackers)
        {
            Build = buildStatus,
            Decisions = [.. systems.SelectMany(s => s.Decisions).OrderBy(d => d.Status).ThenBy(d => d.Id, StringComparer.Ordinal)],
            Events = MergeEvents(systems.SelectMany(system => system.Events), modules, buildStatus),
            Revision = mergedRevision,
            Explanations = DocExplanations.English(modules),
            Code = [.. systems.SelectMany(system => system.Code).GroupBy(code => (code.Name, code.Kind)).Select(group => group.First())
                .OrderBy(code => code.Name, StringComparer.Ordinal).ThenBy(code => code.Kind, StringComparer.Ordinal)],
        };
    }

    private static List<string> Sorted(IEnumerable<string> names) =>
        [.. names.Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal)];

    /// <summary>The evidence of every member together, counted as one build counts its modules.</summary>
    private static DocOwnerEvidence Total(IReadOnlyList<DocOwnerEvidence> members)
    {
        var outcomes = members.SelectMany(member => member.Outcomes).ToArray();
        var variants = members.SelectMany(member => member.Variants ?? []).ToArray();
        return new(members.Sum(member => member.Cc), DocCoverageCounts.Of(outcomes),
            DocMutationCounts.Total(members), outcomes, variants);
    }
}
