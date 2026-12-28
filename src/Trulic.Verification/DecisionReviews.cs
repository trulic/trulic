using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Verification.DecisionPolicy;

namespace Trulic.Verification;

internal sealed record ReviewedTarget(DecisionFingerprint Fingerprint, string Reviewer, DateOnly Date, string? Comment = null);
internal sealed record ReviewFile(int Version, ReviewedTarget[] Reviews)
{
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
            if (file is { Version: 1 } && file.Reviews.All(r => r is not null &&
                !string.IsNullOrWhiteSpace(r.Reviewer) && r.Date != default)) return file;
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
    internal ReviewedTarget? Previous { get; set; }
    internal bool Ambiguous { get; set; }
}

internal static class DecisionReviews
{
    internal static IReadOnlyList<DecisionComparison> Compare(AnalysisResult analysis,
        IReadOnlyDictionary<string, string> files, string? root, IReadOnlyList<VerificationResult> results,
        Action<ModuleDiagnostic> report, IReadOnlySet<string>? landingFailures = null)
    {
        var builder = new DecisionFingerprintBuilder(analysis, root);
        var all = new List<DecisionComparison>();
        foreach (var group in analysis.Decisions.Entries.Where(d => d.Settled && files.ContainsKey(d.Module))
            .GroupBy(d => d.Module))
        {
            var path = Path.ChangeExtension(files[group.Key], ".decisions.json");
            var current = new List<DecisionComparison>();
            foreach (var decision in group)
            {
                var record = builder.Record(decision);
                foreach (var target in decision.Targets)
                {
                    var evidence = DecisionEvidence.For(target, results, landingFailures);
                    var fingerprint = builder.Target(decision, target, record, evidence);
                    current.Add(new(decision, target, fingerprint, evidence, record.Available));
                }
            }
            try { Match(current, ReviewFile.Read(path).Reviews); }
            catch (InvalidDataException ex)
            {
                report(new(group.Key, new Diagnostic(DiagnosticCodes.InvalidDecisionReview, ex.Message,
                    DiagnosticSeverity.Error, group.First().Marker.Location) { RestrictedDecision = group.Any(d => d.Restricted) }));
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
                    if (differences.Length != 0) Warn(item, DiagnosticCodes.DecisionNeedsReview, "Needs review", differences);
                    if (missing.Length != 0) Warn(item, DiagnosticCodes.DecisionUnconfirmed, "Unconfirmed", missing);
                    changed.AddRange(differences);
                    unavailable.AddRange(missing);
                }
                decision.Review = Review(changed, unavailable);
            }
            all.AddRange(current);
        }
        return all;

        void Warn(DecisionComparison item, string code, string status, string[] reasons)
        {
            var message = item.Decision.Restricted ? $"Restricted decision. {status}."
                : $"Decision #{item.Decision.Module}.{item.Decision.Marker.Name}. {status}. {string.Join(" ", reasons)}";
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

    private static IEnumerable<string> Differences(DecisionComparison item)
    {
        if (item.Previous is not { Fingerprint: var old })
        {
            yield return item.Ambiguous ? "Several targets match the review." : "No review for this target.";
            yield break;
        }
        var now = item.Current;
        if (now.Answer != old.Answer) yield return "The business answer changed.";
        if (item.Available && now.References != old.References) yield return "A reference changed.";
        if (now.Content != old.Content) yield return item.Evidence is null ? "The rule changed." : "The specification changed.";
        if (now.Dependencies != old.Dependencies) yield return "A dependency changed.";
        if (now.Inputs is not null && now.Inputs != old.Inputs) yield return "The inputs changed.";
        if (now.Observations is not null && now.Observations != old.Observations) yield return "The result changed.";
        if (now.Strength is not null && now.Strength != old.Strength) yield return "The evidence strength changed.";
    }

    private static IEnumerable<string> Missing(DecisionComparison item)
    {
        if (!item.Available) yield return "A reference is unavailable.";
        if (item.Evidence is { Strength: null } evidence)
            yield return evidence.Failed ? "Verification failed." : "Verification evidence is unavailable.";
    }

    private static void Match(List<DecisionComparison> current, ReviewedTarget[] previous)
    {
        var remaining = previous.ToList();
        Pair(f => (f.Decision, f.Declaration, f.Content));
        Pair(f => (f.Decision, f.Content));
        Pair(f => (f.Decision, f.Declaration));
        Pair(f => (f.Answer, f.Content));
        Pair(f => f.Decision);
        foreach (var item in current.Where(c => c.Previous is null))
            item.Ambiguous = remaining.Any(r => r.Fingerprint.Definition == item.Current.Definition &&
                r.Fingerprint.Module == item.Current.Module && r.Fingerprint.Decision == item.Current.Decision);

        void Pair<T>(Func<DecisionFingerprint, T> identity)
        {
            (string, string, string, T) Key(DecisionFingerprint f) => (f.Definition, f.Module, f.Kind, identity(f));
            var candidates = remaining.ToLookup(r => Key(r.Fingerprint));
            foreach (var group in current.Where(c => c.Previous is null).GroupBy(c => Key(c.Current)))
            {
                var matches = candidates[group.Key];
                if (group.Count() != 1 || matches.Count() != 1) continue;
                var match = matches.Single();
                group.Single().Previous = match;
                remaining.Remove(match);
            }
        }
    }
}
