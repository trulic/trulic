using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Whether a value of one built-in scalar may fill a slot declared as another —
/// the single owner of that question (#835, TRULIC2115).
/// <para>
/// Two rules and no third. Identical base names fit. A whole number fits a
/// WIDER numeric slot. Everything else the rule governs is refused, and
/// refusing is the point: before this, a scalar slot asked nothing, so an
/// unaccepted pair reached the host compiler and 8,440 of
/// <c>OperandTypeGridTests</c>' cells were a raw CS error naming a C# type the
/// source never spelled.
/// </para>
/// <para>
/// The dangerous pair is the one the host ACCEPTS.
/// <c>DateTime</c>-to-<c>Instant</c> compiled through an implicit conversion
/// that reads <c>TimeZoneInfo.Local</c>, so the ticks moved by the machine's
/// offset and nothing said so. A rule that only improved error messages would
/// have left it.
/// </para>
/// </summary>
public static class ScalarSlotFit
{
    /// <summary>
    /// The names this rule answers for: the built-in vocabulary the scalar ABI
    /// maps to a different host type, read from the emitter's own table rather
    /// than listed here. A name with no ABI row lowers to itself and cannot be
    /// reasoned about as a scalar; a shape, a union, a generic parameter and a
    /// collection are not here at all.
    /// </summary>
    private static readonly HashSet<string> Governed =
        new(CommonEmitter.HostMappedScalarNames, StringComparer.Ordinal);

    /// <summary>The names above, for a gate that needs the whole set rather
    /// than one question.</summary>
    public static IReadOnlyCollection<string> GovernedNames => Governed;

    /// <summary>
    /// Whether the pair is this rule's business. Both sides must POSITIVELY
    /// resolve to a governed name; an unresolvable type declines, because
    /// over-fire is the expensive failure for a rule no configuration can
    /// suppress.
    /// </summary>
    public static bool Governs(string? valueBase, string? slotBase) =>
        valueBase is not null && slotBase is not null
        && Governed.Contains(valueBase) && Governed.Contains(slotBase);

    /// <summary>
    /// Whether <paramref name="valueBase"/> fits a <paramref name="slotBase"/>
    /// slot. Ask <see cref="Governs"/> first — this answers false for a pair
    /// the rule does not govern, which is not the same as refusing it.
    /// </summary>
    public static bool Accepts(string valueBase, string slotBase)
    {
        if (string.Equals(valueBase, slotBase, StringComparison.Ordinal))
            return true;

        return WidthRank(valueBase) is { } from
            && WidthRank(slotBase) is { } to
            && from <= to;
    }

    /// <summary>
    /// Whether an <c>Option</c> payload of <paramref name="valueBase"/> fills an
    /// <c>Option</c> payload slot of <paramref name="slotBase"/> (#1147). A pair
    /// <see cref="Accepts"/> admits fills it unchanged. A whole-number narrowing
    /// fills it too: the payload converts at run time, and a value out of the
    /// slot's range fails as an overflow does (§3.11). A <c>Decimal</c> payload
    /// never narrows, because the conversion would drop its fraction. Ask
    /// <see cref="Governs"/> first.
    /// </summary>
    public static bool PayloadAccepts(string valueBase, string slotBase) =>
        Accepts(valueBase, slotBase)
        || IsNumeric(valueBase) && IsNumeric(slotBase)
           && !string.Equals(valueBase, "Decimal", StringComparison.Ordinal);

    /// <summary>
    /// Why an <c>Option</c> payload pair is refused, completing "… cannot fill
    /// the `Option&lt;T&gt;` slot: ".
    /// </summary>
    public static string PayloadRemedy(string valueBase, string slotBase) =>
        string.Equals(valueBase, "Decimal", StringComparison.Ordinal) && IsNumeric(slotBase)
            ? $"a `Decimal` payload would lose its fraction in {Describe(slotBase)} payload, and only a "
              + $"whole-number payload narrows with a check. Declare the payload as {Describe(slotBase)}, "
              + "or widen the slot"
            : Remedy(valueBase, slotBase);

    /// <summary>
    /// Whether two governed scalar bases may meet at <c>==</c> / <c>!=</c>
    /// (#789). Identical declared base names only (after alias peel). §3.1
    /// numeric widenings apply to <see cref="Accepts">slots</see>, not
    /// equality — so <c>Integer</c>↔<c>Int64</c> and <c>Integer</c>↔
    /// <c>Decimal</c> are refused. Ask <see cref="Governs"/> first.
    /// </summary>
    public static bool EqualityAccepts(string leftBase, string rightBase) =>
        string.Equals(leftBase, rightBase, StringComparison.Ordinal);

    /// <summary>
    /// Whether the name is one of the numeric scalars — the single owner of
    /// that set, which the widening rule below and every consumer that needs
    /// "is this a number" both read. Spelling the set twice is how a name
    /// added to one and not the other goes quiet.
    /// </summary>
    public static bool IsNumeric(string baseType) => WidthRank(baseType) is not null;

    /// <summary>
    /// How much a numeric slot holds, so a value fits a slot at or above its
    /// own rank. <c>Int64</c> and <c>Integer</c> share a rank because they
    /// share a host type; a widening BETWEEN them loses nothing and the host
    /// accepts it in both directions.
    /// <para>
    /// Null for a name that is not a number, which is what makes every
    /// non-numeric pair fit only by identity.
    /// </para>
    /// </summary>
    private static int? WidthRank(string baseType) => baseType switch
    {
        "Int32" => 0,
        "Int64" or "Integer" => 1,
        "Decimal" => 2,
        _ => null,
    };

    /// <summary>
    /// Why the pair is refused, completing "… cannot fill a `T` slot: ". A
    /// remedy that names the conversion the language DOES define beats one that
    /// only restates the mismatch.
    /// </summary>
    public static string Remedy(string valueBase, string slotBase) => (valueBase, slotBase) switch
    {
        ("DateTime", "Instant") =>
            "a `DateTime` carries no zone, so it names no point on the timeline. The host would "
            + "convert it by reading the machine's zone, which moves the value. Write "
            + "`.at(zone)` with a `Zone` the caller supplies and declare "
            + "`rejects DaylightSavingFault`, which carries the two kinds a gap label and an "
            + "overlap label produce. `.atEarlier(zone)` and `.atLater(zone)` state a policy "
            + "instead and are total",
        ("Instant", "DateTime") =>
            "an `Instant` is a point on the timeline and a `DateTime` is a label with no zone. "
            + "Write `.in(zone)` with a `Zone` the caller supplies",
        ("Instant" or "Date" or "Time" or "DateTime" or "Duration", _)
            or (_, "Instant" or "Date" or "Time" or "DateTime" or "Duration") =>
            $"{Describe(valueBase)} and {Describe(slotBase)} denote different "
            + "things, and this language "
            + "defines no conversion between them",
        _ when WidthRank(valueBase) is not null && (WidthRank(slotBase) is not null || slotBase == "Byte") =>
            $"{Describe(valueBase)} holds values {Describe(slotBase)} cannot. "
            + "Narrowing is never implicit "
            + $"here — declare the value as {Describe(slotBase)} (a `let` takes an annotation), or widen "
            + "the slot",
        _ =>
            $"{Describe(valueBase)} is not {Describe(slotBase)}, and this "
            + "language defines no conversion "
            + "between them",
    };

    /// <summary>
    /// Why an EQUALITY is refused, completing "… is not an equality this
    /// language defines. ".
    /// <para>
    /// Distinct from <see cref="Remedy"/>, which answers for a SLOT. A slot
    /// admits the numeric widenings, so its remedy talks about narrowing and
    /// about widening the slot — and both halves are false at an equality.
    /// <c>Int32 == Int64</c> is refused even though an <c>Int32</c> fills an
    /// <c>Int64</c> slot, so "holds values an `Int64` cannot" states the
    /// containment BACKWARDS, and there is no slot here to widen. This code is
    /// not overridable, so a remedy false of the program it refuses is worse
    /// than none.
    /// </para>
    /// </summary>
    public static string EqualityRemedy(string leftBase, string rightBase) =>
        IsNumeric(leftBase) && IsNumeric(rightBase)
            ? $"{Describe(leftBase)} and {Describe(rightBase)} are different declared types, "
              + "and this language compares only identical ones. The numeric widenings apply "
              + "where a value fills a slot, not at an equality. Bring both sides to one type "
              + "first — a `let` takes an annotation — then compare"
            : Remedy(leftBase, rightBase);

    /// <summary>
    /// The article a GOVERNED name takes, written down. English pronunciation
    /// is not derivable from spelling — <c>Uuid</c> begins "you" and
    /// <c>Umbrella</c> does not, and nothing in the letters says which — so
    /// this answers from a table over the closed vocabulary and DECLINES for
    /// anything else. Null is the decline.
    /// <para>
    /// A caller that can receive a USER-DEFINED name must therefore render a
    /// phrase that needs no article — see <see cref="Describe"/>.
    /// </para>
    /// </summary>
    public static string? ArticleFor(string name) =>
        Articles.TryGetValue(name, out var article) ? article : null;

    /// <summary>
    /// A name in prose: <c>an `Integer`</c> for a name this rule can
    /// pronounce, and <c>a value of type `User`</c> for one it cannot. The
    /// second form takes its article from "value", so nothing has to be
    /// guessed about a name whose sound is unknown, and it reads in every
    /// position the first one does. A name that holds a map's entry is
    /// described in words, because no declaration can write the entry's type
    /// (<see cref="MapEntry.DescribeName"/>).
    /// </summary>
    public static string Describe(string name) =>
        MapEntry.DescribeName(name)
        ?? (ArticleFor(name) is { } article ? $"{article} `{name}`" : $"a value of type `{name}`");

    /// <summary>
    /// The operation an arithmetic refusal names: <c>`L op R`</c> in the type
    /// names, or <c>`op` over</c> the two described in words where one holds a
    /// map's entry (§3.12).
    /// </summary>
    public static string Operation(string op, string left, string right) =>
        MapEntry.DescribeName(left) is null && MapEntry.DescribeName(right) is null
            ? $"`{left} {op} {right}`"
            : $"`{op}` over {Describe(left)} and {Describe(right)}";

    /// <summary>The negation an arithmetic refusal names, as
    /// <see cref="Operation"/> names a pair.</summary>
    public static string Negation(string operand) =>
        MapEntry.DescribeName(operand) is { } entry ? $"`-` over {entry}" : $"`-{operand}`";

    /// <summary>
    /// <see cref="Describe"/> at the start of a sentence.
    /// </summary>
    public static string DescribeCapitalised(string name) => Capitalised(Describe(name));

    /// <summary>
    /// <paramref name="text"/> with its first letter upper-cased, for a
    /// fragment spliced at the start of a sentence. Here so no caller keeps
    /// its own copy.
    /// </summary>
    public static string Capitalised(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

    /// <summary>
    /// The article each name in the built-in vocabulary takes. Written down
    /// rather than computed: the rule is English, not spelling. <c>Uuid</c> is
    /// read letter by letter — "you-you-eye-dee" — so it takes <c>a</c>.
    /// </summary>
    private static readonly Dictionary<string, string> Articles =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Boolean"] = "a",
            ["Byte"] = "a",
            ["Bytes"] = "a",
            ["CalendarDuration"] = "a",
            ["Date"] = "a",
            ["DateTime"] = "a",
            ["DayOfWeek"] = "a",
            ["Decimal"] = "a",
            ["Duration"] = "a",
            ["Instant"] = "an",
            ["Int32"] = "an",
            ["Int64"] = "an",
            ["Integer"] = "an",
            ["String"] = "a",
            ["Time"] = "a",
            ["Uuid"] = "a",
            ["Zone"] = "a",
        };

    /// <summary>
    /// Every accepted pair over the governed names, for a gate that needs the
    /// whole relation rather than one question. Derived from the two rules, so
    /// a rule change moves this with it.
    /// </summary>
    public static IEnumerable<(string Value, string Slot)> AcceptedPairs() =>
        from value in Governed
        from slot in Governed
        where Accepts(value, slot)
        select (value, slot);

    /// <summary>
    /// Every pair <see cref="EqualityAccepts"/> admits, the equality-site
    /// counterpart of <see cref="AcceptedPairs"/>. Derived from the rule, so a
    /// rule change moves this with it.
    /// </summary>
    public static IEnumerable<(string Left, string Right)> EqualityAcceptedPairs() =>
        from left in Governed
        from right in Governed
        where EqualityAccepts(left, right)
        select (left, right);
}
