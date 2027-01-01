using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>Checks the representation of a host argument before any domain check runs.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IHostInput
{
    void ValidateInput(string parameter);
}

[EditorBrowsable(EditorBrowsableState.Never)]
public interface IHostInput<T>
{
    void ValidateInput(string parameter);
}

[EditorBrowsable(EditorBrowsableState.Never)]
public static class HostInput
{
    // A constrained call avoids boxing a container at each typed entry.
    public static void Require<T>(TrulicSet<T> value, string parameter) where T : notnull => CheckHeld(value, parameter);

    public static void Require<T>(TrulicList<T> value, string parameter) => CheckHeld(value, parameter);

    public static void Require<TKey, TValue>(TrulicMap<TKey, TValue> value, string parameter) where TKey : notnull =>
        CheckHeld(value, parameter);

    public static void Require<T>(Option<T> value, string parameter) => CheckHeld(value, parameter);

    public static void Require<T, E>(Result<T, E> value, string parameter) => CheckHeld(value, parameter);

    private static void CheckHeld<T>(T value, string parameter) where T : struct, IHeldValues =>
        value.ValidateInput(parameter);

    // The netstandard2.0 Enum.IsDefined overload boxes every element of a typed collection.
    private static class Members<T>
    {
        internal static readonly HashSet<T> Defined = new((T[])Enum.GetValues(typeof(T)));
    }

    public static void Require<T>(T value, string parameter)
    {
        if (typeof(T).IsEnum)
        {
            if (!Members<T>.Defined.Contains(value))
                throw new ArgumentOutOfRangeException(parameter);
            return;
        }
        if (value is null)
            throw new ArgumentNullException(parameter);
        if (value is IHostInput input)
            input.ValidateInput(parameter);
        else if (value is IHostInput<T> trait)
            trait.ValidateInput(parameter);
        else if (value is IHeldValues held)
            held.ValidateInput(parameter);
        else if ((typeof(T) == typeof(object) || typeof(T).IsGenericType) && TrulicMap.EntryOf(value) is { } pair)
        {
            Require(pair.Key, parameter);
            Require(pair.Value, parameter);
        }
        else if (value is Enum member && !Enum.IsDefined(member.GetType(), member))
            throw new ArgumentOutOfRangeException(parameter);
    }
}
