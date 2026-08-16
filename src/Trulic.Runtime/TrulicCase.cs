using System.Globalization;

namespace Trulic.Runtime;

/// <summary>
/// Compile target for the case-mapping intrinsics `toLower` and `toUpper`
/// (#729, ADR-0026).
/// <para>
/// A case MAPPING, not a case fold. It does not merge <c>ß</c> with <c>ss</c>,
/// and it does not decompose <c>ﬀ</c>. The platform exposes no case-folding
/// API here, and a folding table would be a second source of Unicode data
/// beside the one <see cref="TrulicString.Nfc"/> already reads.
/// </para>
/// <para>
/// The locale is an argument, never ambient. The purity gate bans
/// <c>CultureInfo.CurrentCulture</c> and the current-culture comparers and
/// permits a named culture, which is the same rule that lets a passed
/// timestamp in while banning the clock.
/// </para>
/// </summary>
public static class TrulicCase
{
    // Resolved once per tailoring. GetCultureInfo returns a cached, read-only
    // instance, so this holds no per-call cost and no mutable state.
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly CultureInfo Lithuanian = CultureInfo.GetCultureInfo("lt-LT");

    /// <summary>The lowercase mapping of <paramref name="value"/> under
    /// <paramref name="locale"/>.</summary>
    public static string ToLower(string value, Locale locale)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        return locale switch
        {
            Locale.Variants.Turkic => Turkish.TextInfo.ToLower(value),
            Locale.Variants.Lithuanian => Lithuanian.TextInfo.ToLower(value),
            _ => value.ToLowerInvariant(),
        };
    }

    /// <summary>The uppercase mapping of <paramref name="value"/> under
    /// <paramref name="locale"/>. Turkish case-insensitive matching is
    /// conventionally done upward, which is why this exists beside
    /// <see cref="ToLower"/>.</summary>
    public static string ToUpper(string value, Locale locale)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        return locale switch
        {
            Locale.Variants.Turkic => Turkish.TextInfo.ToUpper(value),
            Locale.Variants.Lithuanian => Lithuanian.TextInfo.ToUpper(value),
            _ => value.ToUpperInvariant(),
        };
    }
}
