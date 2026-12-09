using System.Globalization;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Syntax;

public static class TrulicIdentifier
{
    public const string RowBlank = "___";

    public static bool IsCombiningMark(char c) =>
        c >= '\u0300'
        && CharUnicodeInfo.GetUnicodeCategory(c)
            is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark;

    public static bool IsStart(char c) => char.IsLetter(c) || c == '_';

    public static bool IsContinue(char c) =>
        char.IsLetterOrDigit(c) || c == '_' || IsCombiningMark(c);

    public static string Canonicalize(string name) => TrulicString.Nfc(name);

    public static bool IsValid(string name)
    {
        if (string.IsNullOrEmpty(name) || !IsStart(name[0]))
            return false;

        for (var i = 1; i < name.Length; i++)
        {
            if (!IsContinue(name[i]))
                return false;
        }

        return true;
    }
}
