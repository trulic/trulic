namespace Trulic.Parsing;

/// <summary>
/// Represents the result of parsing raw input into a validated domain type.
/// Contains either a successfully parsed value or accumulated validation errors.
/// </summary>
public sealed record ParseResult<T>(
    T? Value,
    IReadOnlyList<ParseError> Errors
)
{
    /// <summary>
    /// Indicates whether parsing was successful (no errors).
    /// </summary>
    public bool IsSuccess => Errors.Count == 0;

    /// <summary>
    /// Creates a successful parse result.
    /// </summary>
    public static ParseResult<T> Success(T value) =>
        new(value, Array.Empty<ParseError>());

    /// <summary>
    /// Creates a failed parse result with a single error.
    /// </summary>
    public static ParseResult<T> Failure(ParseError error) =>
        new(default, new[] { error });

    /// <summary>
    /// Creates a failed parse result with multiple errors.
    /// </summary>
    public static ParseResult<T> Failure(IEnumerable<ParseError> errors) =>
        new(default, errors.ToList());

    /// <summary>
    /// Creates a failed parse result with multiple errors from a list.
    /// </summary>
    public static ParseResult<T> Failure(params ParseError[] errors) =>
        new(default, errors);
}
