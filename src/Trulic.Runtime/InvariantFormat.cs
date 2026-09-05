using System.Globalization;

namespace Trulic.Runtime;

/// <summary>
/// Shared invariant-culture value formatting for every runtime rendering that
/// routes through it (#471) — the wrappers' <c>ToString</c>, plus
/// <c>TrulicRender</c> and <c>TrulicText</c>. A wrapped
/// <see cref="IFormattable"/> (decimal, DateTimeOffset, a nested wrapper, ...)
/// is rendered through the supplied format string and provider. Anything else
/// falls back to its own <c>ToString()</c>. Keeping this in one place makes
/// every rendering identical regardless of machine locale. Captured verify
/// traces and diagnostics then stay reproducible across dev machines and CI
/// agents.
/// </summary>
internal static class InvariantFormat
{
    internal static string FormatValue<T>(T value, string? format, IFormatProvider? provider) =>
        value switch
        {
            null => string.Empty,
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
}
