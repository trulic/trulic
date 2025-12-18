using System;
using System.Collections.Generic;

namespace Trulic.Runtime;

public readonly struct Option<T> : IEquatable<Option<T>>
{
    private readonly T _value;
    private readonly bool _isSome;

    private Option(T value)
    {
        _value = value;
        _isSome = true;
    }

    public static Option<T> None => default;
    public static Option<T> Some(T value) => new(value);

    public bool IsSome => _isSome;
    public bool IsNone => !_isSome;

    public TReturn Match<TReturn>(Func<T, TReturn> some, Func<TReturn> none)
    {
        return _isSome ? some(_value) : none();
    }

    public static implicit operator Option<T>(T value) => new(value);

    public override bool Equals(object? obj) => obj is Option<T> other && Equals(other);
    
    public bool Equals(Option<T> other)
    {
        if (!_isSome && !other._isSome) return true;
        if (_isSome != other._isSome) return false;
        return EqualityComparer<T>.Default.Equals(_value, other._value);
    }

    public override int GetHashCode() => _isSome ? _value?.GetHashCode() ?? 0 : 0;

    public static bool operator ==(Option<T> left, Option<T> right) => left.Equals(right);
    public static bool operator !=(Option<T> left, Option<T> right) => !left.Equals(right);
    
    public override string ToString() => _isSome ? $"Some({_value})" : "None";
}
