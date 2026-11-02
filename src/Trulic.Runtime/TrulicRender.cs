using System.Globalization;

namespace Trulic.Runtime;

/// <summary>
/// Renders a Trulic value for a diagnostic — a failing verify row's actual and
/// expected, and each member an emitted record prints.
///
/// <para>A record's synthesized <c>ToString</c> renders each member with its
/// own <c>ToString</c>, and the host default for a composite is neither
/// invariant nor complete. Rendering routes here so every value reads the same
/// on every machine at whatever depth it sits — a <c>Bytes</c> as the hex
/// <see cref="TrulicBytes.ToString()"/> gives, a built-in variant as its
/// name.</para>
/// </summary>
public static class TrulicRender
{
    /// <summary>The word a diagnostic shows for an absent value: a Trulic
    /// <c>None</c>, or a null the host passed.</summary>
    public const string Absent = "none";

    /// <summary>
    /// <paramref name="value"/> as diagnostic text, or <see langword="null"/>
    /// when it is null — callers supply their own word for absence.
    /// </summary>
    public static string? Describe(object? value) =>
        value is null ? null : InvariantFormat.FormatValue(value, null, CultureInfo.InvariantCulture);
}
