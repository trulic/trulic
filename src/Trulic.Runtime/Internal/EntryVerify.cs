using System.Collections;
using System.Collections.Concurrent;
using System.Linq;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// A generated shape, entity, union or alias that can hold checks.
/// <see cref="Recheck"/> re-runs every check the
/// value holds, at any depth, fail-fast (§3.6). Generated code implements it;
/// a host does not.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IRechecked
{
    /// <summary>Re-runs each check this value holds. The first failure throws
    /// <see cref="RecordValidationException"/> or <see cref="AliasValidationException"/>.</summary>
    void Recheck();
}

/// <summary>A runtime container whose items a re-check walks.</summary>
internal interface IHeldValues
{
    void ValidateInput(string parameter);
    void RecheckHeld();
}

/// <summary>
/// The entry re-check of a value whose type a generated entry knows only as a
/// type parameter (Q1 = B; Codex P2 on #1286): a host names the instantiation
/// (<c>BoxTransitions.Clear&lt;Account&gt;</c>), so the walk is the value's
/// own, found at run time. Generated code calls it; a host does not.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class EntryVerify
{
    private static readonly ConcurrentDictionary<Type, bool> MayHoldCache = new();

    /// <summary>The walk of a value of <typeparamref name="T"/>, or null where
    /// no value of it can hold checks.</summary>
    public static Action<T>? For<T>() => Walker<T>.Walk;

    /// <summary>Re-runs every check <paramref name="value"/> holds, at any
    /// depth: a generated value's own walk, each item of a list, a set or a
    /// map, an option's value and a result's either side.</summary>
    public static void Value(object? value)
    {
        if (value is not null) HostInput.Require(value, nameof(value));
        switch (value)
        {
            case null:
                return;
            case IRechecked rechecked:
                rechecked.Recheck();
                return;
            case IHeldValues held:
                held.RecheckHeld();
                return;
            case string:
                return;
            case object entry when TrulicMap.EntryOf(entry) is { } pair:
                Value(pair.Key);
                Value(pair.Value);
                return;
            case IEnumerable items:
                foreach (var item in items)
                    Value(item);
                return;
        }
    }

    private static class Walker<T>
    {
        public static readonly Action<T>? Walk = BuildWalk();

        private static Action<T>? BuildWalk()
        {
            var type = typeof(T);
            if (!MayHold(type))
                return null;
            if (typeof(IRechecked).IsAssignableFrom(type))
            {
                var name = type.IsValueType ? nameof(RecheckStruct) : nameof(RecheckClass);
                var method = typeof(EntryVerify)
                    .GetMethod(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                    .MakeGenericMethod(type);
                return (Action<T>)Delegate.CreateDelegate(typeof(Action<T>), method);
            }
            if (typeof(IHeldValues).IsAssignableFrom(type))
            {
                var name = type.IsValueType ? nameof(RecheckHeldStruct) : nameof(RecheckHeldClass);
                var method = typeof(EntryVerify)
                    .GetMethod(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                    .MakeGenericMethod(type);
                return (Action<T>)Delegate.CreateDelegate(typeof(Action<T>), method);
            }
            return value => Value(value);
        }
    }

    private static void RecheckStruct<T>(T value) where T : struct, IRechecked => value.Recheck();

    private static void RecheckClass<T>(T value) where T : class, IRechecked
    {
        if (value is not null)
            value.Recheck();
    }

    private static void RecheckHeldStruct<T>(T value) where T : struct, IHeldValues => value.RecheckHeld();

    private static void RecheckHeldClass<T>(T value) where T : class, IHeldValues
    {
        if (value is not null)
            value.RecheckHeld();
    }

    private static bool MayHold(Type type) => MayHoldCache.GetOrAdd(type, static t =>
    {
        if (t == typeof(string))
            return false;
        if (typeof(IRechecked).IsAssignableFrom(t))
            return true;
        if (t.IsArray)
            return MayHold(t.GetElementType()!);
        if (t.IsGenericType)
            return t.GetGenericArguments().Any(MayHold);
        // A value type or a sealed class that is no generated value with
        // checks holds none; an abstract or open type may hold one at run time.
        return !(t.IsValueType || t.IsSealed);
    });
}
