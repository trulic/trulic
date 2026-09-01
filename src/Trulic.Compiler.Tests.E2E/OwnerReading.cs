using System.Collections;
using System.Reflection;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Resolves the owner a row names, and reads it as a set of names where it is one.
/// </summary>
/// <remarks>
/// The audit's rows carry their owner as a member reference. This is what turns that reference
/// back into the thing it names, so a row's <see cref="GateProvenance.Derived"/> or
/// <see cref="GateProvenance.Closed"/> claim is resolved rather than read.
/// <para>
/// A name that does not resolve throws. A row pointing at a member that has moved is a claim about
/// something that is gone, and it reads exactly like a claim about something that is there.
/// </para>
/// </remarks>
internal static class OwnerReading
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy;

    /// <summary>The assemblies a row may name an owner in.</summary>
    private static IEnumerable<Assembly> Searched() =>
    [
        typeof(Trulic.Compiler.Syntax.TrulicParser).Assembly,
        typeof(Trulic.Runtime.TrulicList).Assembly,
        typeof(OwnerReading).Assembly,
    ];

    public static Type Resolve(string fullName) =>
        Searched().Select(assembly => assembly.GetType(fullName)).FirstOrDefault(type => type is not null)
        ?? throw new InvalidOperationException(
            $"No assembly this audit reads declares '{fullName}'. A row names it as the owner that "
            + "answers its membership question, and that owner is gone.");

    /// <summary>The member, or a throw naming what the row claims and what is there.</summary>
    public static MemberInfo Member(Type declaring, string member) =>
        declaring.GetMember(member, Any).FirstOrDefault()
        ?? throw new InvalidOperationException(
            $"'{declaring.FullName}' declares no member '{member}'. A row names it as what answers "
            + "its membership question.");

    /// <summary>
    /// The member's value read as a set of names, or null where it is not a set of names.
    /// </summary>
    /// <remarks>
    /// An element contributes its own text where it is a string, its type name where it is a
    /// <see cref="Type"/>, its key where it is a pair, and its first string-valued property
    /// otherwise. An element none of those reaches makes the whole read decline, so a partial
    /// reading never stands in for a complete one.
    /// </remarks>
    public static IReadOnlyList<string>? Names(Type declaring, string member)
    {
        object? value;
        try
        {
            value = Member(declaring, member) switch
            {
                FieldInfo field when field.IsStatic => field.GetValue(null),
                PropertyInfo property when property.GetGetMethod(nonPublic: true)?.IsStatic == true
                    => property.GetValue(null),
                MethodInfo method when method.IsStatic && method.GetParameters().Length == 0
                    => method.Invoke(null, null),
                Type nested when nested.IsEnum => Enum.GetNames(nested),
                _ => null,
            };
        }
        catch (TargetInvocationException)
        {
            return null;
        }

        if (value is not IEnumerable sequence || value is string) return null;

        var names = new List<string>();
        foreach (var element in sequence)
        {
            var name = NameOf(element);
            if (name is null) return null;
            names.Add(name);
        }

        return names;
    }

    private static string? NameOf(object? element) => element switch
    {
        null => null,
        string text => text,
        Type type => type.Name,
        _ => KeyOf(element) ?? FirstStringProperty(element),
    };

    private static string? KeyOf(object element)
    {
        var type = element.GetType();
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(KeyValuePair<,>)) return null;
        return NameOf(type.GetProperty("Key")!.GetValue(element));
    }

    private static string? FirstStringProperty(object element)
    {
        foreach (var property in element.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0) continue;
            if (property.PropertyType == typeof(string)) return (string?)property.GetValue(element);
            if (property.PropertyType == typeof(Type)) return ((Type?)property.GetValue(element))?.Name;
        }

        return null;
    }
}
