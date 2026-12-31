using System;
using System.Collections.Generic;

namespace Trulic.Runtime;

/// <summary>
/// One accumulated boundary-validation failure produced by a generated
/// <c>Parse</c> / <c>Input</c> parser. The shape is the binding contract
/// locked in <c>docs/spec/parse-result.schema.json</c>: a structural
/// <see cref="Path"/> into the parsed value, a stable <see cref="Code"/> from
/// the standard vocabulary (or a <c>Custom:</c>-prefixed user code), an
/// optional human-readable <see cref="Message"/>, and an optional structured
/// <see cref="Meta"/> payload.
/// <para>
/// <see cref="Code"/> is the stable handle a host pattern-matches on;
/// <see cref="Message"/> is non-contract English text that may change between
/// versions. Values of fields with a tag that declares <c>redacts</c> are never carried into
/// <see cref="Message"/> or <see cref="Meta"/> — the generated parsers redact
/// them per the governance rules.
/// </para>
/// </summary>
public sealed class ParseError : IEquatable<ParseError>
{
    /// <summary>
    /// Dot-and-indexer path locating the error relative to the root parsed
    /// value: <c>""</c> for the root, <c>customer.email</c> for a nested
    /// field, <c>items[2].price</c> for a list element, <c>metadata["region"]</c>
    /// for a map entry, <c>payment.Card.Number</c> for a union-variant payload.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Stable error code: a standard vocabulary entry (see
    /// <c>docs/parse-codes.md</c>) or a <c>Custom:</c>-prefixed user rejection
    /// kind.
    /// </summary>
    public string Code { get; }

    /// <summary>Optional human-readable detail. Non-contract; may change.</summary>
    public string? Message { get; }

    /// <summary>
    /// Optional structured payload (e.g. <c>expected</c> vs <c>actual</c>).
    /// Compared by content so two errors with equal entries are equal.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Meta { get; }

    private readonly int _hashCode;

    public ParseError(
        string Path,
        string Code,
        string? Message = null,
        IReadOnlyDictionary<string, string>? Meta = null)
    {
        // Guarded at the public boundary: Path/Code back content-based equality
        // and hashing, so a null here would NRE later rather than at construction.
        this.Path = Path ?? throw new ArgumentNullException(nameof(Path));
        this.Code = Code ?? throw new ArgumentNullException(nameof(Code));
        this.Message = Message;
        // Snapshot Meta into a read-only copy so a caller mutating the passed
        // dictionary can't desync the cached hash / Equals. Null stays null.
        this.Meta = Snapshot(Meta);
        // Now immutable, so compute the content hash once at construction.
        _hashCode = ComputeHashCode(this.Path, this.Code, this.Message, this.Meta);
    }

    private static System.Collections.ObjectModel.ReadOnlyDictionary<string, string>? Snapshot(
        IReadOnlyDictionary<string, string>? meta)
    {
        if (meta is null) return null;
        var copy = new Dictionary<string, string>(meta.Count);
        foreach (var kvp in meta) copy[kvp.Key] = kvp.Value;
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(copy);
    }

    public bool Equals(ParseError? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return Path == other.Path
            && Code == other.Code
            && Message == other.Message
            && MetaEquals(Meta, other.Meta);
    }

    public override bool Equals(object? obj) => Equals(obj as ParseError);

    public override int GetHashCode() => _hashCode;

    private static int ComputeHashCode(
        string path, string code, string? message, IReadOnlyDictionary<string, string>? meta)
    {
        var hash = 17;
        hash = (hash * 31) + path.GetHashCode();
        hash = (hash * 31) + code.GetHashCode();
        hash = (hash * 31) + (message?.GetHashCode() ?? 0);
        // Order-independent without sorting: each entry's hash binds its key to
        // its value, and the per-entry hashes are combined commutatively (sum),
        // so the result is insensitive to enumeration order with no allocation.
        if (meta is not null)
        {
            var metaHash = 0;
            foreach (var kvp in meta)
                metaHash = unchecked(metaHash + ((kvp.Key.GetHashCode() * 397) ^ (kvp.Value?.GetHashCode() ?? 0)));
            hash = (hash * 31) + metaHash;
        }
        return hash;
    }

    private static bool MetaEquals(
        IReadOnlyDictionary<string, string>? a,
        IReadOnlyDictionary<string, string>? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a.Count != b.Count) return false;
        foreach (var kvp in a)
            if (!b.TryGetValue(kvp.Key, out var v) || v != kvp.Value)
                return false;
        return true;
    }

    public override string ToString() =>
        Message is null ? $"{Code} at \"{Path}\"" : $"{Code} at \"{Path}\": {Message}";
}
