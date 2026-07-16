using System;
using System.Collections.Generic;

namespace Trulic.Runtime;

public record ValidationError(string Path, string Message, string Code);

public static class ValidationResult
{
    public static Result<T, IReadOnlyList<ValidationError>> Ok<T>(T value) =>
        Result.Ok<T, IReadOnlyList<ValidationError>>(value);

    /// <summary>A failed validation carrying the accumulated <paramref name="errors"/>.</summary>
    /// <remarks>
    /// Guarded at the public boundary: zero errors would produce an "error"
    /// carrying no diagnosable errors — a vacuous failure. The params array is
    /// snapshotted so a caller mutating it after construction cannot change the
    /// result.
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
        return Result.Error<T, IReadOnlyList<ValidationError>>(copy);
    }
}
