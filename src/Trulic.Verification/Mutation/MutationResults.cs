using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Analysis.Mutation;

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

    /// <summary>One surviving variant: where its edit is, which variant it is,
    /// the equivalence verdict, and on a disproof the input and the row.</summary>
    internal sealed record Survivor(
        int Line,
        int Column,
        string Op,
        string Edit,
        int Occurrence,
        string Verdict,
        string? Witness,
        string? Row,
        bool Accepted);

    /// <summary>One declaration's last result, under the hashes it was measured at.</summary>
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
    public static IReadOnlyDictionary<string, Declaration> Read(string root)
    {
        ArgumentNullException.ThrowIfNull(root);
        try
        {
            var path = Path.Combine(root, RelativePath);
            if (!File.Exists(path)) return new Dictionary<string, Declaration>();
            var file = JsonSerializer.Deserialize<ResultsFile>(File.ReadAllText(path));
            return file is { Declarations: not null } && file.SchemaVersion == SchemaVersion
                ? file.Declarations
                : new Dictionary<string, Declaration>();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Dictionary<string, Declaration>();
        }
    }

    /// <summary>
    /// Rewrites the file after one run: each declaration the run measured
    /// (<paramref name="measured"/>) gets its result, and each other
    /// declaration keeps its earlier one while its hashes in
    /// <paramref name="current"/> still match. <paramref name="baseline"/> is
    /// the baseline in force after the run, which says which survivors are
    /// accepted.
    /// </summary>
    public static void Record(
        string root,
        MutationRunReport report,
        IReadOnlyDictionary<MutationVariant, (string Op, string Edit, int Occurrence)> identities,
        IReadOnlyDictionary<string, MutationRatchet.Entry> current,
        IReadOnlyDictionary<string, MutationRatchet.Entry> baseline,
        Func<string, bool> measured)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(identities);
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
            if (measured(target))
            {
                var variants = byTarget.TryGetValue(target, out var found) ? found : [];
                // Accepted only when the baseline in force still pins this
                // declaration's hashes: a changed one's acceptances are void.
                var accepted = baseline.TryGetValue(target, out var pinned)
                    && pinned.Logic == entry.Logic && pinned.Rows == entry.Rows
                    ? (pinned.Accepted ?? []).Select(a => a.Identity).ToHashSet()
                    : [];
                results[target] = new Declaration(
                    entry.Logic,
                    entry.Rows,
                    variants.Count,
                    variants.Count(v => v.Outcome is MutationVariantOutcome.DistinguishedByRowFailure
                        or MutationVariantOutcome.DistinguishedByDefect
                        or MutationVariantOutcome.DistinguishedByProof
                        or MutationVariantOutcome.DistinguishedByAnalysis),
                    variants.Count(v => v.Outcome == MutationVariantOutcome.EquivalentProved),
                    variants
                        .Where(v => v.Outcome == MutationVariantOutcome.Indistinguishable)
                        .Select(v =>
                        {
                            var identity = identities[v.Variant];
                            return new Survivor(
                                v.Variant.Location.Line,
                                v.Variant.Location.Column,
                                identity.Op,
                                identity.Edit,
                                identity.Occurrence,
                                v.EquivalenceAssessment?.Verdict.ToString() ?? "NotRun",
                                v.EquivalenceAssessment?.Witness,
                                v.EquivalenceAssessment?.Row,
                                accepted.Contains(identity));
                        })
                        .ToList());
            }
            else if (earlier.TryGetValue(target, out var kept)
                     && kept.Logic == entry.Logic && kept.Rows == entry.Rows)
            {
                results[target] = kept;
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
}
