namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static DocRunFacts ProtectImplementations(DocRunFacts run, HashSet<string> implementations)
    {
        run = run with
        {
            WeakRules = (run.Work?.Keys ?? []).Union(run.Evidence?.Modules.Keys ?? [], StringComparer.Ordinal).ToDictionary(module => module,
                module => DocWeakEvidence.Find(module, run.Work?.TryGetValue(module, out var work) == true ? work : null,
                    run.Evidence?.Modules.TryGetValue(module, out var evidence) == true ? evidence.Variants : null, implementations.Contains),
                StringComparer.Ordinal),
        };
        if (implementations.Count == 0) return run;

        bool Visible(DocEvidenceReference reference) => !implementations.Contains(reference.Target);
        IReadOnlyList<DocEvidenceReference> Disclose(IEnumerable<DocEvidenceReference> references) =>
            [.. references.Select(r => Visible(r) ? r : r with
            {
                Target = DocRedaction.Placeholder, Entry = DocRedaction.Placeholder, Protected = true,
            }).Distinct()];

        DocOwnerEvidence Project(DocOwnerEvidence evidence) => evidence with
        {
            Outcomes = [.. evidence.Outcomes.Select(outcome => outcome with
            {
                References = Disclose(outcome.References),
                FailedBy = Disclose(outcome.FailedBy),
            })],
            Variants = evidence.Variants?.Where(v => !implementations.Contains(v.Subject)).Select(v =>
                v.CaughtBy is null ? v : v with { CaughtBy = [.. v.CaughtBy.Where(Visible)] }).ToList(),
        };

        return run with
        {
            Work = run.Work?
                .Where(p => p.Value.Searches.Count > 0 || p.Value.Claims.Any(c => !implementations.Contains(c.Target)))
                .ToDictionary(p => p.Key, p => p.Value with
                {
                    Claims = [.. p.Value.Claims.Where(c => !implementations.Contains(c.Target))],
                    Searches = [.. p.Value.Searches.Where(s => !implementations.Contains(s.Target))],
                    HiddenSearches = p.Value.Searches.Count(s => implementations.Contains(s.Target)),
                    HiddenFailures = p.Value.Searches.Count(s => implementations.Contains(s.Target) && s.Failed),
                    HiddenUnchecked = p.Value.Searches.Count(s => implementations.Contains(s.Target) && s.Unchecked),
                    HiddenUnresolved = p.Value.Searches.Count(s => implementations.Contains(s.Target) && s.Unresolved),
                }, StringComparer.Ordinal),
            Evidence = run.Evidence is not { } report ? null : report with
            {
                Owners = report.Owners.ToDictionary(p => p.Key, p => Project(p.Value), StringComparer.Ordinal),
                Modules = report.Modules.ToDictionary(p => p.Key, p => Project(p.Value), StringComparer.Ordinal),
                Rows = report.Rows.Where(p => Visible(p.Key)).ToDictionary(p => p.Key, p => p.Value),
                Routes = report.Routes.ToDictionary(p => p.Key, p => p.Value.Where(e => Visible(e.Reference)).ToList()),
                TransitionSources = report.TransitionSources?.ToDictionary(p => p.Key,
                    p => Disclose(p.Value)),
            },
            BuildStatus = run.BuildStatus is not { } status ? null : status with
            {
                RejectedClaims = [.. status.RejectedClaims.Select(c => implementations.Contains(c.Target)
                    ? c with { Entry = DocRedaction.Placeholder, Protected = true } : c)],
            },
        };
    }
}
