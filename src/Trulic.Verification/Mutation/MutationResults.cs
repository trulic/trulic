using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The last measured mutation result of each declaration, kept beside the
/// variant cache under <c>&lt;root&gt;/.trulic/</c> (gitignored) so the
/// language server can show it (#922): the hover's mutation counts and the
/// quick fix that inserts the row Z3 found. Every <c>trulic compile</c> that
/// runs the mutation step rewrites it. A declaration it mutated gets this
/// run's result; one it did not keeps the earlier result while both hashes
/// still match, and loses it otherwise. A reader compares the stored hashes
/// with its own before it trusts an entry.
/// </summary>
internal static class MutationResults
{
    public const string SchemaVersion = "1";

    /// <summary>The file, relative to the root.</summary>
    public static readonly string RelativePath = Path.Combine(".trulic", "mutation-results.json");

    /// <summary>One surviving variant: which variant it is, the equivalence
    /// verdict, on a disproof the input and the row, and the TRULIC3017 the
    /// build reported for it, at the severity the project config gave it.
    /// Severity and message are null when the build reported nothing: the
    /// config turned the code off, or the declaration is private. The file
    /// stores no positions: the hashes do not cover them, so a reader finds
    /// the variant with this identity in the text as it is now.</summary>
    internal sealed record Survivor(
        string Op,
        string Edit,
        int Occurrence,
        string Verdict,
        string? Witness,
        string? Row,
        bool Accepted,
        string? Severity = null,
        string? Message = null);

    /// <summary>One declaration's last result, under the hashes it was
    /// measured at.</summary>
    internal sealed record Declaration(
        string Logic,
        string Rows,
        int Variants,
        int Killed,
        int Equivalent,
        IReadOnlyList<Survivor> Survivors);

    private sealed record ResultsFile(string SchemaVersion, IReadOnlyDictionary<string, Declaration> Declarations);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The stored results under <paramref name="root"/>, or an empty
    /// map when there is no file or it does not read.</summary>
    public static IReadOnlyDictionary<string, Declaration> Read(string root) =>
        TryRead(root, out var results) ? results : new Dictionary<string, Declaration>();

    /// <summary>
    /// <see cref="Read"/>, saying whether the file was read: false when it
    /// could not be opened or parsed, which a file a build is writing at the
    /// moment can cause. A missing file, or one of another schema version,
    /// reads as no results.
    /// </summary>
    public static bool TryRead(string root, out IReadOnlyDictionary<string, Declaration> results)
    {
        ArgumentNullException.ThrowIfNull(root);
        results = new Dictionary<string, Declaration>();
        try
        {
            var path = Path.Combine(root, RelativePath);
            if (!File.Exists(path)) return true;
            var file = JsonSerializer.Deserialize<ResultsFile>(File.ReadAllText(path));
            if (file is { Declarations: not null } && file.SchemaVersion == SchemaVersion)
                results = file.Declarations;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Rewrites the file after one run: each declaration the run measured
    /// (<paramref name="measured"/>) gets its result, and each other
    /// declaration keeps its earlier one while its hashes in
    /// <paramref name="current"/> still match. <paramref name="baseline"/> is
    /// the baseline in force after the run, which says which survivors are
    /// accepted. <paramref name="reported"/> holds the TRULIC3017 the run
    /// reported for each survivor, after the config's override.
    /// <paramref name="rechecked"/> holds what the equivalence check said this
    /// build about the accepted survivors of unchanged declarations (null when
    /// the variant is gone), so a kept result reads as a fresh measurement
    /// would.
    /// </summary>
    public static void Record(
        string root,
        MutationRunReport report,
        IReadOnlyDictionary<MutationVariant, (string Op, string Edit, int Occurrence)> identities,
        IReadOnlyDictionary<MutationVariant, Diagnostic> reported,
        IReadOnlyDictionary<(string Target, (string Op, string Edit, int Occurrence) Identity), EquivalenceAssessment?> rechecked,
        IReadOnlyDictionary<string, MutationRatchet.Entry> current,
        IReadOnlyDictionary<string, MutationRatchet.Entry> baseline,
        Func<string, bool> measured)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(reported);
        ArgumentNullException.ThrowIfNull(rechecked);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(measured);

        var earlier = Read(root);
        var byTarget = report.Variants
            .GroupBy(v => v.Variant.TargetFqn, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var results = new SortedDictionary<string, Declaration>(StringComparer.Ordinal);
        foreach (var (target, entry) in current)
        {
            // Accepted only when the baseline in force still pins this
            // declaration's hashes: a changed one's acceptances are void.
            var accepted = baseline.TryGetValue(target, out var pinned)
                && pinned.Logic == entry.Logic && pinned.Rows == entry.Rows
                ? (pinned.Accepted ?? []).Select(a => a.Identity).ToHashSet()
                : [];
            if (measured(target))
            {
                var variants = byTarget.TryGetValue(target, out var found) ? found : [];
                results[target] = new Declaration(
                    entry.Logic,
                    entry.Rows,
                    variants.Count,
                    variants.Count(v => v.Outcome is MutationVariantOutcome.DistinguishedByRowFailure
                        or MutationVariantOutcome.DistinguishedByDefect
                        or MutationVariantOutcome.DistinguishedByProof
                        or MutationVariantOutcome.DistinguishedByAnalysis),
                    variants.Count(v => v.Outcome is MutationVariantOutcome.EquivalentProved or MutationVariantOutcome.EquivalentBySampling),
                    variants
                        .Where(v => v.Outcome == MutationVariantOutcome.Indistinguishable)
                        .Select(v =>
                        {
                            var identity = identities[v.Variant];
                            var diagnostic = reported.GetValueOrDefault(v.Variant);
                            return new Survivor(
                                identity.Op,
                                identity.Edit,
                                identity.Occurrence,
                                v.EquivalenceAssessment?.Verdict.ToString() ?? "NotRun",
                                v.EquivalenceAssessment?.Witness,
                                v.EquivalenceAssessment?.Row,
                                accepted.Contains(identity),
                                diagnostic?.Severity.ToString(),
                                diagnostic?.Message);
                        })
                        .ToList());
            }
            else if (earlier.TryGetValue(target, out var kept)
                     && kept.Logic == entry.Logic && kept.Rows == entry.Rows)
            {
                results[target] = Reconciled(target, kept, accepted, rechecked);
            }
        }

        try
        {
            var path = Path.Combine(root, RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new ResultsFile(SchemaVersion, results), JsonOptions) + "\n");
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The editor loses the counts until the next build; the build loses nothing.
        }
    }

    /// <summary>
    /// An unchanged declaration's earlier result as this build leaves it: a
    /// survivor the check now proves equivalent counts as equivalent, one
    /// whose variant is gone is no longer counted, one it now disproves
    /// carries the new verdict, and each is accepted exactly when the
    /// baseline in force accepts it.
    /// </summary>
    private static Declaration Reconciled(
        string target,
        Declaration kept,
        HashSet<(string Op, string Edit, int Occurrence)> accepted,
        IReadOnlyDictionary<(string Target, (string Op, string Edit, int Occurrence) Identity), EquivalenceAssessment?> rechecked)
    {
        var variants = kept.Variants;
        var equivalent = kept.Equivalent;
        var survivors = new List<Survivor>();
        foreach (var survivor in kept.Survivors)
        {
            var identity = (survivor.Op, survivor.Edit, survivor.Occurrence);
            var now = survivor;
            if (rechecked.TryGetValue((target, identity), out var assessment))
            {
                if (assessment is null)
                {
                    variants--;
                    continue;
                }
                if (assessment.Verdict is EquivalenceVerdict.Proved or EquivalenceVerdict.EquivalentBySampling)
                {
                    equivalent++;
                    continue;
                }
                now = now with
                {
                    Verdict = assessment.Verdict.ToString(),
                    Witness = assessment.Witness,
                    Row = assessment.Row,
                };
            }
            survivors.Add(now with { Accepted = accepted.Contains(identity) });
        }
        return kept with { Variants = variants, Equivalent = equivalent, Survivors = survivors };
    }
}
