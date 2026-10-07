using System.Collections;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The name-keyed scope of a <see cref="BoundSite"/>, which also carries the
/// bound types of its names. A name the scope records without a declared type
/// name, such as a map's entry (<see cref="ExpressionTypes.ScopeName(BoundType)"/>),
/// is still typed here, so <see cref="ExpressionTypes.BaseTypeOf"/> types a
/// receiver the declared reading cannot type by its bound type (#1136).
/// A copy of the scope is a plain dictionary and carries no bound types.
/// </summary>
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

    /// <summary>The names and their declared type names, without the bound
    /// types. The bound reading takes this, so it never asks itself again.</summary>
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
