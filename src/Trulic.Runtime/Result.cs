using System.Globalization;

namespace Trulic.Runtime;

public readonly struct Result<T, E> : IEquatable<Result<T, E>>, IFormattable
{
    private readonly T _value;
    private readonly E _error;
    private readonly bool _isOk;

    private Result(T value)
    {
        _value = value;
        _error = default!;
        _isOk = true;
    }

    private Result(E error, bool _)
    {
        _value = default!;
        _error = error;
        _isOk = false;
    }

    public bool IsOk => _isOk;
    public bool IsError => !_isOk;

    public T Value => _isOk
        ? _value
        : throw new InvalidOperationException("Cannot access Value of an Error result.");

    public E Error => !_isOk
        ? _error
        : throw new InvalidOperationException("Cannot access Error of an Ok result.");

    public TResult Match<TResult>(Func<T, TResult> ok, Func<E, TResult> error) =>
        _isOk ? ok(_value) : error(_error);

    public Result<TResult, E> Map<TResult>(Func<T, TResult> map) =>
        _isOk ? Result.Ok<TResult, E>(map(_value)) : Result.Error<TResult, E>(_error);

    public Result<TResult, E> Bind<TResult>(Func<T, Result<TResult, E>> bind) =>
        _isOk ? bind(_value) : Result.Error<TResult, E>(_error);

    /// <summary>
    /// Transforms the error channel, leaving an Ok untouched — the dual of
    /// <see cref="Map"/>. Without it, error-channel transforms collapse into
    /// nested <see cref="Match"/> calls. (#393)
    /// </summary>
    public Result<T, EResult> MapError<EResult>(Func<E, EResult> mapError)
    {
        if (mapError is null) throw new ArgumentNullException(nameof(mapError));
        return _isOk ? Result.Ok<T, EResult>(_value) : Result.Error<T, EResult>(mapError(_error));
    }

    public bool Equals(Result<T, E> other)
    {
        if (_isOk != other._isOk) return false;
        return _isOk
            ? Equals(_value, other._value)
            : Equals(_error, other._error);
    }

    public override bool Equals(object? obj) =>
        obj is Result<T, E> other && Equals(other);

    public override int GetHashCode() =>
        _isOk ? (_value?.GetHashCode() ?? 0) : (_error?.GetHashCode() ?? 0);

    public static bool operator ==(Result<T, E> left, Result<T, E> right) => left.Equals(right);
    public static bool operator !=(Result<T, E> left, Result<T, E> right) => !left.Equals(right);

    /// <summary>
    /// Invariant-culture rendering (#471); see <see cref="Option{T}.ToString()"/>.
    /// </summary>
    public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

    /// <inheritdoc cref="ToString()"/>
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _isOk
            ? $"Ok({InvariantFormat.FormatValue(_value, format, formatProvider)})"
            : $"Error({InvariantFormat.FormatValue(_error, format, formatProvider)})";

    internal static Result<T, E> CreateOk(T value) => new(value);
    internal static Result<T, E> CreateError(E error) => new(error, false);
}

public static class Result
{
    public static Result<T, E> Ok<T, E>(T value) => Result<T, E>.CreateOk(value);
    public static Result<T, E> Error<T, E>(E error) => Result<T, E>.CreateError(error);
}
