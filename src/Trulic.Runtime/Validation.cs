using System.Collections.Generic;
using System.Linq;

namespace Trulic.Runtime;

/// <summary>
/// Represents a validation error with a path and message.
/// </summary>
public record ValidationError(string Path, string Message);

/// <summary>
/// Accumulates validation failures and provides methods to build a Result.
/// This class is not thread-safe. Create a separate instance for each validation operation.
/// </summary>
/// <remarks>
/// ValidationAccumulator follows a builder pattern optimized for single-threaded usage.
/// After calling ToResult, the internal error list is cleared, allowing the instance to be reused for a new validation operation if desired.
/// For concurrent validation scenarios, create a separate accumulator instance per thread.
/// </remarks>
public class ValidationAccumulator
{
    private readonly List<ValidationError> _errors = new();

    /// <summary>
    /// Adds a validation failure with the specified path and message.
    /// </summary>
    /// <param name="path">The path to the field or property that failed validation.</param>
    /// <param name="msg">The validation error message.</param>
    public void AddFailure(string path, string msg)
    {
        _errors.Add(new ValidationError(path, msg));
    }

    /// <summary>
    /// Evaluates a condition and adds an error if the condition is false.
    /// </summary>
    /// <param name="condition">The condition to evaluate.</param>
    /// <param name="error">The validation error to add if the condition is false.</param>
    public void Evaluate(bool condition, ValidationError error)
    {
        if (!condition)
        {
            _errors.Add(error);
        }
    }

    /// <summary>
    /// Converts the accumulated validation errors to a Result.
    /// </summary>
    /// <typeparam name="T">The success value type.</typeparam>
    /// <param name="value">The value to return if validation succeeded.</param>
    /// <returns>A Result containing either the value (if no errors) or a read-only collection of validation errors.</returns>
    public Result<T, IReadOnlyList<ValidationError>> ToResult<T>(T value)
    {
        if (_errors.Count == 0)
        {
            return Result<T, IReadOnlyList<ValidationError>>.Success(value);
        }

        var errors = _errors.ToArray();
        _errors.Clear();
        return Result<T, IReadOnlyList<ValidationError>>.Failure(errors);
    }
}
