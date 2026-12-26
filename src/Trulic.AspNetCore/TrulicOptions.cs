using Trulic.Runtime;

namespace Trulic.AspNetCore;

/// <summary>How the adapter reports the errors of a request.</summary>
public sealed class TrulicOptions
{
    /// <summary>
    /// The text of an error in a response. The default is the stable <see cref="ParseError.Code"/>, which
    /// <c>openapi.json</c> describes. A message can change between versions.
    /// </summary>
    public Func<ParseError, string> ErrorText { get; set; } = static error => error.Code;
}
