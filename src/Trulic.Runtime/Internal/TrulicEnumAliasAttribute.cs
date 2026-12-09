using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// The wire string an <c>enum</c> member is declared with (<c>PastDue as
/// "past_due"</c>, #353). The generated enum carries one per aliased member,
/// so the member's text projection (<c>.Text</c>, <see cref="TrulicText.Of"/>)
/// renders the alias while the C# member keeps its declared name. A member
/// without the attribute renders as its name.
/// </summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class TrulicEnumAliasAttribute : Attribute
{
    /// <param name="alias">The wire string as declared in the Trulic source.</param>
    public TrulicEnumAliasAttribute(string alias)
    {
        Alias = alias ?? throw new ArgumentNullException(nameof(alias));
    }

    /// <summary>The wire string as declared in the Trulic source.</summary>
    public string Alias { get; }

    private static readonly ConditionalWeakTable<Type, ConcurrentDictionary<Enum, string>> Cache = new();

    /// <summary>
    /// The text of <paramref name="value"/>: its declared alias when the member
    /// carries one, else its member name. A value no member declares — a host
    /// cast the Trulic surface never produces — renders through the host's own
    /// <c>ToString</c>, which spells the underlying number.
    /// </summary>
    public static string TextOf(Enum value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        var members = Cache.GetValue(value.GetType(), static _ => new ConcurrentDictionary<Enum, string>());
        return members.GetOrAdd(value, ResolveText);
    }

    internal static string TextOfEnum<TEnum>(TEnum value) where TEnum : struct, Enum =>
        TypedCache<TEnum>.Members.GetOrAdd(value, static member => ResolveText((Enum)(object)member));

    private static string ResolveText(Enum value)
    {
        var name = value.ToString();
        var field = value.GetType().GetField(name, BindingFlags.Public | BindingFlags.Static);
        return field?.GetCustomAttribute<TrulicEnumAliasAttribute>()?.Alias ?? name;
    }

    private static class TypedCache<TEnum> where TEnum : struct, Enum
    {
        internal static readonly ConcurrentDictionary<TEnum, string> Members = new();
    }
}
