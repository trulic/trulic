using System.Collections;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal sealed class TypedScope : IReadOnlyDictionary<string, string>
{
    private readonly IReadOnlyDictionary<string, string> _names;

    public TypedScope(
        IReadOnlyDictionary<string, string> names,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType> boundTypes,
        ISet<string> binders)
    {
        _names = names;
        Types = types;
        BoundTypes = boundTypes;
        Binders = binders;
    }

    public IReadOnlyDictionary<string, string> Names => _names;

    public IReadOnlyDictionary<string, TypeRef> Types { get; }

    public IReadOnlyDictionary<string, BoundType> BoundTypes { get; }

    public ISet<string> Binders { get; }

    public string this[string key] => _names[key];

    public IEnumerable<string> Keys => _names.Keys;

    public IEnumerable<string> Values => _names.Values;

    public int Count => _names.Count;

    public bool ContainsKey(string key) => _names.ContainsKey(key);

    public bool TryGetValue(string key, out string value) => _names.TryGetValue(key, out value);

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _names.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
