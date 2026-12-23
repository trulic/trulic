using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Verification.Smt;

namespace Trulic.Verification.Mutation;

internal static class MutationResults
{
    public const string SchemaVersion = "4";
    public static readonly string RelativePath = Path.Combine(".trulic", "mutation-results.json");
    internal sealed record Survivor(string Op, string Edit, int Occurrence, string Verdict,
        string? Witness, string? Row, string? Severity = null, string? Message = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, ReplayValue>? Input = null);
    internal sealed record Declaration(string Logic, string Rows, int Variants, int Killed, int Equivalent,
        IReadOnlyList<Survivor> Survivors, DocMutationCounts? Verdicts = null, IReadOnlyList<DocMutationVariant>? Details = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceRows = null)
    {
        public bool Matches(MutationRatchet.Entry current) =>
            Logic == current.Logic && (SourceRows ?? Rows) == current.Rows;
    }
    internal sealed record ResultsFile(string SchemaVersion, string Toolchain, int Catalog,
        IReadOnlyDictionary<string, Declaration> Declarations,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? SkippedProjects = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MutationSubject[]? SkippedTargets = null);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, NewLine = "\n", Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static IReadOnlyDictionary<string, Declaration> Read(string root) =>
        TryRead(root, out var results) ? results.Declarations : new Dictionary<string, Declaration>();

    public static bool TryRead(string root, out ResultsFile results)
    {
        ArgumentNullException.ThrowIfNull(root);
        results = new ResultsFile(SchemaVersion, TrulicVersion.ProofCacheKey, MutationRatchet.CatalogVersion, new Dictionary<string, Declaration>());
        try
        {
            var path = Path.Combine(root, RelativePath);
            if (File.Exists(path))
            {
                var file = JsonSerializer.Deserialize<ResultsFile>(File.ReadAllText(path), JsonOptions);
                if (file is { Declarations: not null } && file.SchemaVersion == SchemaVersion
                    && file.Toolchain == TrulicVersion.ProofCacheKey && file.Catalog == MutationRatchet.CatalogVersion) results = file;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { return false; }
    }

    /// <param name="shown">A survivor as its hint shows it: the editor offers no row the hint leaves out.</param>
    private static SortedDictionary<string, Declaration> Project(IReadOnlyDictionary<string, MutationRatchet.Entry> evidence,
        IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), Diagnostic> reported,
        Func<DocMutationVariant, DocMutationVariant> shown,
        Func<DocMutationVariant, Dictionary<string, ReplayValue>?> input)
    {
        var results = new SortedDictionary<string, Declaration>(StringComparer.Ordinal);
        foreach (var (target, entry) in evidence)
        {
            if (entry.Verdicts is not { } counts || entry.Variants is not { } variants) continue;
            var survivors = new List<Survivor>();
            var details = new List<DocMutationVariant>(variants.Count);
            foreach (var variant in variants)
            {
                var survived = variant.Verdict == DocMutationVerdict.Indistinguishable;
                if (!survived && variant.Comparison is null && variant.Witness is null && variant.Sampling is null)
                {
                    details.Add(variant);
                    continue;
                }
                var hint = shown(variant);
                // The editor needs the catalog identity and row references even when a witness is hidden.
                details.Add(hint with { Edit = variant.Edit, CaughtBy = variant.CaughtBy });
                if (!survived) continue;
                reported.TryGetValue((target, variant.Op, variant.Edit, variant.Occurrence), out var diagnostic);
                var hidden = hint.Witness == DocRedaction.Placeholder || hint.Row == DocRedaction.Placeholder;
                survivors.Add(new Survivor(variant.Op, variant.Edit, variant.Occurrence, variant.Equivalence?.ToString() ?? "NotRun",
                    hidden ? null : hint.Witness, hidden ? null : hint.Row, diagnostic?.Severity.ToString(), diagnostic?.Message,
                    hidden || hint.Row != variant.Row || hint.Row is null || hint.Witness is null || hint.Equivalence != DocEquivalenceVerdict.Disproved
                        ? null : input(variant)));
            }
            results[target] = new Declaration(entry.Logic, entry.Rows, counts.Variants,
                counts.ByRow + counts.ByDefect + counts.ByAnalysis + counts.ByProof, counts.EquivalentZ3 + counts.EquivalentExhaustive,
                survivors, counts, details, entry.SourceRows);
        }
        return results;
    }

    public static void Record(string root, IReadOnlyDictionary<string, MutationRatchet.Entry> evidence,
        IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), Diagnostic> reported, IReadOnlySet<MutationSubject> skipped,
        Func<DocMutationVariant, DocMutationVariant> shown,
        Func<DocMutationVariant, Dictionary<string, ReplayValue>?> input)
    {
        ArgumentNullException.ThrowIfNull(root);
        Write(root, Project(evidence, reported, shown, input), skippedTargets: skipped.OrderBy(s => s.Target, StringComparer.Ordinal).ThenBy(s => s.Kind).ToArray());
    }

    public static void RecordSkipped(string root) =>
        Write(root, new SortedDictionary<string, Declaration>(StringComparer.Ordinal), ["."]);

    /// <summary>The results of a workspace compile (ADR-0050): every member's results in the workspace folder, for
    /// the language server opened there. Each member's folder keeps its own.</summary>
    public static void Merge(string root, IEnumerable<string> memberRoots)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(memberRoots);
        var union = new SortedDictionary<string, Declaration>(StringComparer.Ordinal);
        var projects = new List<string>();
        var targets = new List<MutationSubject>();
        foreach (var member in memberRoots)
        {
            if (!TryRead(member, out var results)) continue;
            if (results.SkippedProjects is { Length: > 0 })
                projects.Add(Path.GetRelativePath(root, member));
            if (results.SkippedTargets is { } skipped) targets.AddRange(skipped);
            foreach (var (target, declaration) in results.Declarations)
                union[target] = declaration;
        }
        Write(root, union, projects.ToArray(), targets.ToArray());
    }

    private static void Write(string root, SortedDictionary<string, Declaration> results,
        string[]? skippedProjects = null, MutationSubject[]? skippedTargets = null)
    {
        try
        {
            var path = Path.Combine(root, RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new ResultsFile(SchemaVersion, TrulicVersion.ProofCacheKey, MutationRatchet.CatalogVersion, results,
                skippedProjects is { Length: > 0 } ? skippedProjects : null,
                skippedTargets is { Length: > 0 } ? skippedTargets : null), JsonOptions) + "\n");
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { /* The durable baseline remains available to readers. */ }
    }
}
