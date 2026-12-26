using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>The type one name in a scope has: the written type reference for it, or a type the binder resolved for it,
/// such as the type of an inferred <c>let</c>, a lambda parameter or a pattern binder.</summary>
internal abstract record ScopeType
{
    private ScopeType() { }

    internal sealed record Written(WrittenType Type) : ScopeType;

    internal sealed record Bound(BoundType Type) : ScopeType;

    public static ScopeType Of(WrittenType written) => new Written(written);

    public static ScopeType Of(TypeReferenceSyntax written) => new Written(WrittenType.Of(written));

    public static ScopeType Of(BoundType bound) => new Bound(bound);

    public static ScopeType Of(BoundTypeRef type) =>
        type.Type is { } bound ? new Bound(bound) : new Written(type.WrittenType);

    public static implicit operator ScopeType(WrittenType written) => new Written(written);

    public static implicit operator ScopeType(TypeReferenceSyntax written) => new Written(WrittenType.Of(written));

    public static implicit operator ScopeType(BoundType bound) => new Bound(bound);

    /// <summary>The type the name has, bound; null when its written type does not bind.</summary>
    public BoundType? Bind(ModuleAnalysis analysis) => this switch
    {
        Written written => analysis.BindType(written.Type),
        Bound bound => bound.Type,
        _ => null,
    };

    /// <summary>The alias checks on this type in <paramref name="analysis"/>.</summary>
    public IReadOnlyList<CheckClauseSyntax> AliasChecks(ModuleAnalysis analysis) => this switch
    {
        Written written => analysis.AliasChecksOf(written.Type),
        Bound bound => analysis.AliasChecksOf(bound.Type),
        _ => [],
    };

    /// <summary>The head of the type as it is spelled.</summary>
    public string Head => this switch
    {
        Written written => written.Type.Head,
        Bound bound => bound.Type.Name.Head,
        _ => throw new InvalidOperationException(),
    };

    /// <summary>Where the type was written, or where the binder placed it.</summary>
    public SourceLocation Location => this switch
    {
        Written written => written.Type.Location,
        Bound bound => bound.Type.Location,
        _ => throw new InvalidOperationException(),
    };

    /// <summary>The type's arguments: the written argument nodes, or the bound arguments.</summary>
    public IReadOnlyList<ScopeType> Arguments => this switch
    {
        Written written => [.. written.Type.Arguments.Select(Of)],
        Bound bound => [.. bound.Type.TypeArguments.Select(Of)],
        _ => throw new InvalidOperationException(),
    };

    /// <summary>The type as it is spelled.</summary>
    public string Format() => this switch
    {
        Written written => written.Type.Format(),
        Bound bound => bound.Type.Name.Format(),
        _ => throw new InvalidOperationException(),
    };

    /// <summary>Whether both stand for the same entry: the same written node or the same bound type.</summary>
    public static bool Same(ScopeType? left, ScopeType? right) => (left, right) switch
    {
        (null, null) => true,
        (Written l, Written r) => l.Type.Equals(r.Type),
        (Bound l, Bound r) => ReferenceEquals(l.Type, r.Type),
        _ => false,
    };

    /// <summary>The type <paramref name="name"/> has in a scope whose written types are <paramref name="written"/>
    /// and whose other types are <paramref name="bound"/>.</summary>
    public static ScopeType? In(
        string name, IReadOnlyDictionary<string, WrittenType> written, IReadOnlyDictionary<string, BoundType>? bound) =>
        written.TryGetValue(name, out var type) ? new Written(type)
        : bound is not null && bound.TryGetValue(name, out var resolved) ? new Bound(resolved)
        : null;
}

/// <summary>The types of the names in scope during a walk: <see cref="Written"/> holds each name whose type is a
/// written type, and <see cref="Bound"/> each other name, at the type the binder resolved for it. A name is in one
/// of them at most.</summary>
internal sealed class ScopeTypes
{
    public ScopeTypes()
    {
        Written = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
        Bound = new Dictionary<string, BoundType>(StringComparer.Ordinal);
    }

    public ScopeTypes(ScopeTypes other)
    {
        Written = new Dictionary<string, WrittenType>(other.Written.Count, StringComparer.Ordinal);
        foreach (var pair in other.Written) Written[pair.Key] = pair.Value;
        Bound = new Dictionary<string, BoundType>(other.Bound.Count, StringComparer.Ordinal);
        foreach (var pair in other.Bound) Bound[pair.Key] = pair.Value;
    }

    /// <summary>The written types of <paramref name="written"/>, with each name only <paramref name="bound"/> has at
    /// its bound type.</summary>
    public ScopeTypes(IReadOnlyDictionary<string, WrittenType>? written, IReadOnlyDictionary<string, BoundType>? bound = null)
        : this()
    {
        if (written is not null)
            foreach (var pair in written) Written[pair.Key] = pair.Value;
        if (bound is not null)
            foreach (var pair in bound)
                if (!Written.ContainsKey(pair.Key))
                    Bound[pair.Key] = pair.Value;
    }

    private ScopeTypes(Dictionary<string, WrittenType> written, Dictionary<string, BoundType> bound) =>
        (Written, Bound) = (written, bound);

    /// <summary>The types of a scope that the walk does not add to: the caller's own maps where a name is in one of them
    /// at most, and copies otherwise.</summary>
    public static ScopeTypes Over(IReadOnlyDictionary<string, WrittenType> written, IReadOnlyDictionary<string, BoundType>? bound) =>
        written is Dictionary<string, WrittenType> own && bound is Dictionary<string, BoundType> others
        && !own.Keys.Any(others.ContainsKey)
            ? new ScopeTypes(own, others)
            : new ScopeTypes(written, bound);

    public Dictionary<string, WrittenType> Written { get; }

    public Dictionary<string, BoundType> Bound { get; }

    public int Count => Written.Count + Bound.Count;

    public bool ContainsKey(string name) => Written.ContainsKey(name) || Bound.ContainsKey(name);

    public ScopeType? this[string name] =>
        Written.TryGetValue(name, out var written) ? ScopeType.Of(written)
        : Bound.TryGetValue(name, out var bound) ? ScopeType.Of(bound)
        : null;

    public void Set(string name, ScopeType? type)
    {
        switch (type)
        {
            case ScopeType.Written written:
                Written[name] = written.Type;
                Bound.Remove(name);
                break;
            case ScopeType.Bound bound:
                Bound[name] = bound.Type;
                Written.Remove(name);
                break;
            default:
                Remove(name);
                break;
        }
    }

    public void Remove(string name)
    {
        Written.Remove(name);
        Bound.Remove(name);
    }

    /// <summary>Each name in scope with its type bound: a written type that does not bind is left out.</summary>
    public Dictionary<string, BoundType> BindAll(ModuleAnalysis analysis)
    {
        var all = new Dictionary<string, BoundType>(Count, StringComparer.Ordinal);
        foreach (var pair in Written)
            if (analysis.BindType(pair.Value) is { } bound)
                all[pair.Key] = bound;
        foreach (var pair in Bound) all[pair.Key] = pair.Value;
        return all;
    }
}
