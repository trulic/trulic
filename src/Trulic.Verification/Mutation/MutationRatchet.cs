using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

internal static class MutationRatchet
{
    public const string SchemaVersion = "0.5";

    public const int CatalogVersion = 13;

    public const string FileName = "mutation-baseline.json";

    public static string FormatLogicHash(ulong hash) =>
        hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);

    internal sealed record Entry(
        string Logic, string Rows,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocMutationCounts? Verdicts = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DocMutationVariant>? Variants = null)
    {
        // The editor can reconstruct caller evidence but cannot rerun the build's outcome analysis.
        [JsonIgnore] public string? SourceRows { get; init; }
    }

    internal sealed record BaselineFile(
        string SchemaVersion,
        int? Catalog,
        IReadOnlyDictionary<string, Entry> Declarations);

    internal sealed record Stored(IReadOnlyDictionary<string, Entry> Entries, int Catalog);

    internal enum ReadProblem
    {
        Malformed,

        OlderSchema,
        RetiredAcceptance,
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NewLine = "\n",
        // An edit is read by people: `>` stays `>`.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static Dictionary<(int Line, int Column), int> Places(BoundCheckOwner declaration)
    {
        var places = new Dictionary<(int, int), int>();
        if (declaration.Body is null) return places;
        foreach (var node in HirWalk.DescendantsAndSelf(declaration.Body))
        {
            if (node.Synthesized || node is BoundConversion or BoundLanding or BoundPresentRead)
                continue;
            places.TryAdd((node.Location.Line, node.Location.Column), places.Count);
        }
        return places;
    }

    public static IReadOnlyDictionary<string, Entry> Current(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>>? untakenOutcomes = null,
        AnalysisResult? analysis = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        IReadOnlyList<BoundModule>? boundModules = null;
        if (analysis?.Bound is { Count: > 0 } existing && existing.Count == modules.Count)
        {
            var same = true;
            for (var i = 0; i < modules.Count; i++)
            {
                if (!ReferenceEquals(existing[i].Syntax, modules[i]))
                {
                    same = false;
                    break;
                }
            }
            if (same)
                boundModules = existing;
        }
        var logic = boundModules is not null
            ? LogicHasher.ComputeBoundTargetHashes(boundModules)
            : LogicHasher.ComputeTargetHashes(modules);
        var rows = boundModules is not null
            ? LogicHasher.ComputeBoundRowHashes(boundModules)
            : LogicHasher.ComputeRowHashes(modules);
        var current = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var declarations = (boundModules ?? HirBinder.Bind(modules)).SelectMany(BoundCheckOwner.Of)
            .ToLookup(owner => CheckOwners.DeclarationTarget(owner.Target), StringComparer.Ordinal);
        foreach (var (target, hash) in logic)
        {
            var rowsHash = rows.TryGetValue(target, out var r) ? r : 0UL;
            foreach (var owner in declarations[target])
            {
                if (!owner.Visibility.EmitsPublic())
                    rowsHash = LogicHasher.Combine(rowsHash, (ulong)owner.Visibility);
            }
            var sourceRows = rowsHash;
            if (untakenOutcomes is not null)
            {
                foreach (var owner in declarations[target])
                    if (untakenOutcomes.TryGetValue(owner.Target, out var untaken) && untaken.Count > 0)
                        rowsHash = WithUntaken(rowsHash, untaken, owner);
            }
            current[target] = new Entry(FormatLogicHash(hash), FormatLogicHash(rowsHash))
            {
                SourceRows = rowsHash == sourceRows ? null : FormatLogicHash(sourceRows),
            };
        }
        return current;
    }

    private static ulong WithUntaken(ulong rowsHash, IReadOnlySet<Coverage.OutcomeKey> untaken, BoundCheckOwner? declaration)
    {
        var places = declaration is null ? new Dictionary<(int, int), int>() : Places(declaration);
        var start = declaration?.Location.Line ?? 0;
        var text = new System.Text.StringBuilder(FormatLogicHash(rowsHash));
        foreach (var key in untaken.OrderBy(k => k.Line).ThenBy(k => k.Column).ThenBy(k => k.Kind).ThenBy(k => k.OutcomeId))
        {
            var at = places.TryGetValue((key.Line, key.Column), out var place)
                ? $"@{place}"
                : $"{key.Line - start}:{key.Column}";
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"|{at}:{key.Kind}#{key.OutcomeId}");
        }
        var hash = 14695981039346656037UL;
        foreach (var c in text.ToString())
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    public static string Write(IReadOnlyDictionary<string, Entry> declarations)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        var sorted = new SortedDictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var (target, entry) in declarations)
        {
            // Example identities belong to the local run. A checked-in baseline cannot certify a row.
            sorted[target] = entry with
            {
                Variants = entry.Variants?.Select(variant => variant.CaughtBy is null ? variant : variant with { CaughtBy = null }).ToArray(),
            };
        }
        return JsonSerializer.Serialize(new BaselineFile(SchemaVersion, CatalogVersion, sorted), JsonOptions) + "\n";
    }

    public static (Stored? Stored, ReadProblem? Problem) Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using (var document = JsonDocument.Parse(json))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) return (null, ReadProblem.Malformed);
                if (RetiredKey(document.RootElement)) return (null, ReadProblem.RetiredAcceptance);
                if (!document.RootElement.TryGetProperty("SchemaVersion", out var version) || version.ValueKind != JsonValueKind.String)
                    return (null, ReadProblem.Malformed);
                if (version.GetString() is "0.1" or "0.2" or "0.3") return (null, ReadProblem.OlderSchema);
                if (version.GetString() == "0.4") return (new Stored(new Dictionary<string, Entry>(), 0), null);
                if (version.GetString() != SchemaVersion) return (null, ReadProblem.Malformed);
            }
            var file = JsonSerializer.Deserialize<BaselineFile>(json, JsonOptions);
            if (file is null) return (null, ReadProblem.Malformed);
            if (file.Declarations is null || file.Catalog is not >= 1) return (null, ReadProblem.Malformed);
            var catalog = file.Catalog.Value;
            foreach (var (target, entry) in file.Declarations)
            {
                if (string.IsNullOrWhiteSpace(target) || entry is null || !IsHash(entry.Logic) || !IsHash(entry.Rows)
                    || entry.Verdicts is null || entry.Variants is null || entry.Variants.Any(variant => variant is null)
                    || entry.Verdicts != DocMutationCounts.Of(entry.Variants)) return (null, ReadProblem.Malformed);
                var seen = new HashSet<(string, string, string, int)>();
                foreach (var variant in entry.Variants)
                {
                    if (variant is null || !Enum.IsDefined(variant.Verdict)
                        || !Enum.GetNames<MutationOp>().Contains(variant.Op, StringComparer.Ordinal) || string.IsNullOrWhiteSpace(variant.Edit)
                        || variant.Subject != target || variant.OracleRows < 0 || variant.DisqualifiedRows < 0 || variant.ExecutedRows < 0
                        || (variant.Equivalence is { } equivalence && !Enum.IsDefined(equivalence)) || variant.Owners is null || variant.Owners.Any(string.IsNullOrWhiteSpace)
                        || variant.Occurrence < 1 || !seen.Add((variant.Subject, variant.Op, variant.Edit, variant.Occurrence))) return (null, ReadProblem.Malformed);
                    if (variant.Owners.Distinct(StringComparer.Ordinal).Count() != variant.Owners.Count
                        || variant.Verdict == DocMutationVerdict.EquivalentProved
                            && (variant.Equivalence != DocEquivalenceVerdict.Proved || variant.Sampling?.ProverDiagnosticCode is not null)
                        || variant.Verdict is not (DocMutationVerdict.EquivalentProved or DocMutationVerdict.EquivalentByExhaustion)
                            && variant.Equivalence is DocEquivalenceVerdict.Proved or DocEquivalenceVerdict.EquivalentByExhaustion)
                        return (null, ReadProblem.Malformed);
                    if (variant.Sampling is { } measured
                        && (measured.Requested <= 0 || measured.Attempted < 0 || measured.Compared < 0 || measured.Excluded < 0 || measured.Lost < 0
                            || measured.Attempted > measured.Requested || measured.Attempted != measured.Compared + measured.Excluded + measured.Lost
                            || measured.RequiredBoundaryCases < 0 || measured.BoundaryInputs is null || measured.ParameterDomains is null
                            || measured.BoundariesComplete && (measured.RequiredBoundaryCases <= 0 || measured.Attempted < measured.RequiredBoundaryCases)
                            || measured.BoundaryInputs.Count != Math.Min(measured.RequiredBoundaryCases, measured.Attempted)
                            || measured.InputDigest is not { Length: 64 } || measured.InputDigest.Any(character => !char.IsAsciiHexDigitLower(character))))
                        return (null, ReadProblem.Malformed);
                    if (variant is { Verdict: DocMutationVerdict.Indistinguishable, Equivalence: DocEquivalenceVerdict.Refused,
                            Comparison: null, Sampling: { Attempted: > 0, Limitation: null } agreement }
                        && (agreement.Compared == 0 || !agreement.BoundariesComplete || agreement.Lost != 0
                            || string.IsNullOrWhiteSpace(agreement.ProverDiagnosticCode)
                            || string.IsNullOrWhiteSpace(agreement.ProverCause)))
                        return (null, ReadProblem.Malformed);
                    if (variant.Verdict == DocMutationVerdict.EquivalentByExhaustion
                        && (variant.Equivalence != DocEquivalenceVerdict.EquivalentByExhaustion
                            || variant.Sampling is not null || string.IsNullOrWhiteSpace(variant.Cause)))
                        return (null, ReadProblem.Malformed);
                }
            }
            return (new Stored(file.Declarations, catalog), null);
        }
        catch (JsonException)
        {
            return (null, ReadProblem.Malformed);
        }
    }

    private static bool RetiredKey(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var property in value.EnumerateObject())
                if (property.Name.Equals("Accepted", StringComparison.OrdinalIgnoreCase)
                    || property.Name.Equals("Reason", StringComparison.OrdinalIgnoreCase) || RetiredKey(property.Value)) return true;
        if (value.ValueKind == JsonValueKind.Array)
            foreach (var element in value.EnumerateArray()) if (RetiredKey(element)) return true;
        return false;
    }

    private static bool IsHash(string? value)
    {
        if (value is null || value.Length != 16) return false;
        foreach (var c in value)
        {
            if (c is (< '0' or > '9') and (< 'a' or > 'f')) return false;
        }
        return true;
    }

    public static bool IsChanged(
        string target,
        IReadOnlyDictionary<string, Entry> current,
        IReadOnlyDictionary<string, Entry> stored)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(stored);
        if (!current.TryGetValue(target, out var now)) return true;
        return !stored.TryGetValue(target, out var then)
            || !string.Equals(then.Logic, now.Logic, StringComparison.Ordinal)
            || !string.Equals(then.Rows, now.Rows, StringComparison.Ordinal)
            || then.Variants is null
            || then.Variants.Any(variant => variant.Comparison is not null
                && (variant.OriginalOutcome is null || variant.VariantOutcome is null
                    || variant.ComparedInput is null
                    || variant.VariantOutcome == DocMutationOutcomeKind.Rejected
                        && string.IsNullOrWhiteSpace(variant.VariantRejectionDisplay)));
    }

    public static string EditOf(MutationVariant variant) => $"{variant.Original} -> {variant.Replacement}";

    public static IReadOnlyList<MutationVariant> InRunOrder(IReadOnlyList<MutationVariant> generated)
    {
        ArgumentNullException.ThrowIfNull(generated);
        return generated
            .Select((variant, index) => (variant, index))
            .OrderBy(v => v.variant.Location.Line)
            .ThenBy(v => v.variant.Location.Column)
            .ThenBy(v => v.index)
            .Select(v => v.variant)
            .ToList();
    }

    public static IReadOnlyDictionary<MutationVariant, (string Op, string Edit, int Occurrence)> Identities(
        IEnumerable<MutationVariant> variants)
    {
        var counts = new Dictionary<(string Target, string Op, string Edit), int>();
        var identities = new Dictionary<MutationVariant, (string, string, int)>(ReferenceEqualityComparer.Instance);
        foreach (var variant in variants)
        {
            var op = variant.Op.ToString();
            var edit = EditOf(variant);
            var key = (variant.TargetFqn, op, edit);
            var occurrence = counts.TryGetValue(key, out var n) ? n + 1 : 1;
            counts[key] = occurrence;
            identities[variant] = (op, edit, occurrence);
        }
        return identities;
    }
}
