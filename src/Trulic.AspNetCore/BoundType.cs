using System.Reflection;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.AspNetCore;

/// <summary>Where a request holds a value of a type.</summary>
internal static class BoundType
{
    /// <summary>Whether Trulic generated the type or a type that it holds.</summary>
    internal static bool IsGenerated(Type type) =>
        Attribute.IsDefined(type, typeof(TrulicGeneratedAttribute), inherit: false)
        || type.IsGenericType && IsBuiltIn(type) && type.GetGenericArguments().Any(IsGenerated);

    /// <summary>
    /// Whether one text holds the value, or one name that repeats. Such a value has its own name in a route or a
    /// query string. Every other type takes the names of its fields.
    /// </summary>
    internal static bool IsText(Type type)
    {
        if (type.IsEnum || type == typeof(string) || type == typeof(TrulicBytes) || type == typeof(Rational))
            return true;
        if (type.IsGenericType)
            return type.GetGenericTypeDefinition() is var open
                && (open == typeof(Option<>) || open == typeof(TrulicList<>))
                && IsText(type.GetGenericArguments()[0]);
        if (Attribute.IsDefined(type, typeof(TrulicAliasDefaultAttribute), inherit: false))
            return type.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance) is { } value && IsText(value.PropertyType);
        return type.IsPrimitive || type == typeof(decimal) || type == typeof(Guid) || type == typeof(DateTimeOffset)
            || type == typeof(DateTime) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(TimeSpan);
    }

    /// <summary>The raw value of a name that the request does not have. A query string has no other way to state an empty
    /// list.</summary>
    internal static object? Missing(Type type) => IsList(type) ? new TextValues([]) : null;

    private static bool IsList(Type type) => type.IsGenericType
        ? type.GetGenericTypeDefinition() == typeof(TrulicList<>)
        : Attribute.IsDefined(type, typeof(TrulicAliasDefaultAttribute), inherit: false) && type.GetProperty("Value") is { } value && IsList(value.PropertyType);

    private static bool IsBuiltIn(Type type) =>
        type.GetGenericTypeDefinition() is var open
        && (open == typeof(Option<>) || open == typeof(TrulicList<>) || open == typeof(TrulicMap<,>));
}
