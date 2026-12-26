using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.Primitives;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.AspNetCore;

/// <summary>Where a request holds a value of a type.</summary>
internal static class BoundType
{
    /// <summary>Whether Trulic generated the type or a type that it holds.</summary>
    internal static bool IsGenerated(Type type) =>
        Attribute.IsDefined(type, typeof(TrulicGeneratedAttribute), inherit: false)
        || IsBuiltIn(type) && type.GetGenericArguments().Any(IsGenerated);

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
        if (IsAlias(type))
            return type.GetProperty("Value") is { } value && IsText(value.PropertyType);
        return type.IsPrimitive || type == typeof(decimal) || type == typeof(Guid) || type == typeof(DateTimeOffset)
            || type == typeof(DateTime) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(TimeSpan);
    }

    /// <summary>
    /// The texts of a record, a list or a map in <paramref name="values"/>, and the start of their names. The name of the
    /// parameter can stand before the names of the fields, as in <c>query.page</c>. A name of no field gives no text.
    /// </summary>
    internal static (string Prefix, List<KeyValuePair<string, StringValues>> Texts) TextsOf(
        Type type, string parameter, bool canOmitName, IReadOnlyCollection<KeyValuePair<string, StringValues>> values)
    {
        var texts = Below(parameter);
        return texts.Count != 0 || !canOmitName ? (parameter, texts) : ("", Below(""));

        List<KeyValuePair<string, StringValues>> Below(string prefix) =>
            [.. values.Where(value => (prefix.Length == 0 || RawInput.IsBelow(value.Key, prefix)) && Takes(type, RawInput.Below(value.Key, prefix)))];
    }

    /// <summary>Whether <paramref name="name"/> starts at a part of the type. A map takes each name.</summary>
    private static bool Takes(Type type, string name)
    {
        var held = Held(type);
        return IsBuiltIn(held) ? !IsList(held) || name.StartsWith('[') : Fields.GetOrAdd(held, FieldsOf).Contains(RawInput.Parts(name)[0]);
    }

    private static readonly ConcurrentDictionary<Type, HashSet<string>> Fields = new();

    private static HashSet<string> FieldsOf(Type type)
    {
        // A union keeps the type of each case in the nested type `Variants`.
        var cases = type.GetNestedType("Variants")?.GetNestedTypes();
        var names = (cases ?? []).Append(type).SelectMany(part => part.GetProperties(BindingFlags.Public | BindingFlags.Instance)).Select(property => property.Name);
        return new(cases is null ? names : names.Append(RawInput.CaseName), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The type without <c>Option</c> and without an alias of the type.</summary>
    private static Type Held(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Option<>) ? Held(type.GetGenericArguments()[0])
        : IsAlias(type) && type.GetProperty("Value") is { } value ? Held(value.PropertyType) : type;

    private static bool IsAlias(Type type) => Attribute.IsDefined(type, typeof(TrulicAliasDefaultAttribute), inherit: false);

    /// <summary>The raw value of a name that the request does not have. A query string has no other way to state an empty
    /// list.</summary>
    internal static object? Missing(Type type) => IsList(type) ? new TextValues([]) : null;

    internal static bool IsList(Type type) => type.IsGenericType
        ? type.GetGenericTypeDefinition() == typeof(TrulicList<>)
        : IsAlias(type) && type.GetProperty("Value") is { } value && IsList(value.PropertyType);

    private static bool IsBuiltIn(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() is var open
        && (open == typeof(Option<>) || open == typeof(TrulicList<>) || open == typeof(TrulicMap<,>));
}
