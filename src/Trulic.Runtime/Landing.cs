using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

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
