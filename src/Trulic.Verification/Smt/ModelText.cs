using System.Globalization;
using Trulic.Compiler.Formatting;

namespace Trulic.Verification.Smt;

/// <summary>What a value that the solver names only by a symbol tells an author. The encoder gives the solver no
/// characters of a text and no items of a list, so the model holds a symbol, and its length where the claim reads it.</summary>
internal static class ModelText
{
    private const int LongestShown = 64;
    private const int LongestWritten = 1_000;
    private const int LongestBuilt = 1_000_000;
    private const string Size = "Length";
    private const string Symbol = "!val!";
    private const string Text = SmtTypeMapping.OpaqueSortPrefix + "String" + Symbol;

    internal static bool IsText(string raw) => raw.StartsWith(Text, StringComparison.Ordinal);

    /// <summary>The value and its witness, or null when <paramref name="raw"/> is no text and no list. Two symbols of
    /// one length become two texts, so a run on them can tell them apart.</summary>
    internal static (string Shown, WitnessModel Witness)? Of(string raw, string? length = null)
    {
        if (Items(raw) is { } items) return Sized("List", items);
        if (IsText(raw) && int.TryParse(raw[Text.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var symbol))
        {
            var letter = symbol < 26 ? ((char)('A' + symbol)).ToString() : "S" + symbol.ToString(CultureInfo.InvariantCulture);
            if (length is null) return Written(letter);
            if (!int.TryParse(length, NumberStyles.None, CultureInfo.InvariantCulture, out var count)) return null;
            return count == 0 ? Written("")
                : count >= letter.Length && count <= LongestWritten ? (Shown(letter.PadRight(count, letter[0])), Written(letter.PadRight(count, letter[0])).Item2)
                : Sized("String", count);
        }
        return null;
    }

    /// <summary>A text as a literal. Only the length of a long run of one character tells a reader something.</summary>
    internal static string Shown(string text) =>
        text.Length > LongestShown && text.All(c => c == text[0]) ? $"String {{ {Size}: {text.Length} }}" : ShownText.Quoted(text);

    /// <summary>A symbol of another type, as its type and a number: two inputs with one number are equal.</summary>
    internal static string Numbered(string raw) =>
        raw.StartsWith(SmtTypeMapping.OpaqueSortPrefix, StringComparison.Ordinal)
        && raw.IndexOf(Symbol, StringComparison.Ordinal) is var at && at > SmtTypeMapping.OpaqueSortPrefix.Length
            ? $"{raw[SmtTypeMapping.OpaqueSortPrefix.Length..at]} #{raw[(at + Symbol.Length)..]}" : raw;

    /// <summary>The number of items or characters that a witness states without the content.</summary>
    internal static int? LengthOf(WitnessModel? witness) =>
        witness is { Kind: WitnessKind.Shape, Fields: { Count: 1 } fields }
        && fields.TryGetValue(Size, out var size)
        && int.TryParse(size.PrimitiveValue, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
        && count <= LongestBuilt ? count : null;

    private static (string, WitnessModel) Written(string text) => Primitive($"\"{text}\"");

    private static (string, WitnessModel) Primitive(string text) =>
        (text, new(WitnessKind.Primitive, PrimitiveValue: text));

    private static (string, WitnessModel) Sized(string type, int count)
    {
        var size = count.ToString(CultureInfo.InvariantCulture);
        return ($"{type} {{ {Size}: {size} }}", new(WitnessKind.Shape, Fields: new Dictionary<string, WitnessModel>(StringComparer.Ordinal)
        {
            [Size] = new(WitnessKind.Primitive, PrimitiveValue: size),
        }));
    }

    private static int? Items(string raw)
    {
        const string unit = "(seq.unit ";
        if (raw.StartsWith("(as seq.empty ", StringComparison.Ordinal)) return 0;
        if (!raw.StartsWith("(seq.", StringComparison.Ordinal)) return null;
        var count = 0;
        for (var at = raw.IndexOf(unit, StringComparison.Ordinal); at >= 0; at = raw.IndexOf(unit, at + unit.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
