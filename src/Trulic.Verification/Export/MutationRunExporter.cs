using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Verification.Mutation;
using Policy = Trulic.Verification.MutationPolicy;

namespace Trulic.Verification;

/// <summary>
/// The machine-readable `compile mutate` run artifact
/// (<c>docs/spec/mutation-run.schema.json</c>): the whole run in the native
/// mutation vocabulary — per-declaration variants with their outcomes and
/// honesty counters, the effective-oracle figures, and the tiers the run
/// excluded. Deliberately timestamp-free: the artifact is a deterministic
/// function of the sources and options, so two runs over the same input are
/// byte-identical.
/// </summary>
/// <param name="SchemaVersion">Version of the artifact schema.</param>
/// <param name="EffectiveOracleSize">Verified verify rows available to
/// oracles — the denominator honesty figure (ADR-0019).</param>
/// <param name="RefusedVerifyRowCount">Baseline verify rows that Refused,
/// permitted but excluded from every oracle.</param>
/// <param name="ExcludedTiers">Verification tiers this run did NOT assess —
/// a result against a partial oracle is a different claim and must say so.</param>
/// <param name="DenominatorSize">Variants in the distinguishing-power
/// denominator (policy-decided).</param>
/// <param name="DistinguishedCount">Distinguished variants inside the
/// denominator (ByAnalysis is excluded by the policy).</param>
/// <param name="IndistinguishableCount">Indistinguishable variants — the
/// under-constraint findings.</param>
/// <param name="UnassessedCount">Variants the harness dropped before they
/// reached a verdict.</param>
/// <param name="NoIndependentOracleCount">Variants whose every candidate row
/// was disqualified by entanglement.</param>
/// <param name="Loss">What the run lost, as
/// <c>MutationPolicy.trulic</c>'s MutationLoss names it: the same value the
/// console line and the exit code read, so the artifact cannot disagree with
/// them.</param>
/// <param name="Declarations">Per-declaration variant results, in the run's
/// deterministic order.</param>
internal sealed record MutationRunArtifact(
    string SchemaVersion,
    int EffectiveOracleSize,
    int RefusedVerifyRowCount,
    IReadOnlyList<string> ExcludedTiers,
    int DenominatorSize,
    int DistinguishedCount,
    int IndistinguishableCount,
    int UnassessedCount,
    int NoIndependentOracleCount,
    string Loss,
    IReadOnlyList<MutationDeclarationArtifact> Declarations);

/// <summary>One mutated declaration's slice of the run artifact.</summary>
/// <param name="Target">Module-qualified declaration name.</param>
/// <param name="LogicHash">The declaration's transitive Logic Hash
/// (16 lowercase hex digits), the identity the `--fail-on-new` ratchet keys
/// on. Empty when the hasher does not cover the declaration kind.</param>
/// <param name="Variants">The declaration's assessed variants, in
/// generation order.</param>
internal sealed record MutationDeclarationArtifact(
    string Target,
    string LogicHash,
    IReadOnlyList<MutationVariantArtifact> Variants);

/// <summary>One assessed variant in the run artifact.</summary>
internal sealed record MutationVariantArtifact(
    MutationOp Op,
    int Line,
    int Column,
    int? EndLine,
    int? EndColumn,
    string Original,
    string Replacement,
    MutationVariantOutcome Outcome,
    int OracleRowCount,
    int DisqualifiedRowCount,
    int ExecutedRowCount,
    bool SiteReached,
    bool CountsInDenominator,
    EquivalenceAssessment? EquivalenceAssessment);

/// <summary>Builds and serializes the `compile mutate` run artifact.</summary>
internal static class MutationRunExporter
{
    public const string SchemaVersion = "0.7";

    /// <summary>The tier names a run reports as excluded. Module verification
    /// conditions never run per variant (ADR-0019); <c>verify … forall</c>
    /// claims, proven and sampled, join only with the opt-in forall tier
    /// (#922).</summary>
    public static IReadOnlyList<string> ExcludedTiers(bool withProofs) =>
        withProofs
            ? new[] { "ModuleVerificationConditions" }
            : new[] { "ForallClaims", "ModuleVerificationConditions" };

    /// <summary>A declaration Logic Hash rendered the way every mutation
    /// surface spells it: 16 lowercase hex digits.</summary>
    public static string FormatLogicHash(ulong hash) =>
        hash.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>
    /// The artifact for a run that never had a baseline to mutate — an
    /// input tree with no module, allowed by <c>--allow-empty</c>. A
    /// <c>--format json</c> consumer must receive a parseable artifact
    /// rather than zero bytes, so the run and its exit code agree about
    /// whether a run happened.
    /// </summary>
    public static MutationRunArtifact EmptyArtifact(bool withProofs, Policy.MutationLoss loss) =>
        new(
            SchemaVersion, 0, 0, ExcludedTiers(withProofs), 0, 0, 0, 0, 0,
            LossName(loss),
            Array.Empty<MutationDeclarationArtifact>());

    /// <summary>The artifact's spelling of a loss shape — the one fold, so
    /// the JSON name and the console line come from one decision.</summary>
    public static string LossName(Policy.MutationLoss loss) =>
        MutationOutcomePolicy.FoldLoss(loss, "NoLoss", "VariantsLost", "NothingAssessed", "NothingDerived");

    public static MutationRunArtifact ToArtifact(
        MutationBaseline baseline, MutationRunReport report, bool withProofs, Policy.MutationLoss loss)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(report);

        var hashes = LogicHasher.ComputeTargetHashes(baseline.Modules);
        var declarations = new List<MutationDeclarationArtifact>();
        foreach (var group in GroupByDeclaration(report))
        {
            declarations.Add(new MutationDeclarationArtifact(
                group.Key,
                hashes.TryGetValue(group.Key, out var hash) ? FormatLogicHash(hash) : "",
                group.Value.Select(ToArtifact).ToList()));
        }

        return new MutationRunArtifact(
            SchemaVersion,
            report.EffectiveOracleSize,
            report.RefusedVerifyRowCount,
            ExcludedTiers(withProofs),
            report.DenominatorSize,
            report.DistinguishedCount,
            report.IndistinguishableCount,
            report.Variants.Count(v => v.Outcome == MutationVariantOutcome.Unassessed),
            report.Variants.Count(v => v.Outcome == MutationVariantOutcome.NoIndependentOracle),
            LossName(loss),
            declarations);
    }

    /// <summary>Variants grouped by target declaration, preserving the run's
    /// deterministic first-appearance order.</summary>
    public static IReadOnlyList<KeyValuePair<string, IReadOnlyList<MutationVariantResult>>>
        GroupByDeclaration(MutationRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var order = new List<string>();
        var byTarget = new Dictionary<string, List<MutationVariantResult>>(StringComparer.Ordinal);
        foreach (var variant in report.Variants)
        {
            if (!byTarget.TryGetValue(variant.Variant.TargetFqn, out var list))
            {
                list = new List<MutationVariantResult>();
                byTarget[variant.Variant.TargetFqn] = list;
                order.Add(variant.Variant.TargetFqn);
            }
            list.Add(variant);
        }
        return order
            .Select(t => new KeyValuePair<string, IReadOnlyList<MutationVariantResult>>(t, byTarget[t]))
            .ToList();
    }

    /// <summary>The exact serialization the artifact ships with: PascalCase
    /// property names, string-valued enums, indented — the
    /// <c>verification-result</c> discipline.</summary>
    public static string ToJson(MutationRunArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        return JsonSerializer.Serialize(artifact, JsonOptions);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        // Operators (`>`, `>=`, `&&`) are the artifact's payload; the default
        // escaper would render them as \uXXXX. Same choice as the doc JSON
        // artifact (DocumentationJsonEmitter): the file is read by tools and
        // humans, never interpolated into HTML.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static MutationVariantArtifact ToArtifact(MutationVariantResult result) =>
        new(result.Variant.Op,
            result.Variant.Location.Line,
            result.Variant.Location.Column,
            result.Variant.End?.Line,
            result.Variant.End?.Column,
            result.Variant.Original,
            result.Variant.Replacement,
            result.Outcome,
            result.OracleRowCount,
            result.DisqualifiedRowCount,
            result.ExecutedRowCount,
            result.SiteReached,
            result.CountsInDenominator,
            result.EquivalenceAssessment);
}
