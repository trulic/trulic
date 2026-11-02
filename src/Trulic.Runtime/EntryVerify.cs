using System.Collections;
using System.Collections.Concurrent;
using System.Linq;
using System.ComponentModel;

namespace Trulic.Runtime;

/// <summary>
/// A generated value whose type holds a record with checks: a shape, an
/// entity, a union or an alias. <see cref="Recheck"/> re-runs every check the
/// value holds, at any depth, fail-fast (§3.6). Generated code implements it;
/// a host does not.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IRechecked
{
    /// <summary>Re-runs every check this value holds; throws
    /// <see cref="RecordValidationException"/> on the first that fails.</summary>
    void Recheck();
}

/// <summary>A runtime container whose items a re-check walks.</summary>
internal interface IHeldValues
{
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
    /// no value of it can hold a record with checks.</summary>
    public static Action<T>? For<T>() => Walker<T>.Walk;

    /// <summary>Re-runs every check <paramref name="value"/> holds, at any
    /// depth: a generated value's own walk, each item of a list, a set or a
    /// map, an option's value and a result's either side.</summary>
    public static void Value(object? value)
    {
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
            case IEnumerable items:
                foreach (var item in items)
                    Value(item);
                return;
        }
    }

    private static class Walker<T>
    {
        public static readonly Action<T>? Walk = MayHold(typeof(T)) ? value => Value(value) : null;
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
