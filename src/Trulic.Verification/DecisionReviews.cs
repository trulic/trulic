using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Verification.DecisionPolicy;

namespace Trulic.Verification;

internal sealed record ReviewSubject(string Module, string Declaration)
{
    internal static ReviewSubject Of(ReviewedTarget review) => new(review.Fingerprint.Module, review.Fingerprint.Declaration);
}

internal sealed record ReviewedTarget(DecisionFingerprint Fingerprint, string Reviewer, DateOnly Date, string? Comment = null)
{
    /// <summary>The text of a public example, so that a later build can show what the reviewer approved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Example { get; init; }
}
internal sealed record ReviewFile(int Version, ReviewedTarget[] Reviews)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Acknowledgement? LastAcknowledgement { get; init; }
    public ReviewSubject[] OtherSubjects { get; init; } = [];

    internal IEnumerable<ReviewSubject> Subjects() => Reviews.Select(ReviewSubject.Of).Concat(OtherSubjects);

    internal ReviewFile WithReviews(ReviewedTarget[] reviews, DecisionLedger project)
    {
        // A function that exists at the review must not look like a rename later, whatever its rule becomes.
        var modules = reviews.Where(r => r.Fingerprint.Evidence is not null).Select(r => r.Fingerprint.Module).ToHashSet();
        var existing = project.LiveSubjects.Where(s => modules.Contains(s.Module)).Except(project.Renamed);
        var others = Subjects().Where(project.LiveSubjects.Contains).Union(existing).Except(reviews.Select(ReviewSubject.Of));
        return this with { Reviews = reviews, OtherSubjects = [.. others.OrderBy(s => s.Module, StringComparer.Ordinal).ThenBy(s => s.Declaration, StringComparer.Ordinal)] };
    }

    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    internal static ReviewFile Read(string path)
    {
        try
        {
            var file = JsonSerializer.Deserialize<ReviewFile>(File.ReadAllText(path), Options);
            if (file is { Version: 1 } && file.OtherSubjects.All(s => s is not null) && file.Reviews.All(r => r is not null &&
                !string.IsNullOrWhiteSpace(r.Reviewer) && r.Date != default &&
                r.Fingerprint.Complete && (r.Example is null || r.Fingerprint.Evidence is not null && !string.IsNullOrWhiteSpace(r.Example))))
                return file;
        }
        catch (FileNotFoundException) { return new(1, []); }
        catch (DirectoryNotFoundException) { return new(1, []); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        throw new InvalidDataException("Cannot read the decision review file.");
    }
}

internal sealed record DecisionComparison(BusinessDecision Decision, DecisionTarget Target, DecisionFingerprint Current,
    DecisionEvidence? Evidence, bool Available)
{
    internal bool Unconfirmed => !Current.Complete || !Available || Evidence is { Complete: false };
    internal bool Eligible => DecisionPolicyFunctions.CanReview(!Unconfirmed, Ambiguous, Evidence?.Failed == true);
    internal ReviewedTarget? Previous { get; set; }
    internal bool Ambiguous { get; set; }
    internal HashSet<ReviewedTarget> AmbiguousMatches { get; } = new(ReferenceEqualityComparer.Instance);
}

internal static class DecisionReviews
{
    internal static IReadOnlyList<DecisionComparison> Compare(AnalysisResult analysis,
        IReadOnlyDictionary<string, string> files, string? root, IReadOnlyList<VerificationResult> results,
        Action<ModuleDiagnostic> report, IReadOnlySet<string>? landingFailures = null, IReadOnlyList<ImplFile>? implementations = null, DecisionLedger? ledger = null,
        IReadOnlyList<string>? reviewFiles = null, DecisionExamples? examples = null)
    {
        var builder = new DecisionFingerprintBuilder(analysis, root, implementations ?? []);
        examples ??= new(analysis);
        var all = new List<DecisionComparison>();
        var groups = analysis.Decisions.Entries.Where(d => d.Settled && files.ContainsKey(d.Module))
            .GroupBy(d => d.Module).ToDictionary(g => Path.ChangeExtension(files[g.Key], ".decisions.json"), ProjectFolders.Comparer);
        ledger ??= new DecisionLedger();
        (ledger.Fingerprints, ledger.Examples) = (builder, examples);
        var complete = ledger.Load(groups.Keys.Concat(reviewFiles ?? []), report, groups);
        // A different definition file can establish that a subject already existed before a rename.
        var savedSubjects = ledger.Files.Values.SelectMany(file => file.Subjects()).ToHashSet();
        foreach (var module in analysis.Hir)
        {
            var name = DecisionFingerprintBuilder.Digest(module.Name);
            foreach (var declaration in module.Declarations)
                ledger.LiveSubjects.Add(new(name, DecisionFingerprintBuilder.Digest(declaration.Name)));
        }
        foreach (var (path, group) in groups)
        {
            var current = new List<DecisionComparison>();
            foreach (var decision in group)
            {
                var record = builder.Record(decision);
                foreach (var target in decision.Targets)
                {
                    var evidence = DecisionEvidence.For(target, decision.Restricted, results, landingFailures, examples, analysis);
                    var fingerprint = builder.Target(decision, target, record, evidence);
                    current.Add(new(decision, target, fingerprint, evidence, record.Available));
                }
            }
            if (ledger.Files.TryGetValue(path, out var file))
            {
                Match(current, file.Reviews, analysis, ledger, complete ? savedSubjects : null);
                if (current.Any(item => item.Previous is { Fingerprint: var saved } &&
                    saved.Content == item.Current.Content && saved.Evidence?.Length != item.Current.Evidence?.Length))
                {
                    ledger.Files.Remove(path);
                    foreach (var item in current) item.Previous = null;
                    report(DecisionLedger.InvalidReview("The decision review file has an incorrect number of observations.", group));
                }
                else ledger.Record(current);
            }
            foreach (var decision in group)
            {
                var comparisons = current.Where(c => c.Decision == decision).ToList();
                var changed = new List<string>();
                var unavailable = new List<string>();
                foreach (var item in comparisons)
                {
                    var differences = Differences(item).ToArray();
                    var missing = Missing(item).ToArray();
                    item.Target.Review = Review(differences, missing);
                    if (item.Evidence is null) changed.AddRange(differences);
                    else
                    {
                        var lost = item.Previous is null ? [] : TargetDifferences(item).ToArray();
                        var text = examples.Text(decision, item.Target);
                        item.Target.Example = examples.Describe(decision, item.Target, item.Evidence, text, Approval(item, lost, text));
                        if (lost.Length != 0) Warn(item, DiagnosticCodes.DecisionApprovalLost, "Approval lost", lost);
                        differences = [.. differences.Except(lost)];
                        changed.AddRange(lost.Length == 0 ? differences : [.. differences, LostApproval]);
                    }
                    if (differences.Length != 0) Warn(item, DiagnosticCodes.DecisionNeedsReview, "Needs review", differences);
                    if (missing.Length != 0) Warn(item, DiagnosticCodes.DecisionUnconfirmed, "Unconfirmed", missing);
                    unavailable.AddRange(missing);
                }
                decision.Review = Review(changed, unavailable);
            }
            all.AddRange(current);
        }
        return all;

        DocApproval Approval(DecisionComparison item, string[] lost, string? text)
        {
            var unavailable = Missing(item).Where(reason => reason != DocDecisionReview.UnavailableReference).ToArray();
            string[] reasons = item.Previous is not null ? [.. lost, .. unavailable] : item.Ambiguous ? [AmbiguousTarget] : [];
            return new(DecisionPolicyFunctions.Approval(item.Previous is not null, lost.Length != 0, unavailable.Length != 0) switch
            {
                ApprovalStatus.Variants.NotApproved => DocApprovalStatus.NotApproved,
                ApprovalStatus.Variants.Lost => DocApprovalStatus.Lost,
                ApprovalStatus.Variants.Unconfirmed => DocApprovalStatus.Unconfirmed,
                ApprovalStatus.Variants.Approved => DocApprovalStatus.Approved,
                _ => throw new InvalidOperationException(),
            }, reasons) { Text = item.Previous is { } prior ? examples.Stored(prior, item.Decision, text) : null };
        }

        void Warn(DecisionComparison item, string code, string status, string[] reasons)
        {
            var message = item.Decision.Restricted ? $"Restricted decision. {status}."
                : $"Decision #{item.Decision.Module}.{item.Decision.Marker.Name}. {status}. {string.Join(" ", reasons)}";
            if (code == DiagnosticCodes.DecisionApprovalLost && item.Target.Example!.Approval.Text is { } approved)
                message += " " + Approved(approved);
            report(new(item.Target.Module, new Diagnostic(code, message, DiagnosticSeverity.Warning,
                item.Target.Marker.Location) { RestrictedDecision = item.Decision.Restricted }));
        }
    }

    private static DocDecisionReview Review(IReadOnlyCollection<string> changes, IReadOnlyCollection<string> missing)
    {
        var status = DecisionPolicyFunctions.Status(changes.Count != 0, missing.Count != 0) switch
        {
            ReviewStatus.Variants.Current => DocReviewStatus.Current,
            ReviewStatus.Variants.Unconfirmed => DocReviewStatus.Unconfirmed,
            ReviewStatus.Variants.NeedsReview => DocReviewStatus.NeedsReview,
            _ => throw new InvalidOperationException(),
        };
        return new(status, changes.Concat(missing).Distinct(StringComparer.Ordinal).ToArray());
    }

    internal const string LostApproval = "An example lost its approval.";
    private const string AmbiguousTarget = "The match with a review is ambiguous.";

    /// <summary>The approved text in one sentence of a message.</summary>
    internal static string Approved(string text) => $"Approved: {text.Replace("\n", "; ", StringComparison.Ordinal)}.";

    private static IEnumerable<string> Differences(DecisionComparison item)
    {
        if (item.Previous is not { Fingerprint: var old })
        {
            yield return item.Ambiguous ? AmbiguousTarget : "No review for this target.";
            yield break;
        }
        var now = item.Current;
        if (now.Answer != old.Answer) yield return "The business answer changed.";
        if (!now.References.Select(r => r.Identity).SequenceEqual(old.References.Select(r => r.Identity)) ||
            now.References.Zip(old.References).Any(pair => pair.First.Contents is { } hash && hash != pair.Second.Contents))
            yield return "A reference changed.";
        foreach (var difference in TargetDifferences(item)) yield return difference;
    }

    /// <summary>What changed in the target itself. For an example, each of these ends its approval.</summary>
    private static IEnumerable<string> TargetDifferences(DecisionComparison item)
    {
        var (now, old) = (item.Current, item.Previous!.Fingerprint);
        if (now.Content != old.Content) yield return item.Evidence is null ? "The rule changed." : "The specification changed.";
        if (now.Dependencies != old.Dependencies || now.Implementations is { } hosts && hosts != old.Implementations)
            yield return "A dependency changed.";
        if (now.Evidence is null || old.Evidence is null) yield break;
        var observed = now.Evidence.Zip(old.Evidence).Where(pair => pair.First is not null).ToArray();
        var comparable = observed.Where(pair => pair.First!.Strength == pair.Second?.Strength);
        if (now.Content == old.Content && old.Parameters?.Any(p => now.Parameters?.TryGetValue(p.Key, out var names) != true || Exchanged(p.Value, names!)) == true)
            yield return "The parameters changed.";
        if (comparable.Any(pair => pair.First!.Inputs != pair.Second?.Inputs)) yield return "The inputs changed.";
        if (comparable.Any(pair => pair.First!.Observations != pair.Second?.Observations)) yield return "The result changed.";
        if (observed.Any(pair => pair.First!.Strength != pair.Second?.Strength)) yield return "The evidence strength changed.";
    }

    /// <summary>One new name is a rename. From two on, nothing tells a rename from an exchange of places.</summary>
    private static bool Exchanged(string[][] old, string[][] now) =>
        old.Length != now.Length || old.Zip(now).Any(call => call.First.Zip(call.Second).Count(name => name.First != name.Second) > 1);

    private static IEnumerable<string> Missing(DecisionComparison item)
    {
        if (item.Current.Implementations is null) yield return "An implementation is unavailable.";
        if (!item.Available) yield return DocDecisionReview.UnavailableReference;
        if (item.Evidence is { Complete: false } evidence)
            yield return evidence.Counterexample ?? (evidence.Failed ? "Verification failed." : "Verification evidence is unavailable.");
    }

    private static void Match(List<DecisionComparison> current, ReviewedTarget[] previous, AnalysisResult analysis, DecisionLedger ledger,
        HashSet<ReviewSubject>? savedSubjects)
    {
        var remaining = previous.ToList();
        var liveNames = analysis.Decisions.Entries.Select(d =>
            (DecisionFingerprintBuilder.Digest(d.Module), DecisionFingerprintBuilder.Digest(d.Marker.Name))).ToHashSet();
        var savedNames = previous.Select(r => (r.Fingerprint.Definition, r.Fingerprint.Decision)).ToHashSet();
        var removed = previous.Where(r => !liveNames.Contains((r.Fingerprint.Definition, r.Fingerprint.Decision)))
            .ToLookup(r => RenameKey(r.Fingerprint));
        var renames = (from item in current
                       where !savedNames.Contains((item.Current.Definition, item.Current.Decision))
                       from prior in removed[RenameKey(item.Current)]
                       where CanMove(item, prior)
                       select (From: prior.Fingerprint.Decision, To: item.Current.Decision)).Distinct().ToArray();
        var sources = renames.ToLookup(pair => pair.To, pair => pair.From);
        var destinations = renames.ToLookup(pair => pair.From, pair => pair.To);

        static (string, string, string, string) RenameKey(DecisionFingerprint f) => (f.Definition, f.Module, f.Kind, f.Answer);

        Pair(f => (f.Decision, f.Declaration, f.Section, f.Content));
        Pair(f => (f.Decision, f.Declaration, f.Content));
        Pair(f => (f.Decision, f.Content));
        // In one block the same inputs are the same case, whatever the edit expects of them. A proof covers inputs without
        // listing them. The passes above decide unchanged content, so this pass can only find a lost approval.
        Pair(f => (f.Decision, f.Declaration, f.Section, Inputs(f)), sameCase: true);
        Pair(f => (f.Decision, f.Declaration, f.Section));
        Pair(f => (f.Decision, f.Declaration));
        Pair(f => f.Decision);
        Pair(f => (f.Answer, f.Declaration, f.Content), rename: true);
        Pair(f => (f.Answer, f.Content), rename: true);

        // A matched target establishes the rename for a sibling whose rule also changed.
        var renamed = current.Where(c => c.Previous is { } p && p.Fingerprint.Decision != c.Current.Decision)
            .Select(c => (From: c.Previous!.Fingerprint.Decision, To: c.Current.Decision)).Distinct()
            .ToDictionary(pair => pair.From, pair => pair.To);
        if (renamed.Count != 0)
            Pair(f => (renamed.GetValueOrDefault(f.Decision, f.Decision), f.Declaration, f.Section));

        foreach (var group in current.GroupBy(c => (c.Current.Decision, c.Current.Module, c.Current.Kind,
            c.Current.Declaration, c.Current.Section, c.Current.Content)).Where(g => g.Count() > 1))
            foreach (var duplicate in group) duplicate.Ambiguous = true;

        bool CanMove(DecisionComparison item, ReviewedTarget match) =>
            item.Evidence is null || (match.Fingerprint.Declaration == item.Current.Declaration || Renamed(item, match)) &&
                (match.Fingerprint.Section == item.Current.Section || match.Fingerprint.Content != item.Current.Content ||
                    !Holds(match.Fingerprint.Peers, item.Current.Section) && !Holds(ledger.Fingerprints!.Peers(item.Target), match.Fingerprint.Section));

        // Another function can have an equal example. Only a renamed function also has the same rule.
        bool Renamed(DecisionComparison item, ReviewedTarget match) =>
            item.Current.Subject is { } subject && subject == match.Fingerprint.Subject &&
            savedSubjects is not null && !savedSubjects.Contains(new(item.Current.Module, item.Current.Declaration)) &&
            !ledger.LiveSubjects.Contains(ReviewSubject.Of(match));

        static bool Holds(string[]? titles, string? title) => title is not null && titles?.Contains(title) == true;

        static string? Inputs(DecisionFingerprint f) => f.Evidence is { Length: > 0 } rows && rows.All(row => row?.Strength == "example")
            ? string.Concat(rows.Select(row => row!.Inputs)) : null;

        void Pair<T>(Func<DecisionFingerprint, T> identity, bool rename = false, bool sameCase = false)
        {
            if (remaining.Count == 0 || !current.Any(c => c.Previous is null))
                return;
            (string, string, string, T) Key(DecisionFingerprint f) => (f.Definition, f.Module, f.Kind, identity(f));
            var candidates = remaining.Where(r => !sameCase || Inputs(r.Fingerprint) is not null).Where(r => !rename || !liveNames.Contains((r.Fingerprint.Definition, r.Fingerprint.Decision)))
                .ToLookup(r => Key(r.Fingerprint));
            var unpaired = current.Where(c => c.Previous is null && (!sameCase || Inputs(c.Current) is not null) &&
                (!rename || !savedNames.Contains((c.Current.Definition, c.Current.Decision))));
            foreach (var group in unpaired.GroupBy(c => Key(c.Current)))
            foreach (var item in group)
            {
                var matches = candidates[group.Key].Where(match => CanMove(item, match) &&
                    (!sameCase || match.Fingerprint.Content != item.Current.Content)).ToArray();
                if (matches.Length == 0) continue;
                if (matches.Length != 1 || group.Any(other => !ReferenceEquals(other, item) && CanMove(other, matches[0])))
                {
                    item.AmbiguousMatches.UnionWith(matches);
                    item.Ambiguous = true;
                    continue;
                }
                var match = matches[0];
                // A missing peer may be the reviewed target. A weaker match must not consume its acknowledgement.
                if (!sameCase && match.Fingerprint.PeerCount > item.Current.PeerCount &&
                    (match.Fingerprint.Content != item.Current.Content || match.Fingerprint.Section != item.Current.Section ||
                    match.Fingerprint.Declaration != item.Current.Declaration))
                    continue;
                if (rename)
                {
                    if (!sources[item.Current.Decision].SequenceEqual([match.Fingerprint.Decision]) ||
                        !destinations[match.Fingerprint.Decision].SequenceEqual([item.Current.Decision]))
                    {
                        item.Ambiguous = true;
                        item.AmbiguousMatches.Add(match);
                        continue;
                    }
                }
                item.Ambiguous = false;
                item.Previous = match;
                remaining.Remove(match);
            }
        }
    }
}
