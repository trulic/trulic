using System.Collections.Generic;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// Value equality for a Trulic value, at any depth.
///
/// <para>Generated scalar and enum comparisons use their C# operators.
/// Generic and composite comparisons use the declared equality of each value,
/// including entity identity and the content of <see cref="TrulicBytes"/>.</para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicEquality
{
    /// <summary>Whether two values are equal under the declared equality of
    /// their type.</summary>
    public static bool AreEqual<T>(T? left, T? right) =>
        Comparer<T?>().Equals(left, right);

    internal static EqualityComparer<T> Comparer<T>() => EqualityComparer<T>.Default;

    /// <summary>A hash consistent with <see cref="AreEqual{T}"/>.</summary>
    public static int HashOf<T>(T? value) => value is null ? 0 : value.GetHashCode();
}
