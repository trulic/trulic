using System.Text;
using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Pins the intrinsic-member table in <c>docs/language-reference.md</c> §3.12 to
/// the compiler's <see cref="IntrinsicMemberCalls"/> set (ADR-0017 truthfulness).
/// The table is generated from the real intrinsic names, so a member documented
/// as shipped must be a real intrinsic, and a new intrinsic must be documented —
/// either drift fails the build. Regenerate with <c>UPDATE_GOLDENS=1</c>.
/// <para>
/// The RECEIVER column is read from <see cref="IntrinsicReceivers"/> rather than
/// written beside the meaning. Written by hand it said <c>Map.contains</c>, a
/// member no map carries (#810, #979): a doc column nothing checks is a claim,
/// and this one is now the compiler's own answer.
/// </para>
/// </summary>
public class IntrinsicReferenceTableTests
{
    private const string BeginMarker = "<!-- BEGIN GENERATED: intrinsic-members (IntrinsicReferenceTableTests) -->";
    private const string EndMarker = "<!-- END GENERATED: intrinsic-members -->";

    /// <summary>
    /// The one-line MEANING of each intrinsic member, keyed by the exact name in
    /// <see cref="IntrinsicMemberCalls"/>. The receivers it hangs off are not
    /// here: <see cref="IntrinsicReceivers"/> owns them and the generator reads
    /// them, so a meaning cannot name a receiver the table denies.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Catalog =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["toDecimalExact"] = "Exact Decimal representation; fails when the value has no bounded Decimal representation (§4.8)",
            ["toIntegerExact"] = "Exact Integer representation; fails for a fraction or an out-of-range value (§4.8)",
            ["mod"] = "Euclidean modulo in `0 <= r < abs(d)` → `Integer`; requires a provably nonzero divisor (`TRULIC2053`), totalizes `d == -1` to `0` (§4.8)",
            ["rem"] = "Truncated remainder with the sign of the dividend → `Integer`; requires a provably nonzero divisor (`TRULIC2053`), totalizes `d == -1` to `0` (§4.8)",
            ["add"] = "Append an element to a list, returning a new list — a map "
                + "inserts with `set`; on a time value or a `Duration`, the same value "
                + "shifted by a `Duration`, lowered to the host's own `Add`, so what "
                + "happens at the edge of the host type is the host's and no Trulic rule "
                + "owns it — a `Time` wraps and the other three throw (§3.1)",
            ["contains"] = "Element-membership test (List) / ordinal substring test (String, §3.1.2) / byte-membership test (Bytes) → `Boolean`; a `Map` tests a key with `containsKey` (§3.9.6)",
            ["startsWith"] = "Ordinal prefix test → `Boolean`; an empty prefix matches (§3.1.2)",
            ["endsWith"] = "Ordinal suffix test → `Boolean`; an empty suffix matches (§3.1.2)",
            ["slice"] = "At most `count` code points from `start` → `String`; both bounds clamp (§3.1.2)",
            ["Trim"] = "Remove the Unicode `White_Space` code points at both ends → `String`; the language states the 25-code-point set, not the host (§3.1.2); written `x.Trim`",
            ["replace"] = "Replace every ordinal occurrence of `old` with `new`, left to right and without overlap → `String`; an empty `old` returns the receiver unchanged (§3.1.2)",
            ["join"] = "Concatenate the parts of a `List<String>` with a separator between each two → `String`; an empty part keeps its place, and an empty list joins to `\"\"` (§3.1.2)",
            ["equalsIgnoringCase"] = "Equality of the two `toUpper(Locale.Invariant)` mappings → `Boolean`; a case mapping, not a case fold (§3.1.2)",
            ["containsKey"] = "Key-presence test → `Boolean`",
            ["get"] = "Look up an index / key / byte position → `Option<T>` / `Option<V>` / `Option<Integer>` (0..255)",
            ["set"] = "Replace at an index / key, returning a new collection — a List index must exist (out-of-range throws, §3.11); an absent Map key inserts",
            ["map"] = "Transform each element → `List<R>` of the results",
            ["filter"] = "Keep elements matching a predicate → `List<T>`, or a `List` of entries over a `Map`",
            ["sort"] = "Stable ascending order by a key selector → `List<T>`, or a `List` of entries over a `Map`; string keys by code point, while `sort(key, Collation)` uses the supplied linguistic order (§3.1.2, ADR-0034)",
            ["split"] = "Split on an ordinal separator; keeps empty parts → `List<String>` (§3.1.2)",
            ["fold"] = "Left fold with a seed → scalar",
            ["reduce"] = "Left fold without a seed → an element (an entry over a `Map`)",
            ["any"] = "Some element matches a predicate → `Boolean`",
            ["exists"] = "Alias of `any`",
            ["some"] = "Alias of `any`",
            ["all"] = "Every element matches a predicate → `Boolean`",
            ["forall"] = "Alias of `all`",
            ["every"] = "Alias of `all`",
            ["sum"] = "Total of a numeric selector → `Integer` for a whole-number selector, `Rational` for a fractional one; an empty sequence totals to zero, and an `Integer` total overflows as `Integer` arithmetic does (§3.11)",
            ["count"] = "Number of elements matching a predicate → `Integer`",
            ["min"] = "The first element with the lowest key → `Option<T>` over a `List`, an `Option` of an entry over a `Map`; `None` when empty, and the key orders as a `sort` key does (§3.12)",
            ["max"] = "The first element with the highest key → `Option<T>` over a `List`, an `Option` of an entry over a `Map`; `None` when empty, and the key orders as a `sort` key does (§3.12)",
            ["Head"] = "First element → `Option<T>`",
            ["FirstOrNone"] = "Alias of `Head`",
            ["Last"] = "Final element → `Option<T>`; an empty list returns `None`",
            ["Distinct"] = "Keep the first of each element under declared equality (§3.7.5), in first-occurrence order → `List<T>`; written `x.Distinct`",
            ["Flatten"] = "Collapse exactly one level in outer-then-inner order → `List<T>`; terminates by the finite outer and inner lengths",
            ["Length"] = "Code-point count (String, §3.1.2) / element count (List) / entry count (Map) / byte count (Bytes) → `Integer`; written `x.Length`",
            ["Text"] = "Invariant rendering → `String`, a function of the value alone (§3.1.2); written `x.Text`",
            ["take"] = "First `n` elements, or bytes → the receiver's own type for a `List`, a `Bytes` and a `String` (counted in code points), a `List` of entries for a `Map`; total — a count past the length keeps all of it, a non-positive one keeps none",
            ["drop"] = "Every element, or byte, after the first `n` → the receiver's own type for a `List`, a `Bytes` and a `String` (counted in code points), a `List` of entries for a `Map`; total — a count past the length keeps none, a non-positive one keeps all",
            ["Reverse"] = "Elements, or bytes, in the opposite order → the receiver's own type (a `String` counted in code points); composes with `sort` for descending rank, which a negated key cannot give a `String` or `Date`",
            ["Keys"] = "The keys, in ascending key order → `List<K>`; string keys by code point (§3.1.2)",
            ["Values"] = "The values, ordered by their keys → `List<V>`",
            ["remove"] = "Remove a key from a new map; an absent key returns an equal map and remaining keys keep ascending order",
            ["toLower"] = "Lowercase mapping under an explicit `Locale` → `String`; a case mapping, not a case fold (§3.1.2)",
            ["toUpper"] = "Uppercase mapping under an explicit `Locale` → `String`; a case mapping, not a case fold (§3.1.2)",
            ["in"] = "The civil label an instant carries in an explicit `Zone` → `LocalDateTime`; total, and the components then hang off `Date` and `Time` (ADR-0029)",
            ["daysUntil"] = "The count of calendar days from the receiver to the argument → `Integer`; total and exact, negative when the argument is earlier, and the proof tier discharges it (ADR-0029)",
            ["at"] = "The instant a civil label names in an explicit `Zone` → `Instant`; REJECTS `SkippedByDaylightSaving` and `AmbiguousByDaylightSaving`, because a gap label never happened and an overlap label happened twice (ADR-0029)",
            ["atEarlier"] = "The EARLIER instant a civil label could name in an explicit `Zone` → `Instant`; total, and equal to `atLater` wherever the label is neither skipped nor ambiguous (ADR-0029)",
            ["atLater"] = "The LATER instant a civil label could name in an explicit `Zone` → `Instant`; total, and the mirror of `atEarlier` (ADR-0029)",
            ["plus"] = "The calendar day a `CalendarDuration` shifts the receiver to → the receiver's own type; months first and days after, and it REJECTS `NoSuchDayInMonth` when the shifted month is shorter than the day the receiver names (ADR-0029)",
            ["plusClamping"] = "The same shift with a missing day taken back to the last day the shifted month has → the receiver's own type; total, so 31 January plus one month is 28 or 29 February (ADR-0029)",
            ["calendarDurationUntil"] = "The span of whole months and left-over days from the receiver to the argument → `CalendarDuration`; the span `plusClamping` takes the receiver to the argument's DATE by — a span carries no time of day, so a `LocalDateTime` round trip keeps the receiver's clock (ADR-0029)",
        };

    [Fact]
    public void Catalog_CoversExactlyTheIntrinsicSet()
    {
        var intrinsics = IntrinsicMemberCalls.All.ToHashSet(StringComparer.Ordinal);
        var documented = Catalog.Keys.ToHashSet(StringComparer.Ordinal);

        var undocumented = intrinsics.Except(documented).OrderBy(n => n).ToList();
        var stale = documented.Except(intrinsics).OrderBy(n => n).ToList();

        Assert.True(
            undocumented.Count == 0 && stale.Count == 0,
            $"Intrinsic doc catalog drifted from IntrinsicMemberCalls.\n" +
            $"  intrinsics missing a catalog row: {string.Join(", ", undocumented)}\n" +
            $"  catalog rows for non-intrinsics: {string.Join(", ", stale)}");
    }

    [Fact]
    public void ReferenceDoc_IntrinsicTable_MatchesGeneratedTable()
    {
        var docPath = Path.Combine(GoldenFile.RepoRoot(), "docs", "language-reference.md");
        var doc = File.ReadAllText(docPath).Replace("\r\n", "\n");

        var begin = doc.IndexOf(BeginMarker, StringComparison.Ordinal);
        var end = doc.IndexOf(EndMarker, StringComparison.Ordinal);
        Assert.True(begin >= 0 && end > begin,
            $"Intrinsic-table markers not found in {docPath}.");

        var generated = BuildTable();
        var newRegion = BeginMarker + "\n\n" + generated + "\n" + EndMarker;
        var updated = doc[..begin] + newRegion + doc[(end + EndMarker.Length)..];

        if (GoldenFile.UpdateGoldens)
        {
            File.WriteAllText(docPath, updated);
            return;
        }

        Assert.True(doc == updated,
            "docs/language-reference.md §3.12 intrinsic table is out of sync with " +
            "IntrinsicMemberCalls. Regenerate with UPDATE_GOLDENS=1 dotnet test.");
    }

    /// <summary>
    /// Every intrinsic hangs off at least one receiver. A name with no carrier
    /// would document an empty Receiver cell — a member the language reserves
    /// and no value has — and the reference would say so without anyone
    /// deciding it.
    /// </summary>
    [Fact]
    public void EveryIntrinsic_HasACarrier()
    {
        var orphans = IntrinsicMemberCalls.All
            .Where(name => IntrinsicReceivers.CarriersOf(name).Count == 0)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.True(orphans.Count == 0,
            "Intrinsic names no receiver kind carries, so §3.12 would document "
            + $"them on nothing: {string.Join(", ", orphans)}");
    }

    private static string BuildTable()
    {
        var sb = new StringBuilder();
        sb.Append("| Member | Receiver | Meaning |\n");
        sb.Append("| :----- | :------- | :------ |\n");
        foreach (var name in IntrinsicMemberCalls.All.OrderBy(n => n, StringComparer.Ordinal))
        {
            var receiver = string.Join(" / ", IntrinsicReceivers.CarriersOf(name));
            sb.Append($"| `{name}` | {receiver} | {Catalog[name]} |\n");
        }
        return sb.ToString().TrimEnd('\n');
    }
}
