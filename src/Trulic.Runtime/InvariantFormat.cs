using System.Globalization;

namespace Trulic.Runtime;

/// <summary>
/// Shared invariant-culture value formatting for every runtime rendering that
/// routes through it (#471) — the wrappers' <c>ToString</c>, plus
/// <c>TrulicRender</c> and <c>TrulicText</c>. A wrapped
/// <see cref="IFormattable"/> (decimal, DateTimeOffset, a nested wrapper, ...)
/// is rendered through the supplied format string and provider. Anything else
/// falls back to its own <c>ToString()</c>. Keeping this in one place
/// guarantees every rendering is identical regardless of machine locale, so
/// captured verify traces and diagnostics are reproducible across dev machines
/// and CI agents.
/// </summary>
internal static class InvariantFormat
{
    internal static string FormatValue<T>(T value, string? format, IFormatProvider? provider) =>
        value switch
        {
            null => string.Empty,
            // `Bytes` lowers to byte[], whose ToString is the type name — so two
            // different byte strings render identically, and a failing verify row
            // reports an actual and an expected that read the same (ADR-0020).
            byte[] bytes => Hex(bytes),
            // A built-in union is a record, and a record renders itself as
            // `Thursday { }`. A domain string wants the variant name.
            // Recognised by the MARKER rather than by a list of type names: a
            // list already missed `InvalidStateError`, the third built-in union
            // (#795, ADR-0029, §3.1.2). A module's own union keeps the host
            // default, which §3.1.2 states and scopes.
            IBuiltInVariant => value.GetType().Name,
            IFormattable f => f.ToString(format, provider ?? CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };

    internal static string Hex(byte[] bytes)
    {
        var chars = new char[bytes.Length * 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            chars[i * 2] = Digit(bytes[i] >> 4);
            chars[(i * 2) + 1] = Digit(bytes[i] & 0xF);
        }
        return new string(chars);
    }

    private static char Digit(int nibble) =>
        (char)(nibble < 10 ? '0' + nibble : 'a' + (nibble - 10));
}
