using System.Collections.Generic;
using System.Linq;

namespace Trulic.Runtime;

/// <summary>
/// The outcome of an accumulating boundary parse: either a fully-validated
/// <typeparamref name="T"/> value, or the complete set of
/// <see cref="ParseError"/>s gathered in deterministic declaration order. The
/// shape is the binding contract from <c>docs/spec/parse-result.schema.json</c>:
/// <see cref="Value"/> is populated iff <see cref="Errors"/> is empty, and
/// <see cref="IsSuccess"/> is exactly <c>Errors.Count == 0</c>.
/// <para>
/// Unlike the fail-fast <c>Validate</c> surface, a parse never stops at the
/// first failure — every error a host needs to render inline (UX forms, API
/// responses, batch imports) is present in one result.
/// </para>
/// </summary>
public readonly struct ParseResult<T> : IEquatable<ParseResult<T>>
{
    private readonly T _value;
    private readonly IReadOnlyList<ParseError>? _errors;

    private ParseResult(T value, IReadOnlyList<ParseError>? errors)
    {
        _value = value;
        _errors = errors;
    }

    /// <summary>The accumulated errors; empty on success. Never null.</summary>
    public IReadOnlyList<ParseError> Errors => _errors ?? Array.Empty<ParseError>();

    /// <summary>True when no errors were accumulated.</summary>
    public bool IsSuccess => Errors.Count == 0;

    /// <summary>
    /// The parsed value. Valid only when <see cref="IsSuccess"/>; accessing it
    /// on a failed result throws, mirroring <see cref="Result{T, E}"/>.
    /// </summary>
    public T Value => IsSuccess
        ? _value
        : throw new InvalidOperationException(
            "Cannot access Value of a ParseResult with errors.");

    /// <summary>The parsed value, or <paramref name="defaultValue"/> on failure.</summary>
    public T GetValueOrDefault(T defaultValue) => IsSuccess ? _value : defaultValue;

    public TResult Match<TResult>(
        Func<T, TResult> success,
        Func<IReadOnlyList<ParseError>, TResult> failure) =>
        IsSuccess ? success(_value) : failure(Errors);

    public bool Equals(ParseResult<T> other)
    {
        if (IsSuccess != other.IsSuccess) return false;
        return IsSuccess
            ? EqualityComparer<T>.Default.Equals(_value, other._value)
            : Errors.SequenceEqual(other.Errors);
    }

    public override bool Equals(object? obj) =>
        obj is ParseResult<T> other && Equals(other);

    public override int GetHashCode()
    {
        if (IsSuccess)
            return _value?.GetHashCode() ?? 0;
        var hash = 17;
        foreach (var error in Errors)
            hash = (hash * 31) + error.GetHashCode();
        return hash;
    }

    public static bool operator ==(ParseResult<T> left, ParseResult<T> right) => left.Equals(right);
    public static bool operator !=(ParseResult<T> left, ParseResult<T> right) => !left.Equals(right);

    public override string ToString() =>
        IsSuccess ? $"Success({_value})" : $"Errors([{string.Join(", ", Errors)}])";

    internal static ParseResult<T> CreateSuccess(T value) => new(value, null);

    internal static ParseResult<T> CreateFailure(IReadOnlyList<ParseError> errors) =>
        new(default!, errors);
}

/// <summary>Factory helpers for <see cref="ParseResult{T}"/>.</summary>
public static class ParseResult
{
    /// <summary>A successful parse carrying <paramref name="value"/>.</summary>
    public static ParseResult<T> Success<T>(T value) => ParseResult<T>.CreateSuccess(value);

    /// <summary>A failed parse carrying the accumulated <paramref name="errors"/>.</summary>
    public static ParseResult<T> Failure<T>(IReadOnlyList<ParseError> errors) =>
        ParseResult<T>.CreateFailure(errors);

    /// <summary>A failed parse carrying a single error.</summary>
    public static ParseResult<T> Failure<T>(ParseError error) =>
        ParseResult<T>.CreateFailure(new[] { error });
}
