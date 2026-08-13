using System.Collections.Generic;

namespace Trulic.Runtime;

/// <summary>
/// Value equality for a Trulic value, at any depth.
///
/// <para>Trulic's <c>Bytes</c> lowers to <c>byte[]</c>, and
/// <c>EqualityComparer&lt;byte[]&gt;.Default</c> is REFERENCE equality. Every
/// composite that compares its members with the default comparer therefore
/// inherits a hole: a shape record, an entity's identity fields, a union
/// variant's payload, a constrained alias wrapper, and the four runtime
/// generics below. Two values a domain calls equal then compare unequal
/// because they sit at different addresses.</para>
///
/// <para>This is the one place that knows <c>Bytes</c> compares by content.
/// Every emitted <c>Equals</c> and <c>GetHashCode</c> routes through it, so a
/// <c>Bytes</c> nested inside a list inside a shape inside a variant is
/// compared by content without any caller knowing it is there. Callers must
/// not re-derive the rule: a second route is how two paths come to
/// disagree.</para>
/// </summary>
public static class TrulicEquality
{
    /// <summary>
    /// Whether two values are equal, comparing <c>Bytes</c> by content.
    /// Composite members recurse, because each composite's own
    /// <c>Equals</c> routes here in turn.
    /// </summary>
    public static bool AreEqual<T>(T? left, T? right)
    {
        if (left is byte[] leftBytes && right is byte[] rightBytes)
            return BytesEqual(leftBytes, rightBytes);
        return EqualityComparer<T?>.Default.Equals(left, right);
    }

    /// <summary>
    /// A hash consistent with <see cref="AreEqual{T}"/>. Content equality with
    /// a reference hash breaks the contract, so a <c>Bytes</c> hashes its
    /// content — O(n) in the length, which is the cost of being able to key a
    /// map by a value the domain calls equal.
    /// </summary>
    public static int HashOf<T>(T? value)
    {
        if (value is byte[] bytes)
        {
            var hash = 17;
            foreach (var b in bytes)
                hash = (hash * 31) + b;
            return hash;
        }
        return value is null ? 0 : value.GetHashCode();
    }

    private static bool BytesEqual(byte[] left, byte[] right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.Length != right.Length) return false;
        for (var i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i]) return false;
        }
        return true;
    }
}
