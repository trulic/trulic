using Trulic.Runtime;

namespace Trulic.AspNetCore;

/// <summary>How the adapter reports the errors of a request.</summary>
public sealed class TrulicOptions
{
    /// <summary>
    /// The text of an error of a <see cref="Parsed{T}"/>, and of an action or a page that <see cref="TrulicMvcExtensions.AddTrulic"/>
    /// binds. The default is the stable <see cref="ParseError.Code"/>, which <c>openapi.json</c> describes. A message can
    /// change between versions.
    /// <para>A handler that calls a parser itself gives its text to <see cref="TrulicHttpExtensions.ToValidationProblem"/> or
    /// <see cref="TrulicMvcExtensions.Merge"/>.</para>
    /// </summary>
    public Func<ParseError, string> ErrorText { get; set; } = static error => error.Code;
}
