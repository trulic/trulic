using System;
using System.Globalization;
using System.Linq;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The closed format sets that decide whether a text names an instant — the
/// single owner for both sides of the rule "the offset comes from the value,
/// never from the machine" (the ADR "Host instants must carry their own
/// offset").
/// <para>
/// The boundary parser matches these at run time (<c>ParserEmitter</c> renders
/// the arrays into the emitted support class from THIS table), and the
/// <c>DateTime</c>-literal rule matches them at compile time. One table, so a
/// text the boundary would refuse cannot compile as a literal, and neither side
/// can drift from the other by an edit.
/// </para>
/// </summary>
public static class HostInstantFormats
{
    /// <summary>
    /// A text names an instant only when it gives a date, a time of day, and a
    /// zone. Every format here demands all three, so no zone-less text matches
    /// one — which is what makes a match PROOF that the text carried its own
    /// offset. <c>K</c> is deliberately absent: it also matches an EMPTY
    /// offset, so a list written with it would accept exactly the zone-less
    /// text the list exists to refuse.
    /// </summary>
    private static readonly string[] Zoned =
    {
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'z'",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzz",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF'Z'",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF'z'",
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz",
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzz",
        "yyyy-MM-dd'T'HH:mm'Z'",
        "yyyy-MM-dd'T'HH:mm'z'",
        "yyyy-MM-dd'T'HH:mmzzz",
        "yyyy-MM-dd'T'HH:mmzz",
        "yyyy-MM-dd HH:mm'Z'",
        "yyyy-MM-dd HH:mm'z'",
        "yyyy-MM-dd HH:mmzzz",
        "yyyy-MM-dd HH:mmzz",
    };

    /// <summary>
    /// The zoned shapes with the designator removed. A match here separates
    /// "the zone is the missing part" from "this is not a date at all", so the
    /// refusal names the part the author or the host has to supply.
    /// <para>
    /// Every entry gives a date AND a time of day, so the remedy the refusal
    /// advises — add <c>Z</c> or an offset — actually lands in
    /// <see cref="Zoned"/>. A BARE DATE is deliberately absent: <c>2026-06-11Z</c>
    /// matches no zoned format (measured), so calling a bare date "missing only
    /// its zone" would advise a fix that fails and hand the author a second
    /// refusal. It is also not an instant text by the rule this series already
    /// applied to <c>2026-06-11+02:00</c> — an offset with no time of day names
    /// a day, not a moment, and accepting it would invent a <c>00:00</c> the
    /// text never stated. A bare date lacks the time AND the zone, so it is
    /// further from an instant, not closer.
    /// </para>
    /// </summary>
    private static readonly string[] Zoneless =
    {
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd'T'HH:mm",
        "yyyy-MM-dd HH:mm",
    };

    /// <summary>
    /// The styles both sides parse under. <c>AssumeUniversal</c> never reads
    /// the machine: it applies only where the text supplied no offset, and a
    /// <see cref="Zoned"/> match proves the text supplied one.
    /// </summary>
    private const DateTimeStyles Styles =
        DateTimeStyles.AssumeUniversal
        | DateTimeStyles.AdjustToUniversal
        | DateTimeStyles.AllowWhiteSpaces;

    /// <summary>
    /// <see cref="Styles"/> itself, for a consumer that parses in process
    /// rather than emitting a parse. <see cref="RenderCSharpStyles"/> answers
    /// the same question in C# SOURCE, and reading the flags back out of that
    /// text would make a rendering format load-bearing: a changed separator or
    /// prefix would throw at the consumer instead of refusing.
    /// </summary>
    public static DateTimeStyles ParseStyles => Styles;

    /// <summary>How a text answers the question "does this name an instant?".</summary>
    public enum Verdict
    {
        /// <summary>The text carries its own offset. It names one instant.</summary>
        Zoned,

        /// <summary>
        /// A date and a time of day, and no zone — so the zone is the ONE part
        /// the text does not supply, and adding it produces an accepted text.
        /// That is what earns the dedicated code: the refusal names a remedy
        /// that works.
        /// </summary>
        ZoneMissing,

        /// <summary>Outside both closed sets. Not an instant text at all.</summary>
        NotAnInstant,
    }

    /// <summary>
    /// Classifies <paramref name="text"/> by matching the closed sets in order.
    /// No lenient parse feeds the answer: a lenient parser converts offset-less
    /// text through the machine's zone, which is the defect this rule removes.
    /// </summary>
    public static Verdict Classify(string? text)
    {
        if (text is null)
            return Verdict.NotAnInstant;
        if (DateTimeOffset.TryParseExact(text, Zoned, CultureInfo.InvariantCulture, Styles, out _))
            return Verdict.Zoned;
        if (DateTimeOffset.TryParseExact(text, Zoneless, CultureInfo.InvariantCulture, Styles, out _))
            return Verdict.ZoneMissing;
        return Verdict.NotAnInstant;
    }

    /// <summary>
    /// <see cref="Styles"/> rendered as a C# expression, DERIVED from the
    /// constant itself rather than spelled out again.
    /// <para>
    /// Every emitter that parses an instant renders its styles from here. The
    /// two that used to write the flags by hand had already drifted —
    /// <c>ExpressionEmitter</c>'s copy omitted <c>AllowWhiteSpaces</c> — which
    /// is the evidence that a hand-restated fact is the wrong shape, not that
    /// the copies needed more care. A drift is now unspellable: both sides read
    /// this constant.
    /// </para>
    /// </summary>
    public static string RenderCSharpStyles() =>
        string.Join(
            " | ",
            Styles.ToString()
                .Split(FlagSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(flag => "System.Globalization.DateTimeStyles." + flag));

    private static readonly string[] FlagSeparator = { ", " };

    /// <summary>
    /// The accepted sets rendered as the body of a C# array initializer,
    /// indented to sit inside the emitted support class. The emitted arrays are
    /// built from THIS table, so the run-time set and the compile-time set stay
    /// one table by construction.
    /// <para>
    /// The tables themselves are private, and these methods are why they can be.
    /// A <c>public static readonly string[]</c> freezes the REFERENCE and not
    /// the contents: any caller could write <c>Zoned[0] = "…"</c> and silently
    /// change both the compile-time classification and the arrays emitted into
    /// host code. An owner whose data a caller can rewrite is not the single
    /// owner this rule claims. Narrowing beats wrapping —
    /// <c>TryParseExact</c> takes a <c>string[]</c>, so an immutable collection
    /// would buy a fresh copy at every call and still not say who may write.
    /// </para>
    /// </summary>
    public static string RenderCSharpZonedFormats(string indent) =>
        RenderArrayBody(Zoned, indent);

    /// <inheritdoc cref="RenderCSharpZonedFormats"/>
    public static string RenderCSharpZonelessFormats(string indent) =>
        RenderArrayBody(Zoneless, indent);

    private static string RenderArrayBody(string[] formats, string indent)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var format in formats)
            sb.Append(indent).Append('"').Append(format.Replace("\"", "\\\"")).Append("\",\n");
        return sb.ToString().TrimEnd('\n');
    }
}
