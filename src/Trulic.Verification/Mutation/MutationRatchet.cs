using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The stored side of incremental mutation (ADR-0019, #922): the root
/// <c>mutation-baseline.json</c>. It maps each declaration's module-qualified
/// name to the two hashes its mutation result depends on — the Logic Hash,
/// which folds everything the declaration calls, and the rows hash
/// (<see cref="LogicHasher.ComputeRowHashes"/>), which covers every row that
/// can judge it — plus the survivors accepted for it. A build mutates only the
/// declarations whose hashes differ from the stored ones, or that the file
/// does not name; every other declaration keeps its stored result.
/// <para>
/// An acceptance names one surviving variant by its operator, its edit and
/// which occurrence of that edit in the declaration it is, and carries the
/// author's reason. It holds only while both stored hashes match, so any
/// change to the declaration or to its judges voids it.
/// </para>
/// </summary>
internal static class MutationRatchet
{
    public const string SchemaVersion = "0.3";

    /// <summary>
    /// The version of the edit catalog the baseline was measured with. Bump it
    /// when the generator derives a variant it did not derive before: a stored
    /// baseline of another version re-measures every declaration once, so
    /// code the old catalog measured meets the new edits.
    /// <c>MutationRatchetTests.TheCatalogVersion_MovesWithTheOperatorSet</c>
    /// holds it beside the operator set.
    /// </summary>
    public const int CatalogVersion = 2;

    /// <summary>The file, at the root beside the root <c>trulic.json</c>.</summary>
    public const string FileName = "mutation-baseline.json";

    /// <summary>A hash as the baseline spells it: 16 lowercase hex digits.</summary>
    public static string FormatLogicHash(ulong hash) =>
        hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>One accepted survivor: the variant's operator, its edit as
    /// <c>original -&gt; replacement</c>, which occurrence of that edit in the
    /// declaration it is (from 1, in source order), and why it may stand.</summary>
    internal sealed record Acceptance(string Op, string Edit, int Occurrence, string Reason)
    {
        /// <summary>The variant this acceptance names, without its reason.</summary>
        [JsonIgnore]
        public (string Op, string Edit, int Occurrence) Identity => (Op, Edit, Occurrence);
    }

    /// <summary>One declaration's stored hashes and its accepted survivors.</summary>
    internal sealed record Entry(
        string Logic,
        string Rows,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyList<Acceptance>? Accepted = null);

    /// <summary>Serializable shape of the baseline file. A schema-0.2 file
    /// names no catalog, and was measured with catalog 1.</summary>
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
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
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

    /// <summary>The current entry of every declaration the Logic Hasher
    /// covers, with no acceptances.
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
        var declarations = new Dictionary<string, FunctionDecl>(StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var fn in module.Declarations.OfType<FunctionDecl>())
                declarations.TryAdd($"{module.Name}.{fn.Name}", fn);
        foreach (var (target, hash) in logic)
        {
            var rowsHash = rows.TryGetValue(target, out var r) ? r : 0UL;
            if (declarations.TryGetValue(target, out var declaration) && !declaration.Visibility.EmitsPublic())
                rowsHash = LogicHasher.Combine(rowsHash, (ulong)declaration.Visibility);
            if (untakenOutcomes is not null
                && untakenOutcomes.TryGetValue(target, out var untaken)
                && untaken.Count > 0)
            {
                rowsHash = WithUntaken(rowsHash, untaken, declarations.GetValueOrDefault(target));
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
            sorted[target] = entry.Accepted is { Count: 0 } ? entry with { Accepted = null } : entry;
        return JsonSerializer.Serialize(new BaselineFile(SchemaVersion, CatalogVersion, sorted), JsonOptions) + "\n";
    }

    /// <summary>Parse a stored baseline file, or say why it cannot be read: it
    /// is not valid JSON, has no declarations map, declares a schema version
    /// this reader does not understand, stores a hash that is not exactly 16
    /// lowercase hex digits, or an acceptance that does not name a variant
    /// (an unknown operator, an empty edit, an occurrence below 1, a missing
    /// reason, or the same variant twice). Without the hash check a malformed
    /// hash would read as a CHANGED declaration — a gate failure — instead of
    /// the malformed-baseline rejection the contract promises. An EMPTY reason
    /// reads: the build reports it, because it is the author's to fill in.</summary>
    public static (Stored? Stored, ReadProblem? Problem) Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using (var document = JsonDocument.Parse(json))
            {
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("SchemaVersion", out var version)
                    && version.ValueKind == JsonValueKind.String
                    && version.GetString() == "0.1")
                {
                    return (null, ReadProblem.OlderSchema);
                }
            }

            var file = JsonSerializer.Deserialize<BaselineFile>(json);
            var catalog = file?.SchemaVersion switch
            {
                "0.2" when file.Catalog is null => 1,
                SchemaVersion when file.Catalog is >= 1 => file.Catalog.Value,
                _ => (int?)null,
            };
            if (file?.Declarations is null || catalog is null)
                return (null, ReadProblem.Malformed);
            foreach (var entry in file.Declarations.Values)
            {
                if (entry is null || !IsHash(entry.Logic) || !IsHash(entry.Rows)) return (null, ReadProblem.Malformed);
                if (entry.Accepted is null) continue;
                var seen = new HashSet<(string, string, int)>();
                foreach (var acceptance in entry.Accepted)
                {
                    if (acceptance is null
                        || !Enum.TryParse<MutationOp>(acceptance.Op, ignoreCase: false, out _)
                        || string.IsNullOrWhiteSpace(acceptance.Edit)
                        || acceptance.Occurrence < 1
                        || acceptance.Reason is null
                        || !seen.Add(acceptance.Identity))
                        return (null, ReadProblem.Malformed);
                }
            }
            return (new Stored(file.Declarations, catalog.Value), null);
        }
        catch (JsonException)
        {
            return (null, ReadProblem.Malformed);
        }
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
            || !string.Equals(then.Rows, now.Rows, StringComparison.Ordinal);
    }

    /// <summary>The edit as an acceptance and a message spell it.</summary>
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
