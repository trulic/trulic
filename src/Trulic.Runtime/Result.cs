using System;
using System.Collections.Generic;

namespace Trulic.Runtime;

public readonly struct Result<T, E> : IEquatable<Result<T, E>>
{
    private readonly T _value;
    private readonly E _error;
    private readonly bool _isSuccess;

    private Result(T value)
    {
        _value = value;
        _error = default!;
        _isSuccess = true;
    }

    private Result(E error)
    {
        _value = default!;
        _error = error;
        _isSuccess = false;
    }

    public static Result<T, E> Success(T value) => new(value);
    public static Result<T, E> Failure(E error) => new(error);

    public bool IsSuccess => _isSuccess;
    public bool IsFailure => !_isSuccess;

    public Result<U, E> Map<U>(Func<T, U> mapper)
    {
        return _isSuccess ? Result<U, E>.Success(mapper(_value)) : Result<U, E>.Failure(_error);
    }

    public Result<U, E> Bind<U>(Func<T, Result<U, E>> binder)
    {
        return _isSuccess ? binder(_value) : Result<U, E>.Failure(_error);
    }

    public TReturn Match<TReturn>(Func<T, TReturn> success, Func<E, TReturn> failure)
    {
        return _isSuccess ? success(_value) : failure(_error);
    }

    public static implicit operator Result<T, E>(T value) => new(value);
    public static implicit operator Result<T, E>(E error) => new(error);

    public override bool Equals(object? obj) => obj is Result<T, E> other && Equals(other);

    public bool Equals(Result<T, E> other)
    {
        if (_isSuccess != other._isSuccess) return false;
        if (_isSuccess) return EqualityComparer<T>.Default.Equals(_value, other._value);
        return EqualityComparer<E>.Default.Equals(_error, other._error);
    }

    public override int GetHashCode() => _isSuccess ? _value?.GetHashCode() ?? 0 : _error?.GetHashCode() ?? 0;

    public static bool operator ==(Result<T, E> left, Result<T, E> right) => left.Equals(right);
    public static bool operator !=(Result<T, E> left, Result<T, E> right) => !left.Equals(right);

    public override string ToString() => _isSuccess ? $"Success({_value})" : $"Failure({_error})";
}
