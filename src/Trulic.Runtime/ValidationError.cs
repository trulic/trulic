using System;
using System.Collections.Generic;

namespace Trulic.Runtime;

/// <summary>
/// One accumulated validation failure. Shape and rendering follow
/// <see cref="ParseError"/> — <c>(Path, Code, Message?)</c> with
/// <see cref="Message"/> optional — so the two boundary-error kinds
/// construct and read identically (#475).
/// </summary>
public record ValidationError(string Path, string Code, string? Message = null)
{
    private readonly string _path = Path ?? throw new ArgumentNullException(nameof(Path));
    private readonly string _code = Code ?? throw new ArgumentNullException(nameof(Code));

    // Guarded at the public boundary, as ParseError does: Path/Code back
    // value equality, so a null here would NRE later rather than at
    // construction. The guards live in the init accessors (not property
    // initializers) so a `with { Path = null }` cannot bypass them through
    // the synthesized copy constructor.
    public string Path
    {
        get => _path;
        init => _path = value ?? throw new ArgumentNullException(nameof(Path));
    }

    public string Code
    {
        get => _code;
        init => _code = value ?? throw new ArgumentNullException(nameof(Code));
    }

    /// <summary>Renders as <see cref="ParseError.ToString"/> does.</summary>
    public override string ToString() =>
        Message is null ? $"{Code} at \"{Path}\"" : $"{Code} at \"{Path}\": {Message}";
}

public static class ValidationResult
{
    public static Result<T, IReadOnlyList<ValidationError>> Ok<T>(T value) =>
        Result.Ok<T, IReadOnlyList<ValidationError>>(value);

    /// <summary>A failed validation carrying the accumulated <paramref name="errors"/>.</summary>
    /// <remarks>
    /// Guarded at the public boundary: zero errors would produce an "error"
    /// carrying no diagnosable errors — a vacuous failure. The params array is
    /// snapshotted, and the snapshot is handed out read-only, so neither a
    /// caller mutating its own array afterwards nor a receiver casting the
    /// error list back to an array can change the result (`README.md`, "a value
    /// never changes after it exists").
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="errors"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="errors"/> is empty or contains a null entry.</exception>
    public static Result<T, IReadOnlyList<ValidationError>> Error<T>(params ValidationError[] errors)
    {
        if (errors is null) throw new ArgumentNullException(nameof(errors));
        if (errors.Length == 0)
            throw new ArgumentException(
                "A failed ValidationResult requires at least one error; an empty list would be a vacuous failure carrying nothing to diagnose.",
                nameof(errors));
        var copy = new ValidationError[errors.Length];
        for (var i = 0; i < copy.Length; i++)
        {
            copy[i] = errors[i] ?? throw new ArgumentException(
                $"Error list contains a null entry at index {i}.", nameof(errors));
        }
        return Result.Error<T, IReadOnlyList<ValidationError>>(Array.AsReadOnly(copy));
    }
}
