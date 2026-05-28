using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Computes the <b>Logic Hash</b> of a function — a stable content hash over
/// its normalized AST (source locations, comments, doc-comments, and
/// specification blocks stripped), folded across its transitive call-closure
/// and the active capability defaults. Two functions with the same Logic Hash
/// have identical executable logic.
/// <para>
/// This is the single hashing primitive #207 promised: the source generator
/// stamps <c>VerifyEntry.LogicHash</c> with it, and the verification runtime
/// reuses it to key the proof / conjecture discharge cache and to seed the
/// conjecture sampler. Living in <c>Trulic.Compiler</c> (netstandard2.0, no
/// native dependency) keeps it usable from inside the source generator, whose
/// analyzer package cannot ship <c>System.IO.Hashing</c>.
/// </para>
/// </summary>
public static class LogicHasher
{
    // ---------------------------------------------------------------------
    // xxHash64 (seed 0) — hand-rolled so the primitive carries no package
    // dependency the source-generator analyzer package would have to bundle.
    // Matches the canonical algorithm bit-for-bit (cross-checked against
    // System.IO.Hashing.XxHash64 in Trulic.Verification.Tests).
    // ---------------------------------------------------------------------

    private const ulong Prime1 = 0x9E3779B185EBCA87UL;
    private const ulong Prime2 = 0xC2B2AE3D27D4EB4FUL;
    private const ulong Prime3 = 0x165667B19E3779F9UL;
    private const ulong Prime4 = 0x85EBCA77C2B2AE63UL;
    private const ulong Prime5 = 0x27D4EB2F165667C5UL;

    /// <summary>xxHash64 of <paramref name="data"/> with the default seed (0).</summary>
    public static ulong XxHash64(byte[] data)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        return XxHash64(data, 0UL);
    }

    /// <summary>xxHash64 of <paramref name="data"/> with an explicit seed.</summary>
    public static ulong XxHash64(byte[] data, ulong seed)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        int len = data.Length;
        int idx = 0;
        ulong h64;

        unchecked
        {
            if (len >= 32)
            {
                ulong v1 = seed + Prime1 + Prime2;
                ulong v2 = seed + Prime2;
                ulong v3 = seed;
                ulong v4 = seed - Prime1;

                int limit = len - 32;
                do
                {
                    v1 = Round(v1, Read64(data, idx)); idx += 8;
                    v2 = Round(v2, Read64(data, idx)); idx += 8;
                    v3 = Round(v3, Read64(data, idx)); idx += 8;
                    v4 = Round(v4, Read64(data, idx)); idx += 8;
                }
                while (idx <= limit);

                h64 = RotateLeft(v1, 1) + RotateLeft(v2, 7) + RotateLeft(v3, 12) + RotateLeft(v4, 18);
                h64 = MergeRound(h64, v1);
                h64 = MergeRound(h64, v2);
                h64 = MergeRound(h64, v3);
                h64 = MergeRound(h64, v4);
            }
            else
            {
                h64 = seed + Prime5;
            }

            h64 += (ulong)len;

            while (idx + 8 <= len)
            {
                ulong k1 = Round(0UL, Read64(data, idx));
                h64 ^= k1;
                h64 = RotateLeft(h64, 27) * Prime1 + Prime4;
                idx += 8;
            }

            if (idx + 4 <= len)
            {
                h64 ^= Read32(data, idx) * Prime1;
                h64 = RotateLeft(h64, 23) * Prime2 + Prime3;
                idx += 4;
            }

            while (idx < len)
            {
                h64 ^= data[idx] * Prime5;
                h64 = RotateLeft(h64, 11) * Prime1;
                idx++;
            }

            return Avalanche(h64);
        }
    }

    private static ulong Round(ulong acc, ulong input)
    {
        unchecked
        {
            acc += input * Prime2;
            acc = RotateLeft(acc, 31);
            acc *= Prime1;
            return acc;
        }
    }

    private static ulong MergeRound(ulong acc, ulong val)
    {
        unchecked
        {
            val = Round(0UL, val);
            acc ^= val;
            acc = acc * Prime1 + Prime4;
            return acc;
        }
    }

    private static ulong Avalanche(ulong h)
    {
        unchecked
        {
            h ^= h >> 33;
            h *= Prime2;
            h ^= h >> 29;
            h *= Prime3;
            h ^= h >> 32;
            return h;
        }
    }

    private static ulong RotateLeft(ulong value, int count) =>
        (value << count) | (value >> (64 - count));

    private static ulong Read64(byte[] data, int offset)
    {
        unchecked
        {
            return data[offset]
                | ((ulong)data[offset + 1] << 8)
                | ((ulong)data[offset + 2] << 16)
                | ((ulong)data[offset + 3] << 24)
                | ((ulong)data[offset + 4] << 32)
                | ((ulong)data[offset + 5] << 40)
                | ((ulong)data[offset + 6] << 48)
                | ((ulong)data[offset + 7] << 56);
        }
    }

    private static ulong Read32(byte[] data, int offset)
    {
        unchecked
        {
            return data[offset]
                | ((ulong)data[offset + 1] << 8)
                | ((ulong)data[offset + 2] << 16)
                | ((ulong)data[offset + 3] << 24);
        }
    }

    /// <summary>
    /// Mix two 64-bit hashes into one, order-sensitively. Used to combine a
    /// function's transitive Logic Hash with a specific proof / conjecture
    /// block's content hash to form that claim's cache key.
    /// </summary>
    public static ulong Combine(ulong a, ulong b)
    {
        unchecked
        {
            ulong h = MergeRound(a + Prime5 + 16, b);
            return Avalanche(h);
        }
    }

    // ---------------------------------------------------------------------
    // AST normalization — reflection-based so every node kind is covered
    // without an explicit per-node switch that could silently miss a type.
    // ---------------------------------------------------------------------

    // Properties skipped when normalizing logic: source spans and comments
    // carry no logic; specification blocks (verify / proof / conjecture /
    // examples) and traceability (fulfills) are not part of a function's
    // executable logic and must not invalidate its cache when edited.
    private static readonly HashSet<string> SkippedPropertyNames = new(StringComparer.Ordinal)
    {
        "EqualityContract",
        "VerifyBlocks",
        "ProofBlocks",
        "ConjectureBlocks",
        "Examples",
        "Fulfills",
    };

    /// <summary>
    /// Content hash of an arbitrary AST node (locations / comments / spec
    /// blocks stripped). Used to hash an individual <c>proof</c> /
    /// <c>conjecture</c> block for its per-claim cache key.
    /// </summary>
    public static ulong NodeHash(AstNode node)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        var sb = new StringBuilder(256);
        Normalize(node, sb);
        return XxHash64(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    private static void Normalize(object? value, StringBuilder sb)
    {
        switch (value)
        {
            case null:
                sb.Append("~;");
                break;
            case AstNode node:
                sb.Append(node.GetType().Name).Append('{');
                foreach (var prop in PropertiesOf(node.GetType()))
                {
                    sb.Append(prop.Name).Append('=');
                    Normalize(prop.GetValue(node), sb);
                }
                sb.Append('}');
                break;
            case string s:
                sb.Append('"').Append(s).Append("\";");
                break;
            case IEnumerable seq:
                sb.Append('[');
                foreach (var item in seq)
                    Normalize(item, sb);
                sb.Append("];");
                break;
            default:
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append(';');
                break;
        }
    }

    // Reflection metadata is stable per type; cache the filtered, ordered
    // property set so repeated normalization across a large module set does
    // not re-reflect and re-sort on every node.
    private static readonly Dictionary<Type, PropertyInfo[]> PropertyCache = new();

    private static PropertyInfo[] PropertiesOf(Type type)
    {
        lock (PropertyCache)
        {
            if (PropertyCache.TryGetValue(type, out var cached))
                return cached;

            var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0)
                .Where(p => !SkippedPropertyNames.Contains(p.Name))
                .Where(p => p.PropertyType != typeof(SourceLocation))
                .Where(p => p.PropertyType != typeof(DocComment))
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .ToArray();
            PropertyCache[type] = props;
            return props;
        }
    }

    // ---------------------------------------------------------------------
    // Transitive per-target hashing.
    // ---------------------------------------------------------------------

    /// <summary>
    /// Compute the Logic Hash of every named declaration across
    /// <paramref name="modules"/>, keyed by module-qualified name
    /// (<c>"Module.Function"</c>, <c>"Module.Shape"</c>, …).
    /// <para>
    /// Each hash is transitive over a <em>name-reference closure</em>: it
    /// folds the declaration's own normalized logic with the own logic of
    /// every other declaration — function <em>or type</em> — whose name
    /// appears as a token anywhere in it, transitively. This captures both
    /// call dependencies (a proof re-discharges when a callee changes) and
    /// type dependencies (a proof over <c>Order</c> re-discharges when
    /// <c>Order</c>'s checks change). The closure is over-approximated: a
    /// coincidental name match folds an extra declaration, which only
    /// over-invalidates — it never misses a real dependency, since Trulic
    /// references everything by name. Recursion is banned, so the reference
    /// graph is walked with a visited set and always terminates. The
    /// capability-defaults fingerprint is folded into every <c>contextual</c>
    /// function's own hash.
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<string, ulong> ComputeTargetHashes(
        IReadOnlyList<ModuleDecl> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));

        // Lower UFCS the same way ManifestEmitter / ProofConjectureDispatcher
        // do before walking, so the hash matches what those paths normalize.
        var rewritten = modules.Select(m => UfcsRewriter.RewriteModule(m)).ToList();

        var capabilityFingerprint = CapabilityDefaultsFingerprint();

        // Own (non-transitive) content hash per top-level declaration, plus an
        // index from simple name to the qualified declarations that bear it.
        var ownHash = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var bySimpleName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var decls = new List<(string Qualified, AstNode Node)>();

        foreach (var module in rewritten)
        {
            foreach (var decl in module.Declarations)
            {
                var name = DeclName(decl);
                if (name is null) continue;

                var qualified = module.Name + "." + name;
                var h = NodeHash(decl);
                if (decl is FunctionDecl { Capabilities.Count: > 0 })
                    h = Combine(h, capabilityFingerprint);

                ownHash[qualified] = h;
                if (!bySimpleName.TryGetValue(name, out var list))
                {
                    list = new List<string>();
                    bySimpleName[name] = list;
                }
                list.Add(qualified);
                decls.Add((qualified, decl));
            }
        }

        // Reference edges: a declaration depends on every other declaration
        // whose simple name appears as a token anywhere in its logic.
        var refs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (qualified, node) in decls)
        {
            var edges = new HashSet<string>(StringComparer.Ordinal);
            var tokens = new HashSet<string>(StringComparer.Ordinal);
            CollectNameTokens(node, tokens);
            foreach (var token in tokens)
                if (bySimpleName.TryGetValue(token, out var targets))
                    foreach (var t in targets)
                        if (!string.Equals(t, qualified, StringComparison.Ordinal))
                            edges.Add(t);
            refs[qualified] = edges;
        }

        var result = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var (qualified, _) in decls)
            result[qualified] = TransitiveHash(qualified, ownHash, refs);
        return result;
    }

    private static ulong TransitiveHash(
        string start,
        Dictionary<string, ulong> ownHash,
        Dictionary<string, HashSet<string>> refs)
    {
        // Collect the reachable closure (including the start node). The
        // reference graph may contain cycles between *types*, so a visited set
        // is required for termination.
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!reachable.Add(node)) continue;
            if (refs.TryGetValue(node, out var edges))
                foreach (var edge in edges)
                    stack.Push(edge);
        }

        // Fold the own-hashes in sorted order so the result is independent of
        // traversal order.
        ulong acc = 0UL;
        foreach (var node in reachable.OrderBy(n => n, StringComparer.Ordinal))
            if (ownHash.TryGetValue(node, out var h))
                acc = Combine(acc, h);
        return acc;
    }

    private static string? DeclName(AstNode decl) => decl switch
    {
        FunctionDecl f => f.Name,
        ShapeDecl s => s.Name,
        EntityDecl e => e.Name,
        UnionDecl u => u.Name,
        ErrorDecl er => er.Name,
        TraitDecl t => t.Name,
        TypeAliasDecl a => a.Name,
        ProjectionDecl p => p.Name,
        _ => null,
    };

    private static void CollectNameTokens(object? value, HashSet<string> tokens)
    {
        switch (value)
        {
            case null:
                break;
            case string s:
                tokens.Add(s);
                break;
            case AstNode node:
                foreach (var prop in PropertiesOf(node.GetType()))
                    CollectNameTokens(prop.GetValue(node), tokens);
                break;
            case IEnumerable seq:
                foreach (var item in seq)
                    CollectNameTokens(item, tokens);
                break;
            default:
                // Scalars (int / bool / enum) cannot name a declaration.
                break;
        }
    }

    /// <summary>
    /// Stable fingerprint of the active capability defaults. Folded into a
    /// <c>contextual</c> function's Logic Hash so changing a default
    /// invalidates cached results that observed it.
    /// </summary>
    public static ulong CapabilityDefaultsFingerprint()
    {
        var sb = new StringBuilder();
        sb.Append("Moment=").Append(CanonicalCapabilityDefaults.Moment.UtcTicks.ToString(CultureInfo.InvariantCulture));
        sb.Append(";Offset=").Append(CanonicalCapabilityDefaults.Moment.Offset.Ticks.ToString(CultureInfo.InvariantCulture));
        sb.Append(";CauseId=").Append(CanonicalCapabilityDefaults.CauseId.ToString("N", CultureInfo.InvariantCulture));
        sb.Append(";Seed=").Append(CanonicalCapabilityDefaults.Seed.ToString(CultureInfo.InvariantCulture));
        return XxHash64(Encoding.UTF8.GetBytes(sb.ToString()));
    }
}
