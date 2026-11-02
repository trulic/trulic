namespace Trulic.Runtime;

/// <summary>
/// A value landing in an alias slot inside a function whose <c>rejects</c>
/// clause carries the rejection the alias's check names (#751). The landing is
/// a call that can reject: a failed check the function declares leaves the
/// function as its error, and any other failed check throws as before.
/// </summary>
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
/// A landing's declared rejection on its way to the function that declares it:
/// an alias's check through <see cref="Landing.Land{TValue, TAlias}"/>, or a record's through
/// the record's own generated landing.
/// Generated code catches it at the function's own body and returns
/// <see cref="Kind"/> as the error; it never reaches a host.
/// </summary>
public sealed class LandingRejectionException : Exception
{
    public LandingRejectionException(object kind, AliasValidationException failure)
        : base(failure?.Message, failure)
    {
        Kind = kind ?? throw new ArgumentNullException(nameof(kind));
    }

    /// <summary>A record built in a function whose clause carries the
    /// rejection its failing check names: the record's guard threw
    /// <paramref name="failure"/>.</summary>
    public LandingRejectionException(object kind, RecordValidationException failure)
        : base(failure?.Message, failure)
    {
        Kind = kind ?? throw new ArgumentNullException(nameof(kind));
    }

    /// <summary>The typed rejection the failing check names.</summary>
    public object Kind { get; }
}

/// <summary>
/// A generated union over several rejection channels (#751): the error type of
/// a function whose <c>rejects</c> clause lists more than one error. Each
/// variant wraps one channel's value, and <see cref="Kind"/> is that value.
/// </summary>
public interface IRejectionUnion
{
    /// <summary>The wrapped rejection: a member of one of the listed errors.</summary>
    object Kind { get; }
}
