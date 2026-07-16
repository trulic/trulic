using System.Globalization;

namespace Trulic.Runtime;

/// <summary>
/// Shared invariant-culture value formatting for the runtime wrappers'
/// <c>ToString</c> implementations (#471). A wrapped <see cref="IFormattable"/>
/// (decimal, DateTimeOffset, a nested wrapper, ...) is rendered through the
/// supplied format string and provider; anything else falls back to its own
/// <c>ToString()</c>. Keeping this in one place guarantees every wrapper
/// renders identically regardless of machine locale, so captured verify traces
/// and diagnostics are reproducible across dev machines and CI agents.
/// </summary>
internal static class InvariantFormat
{
    internal static string FormatValue<T>(T value, string? format, IFormatProvider? provider) =>
        value switch
        {
            null => string.Empty,
            IFormattable f => f.ToString(format, provider ?? CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
}
