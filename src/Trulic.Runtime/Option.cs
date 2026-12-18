using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

public readonly struct Option<T> : IEquatable<Option<T>>, IComparable<Option<T>>, IComparable, IFormattable, IHeldValues
{
    private readonly T _value;
    private readonly bool _isSome;

    private Option(T value)
    {
        _value = value;
        _isSome = true;
    }

    [MemberNotNullWhen(true, nameof(_value))]
    public bool IsSome => _isSome;

    public bool IsNone => !_isSome;

    void IHeldValues.ValidateInput(string parameter)
    {
        if (_isSome) HostInput.Require(_value, parameter);
    }

    void IHeldValues.RecheckHeld()
    {
        if (_isSome) EntryVerify.For<T>()?.Invoke(_value);
    }

    public T Value => _isSome
        ? _value
        : throw new InvalidOperationException("Cannot access Value of None.");

    public TResult Match<TResult>(Func<T, TResult> some, Func<TResult> none)
    {
        // Both delegates are guarded regardless of which branch runs: a null
        // handler is a caller bug even when this instance would not invoke it.
        if (some is null) throw new ArgumentNullException(nameof(some));
        if (none is null) throw new ArgumentNullException(nameof(none));
        return _isSome ? some(_value) : none();
    }

    /// <summary>
    /// Applies <paramref name="map"/> to the wrapped value, preserving Some/None.
    /// </summary>
    /// <remarks>
    /// Contract (#511): on Some, <paramref name="map"/> must return a non-null
    /// value — Option holds no null, so a null result is a programming error and
    /// throws <see cref="InvalidOperationException"/> (use <see cref="Bind"/>
    /// returning <c>None</c> to represent absence). On None the selector is not
    /// invoked.
    /// </remarks>
    public Option<TResult> Map<TResult>(Func<T, TResult> map)
    {
        if (map is null) throw new ArgumentNullException(nameof(map));
        if (!_isSome) return Option.None<TResult>();
        var result = map(_value);
        if (result is null)
            throw new InvalidOperationException(
                "Option.Map selector returned null; Map must return a non-null value. Use Bind returning None to represent absence.");
        return Option.Some(result);
    }

    public Option<TResult> Bind<TResult>(Func<T, Option<TResult>> bind)
    {
        if (bind is null) throw new ArgumentNullException(nameof(bind));
        return _isSome ? bind(_value) : Option.None<TResult>();
    }

    /// <summary>
    /// Keeps a Some whose value satisfies <paramref name="predicate"/>;
    /// otherwise None. The predicate is not invoked on None. (#393)
    /// </summary>
    public Option<T> Filter(Func<T, bool> predicate)
    {
        if (predicate is null) throw new ArgumentNullException(nameof(predicate));
        return _isSome && predicate(_value) ? this : Option.None<T>();
    }

    public T GetValueOrDefault(T defaultValue) =>
        _isSome ? _value : defaultValue;

    /// <summary>
    /// The wrapped value, or the result of <paramref name="fallback"/> on None.
    /// The thunk is not invoked on Some, so an expensive fallback is computed
    /// only when needed — unlike <see cref="GetValueOrDefault"/>. (#393)
    /// </summary>
    public T GetOrElse(Func<T> fallback)
    {
        if (fallback is null) throw new ArgumentNullException(nameof(fallback));
        return _isSome ? _value : fallback();
    }

    /// <summary>
    /// Collapses the option to a value: <paramref name="fold"/> applied to the
    /// wrapped value on Some, <paramref name="ifNone"/> on None — a
    /// value-seeded <see cref="Match"/>, seed-first like the list
    /// <c>fold</c>. (#393)
    /// </summary>
    public TResult Fold<TResult>(TResult ifNone, Func<T, TResult> fold)
    {
        if (fold is null) throw new ArgumentNullException(nameof(fold));
        return _isSome ? fold(_value) : ifNone;
    }

    public bool Equals(Option<T> other)
    {
        if (_isSome != other._isSome) return false;
        if (!_isSome) return true;
        return TrulicEquality.AreEqual(_value, other._value);
    }

    public override bool Equals(object? obj) =>
        obj is Option<T> other && Equals(other);

    public override int GetHashCode() =>
        _isSome ? TrulicEquality.HashOf(_value) : 0;

    public static bool operator ==(Option<T> left, Option<T> right) => left.Equals(right);
    public static bool operator !=(Option<T> left, Option<T> right) => !left.Equals(right);

    /// <summary>
    /// The order of two options, which <see cref="TrulicOrdering"/> owns:
    /// <c>None</c> is below every <c>Some</c>, and two <c>Some</c> values order
    /// by their payloads (language reference §3.10).
    /// </summary>
    public int CompareTo(Option<T> other) => TrulicOrdering.CompareOptions(this, other);

    int IComparable.CompareTo(object? obj) => obj switch
    {
        Option<T> other => TrulicOrdering.CompareOptions(this, other),
        _ => throw new ArgumentException($"An Option<{typeof(T).Name}> orders only against another.", nameof(obj)),
    };

    public static bool operator <(Option<T> left, Option<T> right) => TrulicOrdering.CompareOptions(left, right) < 0;
    public static bool operator <=(Option<T> left, Option<T> right) => TrulicOrdering.CompareOptions(left, right) <= 0;
    public static bool operator >(Option<T> left, Option<T> right) => TrulicOrdering.CompareOptions(left, right) > 0;
    public static bool operator >=(Option<T> left, Option<T> right) => TrulicOrdering.CompareOptions(left, right) >= 0;

    /// <summary>
    /// Invariant-culture rendering (#471): a wrapped decimal renders as
    /// <c>Some(1.5)</c> on every machine locale, keeping verify traces and
    /// diagnostics reproducible. Pass an explicit provider via
    /// <see cref="ToString(string?, IFormatProvider?)"/> for locale-aware text.
    /// </summary>
    public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

    /// <inheritdoc cref="ToString()"/>
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _isSome ? $"Some({InvariantFormat.FormatValue(_value, format, formatProvider)})" : "None";

    internal static Option<T> CreateSome(T value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        return new(value);
    }
    internal static Option<T> CreateNone() => default;
}

public static class Option
{
    public static Option<T> Some<T>(T value) => Option<T>.CreateSome(value);
    public static Option<T> None<T>() => Option<T>.CreateNone();
}
