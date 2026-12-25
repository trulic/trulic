using System.Text;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Formatting;

/// <summary>The text of a run-time value or an authored name in a report or a guide.</summary>
internal static class ShownText
{
    /// <summary>A value. It is a literal when a character or an end of it would not show, so two values that differ do
    /// not look alike and a value cannot control the terminal.</summary>
    internal static string Value(string text) =>
        text.Length == 0 || text[0] == ' ' || text[text.Length - 1] == ' ' || HasHidden(text) ? LiteralText.Quote(text) : text;

    /// <summary>A text value as a literal, with an escape for each character that does not show.</summary>
    internal static string Quoted(string text) => LiteralText.Quote(text);

    /// <summary>The text with an escape for each character that does not show.</summary>
    internal static string Visible(string text)
    {
        if (!HasHidden(text)) return text;
        var shown = new StringBuilder(text.Length + 8);
        for (var i = 0; i < text.Length; i++)
            LiteralText.AppendVisible(shown, text, i);
        return shown.ToString();
    }

    private static bool HasHidden(string text)
    {
        for (var i = 0; i < text.Length; i++)
            if (LiteralText.IsHidden(text, i)) return true;
        return false;
    }
}
