using System.Globalization;
using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

public readonly struct Result<T, E> : IEquatable<Result<T, E>>, IFormattable, IHeldValues
{
    private readonly T _value;
    private readonly E _error;
    private enum State : byte { Uninitialized, Ok, Error }
    private readonly State _state;

    private Result(T value)
    {
        _value = value;
        _error = default!;
        _state = State.Ok;
    }

    private Result(E error, bool _)
    {
        _value = default!;
        _error = error;
        _state = State.Error;
    }

    public bool IsOk => _state == State.Ok;
    public bool IsError => _state == State.Error;

    private void RequireResult()
    {
        if (_state == State.Uninitialized)
            throw new InvalidOperationException("The result is uninitialized.");
    }

    void IHeldValues.ValidateInput(string parameter)
    {
        RequireResult();
        if (IsOk) HostInput.Require(_value, parameter);
        else HostInput.Require(_error, parameter);
    }

    void IHeldValues.RecheckHeld()
    {
        RequireResult();
        if (IsOk) EntryVerify.For<T>()?.Invoke(_value);
        else EntryVerify.For<E>()?.Invoke(_error);
    }

    public T Value => IsOk
        ? _value
        : throw new InvalidOperationException("Cannot access Value without an Ok result.");

    public E Error => IsError
        ? _error
        : throw new InvalidOperationException("Cannot access Error without an Error result.");

    public TResult Match<TResult>(Func<T, TResult> ok, Func<E, TResult> error)
    {
        // Both delegates are guarded regardless of which branch runs: a null
        // handler is a caller bug even when this instance would not invoke it.
        if (ok is null) throw new ArgumentNullException(nameof(ok));
        if (error is null) throw new ArgumentNullException(nameof(error));
        RequireResult();
        return IsOk ? ok(_value) : error(_error);
    }

    /// <summary>
    /// Transforms the value channel, leaving an Error untouched.
    /// </summary>
    /// <remarks>
    /// Contract (#475): on Ok, <paramref name="map"/> must return a non-null
    /// value — Result holds no null (the <see cref="Option{T}.Map"/> contract
    /// from #511), so a null result is a programming error and throws
    /// <see cref="InvalidOperationException"/> naming the selector rather than
    /// surfacing as the Ok factory's ArgumentNullException. On Error the
    /// selector is not invoked.
    /// </remarks>
    public Result<TResult, E> Map<TResult>(Func<T, TResult> map)
    {
        if (map is null) throw new ArgumentNullException(nameof(map));
        RequireResult();
        if (!IsOk) return new Result<TResult, E>(_error, false);
        var result = map(_value);
        if (result is null)
            throw new InvalidOperationException(
                "Result.Map selector returned null; Map must return a non-null value.");
        return Result.Ok<TResult, E>(result);
    }

    public Result<TResult, E> Bind<TResult>(Func<T, Result<TResult, E>> bind)
    {
        if (bind is null) throw new ArgumentNullException(nameof(bind));
        RequireResult();
        return IsOk ? bind(_value) : new Result<TResult, E>(_error, false);
    }

    /// <summary>
    /// Transforms the error channel, leaving an Ok untouched — the dual of
    /// <see cref="Map"/>. Without it, error-channel transforms collapse into
    /// nested <see cref="Match"/> calls. (#393)
    /// </summary>
    /// <remarks>
    /// Contract (#475): on Error, <paramref name="mapError"/> must return a
    /// non-null error, mirroring <see cref="Map"/>'s selector contract.
    /// </remarks>
    public Result<T, EResult> MapError<EResult>(Func<E, EResult> mapError)
    {
        if (mapError is null) throw new ArgumentNullException(nameof(mapError));
        RequireResult();
        if (IsOk) return new Result<T, EResult>(_value);
        var result = mapError(_error);
        if (result is null)
            throw new InvalidOperationException(
                "Result.MapError selector returned null; MapError must return a non-null error.");
        return Result.Error<T, EResult>(result);
    }

    public bool Equals(Result<T, E> other)
    {
        if (_state != other._state) return false;
        if (_state == State.Uninitialized) return true;
        return IsOk
            ? TrulicEquality.AreEqual(_value, other._value)
            : TrulicEquality.AreEqual(_error, other._error);
    }

    public override bool Equals(object? obj) =>
        obj is Result<T, E> other && Equals(other);

    public override int GetHashCode() =>
        _state == State.Uninitialized ? 0 :
        IsOk ? TrulicEquality.HashOf(_value) : TrulicEquality.HashOf(_error);

    public static bool operator ==(Result<T, E> left, Result<T, E> right) => left.Equals(right);
    public static bool operator !=(Result<T, E> left, Result<T, E> right) => !left.Equals(right);

    /// <summary>
    /// Invariant-culture rendering (#471); see <see cref="Option{T}.ToString()"/>.
    /// </summary>
    public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

    /// <inheritdoc cref="ToString()"/>
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _state == State.Uninitialized ? "Uninitialized" :
        IsOk
            ? $"Ok({InvariantFormat.FormatValue(_value, format, formatProvider)})"
            : $"Error({InvariantFormat.FormatValue(_error, format, formatProvider)})";

    internal static Result<T, E> CreateOk(T value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        return new(value);
    }

    internal static Result<T, E> CreateError(E error)
    {
        if (error is null) throw new ArgumentNullException(nameof(error));
        return new(error, false);
    }
}

public static class Result
{
    public static Result<T, E> Ok<T, E>(T value) => Result<T, E>.CreateOk(value);
    public static Result<T, E> Error<T, E>(E error) => Result<T, E>.CreateError(error);
}
