using System.Collections.Generic;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// Value equality for a Trulic value, at any depth.
///
/// <para>C# has no <c>==</c> for an unconstrained type parameter, so every
/// emitted <c>Equals</c>, <c>GetHashCode</c> and <c>==</c> routes here and
/// lets the host resolve the comparison from the operands. Each Trulic scalar
/// answers by VALUE on its own — <see cref="TrulicBytes"/> included — so this
/// seam holds no per-type rule, and a composite member's own <c>Equals</c>
/// arrives back here.</para>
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
