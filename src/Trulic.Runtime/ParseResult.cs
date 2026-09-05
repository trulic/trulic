using System.Collections.Generic;
using System.Globalization;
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
public readonly struct ParseResult<T> : IEquatable<ParseResult<T>>, IFormattable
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
        Func<IReadOnlyList<ParseError>, TResult> failure)
    {
        if (success is null) throw new ArgumentNullException(nameof(success));
        if (failure is null) throw new ArgumentNullException(nameof(failure));
        return IsSuccess ? success(_value) : failure(Errors);
    }

    /// <summary>
    /// Projects the accumulated <see cref="Errors"/> into a path-keyed error
    /// map — the shape ASP.NET <c>ValidationProblemDetails</c> /
    /// <c>ModelStateDictionary</c>, RFC 7807 ProblemDetails, and GraphQL error
    /// extensions all consume. Keys are <see cref="ParseError.Path"/> (the same
    /// dot-and-indexer convention those surfaces use); each value lists, in
    /// accumulation order, the selected text for the errors at that path. Path
    /// keys themselves are ordered by first occurrence, so the projection is
    /// deterministic. <paramref name="select"/> defaults to
    /// <c>Message ?? Code</c>.
    /// <para>
    /// This is a pure view of the contract: the runtime stays framework-
    /// agnostic, and a host adapts the map to its framework in one line (e.g.
    /// <c>TypedResults.ValidationProblem(result.ToErrorMap().ToDictionary(e =&gt; e.Key, e =&gt; e.Value.ToArray()))</c>).
    /// </para>
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ToErrorMap(Func<ParseError, string>? select = null)
    {
        select ??= e => e.Message ?? e.Code;
        var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var error in Errors)
        {
            if (!groups.TryGetValue(error.Path, out var list))
            {
                groups[error.Path] = list = new List<string>();
                order.Add(error.Path);
            }
            list.Add(select(error));
        }
        var result = new Dictionary<string, IReadOnlyList<string>>(order.Count, StringComparer.Ordinal);
        foreach (var key in order)
            result[key] = groups[key].AsReadOnly(); // not downcast-mutable
        return result;
    }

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

    /// <summary>
    /// Invariant-culture rendering (#471); see <see cref="Option{T}.ToString()"/>.
    /// </summary>
    public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

    /// <inheritdoc cref="ToString()"/>
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        IsSuccess
            ? $"Success({InvariantFormat.FormatValue(_value, format, formatProvider)})"
            : $"Errors([{string.Join(", ", Errors)}])";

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
    /// <remarks>
    /// Guarded at the public boundary: a null <em>or empty</em> list would
    /// otherwise surface as <see cref="ParseResult{T}.Errors"/> being empty,
    /// silently turning the failure into a success carrying a null value — a
    /// refactor collapsing <c>errors.Any() ? Failure(errors) : …</c> into an
    /// unconditional call would mint a "valid" null domain value with no
    /// exception. The list is snapshotted, and the snapshot is handed out
    /// read-only, so neither a caller mutating its own list afterwards nor a
    /// receiver casting <see cref="ParseResult{T}.Errors"/> back to the array
    /// behind it can change the result (`README.md`, "a value never changes
    /// after it exists").
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="errors"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="errors"/> is empty or contains a null entry.</exception>
    public static ParseResult<T> Failure<T>(IReadOnlyList<ParseError> errors)
    {
        if (errors is null) throw new ArgumentNullException(nameof(errors));
        if (errors.Count == 0)
            throw new ArgumentException(
                "A failed ParseResult requires at least one error; an empty list would read back as a success carrying a null value.",
                nameof(errors));
        var copy = new ParseError[errors.Count];
        for (var i = 0; i < copy.Length; i++)
        {
            copy[i] = errors[i] ?? throw new ArgumentException(
                $"Error list contains a null entry at index {i}.", nameof(errors));
        }
        return ParseResult<T>.CreateFailure(Array.AsReadOnly(copy));
    }

    /// <summary>A failed parse carrying a single error.</summary>
    public static ParseResult<T> Failure<T>(ParseError error) =>
        ParseResult<T>.CreateFailure(Array.AsReadOnly(
            new[] { error ?? throw new ArgumentNullException(nameof(error)) }));
}
