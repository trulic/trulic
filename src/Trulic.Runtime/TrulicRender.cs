using System.Globalization;

namespace Trulic.Runtime;

/// <summary>
/// Renders a Trulic value for a diagnostic — a failing verify row's actual and
/// expected, and each member an emitted record prints.
///
/// <para>A record's synthesized <c>ToString</c> renders each member with its own
/// <c>ToString</c>, and <c>Bytes</c> lowers to <c>byte[]</c>, whose <c>ToString</c>
/// is the type name. Two different byte strings therefore render identically, so
/// a row that fails on its payload reports an actual and an expected that read
/// the same. Rendering routes here so a <c>Bytes</c> shows its content as hex at
/// whatever depth it sits.</para>
/// </summary>
public static class TrulicRender
{
    /// <summary>
    /// <paramref name="value"/> as diagnostic text, or <see langword="null"/>
    /// when it is null — callers supply their own word for absence.
    /// </summary>
    public static string? Describe(object? value) =>
        value is null ? null : InvariantFormat.FormatValue(value, null, CultureInfo.InvariantCulture);
}
