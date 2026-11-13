using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;

namespace Trulic.Verification.Mutation;

/// <summary>
/// Typed mutation evidence pinned to the declaration logic, judging rows and
/// edit catalog. Unchanged declarations retain verdicts and sample provenance.
/// </summary>
internal static class MutationRatchet
{
    public const string SchemaVersion = "0.4";

    /// <summary>
    /// The version of the edit catalog the baseline was measured with. Bump it
    /// when the generator derives a variant it did not derive before: a stored
    /// baseline of another version re-measures every declaration once, so
    /// code the old catalog measured meets the new edits. Bump it too when a
    /// verdict needs evidence a stored one lacks: version 5 combines exact Rational evidence
    /// with the run of every stored Z3 verdict (#1049), and version 6 fails a forall claim
    /// on a Z3 defect model the run confirms, where a sampler could hold (#1261). Every build re-measures every
    /// declaration until <c>trulic compile --update-baseline</c> records the
    /// new version.
    /// <c>MutationRatchetTests.TheCatalogVersion_MovesWithTheOperatorSet</c>
    /// holds it beside the operator set.
    /// </summary>
    public const int CatalogVersion = 8;

    /// <summary>The file, at the root beside the root <c>trulic.json</c>.</summary>
    public const string FileName = "mutation-baseline.json";

    /// <summary>A hash as the baseline spells it: 16 lowercase hex digits.</summary>
    public static string FormatLogicHash(ulong hash) =>
        hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);

    internal sealed record Entry(
        string Logic, string Rows,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocMutationCounts? Verdicts = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DocMutationVariant>? Variants = null);

    /// <summary>The versioned typed evidence file.</summary>
    internal sealed record BaselineFile(
        string SchemaVersion,
        int? Catalog,
        IReadOnlyDictionary<string, Entry> Declarations);

    /// <summary>A stored baseline: its entries and the catalog that measured
    /// them.</summary>
    internal sealed record Stored(IReadOnlyDictionary<string, Entry> Entries, int Catalog);

    /// <summary>Why a stored file could not be read.</summary>
    internal enum ReadProblem
    {
        /// <summary>Not a baseline this reader understands.</summary>
        Malformed,

        /// <summary>A schema-0.1 file, which stored only Logic Hashes and
        /// accepted every survivor of an unchanged declaration silently.</summary>
        OlderSchema,
        RetiredAcceptance,
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        // The indent break is pinned. Left at its default the writer takes
        // Environment.NewLine, so the same modules produce different bytes on
        // Windows and on Linux, and a regeneration on the other platform
        // rewrites every line of a file nothing changed.
        NewLine = "\n",
        // An edit is read by people: `>` stays `>`.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Each position a node of <paramref name="declaration"/>'s
    /// body begins at, numbered in the order a walk of the body first meets
    /// it (review N22).</summary>
    private static Dictionary<(int Line, int Column), int> Places(FunctionDecl declaration)
    {
        var places = new Dictionary<(int, int), int>();
        if (declaration.Body is null) return places;
        Visit(declaration.Body);
        return places;

        void Visit(AstNode node)
        {
            places.TryAdd((node.Location.Line, node.Location.Column), places.Count);
            foreach (var child in AstWalk.Children(node)) Visit(child);
        }
    }

    /// <summary>The current hashes of every declaration the Logic Hasher
    /// covers, before mutation measures its variants.
    /// <para>A declaration with outcomes in <paramref name="untakenOutcomes"/>
    /// (those TRULIC3005 names, <see cref="MutationBaseline.UntakenOutcomes"/>)
    /// is measured without the variants inside them, so its rows hash folds
    /// them in: when the set changes — a row takes one, or the project
    /// switches TRULIC3005 off — the stored hash no longer matches and the
    /// declaration is measured again (review r4438976672). A key enters by
    /// its decision's place among the declaration's syntax, so an edit that
    /// moves the keys but not the outcomes (lines above the declaration, a
    /// comment inside it) does not (review N18, N22). A declaration with
    /// none keeps its plain rows hash.</para></summary>
    public static IReadOnlyDictionary<string, Entry> Current(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>>? untakenOutcomes = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var logic = LogicHasher.ComputeTargetHashes(modules);
        var rows = LogicHasher.ComputeRowHashes(modules);
        var current = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var declarations = modules.SelectMany(module => CheckOwners.Functions(module)
            .Select(fn => (Target: CheckOwners.Target(module, fn), Function: fn)))
            .ToLookup(owner => CheckOwners.DeclarationTarget(owner.Target), StringComparer.Ordinal);
        foreach (var (target, hash) in logic)
        {
            var rowsHash = rows.TryGetValue(target, out var r) ? r : 0UL;
            foreach (var owner in declarations[target])
            {
                if (!owner.Function.Visibility.EmitsPublic())
                    rowsHash = LogicHasher.Combine(rowsHash, (ulong)owner.Function.Visibility);
                if (untakenOutcomes is not null && untakenOutcomes.TryGetValue(owner.Target, out var untaken) && untaken.Count > 0)
                    rowsHash = WithUntaken(rowsHash, untaken, owner.Function);
            }
            current[target] = new Entry(FormatLogicHash(hash), FormatLogicHash(rowsHash));
        }
        return current;
    }

    // FNV-1a over the rows hash and the untaken outcomes in a fixed order, so
    // the same set gives the same bytes on every run and platform. A key's
    // decision is named by its place among the positions the declaration's
    // syntax begins at (Places): the Logic Hash and the rows hash ignore
    // layout, and so does this. A comment or a blank line adds no node, and
    // an edit that adds one changes the Logic Hash. A key at no node's
    // position (none is known) keeps its line from the declaration's first.
    private static ulong WithUntaken(ulong rowsHash, IReadOnlySet<Coverage.OutcomeKey> untaken, FunctionDecl? declaration)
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

    /// <summary>The baseline file content: declarations in ordinal order, so
    /// the file is deterministic and diff-friendly.
    /// <para>
    /// The text ends with a final newline, which <c>.editorconfig</c> asks of
    /// every committed file. The writer appends it rather than a person adding
    /// it to the file, because a committed baseline must reproduce byte for
    /// byte from <c>trulic compile --update-baseline</c>. Every break is
    /// a bare line feed, the indent breaks above included, so a run on Windows
    /// and a run on Linux write the same bytes.
    /// </para></summary>
    public static string Write(IReadOnlyDictionary<string, Entry> declarations)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        var sorted = new SortedDictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var (target, entry) in declarations)
            sorted[target] = entry;
        return JsonSerializer.Serialize(new BaselineFile(SchemaVersion, CatalogVersion, sorted), JsonOptions) + "\n";
    }

    /// <summary>Read complete typed evidence, or refuse malformed and retired data.</summary>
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
                        || (variant.Equivalence is { } equivalence && !Enum.IsDefined(equivalence)) || variant.Owners is not { Count: > 0 } || variant.Owners.Any(string.IsNullOrWhiteSpace)
                        || variant.Occurrence < 1 || !seen.Add((variant.Subject, variant.Op, variant.Edit, variant.Occurrence))) return (null, ReadProblem.Malformed);
                    if (variant.Owners.Distinct(StringComparer.Ordinal).Count() != variant.Owners.Count
                        || variant.Verdict == DocMutationVerdict.EquivalentProved
                            && (variant.Equivalence != DocEquivalenceVerdict.Proved || variant.Sampling?.ProverDiagnosticCode is not null)
                        || variant.Verdict is not (DocMutationVerdict.EquivalentProved or DocMutationVerdict.EquivalentBySampling)
                            && variant.Equivalence is DocEquivalenceVerdict.Proved or DocEquivalenceVerdict.EquivalentBySampling)
                        return (null, ReadProblem.Malformed);
                    if (variant.Sampling is { } measured
                        && (measured.Requested <= 0 || measured.Attempted < 0 || measured.Compared < 0 || measured.Excluded < 0 || measured.Lost < 0
                            || measured.Attempted > measured.Requested || measured.Attempted != measured.Compared + measured.Excluded + measured.Lost
                            || measured.RequiredBoundaryCases < 0 || measured.BoundaryInputs is null || measured.ParameterDomains is null
                            || measured.BoundariesComplete && (measured.RequiredBoundaryCases <= 0 || measured.Attempted < measured.RequiredBoundaryCases)
                            || measured.BoundaryInputs.Count != Math.Min(measured.RequiredBoundaryCases, measured.Attempted)
                            || measured.InputDigest is not { Length: 64 } || measured.InputDigest.Any(character => !char.IsAsciiHexDigitLower(character))))
                        return (null, ReadProblem.Malformed);
                    if (variant.Verdict == DocMutationVerdict.EquivalentBySampling
                        && (variant.Equivalence != DocEquivalenceVerdict.EquivalentBySampling
                            || variant.DiagnosticCode != Trulic.Compiler.Diagnostics.DiagnosticCodes.ProofRefusedNonExactOperation
                            || string.IsNullOrWhiteSpace(variant.Cause) || variant.Sampling is not { Compared: > 0, Lost: 0, BoundariesComplete: true } sample
                            || string.IsNullOrWhiteSpace(sample.ProverDiagnosticCode) || string.IsNullOrWhiteSpace(sample.ProverCause)
                            || sample.Requested <= 0 || sample.Attempted < 0 || sample.Excluded < 0 || sample.RequiredBoundaryCases < 0
                            || sample.Attempted > sample.Requested || sample.Attempted != sample.Compared + sample.Excluded
                            || sample.BoundaryInputs is null || sample.ParameterDomains is null || sample.BoundaryInputs.Count != sample.RequiredBoundaryCases
                            || sample.InputDigest is not { Length: 64 } || sample.InputDigest.Any(character => !char.IsAsciiHexDigitLower(character)))) return (null, ReadProblem.Malformed);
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

    /// <summary>Exactly 16 lowercase hex digits — the shape
    /// <see cref="FormatLogicHash"/> writes.</summary>
    private static bool IsHash(string? value)
    {
        if (value is null || value.Length != 16) return false;
        foreach (var c in value)
        {
            if (c is (< '0' or > '9') and (< 'a' or > 'f')) return false;
        }
        return true;
    }

    /// <summary>
    /// Whether <paramref name="target"/> must be mutated: the stored baseline
    /// has never seen it, or either stored hash differs from the current one.
    /// A declaration the current hasher does not cover counts as changed — the
    /// step must fail loudly rather than silently tolerate what it cannot key.
    /// </summary>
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

    /// <summary>The edit identity shared by storage and diagnostics.</summary>
    public static string EditOf(MutationVariant variant) => $"{variant.Original} -> {variant.Replacement}";

    /// <summary>
    /// One module's generated variants in the run's order: by where the edit
    /// starts, then in generation order. <see cref="Identities"/> counts
    /// occurrences in this order, so the editor, which places a stored
    /// survivor by its identity, orders the same way.
    /// </summary>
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

    /// <summary>
    /// Each variant's identity within its declaration: its operator, its edit
    /// and which occurrence of that pair it is, counted in the order given
    /// (the run's deterministic source order, <see cref="InRunOrder"/>).
    /// </summary>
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
