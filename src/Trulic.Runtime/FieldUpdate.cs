using System;
using System.Collections.Generic;

namespace Trulic.Runtime;

/// <summary>
/// Represents an optional field update for a checked Trulic record's validated <c>With(...)</c> method (#1764).
/// An omitted parameter (<c>default</c>) leaves the existing field value unchanged; passing a value (including
/// <c>Option.None&lt;T&gt;()</c> for an optional field) sets the field to that value in the candidate record.
/// </summary>
public readonly struct FieldUpdate<T> : IEquatable<FieldUpdate<T>>
{
    private readonly T _value;
    private readonly bool _isSet;

    internal FieldUpdate(T value)
    {
        _value = value;
        _isSet = true;
    }

    /// <summary>True when a replacement value was supplied; false when the field stays unchanged.</summary>
    public bool IsSet => _isSet;

    /// <summary>The supplied replacement value. Throws if <see cref="IsSet"/> is false.</summary>
    public T Value => _isSet
        ? _value
        : throw new InvalidOperationException("FieldUpdate has no value because the field was omitted.");

    /// <summary>Implicitly wraps <paramref name="value"/> as a supplied field update.</summary>
    public static implicit operator FieldUpdate<T>(T value) => new(value);

    /// <summary>Returns <see cref="Value"/> when <see cref="IsSet"/> is true, otherwise <paramref name="current"/>.</summary>
    public T ApplyOr(T current) => _isSet ? _value : current;

    public bool Equals(FieldUpdate<T> other) =>
        _isSet == other._isSet && (!_isSet || EqualityComparer<T>.Default.Equals(_value, other._value));

    public override bool Equals(object? obj) => obj is FieldUpdate<T> other && Equals(other);

    public override int GetHashCode() =>
        _isSet ? unchecked((17 * 31) + (_value is null ? 0 : EqualityComparer<T>.Default.GetHashCode(_value))) : 0;

    public static bool operator ==(FieldUpdate<T> left, FieldUpdate<T> right) => left.Equals(right);

    public static bool operator !=(FieldUpdate<T> left, FieldUpdate<T> right) => !left.Equals(right);

    public override string ToString() => _isSet ? $"Set({InvariantFormat.FormatValue(_value, format: null, provider: null)})" : "Unchanged";
}

/// <summary>Factory helpers for <see cref="FieldUpdate{T}"/> (#1764).</summary>
public static class FieldUpdate
{
    /// <summary>An update that leaves the field unchanged.</summary>
    public static FieldUpdate<T> Unchanged<T>() => default;

    /// <summary>Creates an update that replaces the field with <paramref name="value"/>.</summary>
    public static FieldUpdate<T> Set<T>(T value) => new(value);
}
