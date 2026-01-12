namespace Trulic.Parsing;

/// <summary>
/// Represents a single validation/parsing error encountered during boundary parsing.
/// </summary>
public sealed record ParseError(
    string Path,
    string Code,
    string? Message = null,
    object? Meta = null
)
{
    /// <summary>
    /// Creates a parse error for a missing required field.
    /// </summary>
    public static ParseError MissingRequired(string path) =>
        new(path, "MissingRequired", "This field is required");

    /// <summary>
    /// Creates a parse error for an invalid format.
    /// </summary>
    public static ParseError InvalidFormat(string path, string? message = null) =>
        new(path, "InvalidFormat", message ?? "Invalid format");

    /// <summary>
    /// Creates a parse error for an out-of-range value.
    /// </summary>
    public static ParseError OutOfRange(string path, object? min = null, object? max = null)
    {
        var meta = new Dictionary<string, object?>();
        if (min is not null) meta["min"] = min;
        if (max is not null) meta["max"] = max;
        
        return new ParseError(
            path,
            "OutOfRange",
            "Value is out of the allowed range",
            meta.Count > 0 ? meta : null
        );
    }

    /// <summary>
    /// Creates a parse error for an unknown union tag/variant.
    /// </summary>
    public static ParseError UnknownUnionTag(string path, string tag) =>
        new(path, "UnknownUnionTag", $"Unknown variant: {tag}", new { tag });
}
