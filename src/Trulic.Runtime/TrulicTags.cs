using System;
using System.Collections.Generic;
using System.Reflection;

namespace Trulic.Runtime;

/// <summary>
/// Runtime helpers for querying Trulic tag metadata on generated types.
/// </summary>
public static class TrulicTags
{
    /// <summary>
    /// Returns true when the named property on <paramref name="obj"/> carries a
    /// <see cref="TrulicTagAttribute"/> whose <see cref="TrulicTagAttribute.Name"/>
    /// matches <paramref name="tagName"/>.
    /// </summary>
    public static bool Has(object obj, string propertyName, string tagName)
    {
        if (obj is null) throw new ArgumentNullException(nameof(obj));
        if (propertyName is null) throw new ArgumentNullException(nameof(propertyName));
        if (tagName is null) throw new ArgumentNullException(nameof(tagName));

        var prop = obj.GetType().GetProperty(propertyName);
        if (prop is null) return false;

        var attrs = (TrulicTagAttribute[])prop.GetCustomAttributes(typeof(TrulicTagAttribute), false);
        foreach (var attr in attrs)
            if (attr.Name == tagName) return true;

        return false;
    }

    /// <summary>
    /// Returns all <see cref="TrulicTagAttribute"/> instances on the named property
    /// of <paramref name="obj"/>.
    /// </summary>
    public static IReadOnlyList<TrulicTagAttribute> GetTags(object obj, string propertyName)
    {
        if (obj is null) throw new ArgumentNullException(nameof(obj));
        if (propertyName is null) throw new ArgumentNullException(nameof(propertyName));

        var prop = obj.GetType().GetProperty(propertyName);
        if (prop is null) return Array.Empty<TrulicTagAttribute>();

        return (TrulicTagAttribute[])prop.GetCustomAttributes(typeof(TrulicTagAttribute), false);
    }
}
