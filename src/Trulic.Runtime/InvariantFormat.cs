using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

/// <summary>
/// Shared invariant-culture value formatting for every runtime rendering that
/// routes through it (#471) — the wrappers' <c>ToString</c>, plus
/// <c>TrulicRender</c> and <c>TrulicText</c>. A wrapped
/// <see cref="IFormattable"/> (decimal, DateTimeOffset, a nested wrapper, ...)
/// is rendered through the supplied format string and provider, and a union
/// variant by its name (with its payload, for a declared one). Anything else
/// falls back to its own <c>ToString()</c>. Keeping this in one place makes
/// every rendering identical regardless of machine locale. Captured verify
/// traces and diagnostics then stay reproducible across dev machines and CI
/// agents.
/// </summary>
internal static class InvariantFormat
{
    internal static string FormatValue<T>(T value, string? format, IFormatProvider? provider) =>
        value switch
        {
            null => string.Empty,
            // A built-in union is a record, and a record renders itself as
            // `Thursday { }`. A domain string wants the variant name.
            // Recognised by the MARKER rather than by a list of type names: a
            // list once missed the third built-in union (#795, ADR-0029, §3.1.2).
            IBuiltInVariant => value.GetType().Name,
            IDeclaredVariant variant => Construction(value.GetType().Name, variant.Payload, format, provider),
            ExternFault.Variants.Unexpected fault => Construction(value.GetType().Name, fault.Payload, format, provider),
            IFormattable f => f.ToString(format, provider ?? CultureInfo.InvariantCulture),
            _ when EntryOf(value) is var (key, entryValue) =>
                $"{FormatValue(key, format, provider)}: {FormatValue(entryValue, format, provider)}",
            _ => value.ToString() ?? string.Empty,
        };

    /// <summary>A declared variant as §3.5.1 constructs it (#825, §3.1.2): its
    /// name, one field in parentheses, or two or more by name in braces.</summary>
    private static string Construction(
        string name, IReadOnlyList<KeyValuePair<string, object?>> payload, string? format, IFormatProvider? provider)
    {
        if (payload.Count == 0) return name;
        if (payload.Count == 1) return $"{name}({Field(payload[0].Value, format, provider)})";
        var fields = new string[payload.Count];
        for (var i = 0; i < payload.Count; i++)
            fields[i] = $"{payload[i].Key}: {Field(payload[i].Value, format, provider)}";
        return $"{name} {{ {string.Join(", ", fields)} }}";
    }

    /// <summary>A payload field or a type case's value: a <c>String</c>, or an
    /// alias whose chain ends at one, as Trulic writes its literal; anything
    /// else as this formatter renders it.</summary>
    internal static string Field(object? value, string? format, IFormatProvider? provider) => value switch
    {
        string text => StringLiteral(text),
        IStringAlias alias => StringLiteral(alias.Text),
        _ => FormatValue(value, format, provider),
    };

    /// <summary><paramref name="text"/> quoted, with the escapes the Trulic
    /// lexer reads.</summary>
    private static string StringLiteral(string text)
    {
        var sb = new StringBuilder(text.Length + 2).Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                default:
                    if (char.IsControl(c))
                        sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    /// <summary>The key and value of a map's entry, which renders as the map
    /// renders it: <c>key: value</c> (#1103). Null for any other value.</summary>
    private static (object? Key, object? Value)? EntryOf(object value)
    {
        var type = value.GetType();
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(KeyValuePair<,>))
            return null;
        return (type.GetProperty("Key")!.GetValue(value), type.GetProperty("Value")!.GetValue(value));
    }
}
