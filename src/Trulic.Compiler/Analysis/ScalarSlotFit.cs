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
            $"{ArticleFor(valueBase)} `{valueBase}` and {ArticleFor(slotBase)} `{slotBase}` denote different "
            + "things, and this language "
            + "defines no conversion between them",
        _ when WidthRank(valueBase) is not null && WidthRank(slotBase) is not null =>
            $"{ArticleFor(valueBase)} `{valueBase}` holds values {ArticleFor(slotBase)} `{slotBase}` cannot. "
            + "Narrowing is never implicit "
            + $"here — declare the value {ArticleFor(slotBase)} `{slotBase}` (a `let` takes an annotation), or widen "
            + "the slot",
        _ =>
            $"{ArticleFor(valueBase)} `{valueBase}` is not {ArticleFor(slotBase)} `{slotBase}`, and this "
            + "language defines no conversion "
            + "between them",
    };

    /// <summary>
    /// The indefinite article a name takes — the single owner of that question,
    /// which every site rendering a type name in prose must read. Public
    /// because a diagnostic's LEAD-IN spells an article too, and a site that
    /// hard-codes one contradicts the remedy in the same sentence.
    /// <para>
    /// The article follows the first SOUND, not the first letter, and the two
    /// part company only for a name read letter by letter: <c>Uuid</c> begins
    /// "you", so "a Uuid". That is a fact about <c>Uuid</c> and not about
    /// <c>U</c> — the callers here include the temporal rules, which pass
    /// USER-DEFINED type names, and dropping <c>U</c> from the vowels made
    /// every one of those read "a Umbrella".
    /// </para>
    /// </summary>
    public static string ArticleFor(string name) =>
        name.Length > 0
        && "AEIOU".IndexOf(name[0]) >= 0
        && !ReadLetterByLetter.Contains(name)
            ? "an"
            : "a";

    /// <summary>
    /// Names whose first letter is pronounced as a LETTER, so the article
    /// follows the letter's own sound rather than the vowel it is written
    /// with. Written down because nothing about the spelling reveals it.
    /// </summary>
    private static readonly HashSet<string> ReadLetterByLetter =
        new(StringComparer.Ordinal) { "Uuid" };

    /// <summary>
    /// <see cref="ArticleFor"/> at the start of a sentence. Here so a site that needs
    /// the capital does not keep its own copy of the vowel set — the copies
    /// that existed spelled it <c>"AEIOU"</c> and printed "an `Uuid`" beside
    /// this rule's "a `Uuid`".
    /// </summary>
    public static string ArticleForCapitalised(string name) =>
        ArticleFor(name) == "an" ? "An" : "A";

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
