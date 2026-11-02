using System.Globalization;
using Trulic.Runtime;

namespace Trulic.Compiler.Syntax;

/// <summary>
/// The single owner of what characters may form a Trulic identifier and of the
/// canonical (NFC) spelling of a name (#579).
///
/// Identifier VALUES are NFC-normalized at lex time, mirroring string literal
/// values (#375): a name written in NFC and referenced in NFD is one symbol,
/// not two visually identical ones. Tooling that decides "is this an
/// identifier character?" — rename validation, whole-word replacement,
/// highlighting — must ask here rather than re-deriving the rule, or it drifts
/// from the lexer and starts refusing (or mis-splitting) legal source.
///
/// A raw source name is NOT the same length as its canonical value, so an
/// identifier's edit span always comes from the token's
/// <c>EndColumn - Column</c>, never from <c>Value.Length</c>.
/// </summary>
public static class TrulicIdentifier
{
    /// <summary>
    /// The blank a suggested verify row holds as its expected value (#1276
    /// Q2): <c>trulic compile fix</c> writes <c>(-1) == ___</c> for an outcome
    /// no row takes, and the author states the value. It lexes as a name, so
    /// the file still parses and formats, and analysis reports it
    /// (TRULIC2002) until the author replaces it: the build stays red.
    /// </summary>
    public const string RowBlank = "___";

    /// <summary>
    /// True for a Unicode combining mark (Mn/Mc), legal in identifier CONTINUE
    /// position — never in start position. This admits the decomposed spelling
    /// of an accented name so it scans as one word; the resulting value is then
    /// composed to NFC. Enclosing marks (Me) stay out, matching UAX #31, which
    /// draws its continue class from Mn and Mc only. The ASCII fast path keeps
    /// the check off the lexer's hot loop for ordinary source.
    /// </summary>
    public static bool IsCombiningMark(char c) =>
        c >= '\u0300'
        && CharUnicodeInfo.GetUnicodeCategory(c)
            is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark;

    /// <summary>True for a character that may START an identifier.</summary>
    public static bool IsStart(char c) => char.IsLetter(c) || c == '_';

    /// <summary>True for a character that may CONTINUE an identifier.</summary>
    public static bool IsContinue(char c) =>
        char.IsLetterOrDigit(c) || c == '_' || IsCombiningMark(c);

    /// <summary>
    /// The canonical (NFC) spelling of a name. Lenient: ill-formed UTF-16 is
    /// returned unchanged rather than throwing, matching literal ingest.
    /// </summary>
    public static string Canonicalize(string name) => TrulicString.Nfc(name);

    /// <summary>
    /// True when <paramref name="name"/> is spelled as a legal identifier.
    /// Callers that validate a user-supplied name should
    /// <see cref="Canonicalize"/> it first, so a decomposed spelling is judged
    /// in the same form the lexer would store.
    /// </summary>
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
