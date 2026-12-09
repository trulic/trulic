using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// A value landing in an alias slot inside a function whose <c>rejects</c>
/// clause carries the rejection the alias's check names (#751). The landing is
/// a call that can reject: a failed check the function declares leaves the
/// function as its error, and any other failed check throws as before.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class Landing
{
    /// <summary>
    /// Runs <paramref name="land"/> over <paramref name="value"/>. When a check
    /// fails with a rejection <paramref name="accepts"/> takes, throws
    /// <see cref="LandingRejectionException"/> for the enclosing function to return.
    /// </summary>
    public static TAlias Land<TValue, TAlias>(TValue value, Func<TValue, TAlias> land, Func<object, bool> accepts)
    {
        if (land is null) throw new ArgumentNullException(nameof(land));
        if (accepts is null) throw new ArgumentNullException(nameof(accepts));
        try
        {
            return land(value);
        }
        catch (AliasValidationException failed) when (failed.Rejection is { } kind && accepts(kind))
        {
            throw new LandingRejectionException(kind, failed);
        }
    }
}

/// <summary>
/// A generated union over several rejection channels (#751): the error type of
/// a function whose <c>rejects</c> clause lists more than one error. Each
/// variant wraps one channel's value, and <see cref="Kind"/> is that value.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IRejectionUnion
{
    /// <summary>The wrapped rejection: a member of one of the listed errors.</summary>
    object Kind { get; }
}
