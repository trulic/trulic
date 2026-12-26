using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Primitives;
using Trulic.Runtime;

namespace Trulic.AspNetCore;

/// <summary>Request data as the input of a generated parser, and its errors as a response.</summary>
public static class TrulicHttpExtensions
{
    /// <summary>
    /// The input for <c>T.Parse</c> or <c>T.ParseInput</c> from a form, a query string or headers. A name is a path like
    /// <see cref="ParseError.Path"/>: <c>Lines[0].Sku</c>, <c>Tags["region"]</c>, <c>Status.$type</c>. An empty text is no
    /// value.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> ToRawInput(this IEnumerable<KeyValuePair<string, StringValues>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return RawInput.From(values);
    }

    /// <summary>The errors of a <see cref="ParseResult{T}"/> or an <see cref="Input{T}"/> as a response with the status 400.
    /// <paramref name="errorText"/> gives the text of each error. The default is its <see cref="ParseError.Code"/>.</summary>
    /// <exception cref="ArgumentException">There is no error.</exception>
    public static ValidationProblem ToValidationProblem(this IReadOnlyList<ParseError> errors, Func<ParseError, string>? errorText = null) =>
        TypedResults.ValidationProblem(ParseResult.Failure<bool>(errors).ToErrorMap(errorText ?? (static error => error.Code))
            .ToDictionary(error => error.Key, error => error.Value.ToArray(), StringComparer.Ordinal));
}
