using System.Globalization;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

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
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicRender
{
    /// <summary>The word a diagnostic shows for an absent value: a Trulic
    /// <c>None</c>, or a null the host passed.</summary>
    public const string Absent = "none";

    /// <summary>Stands in the text of a record or a case for a field with a redacting tag.</summary>
    public static object Redacted { get; } = new RedactedValue();

    private sealed class RedactedValue
    {
        public override string ToString() => "<redacted>";
    }

    /// <summary>
    /// <paramref name="value"/> as diagnostic text, or <see langword="null"/>
    /// when it is null — callers supply their own word for absence.
    /// </summary>
    public static string? Describe(object? value) =>
        value is null ? null : InvariantFormat.FormatValue(value, null, CultureInfo.InvariantCulture);

    /// <summary>
    /// The value a union's type case holds, as a variant's field renders
    /// (§3.1.2): a <c>String</c>, or an alias whose chain ends at one, as a
    /// quoted literal, so a case that holds <c>"Unknown"</c> does not read as
    /// the inline case <c>Unknown</c>. Generated code calls it; a host does not.
    /// </summary>
    public static string? DescribeCase(object? value) =>
        value is null ? null : InvariantFormat.Field(value, null, CultureInfo.InvariantCulture);
}
