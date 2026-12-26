using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Extensions.Primitives;
using Trulic.Runtime.Internal;

namespace Trulic.AspNetCore;

/// <summary>Builds the raw input of a generated parser from named texts, such as the fields of a form.</summary>
internal static class RawInput
{
    /// <summary>The depth of JSON that <c>System.Text.Json</c> accepts.</summary>
    private const int MaxDepth = 64;

    /// <summary>The name that states the case of a union.</summary>
    internal const string CaseName = "$type";

    /// <summary>The raw value of <paramref name="texts"/> below <paramref name="parent"/>, or null without a text.</summary>
    internal static object? Below(string parent, IReadOnlyCollection<KeyValuePair<string, StringValues>> texts) =>
        texts.Count == 0 ? null : From(texts.Select(text => KeyValuePair.Create(Below(text.Key, parent), text.Value)));

    internal static IReadOnlyDictionary<string, object?> From(IEnumerable<KeyValuePair<string, StringValues>> values)
    {
        var root = new Node();
        foreach (var (name, texts) in values)
        {
            var node = root;
            foreach (var part in Parts(name))
                node = node.Child(part);
            node.Texts = StringValues.Concat(node.Texts, texts);
        }
        return root.Read("") as IReadOnlyDictionary<string, object?> ?? ImmutableDictionary<string, object?>.Empty;
    }

    /// <summary>The value of <paramref name="name"/> with the names below it, such as <c>tags</c> and <c>tags[0]</c>.</summary>
    internal static object? Named(IEnumerable<KeyValuePair<string, StringValues>> values, string name) =>
        From(values.Where(value => IsBelow(value.Key, name) || value.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(value => KeyValuePair.Create("value" + value.Key[name.Length..], value.Value))).GetValueOrDefault("value");

    internal static bool IsBelow(string name, string parent) =>
        name.Length > parent.Length && name.StartsWith(parent, StringComparison.OrdinalIgnoreCase) && name[parent.Length] is '.' or '[';

    /// <summary>The rest of a name below <paramref name="parent"/>, such as <c>count</c> for <c>line.count</c>.</summary>
    internal static string Below(string name, string parent) =>
        parent.Length == 0 ? name : name[(parent.Length + (name[parent.Length] == '.' ? 1 : 0))..];

    /// <summary>The value of one name. An empty text is no value, as MVC reads it.</summary>
    internal static object? Value(StringValues texts) =>
        texts.All(string.IsNullOrEmpty) ? null : new TextValues([.. texts.Select(text => string.IsNullOrEmpty(text) ? null : text)]);

    /// <summary>The parts of <c>Items[0].Sku</c> or <c>Tags["region"]</c>, the names that <c>ParseError.Path</c> gives.
    /// Text in another form is one part.</summary>
    internal static IReadOnlyList<string> Parts(string name)
    {
        var parts = new List<string>();
        for (var at = 0; at < name.Length;)
        {
            if (parts.Count == MaxDepth || Part(name, ref at) is not { } part) return [name];
            parts.Add(part);
        }
        return parts.Count == 0 ? [name] : parts;
    }

    private static string? Part(string name, ref int at)
    {
        if (name[at] == '[')
        {
            if (at + 1 < name.Length && name[at + 1] == '"') return Quoted(name, ref at);
            var close = name.IndexOf(']', at);
            if (close <= at + 1) return null;
            var key = name[(at + 1)..close];
            at = close + 1;
            return key;
        }
        var start = at > 0 && name[at] == '.' ? at + 1 : at;
        if (at > 0 && start == at) return null;
        var end = name.AsSpan(start).IndexOfAny('.', '[');
        at = end < 0 ? name.Length : start + end;
        return at == start ? null : name[start..at];
    }

    private static string? Quoted(string name, ref int at)
    {
        var key = new System.Text.StringBuilder();
        for (var i = at + 2; i < name.Length; i++)
        {
            if (name[i] == '"')
            {
                if (i + 1 >= name.Length || name[i + 1] != ']') return null;
                at = i + 2;
                return key.ToString();
            }
            if (name[i] == '\\' && ++i == name.Length) return null;
            key.Append(name[i]);
        }
        return null;
    }

    private sealed class Node
    {
        private Dictionary<string, Node>? _children;

        public StringValues Texts { get; set; }

        public Node Child(string part)
        {
            _children ??= new(StringComparer.OrdinalIgnoreCase);
            if (!_children.TryGetValue(part, out var child))
                _children[part] = child = new Node();
            return child;
        }

        public object? Read(string part)
        {
            var parts = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, child) in _children ?? [])
                parts[name] = child.Read(name);
            var fields = parts.Where(each => each.Value is not null).ToDictionary(StringComparer.OrdinalIgnoreCase);
            if (Value(Texts) is { } value)
                return fields.Count != 0 ? new TextAndParts()
                    // A generated union parser reads the name of its case as plain text.
                    : part.Equals(CaseName, StringComparison.OrdinalIgnoreCase) ? TrulicParseSupport.Unwrap(value) : value;
            return fields.Count == 0 ? null : Items(parts) is { } items ? new Indexed(items, fields) : fields;
        }

        /// <summary>The elements when the names are the numbers from 0. An empty element between others stays empty.</summary>
        private static object?[]? Items(Dictionary<string, object?> parts)
        {
            var items = new object?[parts.Count];
            for (var i = 0; i < items.Length; i++)
                if (!parts.TryGetValue(i.ToString(CultureInfo.InvariantCulture), out items[i])) return null;
            return items;
        }
    }

    /// <summary>A name with a text and with parts, such as <c>tags=a&amp;tags[0]=b</c>. No parser takes it.</summary>
    private sealed class TextAndParts
    {
        public override string ToString() => "a text and parts";
    }

    /// <summary>The numbers from 0 can be the places of a list or the keys of a map. The parser knows which.</summary>
    [SuppressMessage("Naming", "CA1710:Identifiers should have correct suffix", Justification = "It is a list and a map.")]
    private sealed class Indexed(object?[] items, Dictionary<string, object?> fields) : IReadOnlyList<object?>, IReadOnlyDictionary<string, object?>
    {
        public object? this[int index] => items[index];
        public object? this[string key] => fields[key];
        public IEnumerable<string> Keys => fields.Keys;
        public IEnumerable<object?> Values => fields.Values;
        int IReadOnlyCollection<object?>.Count => items.Length;
        int IReadOnlyCollection<KeyValuePair<string, object?>>.Count => fields.Count;
        public bool ContainsKey(string key) => fields.ContainsKey(key);
        public bool TryGetValue(string key, [MaybeNullWhen(false)] out object? value) => fields.TryGetValue(key, out value);
        IEnumerator<KeyValuePair<string, object?>> IEnumerable<KeyValuePair<string, object?>>.GetEnumerator() => fields.GetEnumerator();
        IEnumerator<object?> IEnumerable<object?>.GetEnumerator() => ((IEnumerable<object?>)items).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => items.GetEnumerator();
    }
}
