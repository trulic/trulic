using System.Text;
using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Pins the intrinsic-member table in <c>docs/language-reference.md</c> §3.12 to
/// the compiler's <see cref="IntrinsicMemberCalls"/> set (ADR-0017 truthfulness).
/// The table is generated from the real intrinsic names, so a member documented
/// as shipped must be a real intrinsic, and a new intrinsic must be documented —
/// either drift fails the build. Regenerate with <c>UPDATE_GOLDENS=1</c>.
/// </summary>
public class IntrinsicReferenceTableTests
{
    private const string BeginMarker = "<!-- BEGIN GENERATED: intrinsic-members (IntrinsicReferenceTableTests) -->";
    private const string EndMarker = "<!-- END GENERATED: intrinsic-members -->";

    /// <summary>
    /// One documentation row per intrinsic member: receiver and a one-line
    /// meaning. Keyed by the exact name in <see cref="IntrinsicMemberCalls"/>.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (string Receiver, string Meaning)> Catalog =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["add"] = ("List / Map", "Append an element / insert an entry, returning a new collection"),
            ["contains"] = ("List / String", "Membership test (List) / ordinal substring test (String, §3.1.2) → `Boolean`"),
            ["startsWith"] = ("String", "Ordinal prefix test → `Boolean`; an empty prefix matches (§3.1.2)"),
            ["endsWith"] = ("String", "Ordinal suffix test → `Boolean`; an empty suffix matches (§3.1.2)"),
            ["slice"] = ("String", "At most `count` code points from `start` → `String`; both bounds clamp (§3.1.2)"),
            ["containsKey"] = ("Map", "Key-presence test → `Boolean`"),
            ["get"] = ("List / Map", "Look up an index / key → `Option<T>` / `Option<V>`"),
            ["set"] = ("List / Map", "Replace at an index / key, returning a new collection — a List index must exist (out-of-range throws, §3.11); an absent Map key inserts"),
            ["map"] = ("List", "Transform each element → `List`"),
            ["filter"] = ("List", "Keep elements matching a predicate → `List`"),
            ["sort"] = ("List", "Stable ascending order by a key selector → `List`; string keys use ordinal code-point order, while `sort(key, Collation)` uses the supplied linguistic order (§3.1.2, ADR-0034)"),
            ["split"] = ("String", "Split on an ordinal separator → `List<String>`; keeps empty parts (§3.1.2)"),
            ["fold"] = ("List", "Left fold with a seed → scalar"),
            ["reduce"] = ("List", "Left fold without a seed → scalar"),
            ["any"] = ("List", "Some element matches a predicate → `Boolean`"),
            ["exists"] = ("List", "Alias of `any`"),
            ["some"] = ("List", "Alias of `any`"),
            ["all"] = ("List", "Every element matches a predicate → `Boolean`"),
            ["forall"] = ("List", "Alias of `all`"),
            ["every"] = ("List", "Alias of `all`"),
            ["head"] = ("List", "First element → `Option<T>`"),
            ["firstOrNone"] = ("List", "Alias of `head`"),
            ["last"] = ("List", "Final element → `Option<T>`; an empty list returns `None`"),
            ["distinct"] = ("List", "Keep the first of each element under declared equality (§3.7.5), in first-occurrence order → `List<T>`; written `x.distinct()`"),
            ["flatten"] = ("List<List<T>>", "Collapse exactly one level in outer-then-inner order → `List<T>`; terminates by the finite outer and inner lengths"),
            ["length"] = ("String / List / Map", "Code-point count (String, §3.1.2) / element count (List) / entry count (Map) → `Integer`; written `x.length` or `x.length()`"),
            ["text"] = ("Any value", "Invariant rendering → `String`, a function of the value alone (§3.1.2); written `x.text` or `x.text()`"),
            ["take"] = ("List", "First `n` elements → `List`; total — a count past the length keeps the whole list, a non-positive one keeps none"),
            ["drop"] = ("List", "Every element after the first `n` → `List`; total — a count past the length keeps none, a non-positive one keeps all"),
            ["reverse"] = ("List", "Elements in the opposite order → `List`; composes with `sort` for descending rank, which a negated key cannot give a `String` or `Date`"),
            ["keys"] = ("Map", "The keys, in ascending key order → `List<K>`; string keys by code point (§3.1.2)"),
            ["values"] = ("Map", "The values, ordered by their keys → `List<V>`"),
            ["remove"] = ("Map", "Remove a key from a new map; an absent key returns an equal map and remaining keys keep ascending order"),
            ["toLower"] = ("String", "Lowercase mapping under an explicit `Locale` → `String`; a case mapping, not a case fold (§3.1.2)"),
            ["toUpper"] = ("String", "Uppercase mapping under an explicit `Locale` → `String`; a case mapping, not a case fold (§3.1.2)"),
            ["in"] = ("Instant", "The civil label an instant carries in an explicit `Zone` → `DateTime`; total, and the components then hang off `Date` and `Time` (ADR-0029)"),
            ["daysUntil"] = ("Date", "The count of calendar days from the receiver to the argument → `Integer`; total and exact, negative when the argument is earlier, and the proof tier discharges it (ADR-0029)"),
            ["at"] = ("DateTime", "The instant a civil label names in an explicit `Zone` → `Instant`; REJECTS `SkippedByDaylightSaving` and `AmbiguousByDaylightSaving`, because a gap label never happened and an overlap label happened twice (ADR-0029)"),
            ["atEarlier"] = ("DateTime", "The EARLIER instant a civil label could name in an explicit `Zone` → `Instant`; total, and equal to `atLater` wherever the label is neither skipped nor ambiguous (ADR-0029)"),
            ["atLater"] = ("DateTime", "The LATER instant a civil label could name in an explicit `Zone` → `Instant`; total, and the mirror of `atEarlier` (ADR-0029)"),
            ["plus"] = ("Date / DateTime", "The calendar day a `CalendarDuration` shifts the receiver to → the receiver's own type; months first and days after, and it REJECTS `NoSuchDayInMonth` when the shifted month is shorter than the day the receiver names (ADR-0029)"),
            ["plusClamping"] = ("Date / DateTime", "The same shift with a missing day taken back to the last day the shifted month has → the receiver's own type; total, so 31 January plus one month is 28 or 29 February (ADR-0029)"),
            ["calendarDurationUntil"] = ("Date / DateTime", "The span of whole months and left-over days from the receiver to the argument → `CalendarDuration`; the span `plusClamping` takes the receiver to the argument's DATE by — a span carries no time of day, so a `DateTime` round trip keeps the receiver's clock (ADR-0029)"),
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

    private static string BuildTable()
    {
        var sb = new StringBuilder();
        sb.Append("| Member | Receiver | Meaning |\n");
        sb.Append("| :----- | :------- | :------ |\n");
        foreach (var name in IntrinsicMemberCalls.All.OrderBy(n => n, StringComparer.Ordinal))
        {
            var (receiver, meaning) = Catalog[name];
            sb.Append($"| `{name}` | {receiver} | {meaning} |\n");
        }
        return sb.ToString().TrimEnd('\n');
    }
}
