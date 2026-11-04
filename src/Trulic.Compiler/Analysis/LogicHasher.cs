using System;
using System.Collections;
using System.Collections.Concurrent;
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
/// specification blocks stripped), folded across its transitive call-closure.
/// The hash is purely source-derived (ADR-0011); codegen injects no capability
/// defaults for it to fold. Two functions with the same
/// Logic Hash have identical executable logic.
/// <para>
/// This is the single hashing primitive: the source generator
/// stamps <c>VerifyEntry.LogicHash</c> with it, and the verification runtime
/// reuses it to key the forall-claim discharge cache and to seed the
/// sampler. Living in <c>Trulic.Compiler</c> (netstandard2.0, no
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
    /// function's transitive Logic Hash with a specific forall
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
    // carry no logic; specification blocks (verify, with or without forall, and
    // examples) and traceability (fulfills) are not part of a function's
    // executable logic and must not invalidate its cache when edited.
    // `MatchExpr.Handling` is derived from the callee, whose own hash the
    // transitive fold already carries. `VerifyAssertion.StartsFromState`
    // says how to read a row's second input, which the hash already reads
    // (#744); hashing it would move every specified hash, and with them
    // every accepted survivor in a mutation baseline.
    /// <summary>The name of the flag a function's visibility replaced
    /// (#1247), which its hash still spells.</summary>
    private const string LegacyIsPublicName = "IsPublic";

    private static readonly HashSet<string> SkippedPropertyNames = new(StringComparer.Ordinal)
    {
        "EqualityContract",
        "Handling",
        "StartsFromState",
        "VerifyBlocks",
        "ForallBlocks",
        "Examples",
        "Fulfills",
        // A transition's or an arrow's `because` (#744) is documentation, as
        // `Fulfills` is; a check's `Because` stays in the hash as it was.
        "StatedRationale",
        // The type case an arrow's target enters (#744 with #1241, D8) is
        // read off the target, which the hash already reads.
        "EnteredCase",
        // Whether a row wrote `is` for `==` (#744; local review N6) is
        // spelling; ComparisonOp holds the operator.
        "SpelledIs",
    };

    /// <summary>
    /// Content hash of an arbitrary AST node (locations / comments / spec
    /// blocks stripped). Used to hash an individual <c>verify … forall</c>
    /// block for its per-claim cache key.
    /// </summary>
    public static ulong NodeHash(AstNode node)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        return NodeHash(node, PropertiesOf);
    }

    /// <summary>
    /// The normal form <see cref="NodeHash(AstNode)"/> hashes: the node's
    /// structure, names, operators and literals, with locations and comments
    /// stripped. Two nodes have the same normal form exactly when they say
    /// the same thing in the same scope, so a caller that compares
    /// expressions written in one scope compares these strings rather than
    /// keeping a second comparer (#744).
    /// </summary>
    internal static string NormalForm(AstNode node)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        var sb = new StringBuilder(256);
        Normalize(node, sb, PropertiesOf);
        return sb.ToString();
    }

    /// <summary>
    /// <see cref="NormalForm(AstNode)"/> with a hook: for each node, before it
    /// is normalized, <paramref name="intercept"/> may return the text that
    /// stands for it instead. The hook gets the normalizer, so it can build
    /// that text from the node's children.
    /// </summary>
    internal static string NormalForm(AstNode node, Func<AstNode, Func<AstNode, string>, string?> intercept)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        if (intercept is null) throw new ArgumentNullException(nameof(intercept));
        string Form(AstNode child)
        {
            var sb = new StringBuilder(256);
            Normalize(child, sb, PropertiesOf, Intercepted);
            return sb.ToString();
        }
        bool Intercepted(AstNode child, StringBuilder sb)
        {
            if (intercept(child, Form) is not { } text) return false;
            sb.Append(text);
            return true;
        }
        return Form(node);
    }

    private static ulong NodeHash(AstNode node, Func<Type, PropertyInfo[]> propertiesOf)
    {
        var sb = new StringBuilder(256);
        Normalize(node, sb, propertiesOf);
        return XxHash64(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    /// <summary>
    /// Fold into <paramref name="seed"/> the transitive Logic Hash of every
    /// declaration in <paramref name="targetHashes"/> — other than
    /// <paramref name="self"/> — whose simple name is referenced by a name
    /// token inside <paramref name="block"/>, combined in Ordinal name order.
    /// <para>
    /// A declaration's transitive Logic Hash deliberately excludes its
    /// specification blocks (<c>verify</c> (with or without <c>forall</c>),
    /// see <see cref="SkippedPropertyNames"/>), so a helper referenced only
    /// from such a block is invisible to it. Editing that helper must still
    /// move the block's cache key / dirty-detection hash, or a stale result is
    /// replayed. Reference detection reuses the same <see cref="CollectNameTokens"/>
    /// surface as <see cref="ComputeTargetHashes"/>, so a block's dependency
    /// set is resolved identically to the transitive walk — over-approximating
    /// (a coincidental name match folds an extra declaration), never missing.
    /// </para>
    /// </summary>
    public static ulong FoldReferencedDependencies(
        ulong seed,
        AstNode block,
        string self,
        IReadOnlyDictionary<string, ulong>? targetHashes)
    {
        if (block is null) throw new ArgumentNullException(nameof(block));
        if (targetHashes is null) return seed;

        var tokens = new HashSet<string>(StringComparer.Ordinal);
        CollectNameTokens(block, tokens);
        return FoldTokens(seed, tokens, self, targetHashes);
    }

    private static ulong FoldTokens(
        ulong seed,
        HashSet<string> tokens,
        string self,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var matches = new List<KeyValuePair<string, ulong>>();
        foreach (var kv in targetHashes)
        {
            if (!string.Equals(kv.Key, self, StringComparison.Ordinal)
                && tokens.Contains(SimpleName(kv.Key)))
            {
                matches.Add(kv);
            }
        }
        matches.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.Ordinal));
        foreach (var dependency in matches)
        {
            seed = Combine(seed, dependency.Value);
        }
        return seed;
    }

    private static string SimpleName(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx >= 0 ? qualified.Substring(idx + 1) : qualified;
    }

    private static void Normalize(object? value, StringBuilder sb) => Normalize(value, sb, PropertiesOf);

    private static void Normalize(
        object? value, StringBuilder sb, Func<Type, PropertyInfo[]> propertiesOf,
        Func<AstNode, StringBuilder, bool>? intercepted = null)
    {
        switch (value)
        {
            case null:
                sb.Append("~;");
                break;
            case AstNode hooked when intercepted is not null && intercepted(hooked, sb):
                break;
            case AstNode node:
                sb.Append(node.GetType().Name).Append('{');
                // Visibility is no executable logic (#1247): `private` moves no
                // hash, and a function hashes as it did when it carried the
                // `IsPublic` flag (false only for a bare extern, ADR-0005), at
                // that flag's place in the ordinal property order.
                var legacyIsPublic = node is FunctionDecl function
                    ? function.Visibility != Visibility.Internal
                    : (bool?)null;
                foreach (var prop in propertiesOf(node.GetType()))
                {
                    if (legacyIsPublic is { } isPublic
                        && string.CompareOrdinal(prop.Name, LegacyIsPublicName) > 0)
                    {
                        sb.Append(LegacyIsPublicName).Append('=');
                        Normalize(isPublic, sb, propertiesOf, intercepted);
                        legacyIsPublic = null;
                    }
                    if (prop.Name == nameof(FunctionDecl.Visibility)
                        && prop.PropertyType == typeof(Visibility))
                        continue;
                    // A name with no type arguments written hashes as it did
                    // before the spelling existed (#1241, D2).
                    if (node is QualifiedIdentifierExpr { HeadTypeArguments.Count: 0 }
                        && prop.Name == nameof(QualifiedIdentifierExpr.HeadTypeArguments))
                        continue;
                    // The rewrite writes a bare `{ … }`'s type in, so it
                    // hashes as the construction that names it (#1241, D14).
                    if (node is ConstructExpr && prop.Name == nameof(ConstructExpr.Bare))
                        continue;
                    // A `rejects` clause of one channel hashes as it did
                    // before `|` existed (#751).
                    if (node is FunctionDecl { MoreRejects.Count: 0 }
                        && prop.Name == nameof(FunctionDecl.MoreRejects))
                        continue;
                    sb.Append(prop.Name).Append('=');
                    Normalize(prop.GetValue(node), sb, propertiesOf, intercepted);
                }
                if (legacyIsPublic is { } trailing)
                {
                    sb.Append(LegacyIsPublicName).Append('=');
                    Normalize(trailing, sb, propertiesOf, intercepted);
                }
                sb.Append('}');
                break;
            case string s:
                sb.Append('"').Append(s).Append("\";");
                break;
            case IEnumerable seq:
                sb.Append('[');
                foreach (var item in seq)
                    Normalize(item, sb, propertiesOf, intercepted);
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
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> PropertyCache = new();

    private static PropertyInfo[] PropertiesOf(Type type) =>
        PropertyCache.GetOrAdd(type, t => Readable(t)
            .Where(p => !SkippedPropertyNames.Contains(p.Name))
            .ToArray());

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> SpecifiedPropertyCache = new();

    // Every property PropertiesOf keeps, plus the specification blocks.
    private static PropertyInfo[] SpecifiedPropertiesOf(Type type) =>
        SpecifiedPropertyCache.GetOrAdd(type, t => Readable(t)
            .Where(p => !SkippedPropertyNames.Contains(p.Name) || SpecificationPropertyNames.Contains(p.Name))
            .ToArray());

    private static readonly HashSet<string> SpecificationPropertyNames = new(StringComparer.Ordinal)
    {
        "VerifyBlocks",
        "ForallBlocks",
        "Examples",
    };

    private static IEnumerable<PropertyInfo> Readable(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
            .Where(p => p.PropertyType != typeof(SourceLocation))
            .Where(p => p.PropertyType != typeof(DocComment))
            // An extern's justification is prose about the host body, which
            // the hash never sees: editing it re-proves and re-mutates nothing.
            .Where(p => !(p.DeclaringType == typeof(FunctionDecl) && p.Name == nameof(FunctionDecl.Because)))
            .OrderBy(p => p.Name, StringComparer.Ordinal);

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
    /// graph is walked with a visited set and always terminates.
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<string, ulong> ComputeTargetHashes(
        IReadOnlyList<ModuleDecl> modules)
    {
        // The null guard lives in BuildReferenceGraph, which every path here
        // goes through — duplicating it would be dead code, indistinguishable
        // from its own removal.
        var (ownHash, refs) = BuildReferenceGraph(modules);
        return TransitiveHashes(ownHash, refs);
    }

    /// <summary>
    /// <see cref="ComputeTargetHashes"/> with the specification blocks
    /// (<c>verify</c>, with or without <c>forall</c>, examples) of every
    /// declaration in the closure included, and the names they reference
    /// followed. The mutation outcome cache keys a row's subject by it, so an
    /// edit to a row, to an example a row reads, or to a helper only a row
    /// names moves the key.
    /// </summary>
    public static IReadOnlyDictionary<string, ulong> ComputeSpecifiedHashes(
        IReadOnlyList<ModuleDecl> modules)
    {
        var (ownHash, refs) = BuildReferenceGraph(modules, SpecifiedPropertiesOf);
        return TransitiveHashes(ownHash, refs);
    }

    /// <summary>
    /// The <b>rows hash</b> of every declaration (#922): a hash over the
    /// specification blocks (<c>verify</c>, <c>proof</c>, <c>conjecture</c>,
    /// examples) that can judge a variant of it — its own, and those of every
    /// declaration whose logic reaches it, since a caller's row runs the
    /// callee. Each block also folds the Logic Hash of the names it references,
    /// so an edit to a helper only a row names moves it. The mutation baseline
    /// stores it beside the Logic Hash: a declaration whose logic is unchanged
    /// but whose judges changed must be mutated again, because a new row can
    /// kill a survivor the old rows let stand. Over-approximate in the same
    /// direction as the Logic Hash closure: it can move without need, never
    /// stay put when a judge changed.
    /// </summary>
    public static IReadOnlyDictionary<string, ulong> ComputeRowHashes(IReadOnlyList<ModuleDecl> modules)
    {
        var rewritten = RewriteForHashing(modules);
        var (ownHash, refs) = BuildRewrittenReferenceGraph(rewritten, PropertiesOf);
        var targetHashes = TransitiveHashes(ownHash, refs);

        var specification = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var module in rewritten)
        {
            foreach (var decl in module.Declarations)
            {
                var name = DeclName(decl);
                if (name is null) continue;
                var qualified = module.Name + "." + name;
                var blocks = new List<AstNode>();
                CollectSpecificationBlocks(decl, blocks);
                if (blocks.Count == 0) continue;
                var tokens = new HashSet<string>(StringComparer.Ordinal);
                var h = specification.TryGetValue(qualified, out var earlier) ? earlier : 0UL;
                foreach (var block in blocks)
                {
                    h = Combine(h, NodeHash(block));
                    CollectNameTokens(block, tokens);
                }
                specification[qualified] = FoldTokens(h, tokens, qualified, targetHashes);
            }
        }

        // Who can judge whom: a declaration's rows judge every declaration in
        // its logic closure.
        var judges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var judge in specification.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { judge };
            var pending = new Stack<string>();
            pending.Push(judge);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!refs.TryGetValue(current, out var edges)) continue;
                foreach (var next in edges)
                    if (seen.Add(next)) pending.Push(next);
            }
            foreach (var judged in seen)
            {
                if (!judges.TryGetValue(judged, out var list))
                {
                    list = new List<string>();
                    judges[judged] = list;
                }
                list.Add(judge);
            }
        }

        var result = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var target in ownHash.Keys)
        {
            var h = 0UL;
            if (judges.TryGetValue(target, out var list))
            {
                foreach (var judge in list)
                    h = Combine(Combine(h, XxHash64(Encoding.UTF8.GetBytes(judge))), specification[judge]);
            }
            result[target] = h;
        }
        return result;
    }

    // Every specification block under a declaration, at any depth (a
    // transition arrow carries its own), in source order.
    private static void CollectSpecificationBlocks(object? value, List<AstNode> blocks)
    {
        switch (value)
        {
            case AstNode node:
                foreach (var property in Readable(node.GetType()))
                {
                    var child = property.GetValue(node);
                    if (SpecificationPropertyNames.Contains(property.Name))
                    {
                        if (child is IEnumerable items)
                            foreach (var item in items)
                                if (item is AstNode block) blocks.Add(block);
                    }
                    else
                    {
                        CollectSpecificationBlocks(child, blocks);
                    }
                }
                break;
            case string:
                break;
            case IEnumerable items:
                foreach (var item in items) CollectSpecificationBlocks(item, blocks);
                break;
        }
    }

    internal static (IReadOnlyDictionary<string, ulong> Target, IReadOnlyDictionary<string, ulong> Specified)
        ComputeTargetAndSpecifiedHashes(IReadOnlyList<ModuleDecl> modules)
    {
        var rewritten = RewriteForHashing(modules);
        var (ownHash, refs) = BuildRewrittenReferenceGraph(rewritten, PropertiesOf);
        var (specifiedOwnHash, specifiedRefs) = BuildRewrittenReferenceGraph(rewritten, SpecifiedPropertiesOf);
        return (TransitiveHashes(ownHash, refs), TransitiveHashes(specifiedOwnHash, specifiedRefs));
    }

    /// <summary>
    /// The two halves of <see cref="ComputeTargetHashes"/>: each declaration's
    /// own (non-transitive) content hash, and the name-reference edges between
    /// declarations. Split out so the transitive fold
    /// (<see cref="TransitiveHashes"/>) can be exercised — and compared against a
    /// naive reference walk — over a real module set without re-deriving the
    /// graph in a consumer.
    /// </summary>
    internal static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        BuildReferenceGraph(IReadOnlyList<ModuleDecl> modules) => BuildReferenceGraph(modules, PropertiesOf);

    private static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        BuildReferenceGraph(IReadOnlyList<ModuleDecl> modules, Func<Type, PropertyInfo[]> propertiesOf)
        => BuildRewrittenReferenceGraph(RewriteForHashing(modules), propertiesOf);

    private static List<ModuleDecl> RewriteForHashing(IReadOnlyList<ModuleDecl> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));

        // Lower UFCS before walking, MODULE-LOCALLY: this is the one rewrite
        // caller that is not given the module set (#622). The hash is a cache key
        // for forall claims, the mutation ratchet and the emitted
        // manifest, so widening the rewrite moves every recorded key.
        //
        // One route is covered. An edit to a directly imported declaration the
        // consumer NAMES still invalidates it, because the transitive fold folds
        // that declaration's own hash in
        // (RewriteInputAgreementTests.ImportedUnionEdit_InvalidatesTheConsumersTargetHash).
        //
        // A route that was OPEN is closed (#744): a transition in a module the
        // consumer does not import no longer adds a member to the consumer's
        // error, because a block's refusal lives in its own channel. Measured by
        // RewriteInputAgreementTests.AnUnimportedTransition_LeavesTheWideLoweredTreeUnmoved.
        // Do not read the narrowing here as a completeness claim.
        var logicCalleeEmits = UfcsRewriter.BuildCalleeEmits(modules);
        return modules
            .Select(m => UfcsRewriter.RewriteModule(m, calleeEmits: logicCalleeEmits))
            .ToList();
    }

    private static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        BuildRewrittenReferenceGraph(IReadOnlyList<ModuleDecl> rewritten, Func<Type, PropertyInfo[]> propertiesOf)
    {
        // Own (non-transitive) content hash per top-level declaration, plus an
        // index from simple name to the qualified declarations that bear it.
        var ownHash = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var collidingOwnHashes = new Dictionary<string, List<ulong>>(StringComparer.Ordinal);
        var bySimpleName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var decls = new List<(string Qualified, AstNode Node)>();

        foreach (var module in rewritten)
        {
            // Fold the module's import set into every declaration's own hash.
            // The reference closure is built from simple-name tokens, so it
            // can't see a change to *which* declaration a name resolves to —
            // flipping `import P` to `import E` (where both expose a `Call`)
            // leaves every body token unchanged and would otherwise hit a
            // stale cache entry (#392). Binding the imports into the hash makes
            // a resolution change invalidate the affected module's claims.
            var importFingerprint = ImportFingerprint(module);
            foreach (var decl in module.Declarations)
            {
                var name = DeclName(decl);
                if (name is null) continue;

                var qualified = module.Name + "." + name;
                var h = NodeHash(decl, propertiesOf);
                // ADR-0011: the Logic Hash is purely source-derived — it no
                // longer folds "active capability defaults", because codegen no
                // longer injects them (the host supplies capabilities).
                h = Combine(h, importFingerprint);

                if (!collidingOwnHashes.TryGetValue(qualified, out var ownHashes))
                {
                    ownHashes = new List<ulong>();
                    collidingOwnHashes[qualified] = ownHashes;
                }
                ownHashes.Add(h);
                if (!bySimpleName.TryGetValue(name, out var list))
                {
                    list = new List<string>();
                    bySimpleName[name] = list;
                }
                list.Add(qualified);
                decls.Add((qualified, decl));
            }
        }

        foreach (var pair in collidingOwnHashes)
        {
            var qualified = pair.Key;
            var hashes = pair.Value;
            hashes.Sort();
            var folded = hashes[0];
            for (var i = 1; i < hashes.Count; i++) folded = Combine(folded, hashes[i]);
            ownHash[qualified] = folded;
        }

        // Reference edges: a declaration depends on every other declaration
        // whose simple name appears as a token anywhere in its logic.
        var refs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (qualified, node) in decls)
        {
            var edges = new HashSet<string>(StringComparer.Ordinal);
            var tokens = new HashSet<string>(StringComparer.Ordinal);
            var hasQualifiedCollision = collidingOwnHashes[qualified].Count > 1;
            CollectNameTokens(node, tokens, propertiesOf);
            foreach (var token in tokens)
                if (bySimpleName.TryGetValue(token, out var targets))
                    foreach (var t in targets)
                        if (!string.Equals(t, qualified, StringComparison.Ordinal))
                            edges.Add(t);
            if (hasQualifiedCollision)
            {
                // A shared string key normally suppresses self-edges. Retain
                // one only when nested source mentions the shared name; omit
                // the declaration's own Name so a collision alone adds none.
                var nestedTokens = new HashSet<string>(StringComparer.Ordinal);
                CollectDeclarationReferenceTokens(node, nestedTokens, propertiesOf);
                if (nestedTokens.Contains(SimpleName(qualified))) edges.Add(qualified);
            }
            if (refs.TryGetValue(qualified, out var existing)) existing.UnionWith(edges);
            else refs[qualified] = edges;
        }

        return (ownHash, refs);
    }

    private static void CollectDeclarationReferenceTokens(
        AstNode declaration, HashSet<string> tokens, Func<Type, PropertyInfo[]> propertiesOf)
    {
        foreach (var property in propertiesOf(declaration.GetType()))
        {
            if (string.Equals(property.Name, "Name", StringComparison.Ordinal)) continue;
            CollectNameTokens(property.GetValue(declaration), tokens, propertiesOf);
        }
    }

    /// <summary>
    /// For every declaration, the fold of own-hashes over its transitive
    /// reference closure (including itself) in Ordinal name order — the value
    /// the old per-node walk produced, but shared across the graph instead of
    /// recomputed from scratch for each declaration.
    ///
    /// <para>Declarations are condensed into strongly-connected components (a
    /// reference cycle between types is one component); each component's
    /// reachable-declaration set is built once by OR-ing its successors' sets in
    /// reverse-topological order, and the fold is evaluated once per component
    /// and shared by its members. The closure is a bitset indexed by
    /// Ordinal-sorted declaration position, so enumerating its set bits
    /// low-to-high reproduces the old <c>OrderBy(Ordinal)</c> fold order
    /// exactly. The output is byte-identical to the per-node walk — it keys the
    /// #207 proof cache and #276's affected-target selection, so it must not
    /// drift — but the per-node BFS + sort (O(declarations²)) is gone.</para>
    /// </summary>
    internal static Dictionary<string, ulong> TransitiveHashes(
        Dictionary<string, ulong> ownHash,
        Dictionary<string, HashSet<string>> refs)
    {
        // Declarations indexed in Ordinal order; the index doubles as the fold
        // order, so a closure bitset enumerated low-to-high folds in name order.
        var ordered = ownHash.Keys.OrderBy(q => q, StringComparer.Ordinal).ToArray();
        var n = ordered.Length;
        var result = new Dictionary<string, ulong>(n, StringComparer.Ordinal);
        if (n == 0) return result;

        var indexOf = new Dictionary<string, int>(n, StringComparer.Ordinal);
        for (var i = 0; i < n; i++) indexOf[ordered[i]] = i;

        // Adjacency in index space. Every edge target is a declaration name (the
        // edges are built from the same name table), so all resolve.
        var adj = new int[n][];
        for (var i = 0; i < n; i++)
        {
            if (refs.TryGetValue(ordered[i], out var edges) && edges.Count > 0)
            {
                var list = new List<int>(edges.Count);
                foreach (var e in edges)
                    if (indexOf.TryGetValue(e, out var j)) list.Add(j);
                adj[i] = list.ToArray();
            }
            else
            {
                adj[i] = Array.Empty<int>();
            }
        }

        // Condense into SCCs. Component ids are assigned in reverse-topological
        // order: a component is finalized only after every component it points
        // to, so a successor always has a smaller id than its predecessor.
        var (comp, componentCount) = StronglyConnectedComponents(adj);

        var members = new List<int>[componentCount];
        for (var c = 0; c < componentCount; c++) members[c] = new List<int>();
        for (var v = 0; v < n; v++) members[comp[v]].Add(v);

        // Build each component's closure bitset and fold it. Ascending component
        // id is a valid reverse-topological order, so a successor's closure is
        // always ready when its predecessor is processed.
        var words = (n + 63) / 64;
        var reach = new ulong[componentCount][];
        // Each successor component is OR-ed in at most once per component, even
        // when several of c's vertices point into it. mergedInto[cw] == c marks
        // "already merged during this c" — a reused timestamp array, so no
        // per-component allocation.
        var mergedInto = new int[componentCount];
        for (var i = 0; i < componentCount; i++) mergedInto[i] = -1;
        for (var c = 0; c < componentCount; c++)
        {
            var bits = new ulong[words];
            foreach (var v in members[c])
                bits[v >> 6] |= 1UL << (v & 63);
            foreach (var v in members[c])
                foreach (var w in adj[v])
                {
                    var cw = comp[w];
                    if (cw == c || mergedInto[cw] == c) continue; // same component or already merged
                    mergedInto[cw] = c;
                    var succ = reach[cw];
                    for (var k = 0; k < words; k++) bits[k] |= succ[k];
                }
            reach[c] = bits;

            // Fold own-hashes over the closure, enumerating set bits ascending
            // (== Ordinal name order), matching the old OrderBy(Ordinal) fold.
            var acc = 0UL;
            for (var k = 0; k < words; k++)
            {
                var w = bits[k];
                while (w != 0)
                {
                    var idx = (k << 6) + TrailingZeroCount(w);
                    acc = Combine(acc, ownHash[ordered[idx]]);
                    w &= w - 1; // clear lowest set bit
                }
            }

            foreach (var v in members[c]) result[ordered[v]] = acc;
        }

        return result;
    }

    /// <summary>
    /// Iterative Tarjan SCC over an index-space adjacency list. Returns the
    /// component id per vertex and the component count. Iterative (explicit
    /// stack) so a deep reference chain cannot overflow the call stack.
    /// Component ids are assigned in reverse-topological order of the
    /// condensation (successors before predecessors).
    /// </summary>
    private static (int[] Comp, int Count) StronglyConnectedComponents(int[][] adj)
    {
        var n = adj.Length;
        var index = new int[n];        // 1-based discovery order; 0 = unvisited
        var low = new int[n];
        var onStack = new bool[n];
        var comp = new int[n];
        for (var i = 0; i < n; i++) comp[i] = -1;

        var sccStack = new Stack<int>();
        var callStack = new Stack<(int Node, int Edge)>();
        var nextIndex = 1;
        var componentCount = 0;

        for (var start = 0; start < n; start++)
        {
            if (index[start] != 0) continue;
            callStack.Push((start, 0));
            while (callStack.Count > 0)
            {
                var (v, ei) = callStack.Pop();
                if (ei == 0)
                {
                    index[v] = low[v] = nextIndex++;
                    sccStack.Push(v);
                    onStack[v] = true;
                }

                var edges = adj[v];
                var descended = false;
                for (var i = ei; i < edges.Length; i++)
                {
                    var w = edges[i];
                    if (index[w] == 0)
                    {
                        callStack.Push((v, i + 1)); // resume v after w returns
                        callStack.Push((w, 0));     // descend into w
                        descended = true;
                        break;
                    }
                    if (onStack[w] && index[w] < low[v])
                        low[v] = index[w];
                }
                if (descended) continue;

                if (low[v] == index[v])
                {
                    int w;
                    do
                    {
                        w = sccStack.Pop();
                        onStack[w] = false;
                        comp[w] = componentCount;
                    } while (w != v);
                    componentCount++;
                }

                // Propagate v's low-link to its parent (now on top of the stack).
                if (callStack.Count > 0)
                {
                    var parent = callStack.Peek().Node;
                    if (low[v] < low[parent]) low[parent] = low[v];
                }
            }
        }

        return (comp, componentCount);
    }

    /// <summary>
    /// Index of the lowest set bit of <paramref name="value"/> (which must be
    /// non-zero). A binary-search fallback for netstandard2.0, which has no
    /// <c>System.Numerics.BitOperations</c>.
    /// </summary>
    private static int TrailingZeroCount(ulong value)
    {
        var c = 0;
        if ((value & 0xFFFFFFFFUL) == 0) { c += 32; value >>= 32; }
        if ((value & 0xFFFFUL) == 0) { c += 16; value >>= 16; }
        if ((value & 0xFFUL) == 0) { c += 8; value >>= 8; }
        if ((value & 0xFUL) == 0) { c += 4; value >>= 4; }
        if ((value & 0x3UL) == 0) { c += 2; value >>= 2; }
        if ((value & 0x1UL) == 0) { c += 1; }
        return c;
    }


    /// <summary>
    /// Stable fingerprint of a module's import set — each import's resolved
    /// module path, its binding alias, and any selective type list. Sorted so
    /// the fingerprint is order-independent (reordering imports is not a logic
    /// change), but any change to what is imported (or how it is aliased)
    /// shifts the hash and invalidates that module's cached claims.
    /// </summary>
    private static ulong ImportFingerprint(ModuleDecl module)
    {
        var entries = module.Imports
            .Select(i =>
            {
                var alias = string.IsNullOrEmpty(i.Alias)
                    ? i.ModulePath.Split('.').Last()
                    : i.Alias!;
                var types = i.TypeList.Count == 0
                    ? ""
                    : "(" + string.Join(",", i.TypeList.OrderBy(t => t, StringComparer.Ordinal)) + ")";
                return $"{alias}=>{i.ModulePath}{types}";
            })
            .OrderBy(s => s, StringComparer.Ordinal);
        return XxHash64(Encoding.UTF8.GetBytes(string.Join(";", entries)));
    }

    /// <summary>The name a declaration is keyed by (<c>Module.Name</c>), or
    /// null for a node that is no declaration the hasher keys.</summary>
    internal static string? DeclName(AstNode decl) => decl switch
    {
        FunctionDecl f => f.Name,
        ShapeDecl s => s.Name,
        EntityDecl e => e.Name,
        UnionDecl u => u.Name,
        EnumDecl en => en.Name,
        ErrorDecl er => er.Name,
        TraitDecl t => t.Name,
        TypeAliasDecl a => a.Name,
        _ => null,
    };

    /// <summary>
    /// Every string token a node carries, reflectively — identifiers, member
    /// path segments, construction type names, literals. This is the walk the
    /// reference graph's edges are built from; exposed internal so a consumer
    /// resolving names against those edges (the mutation oracle's row-closure
    /// filter) collects tokens with identical, over-approximate semantics.
    /// </summary>
    internal static void CollectNameTokens(object? value, HashSet<string> tokens) =>
        CollectNameTokens(value, tokens, PropertiesOf);

    private static void CollectNameTokens(object? value, HashSet<string> tokens, Func<Type, PropertyInfo[]> propertiesOf)
    {
        switch (value)
        {
            case null:
                break;
            case string s:
                tokens.Add(s);
                break;
            case AstNode node:
                foreach (var prop in propertiesOf(node.GetType()))
                    CollectNameTokens(prop.GetValue(node), tokens, propertiesOf);
                break;
            case IEnumerable seq:
                foreach (var item in seq)
                    CollectNameTokens(item, tokens, propertiesOf);
                break;
            default:
                // Scalars (int / bool / enum) cannot name a declaration.
                break;
        }
    }

}
