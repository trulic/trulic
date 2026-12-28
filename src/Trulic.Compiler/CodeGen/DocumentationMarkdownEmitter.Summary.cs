using System.Globalization;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

public static partial class DocumentationMarkdownEmitter
{
    internal const string EvidenceAnchor = "/evidence";
    internal const string TrustAnchor = "/trust";

    private static void WriteClaimOverview(Page page, DocModule module)
    {
        var sb = page.Builder;
        var hosts = DocVerifyHost.Of(module).ToList();
        var guarantees = hosts.SelectMany(h => h.ForallClaims.Select(c => (h.Name, Claim: c))).ToList();
        var scenarios = hosts.SelectMany(h => h.Verifications.Select(v => (h.Name, Example: v))).ToList();
        if (guarantees.Count == 0 && scenarios.Count == 0) return;

        void Summary(string name, string title, string? reason, ClaimResult result)
        {
            sb.Append("- ").Append(EscapeInline(title)).Append(" · ").Append(InlineCode(name))
                .Append(" · ").Append(result.Label());
            if (reason is not null) sb.Append(" — ").Append(EscapeInline(reason));
            sb.Append('\n');
        }

        if (guarantees.Count > 0)
        {
            sb.Append("## Guarantees\n\n");
            foreach (var (name, claim) in guarantees)
                Summary(name, claim.Name, claim.Because, claim.Result);
            sb.Append('\n');
        }
        if (scenarios.Count > 0)
        {
            sb.Append("## Scenarios\n\n");
            foreach (var (name, example) in scenarios)
                Summary(name, example.Name, example.Because, example.Result);
            sb.Append('\n');
        }
    }

    /// <summary>What the build establishes for the module, before its first rule (ADR-0076). Every count is the
    /// size of a list the model holds, and no line combines two kinds of evidence into one figure.</summary>
    private static void WriteSummary(Page page, DocSystem docs, DocModule module)
    {
        var sb = page.Builder;
        var start = sb.Length;
        sb.Append("**Evidence in this build**");
        if (docs.Revision is { } revision)
            sb.Append(" · source `").Append(revision.SourceDigest.Length > 12 ? revision.SourceDigest.Substring(0, 12) : revision.SourceDigest).Append('`');
        sb.Append("\n\n");
        if (BuildLine(page, docs, module) is { } build)
            sb.Append("- **Build:** ").Append(build).Append('\n');
        if (module.Summary is not { } summary)
        {
            sb.Append("- **Claims:** ").Append(docs.Revision?.StaleEvidence == true
                ? "withheld, because the recorded evidence belongs to another source revision" : "not run in this build").Append("\n\n");
            page.Part(start, "evidence-summary");
            return;
        }
        sb.Append("- **Examples:** ").Append(Claims(page, module, summary.Examples, forall: false)).Append('\n');
        sb.Append("- **Claims about all inputs:** ").Append(Claims(page, module, summary.ForallClaims, forall: true)).Append('\n');
        sb.Append("- **Outcomes:** ").Append(Outcomes(page, module)).Append('\n');
        sb.Append("- **Would we notice a change?** ").Append(Mutations(module)).Append('\n');
        sb.Append("- **Assumptions and limits:** ").Append(Trust(module)).Append("\n\n");
        page.Part(start, "evidence-summary");
    }

    private enum ModuleBuild { Unknown, Passed, Own, Elsewhere }

    private static (ModuleBuild Verdict, IReadOnlyList<DocBuildDiagnostic> Diagnostics, IReadOnlyList<DocRejectedClaim> Rejected)
        BuildOf(DocSystem docs, DocModule module)
    {
        if (docs.Build is not { } build) return (ModuleBuild.Unknown, [], []);
        if (build.Outcome == DocBuildOutcome.Passed) return (ModuleBuild.Passed, [], []);
        var diagnostics = build.Diagnostics.Where(d => string.Equals(d.Module, module.Name, StringComparison.Ordinal)).ToList();
        var rejected = build.RejectedClaims.Where(claim => string.Equals(claim.Module, module.Name, StringComparison.Ordinal)).ToList();
        return (diagnostics.Count + rejected.Count > 0 || module.Work?.Totals.Failures > 0
            ? ModuleBuild.Own : ModuleBuild.Elsewhere, diagnostics, rejected);
    }

    private static string? BuildLine(Page page, DocSystem docs, DocModule module) => BuildOf(docs, module) switch
    {
        (ModuleBuild.Passed, _, _) => "passed",
        (ModuleBuild.Own, var diagnostics, var rejected) => "failed in this module ("
            + string.Join("; ", new[]
            {
                string.Join(", ", diagnostics.Select(d => d.Code).Distinct(StringComparer.Ordinal).OrderBy(code => code, StringComparer.Ordinal).Select(code => $"`{code}`")),
                module.Work?.Totals.Failures > 0 ? "exploration failed" : "",
            }.Concat(Rejections(page, module, rejected)).Where(part => part.Length > 0)) + ")",
        (ModuleBuild.Elsewhere, _, _) => "failed in another part of this build ([Modules](README.md))",
        _ => null,
    };

    /// <summary>One phrase for each rule and rejected result of the module, such as
    /// <c>verify.failOn rejects 1 sampled claim [Fee “price”]</c> or <c>1 failed example skips mutation analysis
    /// [Double “wrong”, row 1]</c>. A claim keeps its own result in the summary. A result that the summary does not
    /// list, such as an invariant that a transition must preserve, is a verification condition of its declaration.</summary>
    private static IEnumerable<string> Rejections(Page page, DocModule module, IReadOnlyList<DocRejectedClaim> rejected)
    {
        var claims = module.Summary is { } summary ? summary.Examples.Concat(summary.ForallClaims).ToList() : [];
        return rejected
            .Select(entry => (Claim: claims.FirstOrDefault(c => c.Reference.Target == entry.Target && c.Reference.Entry == entry.Entry), Entry: entry))
            .GroupBy(item => (item.Entry.Rule, item.Entry.State, Kind: item.Entry.Protected == true ? RejectedKind.Protected : item.Claim is null ? RejectedKind.Condition
                : item.Claim.Row is not null ? RejectedKind.Example : RejectedKind.Claim))
            .OrderBy(group => group.Key.Rule).ThenBy(group => group.Key.State).ThenBy(group => group.Key.Kind)
            .Select(group =>
            {
                var count = group.Count();
                var noun = group.Key.Kind switch
                {
                    RejectedKind.Example => count == 1 ? "example" : "examples",
                    RejectedKind.Protected => count == 1 ? "protected claim" : "protected claims",
                    RejectedKind.Claim => count == 1 ? "claim" : "claims",
                    _ => count == 1 ? "verification condition" : "verification conditions",
                };
                var counted = count.ToString(CultureInfo.InvariantCulture) + " " + DocJson.NameOf(group.Key.State) + " " + noun;
                var names = group.Key.Kind is RejectedKind.Condition or RejectedKind.Protected
                    ? "of " + string.Join(", ", group.Select(item => InlineCode(DeclarationOf(module, item.Entry.Target))).Distinct(StringComparer.Ordinal))
                    : string.Join(", ", group.Select(item => ClaimName(page, item.Claim!)));
                return group.Key.Rule == DocRejectingRule.FailOn
                    ? "`verify.failOn` rejects " + counted + " " + names
                    : counted + " " + (count == 1 ? "skips" : "skip") + " mutation analysis " + names;
            });
    }

    private enum RejectedKind { Example, Claim, Condition, Protected }

    private static string DeclarationOf(DocModule module, string target) =>
        target.StartsWith(module.Name + ".", StringComparison.Ordinal) ? target[(module.Name.Length + 1)..] : target;

    private static readonly string[] ResultOrder =
        ["verified", "proven", "sampled", "failed", "unverified", "refused", "skipped", "noResult", "notRun"];

    private static string ResultKey(ClaimResult result) => result switch
    {
        ClaimResult.Verified => "verified",
        ClaimResult.Proven => "proven",
        ClaimResult.Sampled => "sampled",
        ClaimResult.Failed => "failed",
        ClaimResult.Unverified => "unverified",
        ClaimResult.Refused => "refused",
        ClaimResult.Skipped => "skipped",
        ClaimResult.NoResult => "noResult",
        _ => "notRun",
    };

    private static string ResultWord(string key, bool forall) => key switch
    {
        "verified" => forall ? "verified" : "passed",
        "skipped" => "skipped because an example failed",
        "noResult" => "without a result",
        "notRun" => "not run",
        _ => key,
    };

    private static string Claims(Page page, DocModule module, IReadOnlyList<DocSummaryClaim> claims, bool forall)
    {
        var hidden = module.Functions.Where(f => f.Protected is not null)
            .SelectMany(f => (forall ? f.Protected!.ForallClaims : f.Protected!.Examples)
                .Select(c => $"{c.Count} {ResultWord(ResultKey(c.Result), forall)} ({EscapeInline(f.Name)}, protected)")).ToList();
        if (claims.Count == 0) return hidden.Count == 0 ? "none" : string.Join(" · ", hidden);
        var groups = claims.GroupBy(claim => ResultKey(claim.Result))
            .OrderBy(group => Array.IndexOf(ResultOrder, group.Key));
        return string.Join(" · ", groups.Select(group =>
        {
            var count = group.Count().ToString(CultureInfo.InvariantCulture) + " " + ResultWord(group.Key, forall);
            // A passed example is one of many: its declaration leads to it. Anything less, and every forall claim, is listed.
            if (!forall && group.Key == "verified")
                return count + " (" + string.Join(", ", group.GroupBy(claim => claim.Declaration).Select(declaration =>
                    DeclarationLink(module, declaration.Key) + " " + declaration.Count().ToString(CultureInfo.InvariantCulture))) + ")";
            return count + ": " + string.Join(", ", group.Select(claim => ClaimLink(page, module, claim)));
        }).Concat(hidden));
    }

    private static string ClaimName(Page page, DocSummaryClaim claim)
    {
        var text = EscapeInline(claim.Declaration.Name) + " “" + EscapeInline(claim.Label) + "”"
            + (claim.Row is { } row ? ", row " + row.ToString(CultureInfo.InvariantCulture) : "");
        return page.Links.Find(claim.Reference) is { } destination ? $"[{text}]({destination.Module}.md#{destination.Anchor})" : text;
    }

    private static string ClaimLink(Page page, DocModule module, DocSummaryClaim claim)
    {
        var link = ClaimName(page, claim);
        if (claim.Scope is { } scope)
            link += " " + InlineCode(scope);
        if (claim.Result is ClaimResult.Sampled sampled)
            link += " on " + sampled.Cases.ToString(CultureInfo.InvariantCulture) + " cases";
        return link;
    }

    private static string DeclarationLink(DocModule module, DocDeclarationTarget target) =>
        module.DeclarationLinks.Any(links => links.Target == target) ? TargetLink(target) : InlineCode(target.Name);

    private static string TargetLink(DocDeclarationTarget target) =>
        $"[{EscapeInline(target.Name)}]({target.Module}.md#{target.Anchor})";

    private static string Outcomes(Page page, DocModule module)
    {
        if (module.Evidence is not { } evidence) return "not measured in this build";
        if (evidence.Outcomes.Count == 0) return DocOwnerEvidence.NoOutcomes;
        var outcomes = evidence.Outcomes;
        string Count(int count) => count.ToString(CultureInfo.InvariantCulture);
        // Each established kind names the declarations that hold it, as the examples line does.
        string ByDeclaration(IEnumerable<DocOutcomeEvidence> held) =>
            string.Join(", ", held.GroupBy(o => OwnerLink(module, o.Id.Owner), StringComparer.Ordinal).Select(group => group.Key + " " + Count(group.Count())));
        var established = new[] { (DocCoverageKind.ByExample, "by examples"), (DocCoverageKind.ByProofOnly, "by proof"), (DocCoverageKind.SampledOnly, "sampled") }
            .Select(kind => (Name: kind.Item2, Outcomes: outcomes.Where(o => o.Obligation == kind.Item1).ToList()))
            .Where(kind => kind.Outcomes.Count > 0).ToList();
        var parts = new List<string>
        {
            Count(established.Sum(kind => kind.Outcomes.Count)) + " of " + Count(outcomes.Count) + " with passing evidence"
                + (established.Count == 0 ? "" : " (" + string.Join(" · ", established.Select(kind =>
                    Count(kind.Outcomes.Count) + " " + kind.Name + ": " + ByDeclaration(kind.Outcomes))) + ")"),
        };
        void Gap(IReadOnlyList<DocOutcomeEvidence> gaps, string words, Func<DocOutcomeEvidence, IEnumerable<string>> links)
        {
            if (gaps.Count > 0)
                parts.Add(Count(gaps.Count) + " " + words + ": " + string.Join(", ", gaps.SelectMany(links).Distinct(StringComparer.Ordinal)));
        }
        var owed = outcomes.Where(o => o.Owed).ToList();
        Gap([.. owed.Where(o => o.FailedBy.Count > 0)], "reached only by a failed example",
            o => o.FailedBy.Select(reference => reference.Protected == true ? OwnerLink(module, o.Id.Owner) : RowLink(page, module, reference)));
        Gap([.. owed.Where(o => o.FailedBy.Count == 0 && o.Obligation == DocCoverageKind.UnverifiedOnly)], "reached only by an unverified example",
            o => o.References.Where(r => r.Kind == DocEvidenceReferenceKind.Row).Select(reference => reference.Protected == true ? OwnerLink(module, o.Id.Owner) : RowLink(page, module, reference)));
        Gap([.. owed.Where(o => o.Obligation == DocCoverageKind.None)], "reached by no example", o => [OutcomeLink(module, o.Id)]);
        Gap([.. outcomes.Where(o => o.Obligation == DocCoverageKind.Dead)], "proved unreachable", o => [OutcomeLink(module, o.Id)]);
        var plain = outcomes.Where(o => !o.RequiresEvidence && o.Obligation is DocCoverageKind.None or DocCoverageKind.UnverifiedOnly).ToList();
        if (plain.Count > 0) parts.Add(Count(plain.Count) + " plain, no example owed: " + ByDeclaration(plain));
        return string.Join(" · ", parts);
    }

    private static string RowLink(Page page, DocModule module, DocEvidenceReference reference)
    {
        if (page.Links.Find(reference) is not { } destination) return $"`{reference.Target}.{reference.Entry}`";
        var claim = module.Summary?.Examples.FirstOrDefault(example => example.Reference == reference);
        var text = claim is null ? EscapeInline(reference.Target + " " + destination.Text)
            : EscapeInline(claim.Declaration.Name) + " “" + EscapeInline(claim.Label) + "”, row " + claim.Row!.Value.ToString(CultureInfo.InvariantCulture);
        return $"[{text}]({destination.Module}.md#{destination.Anchor})";
    }

    private static string OutcomeLink(DocModule module, DocOutcomeId outcome) =>
        OwnerLink(module, outcome.Owner) + " line " + outcome.Line.ToString(CultureInfo.InvariantCulture);

    /// <summary>A link to the declaration that owns the outcomes of <paramref name="target"/>.</summary>
    private static string OwnerLink(DocModule module, string target)
    {
        var owner = module.OutcomeOwners.FirstOrDefault(o => o.Target == target);
        var name = owner?.Declaration is { } declaration && declaration.StartsWith(module.Name + ".", StringComparison.Ordinal)
            ? declaration.Substring(module.Name.Length + 1) : target;
        var found = owner is null ? null : module.DeclarationLinks.Select(links => links.Target).FirstOrDefault(t => t.Name == name
            && (owner.Kind == DocOutcomeOwnerKind.Function ? t.Kind == "function" : t.Kind is not ("function" or "const")));
        return found is null ? InlineCode(name) : $"[{EscapeInline(name)}]({found.Module}.md#{found.Anchor})";
    }

    private static string Mutations(DocModule module)
    {
        if (module.Evidence is not { } evidence) return "not measured in this build";
        // An owner the run skipped, for example after a failed row, has no counts. The module counts the rest.
        var skipped = module.OutcomeOwners.Where(owner => owner.Evidence is { Mutation: null })
            .Select(owner => owner.Declaration).Distinct(StringComparer.Ordinal)
            .Select(declaration => DeclarationNamed(module, declaration)).ToList();
        var counts = evidence.Mutation ?? evidence.PartialMutation ?? DocMutationCounts.Of(evidence.Variants ?? []);
        var parts = new List<string>();
        if (counts.Variants > 0)
        {
            var unresolved = counts.Survivors + counts.NoIndependentOracle + counts.Unassessed;
            parts.Add($"[{counts.Variants.ToString(CultureInfo.InvariantCulture)} {(counts.Variants == 1 ? "change" : "changes")}]({module.Name}.md#{EvidenceAnchor})");
            var settled = DocBuckets.Nonzero((counts.ByRow + counts.ByDefect + counts.ByAnalysis + counts.ByProof, "detected"),
                (counts.EquivalentZ3 + counts.EquivalentExhaustive, "equivalent"));
            if (settled.Length > 0) parts.Add(settled);
            if (unresolved > 0)
                parts.Add(unresolved.ToString(CultureInfo.InvariantCulture) + " unresolved ("
                    + DocBuckets.Nonzero((counts.Survivors, counts.Survivors == 1 ? "missed change" : "missed changes"),
                        (counts.NoIndependentOracle, "no independent check"), (counts.Unassessed, "unassessed"))
                    + "): " + string.Join(", ", module.OutcomeOwners
                        .Where(o => o.Evidence?.Mutation is { Survivors: > 0 } or { NoIndependentOracle: > 0 } or { Unassessed: > 0 })
                        .Select(o => o.Declaration).Distinct(StringComparer.Ordinal).Select(subject => DeclarationNamed(module, subject))));
        }
        if (skipped.Count > 0)
            parts.Add("not measured: " + string.Join(", ", skipped));
        return parts.Count == 0 ? "no changes tested" : string.Join(" · ", parts);
    }

    /// <summary>A link to the declaration a qualified name gives, preferring a function to a type of one name.</summary>
    private static string DeclarationNamed(DocModule module, string qualified)
    {
        var name = qualified.StartsWith(module.Name + ".", StringComparison.Ordinal) ? qualified.Substring(module.Name.Length + 1) : qualified;
        return module.DeclarationLinks.Select(links => links.Target).Where(target => target.Name == name)
            .OrderBy(target => target.Kind == "function" ? 0 : 1).FirstOrDefault() is { } found
            ? DeclarationLink(module, found) : InlineCode(name);
    }

    private static string Trust(DocModule module)
    {
        if (module.Trust.Count == 0) return "none listed in the trust report";
        return string.Join(" · ", module.Trust.GroupBy(entry => entry.Kind).OrderBy(group => group.Key).Select(group =>
            $"[{group.Count().ToString(CultureInfo.InvariantCulture)} {group.Key.Label()}]({module.Name}.md#{TrustAnchor})"));
    }

    /// <summary>The rows and claims the summary links to, which the page must give an anchor.</summary>
    internal static IEnumerable<DocEvidenceReference> SummaryReferences(DocModule module)
    {
        if (module.Summary is not { } summary) return [];
        var owed = module.Evidence?.Outcomes.Where(o => o.Owed) ?? [];
        return summary.Examples.Where(claim => claim.Result is not ClaimResult.Verified).Select(claim => claim.Reference)
            .Concat(summary.ForallClaims.Select(claim => claim.Reference))
            .Concat(owed.SelectMany(o => o.FailedBy.Count > 0 ? o.FailedBy
                : o.References.Where(r => r.Kind == DocEvidenceReferenceKind.Row)));
    }
}
