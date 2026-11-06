using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Mutation;

/// <summary>The editor projection of the persisted mutation evidence.</summary>
internal static class MutationResults
{
    public const string SchemaVersion = "3";
    public static readonly string RelativePath = Path.Combine(".trulic", "mutation-results.json");
    internal sealed record Survivor(string Op, string Edit, int Occurrence, string Verdict,
        string? Witness, string? Row, string? Severity = null, string? Message = null);
    internal sealed record Declaration(string Logic, string Rows, int Variants, int Killed, int Equivalent,
        IReadOnlyList<Survivor> Survivors, DocMutationCounts? Verdicts = null, IReadOnlyList<DocMutationVariant>? Details = null);
    private sealed record ResultsFile(string SchemaVersion, string Toolchain, int Catalog, IReadOnlyDictionary<string, Declaration> Declarations);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, NewLine = "\n", Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static IReadOnlyDictionary<string, Declaration> Read(string root) =>
        TryRead(root, out var results) ? results : new Dictionary<string, Declaration>();

    public static bool TryRead(string root, out IReadOnlyDictionary<string, Declaration> results)
    {
        ArgumentNullException.ThrowIfNull(root);
        results = new Dictionary<string, Declaration>();
        try
        {
            var path = Path.Combine(root, RelativePath);
            if (File.Exists(path))
            {
                var file = JsonSerializer.Deserialize<ResultsFile>(File.ReadAllText(path), JsonOptions);
                if (file is { Declarations: not null } && file.SchemaVersion == SchemaVersion
                    && file.Toolchain == TrulicVersion.ProofCacheKey && file.Catalog == MutationRatchet.CatalogVersion) results = file.Declarations;
            }
            else if (File.Exists(Path.Combine(root, MutationRatchet.FileName)))
            {
                var (stored, _) = MutationRatchet.Read(File.ReadAllText(Path.Combine(root, MutationRatchet.FileName)));
                if (stored is not null && stored.Catalog == MutationRatchet.CatalogVersion) results = Project(stored.Entries, new Dictionary<(string, string, string, int), Diagnostic>());
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { return false; }
    }

    private static SortedDictionary<string, Declaration> Project(IReadOnlyDictionary<string, MutationRatchet.Entry> evidence,
        IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), Diagnostic> reported)
    {
        var results = new SortedDictionary<string, Declaration>(StringComparer.Ordinal);
        foreach (var (target, entry) in evidence)
        {
            if (entry.Verdicts is not { } counts || entry.Variants is not { } variants) continue;
            var survivors = variants.Where(variant => variant.Verdict == DocMutationVerdict.Indistinguishable).Select(variant =>
            {
                reported.TryGetValue((target, variant.Op, variant.Edit, variant.Occurrence), out var diagnostic);
                return new Survivor(variant.Op, variant.Edit, variant.Occurrence, variant.Equivalence?.ToString() ?? "NotRun",
                    variant.Witness, variant.Row, diagnostic?.Severity.ToString(), diagnostic?.Message);
            }).ToArray();
            results[target] = new Declaration(entry.Logic, entry.Rows, counts.Variants,
                counts.ByRow + counts.ByDefect + counts.ByAnalysis + counts.ByProof, counts.EquivalentZ3 + counts.EquivalentSampled,
                survivors, counts, variants);
        }
        return results;
    }

    public static void Record(string root, IReadOnlyDictionary<string, MutationRatchet.Entry> evidence,
        IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), Diagnostic> reported)
    {
        ArgumentNullException.ThrowIfNull(root);
        var results = Project(evidence, reported);
        try
        {
            var path = Path.Combine(root, RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new ResultsFile(SchemaVersion, TrulicVersion.ProofCacheKey, MutationRatchet.CatalogVersion, results), JsonOptions) + "\n");
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { /* The durable baseline remains available to readers. */ }
    }
}
