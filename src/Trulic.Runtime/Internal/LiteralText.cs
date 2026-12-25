using System.Globalization;
using System.Text;

namespace Trulic.Runtime.Internal;

/// <summary>How Trulic writes a <c>String</c> literal. Each character that a reader cannot see is an escape.</summary>
internal static class LiteralText
{
    internal static string Quote(string text)
    {
        var literal = new StringBuilder(text.Length + 2).Append('"');
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '\\' or '"')
                literal.Append('\\').Append(text[i]);
            else
                AppendVisible(literal, text, i);
        }
        return literal.Append('"').ToString();
    }

    /// <summary>Appends the character at <paramref name="at"/>, or its escape when it is hidden.</summary>
    internal static void AppendVisible(StringBuilder shown, string text, int at)
    {
        if (!IsHidden(text, at))
            shown.Append(text[at]);
        else
            shown.Append(text[at] switch
            {
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\0' => "\\0",
                var c => "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture),
            });
    }

    /// <summary>Whether the character has no shape, looks like a plain space, or is half of a pair. The list is written
    /// out because the Unicode tables of two hosts can differ. The two joiners are not in it: scripts and emoji need them.</summary>
    internal static bool IsHidden(string text, int at) => text[at] switch
    {
        < ' ' or >= '\u007f' and <= '\u00a0' or '\u00ad' or '\u061c' => true,
        '\u115f' or '\u1160' or '\u1680' or '\u180e' or '\u3164' or '\uffa0' => true,
        >= '\u2000' and <= '\u200b' or '\u200e' or '\u200f' or >= '\u2028' and <= '\u202f' or >= '\u205f' and <= '\u206f' => true,
        '\ufeff' or >= '\ufff9' and <= '\ufffb' or '\ufffe' or '\uffff' => true,
        // Plane 14 holds tags and variation selectors only.
        '\udb40' => true,
        >= '\ud800' and <= '\udbff' => at + 1 == text.Length || !char.IsLowSurrogate(text[at + 1]),
        >= '\udc00' and <= '\udfff' => at == 0 || !char.IsHighSurrogate(text[at - 1]) || text[at - 1] == '\udb40',
        _ => false,
    };
}
