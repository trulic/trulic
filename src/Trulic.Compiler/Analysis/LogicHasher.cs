using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

public static partial class LogicHasher
{

    private const ulong Prime1 = 0x9E3779B185EBCA87UL;
    private const ulong Prime2 = 0xC2B2AE3D27D4EB4FUL;
    private const ulong Prime3 = 0x165667B19E3779F9UL;
    private const ulong Prime4 = 0x85EBCA77C2B2AE63UL;
    private const ulong Prime5 = 0x27D4EB2F165667C5UL;

    public static ulong XxHash64(byte[] data)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        return XxHash64(data, 0UL);
    }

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

    public static ulong Combine(ulong a, ulong b)
    {
        unchecked
        {
            ulong h = MergeRound(a + Prime5 + 16, b);
            return Avalanche(h);
        }
    }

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
        "StatedRationale",
        "EnteredCase",
        "SpelledIs",
        nameof(Block.IsElseIf),
    };

    public static ulong NodeHash(AstNode node)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        return NodeHash(node, PropertiesOf);
    }

    internal static string NormalForm(AstNode node)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        var sb = new StringBuilder(256);
        Normalize(node, sb, PropertiesOf);
        return sb.ToString();
    }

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

    private static ulong NodeHash(AstNode node, Func<Type, PropAccessor[]> propertiesOf)
    {
        var sb = new StringBuilder(256);
        Normalize(node, sb, propertiesOf);
        return XxHash64(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    public static ulong FoldReferencedDependencies(
        ulong seed,
        AstNode block,
        string self,
        IReadOnlyDictionary<string, ulong>? targetHashes)
    {
        if (block is null) throw new ArgumentNullException(nameof(block));
        if (targetHashes is null) return seed;

        if (targetHashes is SourceHashes source)
            return FoldBoundReferences(seed, block, self, source);

        throw new ArgumentException("Dependency folding requires source-bound hashes from ComputeTargetHashes.", nameof(targetHashes));
    }

    private static void Normalize(object? value, StringBuilder sb) => Normalize(value, sb, PropertiesOf);

    private static void Normalize(
        object? value, StringBuilder sb, Func<Type, PropAccessor[]> propertiesOf,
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
                var legacyIsPublic = node is FunctionDecl function
                    ? function.Visibility != Visibility.Internal
                    : (bool?)null;
                foreach (var prop in propertiesOf(node.GetType()))
                {
                    if (legacyIsPublic is { } isPublic && prop.AfterLegacyIsPublic)
                    {
                        sb.Append(LegacyIsPublicName).Append('=');
                        Normalize(isPublic, sb, propertiesOf, intercepted);
                        legacyIsPublic = null;
                    }
                    if (prop.IsVisibility)
                        continue;
                    if (prop.IsHeadTypeArguments && node is QualifiedIdentifierExpr { HeadTypeArguments.Count: 0 })
                        continue;
                    if (prop.IsBare && node is ConstructExpr)
                        continue;
                    if (prop.IsMoreRejects && node is FunctionDecl { MoreRejects.Count: 0 })
                        continue;
                    sb.Append(prop.Name).Append('=');
                    Normalize(prop.Get(node), sb, propertiesOf, intercepted);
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

    private sealed class PropAccessor
    {
        internal readonly string Name;
        internal readonly bool IsVisibility;
        internal readonly bool IsHeadTypeArguments;
        internal readonly bool IsBare;
        internal readonly bool IsMoreRejects;
        internal readonly bool IsSpecification;
        internal readonly bool AfterLegacyIsPublic;
        internal readonly Func<object, object?> Get;

        internal PropAccessor(PropertyInfo property)
        {
            Name = property.Name;
            IsVisibility = Name == nameof(FunctionDecl.Visibility) && property.PropertyType == typeof(Visibility);
            IsHeadTypeArguments = Name == nameof(QualifiedIdentifierExpr.HeadTypeArguments);
            IsBare = Name == nameof(ConstructExpr.Bare);
            IsMoreRejects = Name == nameof(FunctionDecl.MoreRejects);
            IsSpecification = SpecificationPropertyNames.Contains(Name);
            AfterLegacyIsPublic = string.CompareOrdinal(Name, LegacyIsPublicName) > 0;
            Get = CompileGetter(property);
        }

        private static Func<object, object?> CompileGetter(PropertyInfo property)
        {
            var instance = Expression.Parameter(typeof(object), "instance");
            var cast = Expression.Convert(instance, property.DeclaringType!);
            var access = Expression.Property(cast, property);
            var box = Expression.Convert(access, typeof(object));
            return Expression.Lambda<Func<object, object?>>(box, instance).Compile();
        }
    }

    private static readonly ConcurrentDictionary<Type, PropAccessor[]> ReadablePropertyCache = new();
    private static readonly ConcurrentDictionary<Type, PropAccessor[]> PropertyCache = new();
    private static readonly ConcurrentDictionary<Type, PropAccessor[]> SpecifiedPropertyCache = new();

    private static PropAccessor[] ReadablePropertiesOf(Type type) =>
        ReadablePropertyCache.GetOrAdd(type, t => Readable(t).Select(p => new PropAccessor(p)).ToArray());

    private static PropAccessor[] PropertiesOf(Type type) =>
        PropertyCache.GetOrAdd(type, t => ReadablePropertiesOf(t)
            .Where(p => !SkippedPropertyNames.Contains(p.Name))
            .ToArray());

    // Every property PropertiesOf keeps, plus the specification blocks.
    private static PropAccessor[] SpecifiedPropertiesOf(Type type) =>
        SpecifiedPropertyCache.GetOrAdd(type, t => ReadablePropertiesOf(t)
            .Where(p => !SkippedPropertyNames.Contains(p.Name) || p.IsSpecification)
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
            .Where(p => !(p.DeclaringType == typeof(FunctionDecl) && p.Name == nameof(FunctionDecl.Because)))
            .OrderBy(p => p.Name, StringComparer.Ordinal);

    private const int HashCachePerHead = 4;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModuleDecl, List<HashCacheEntry>> TargetHashCache = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModuleDecl, List<HashCacheEntry>> SpecifiedHashCache = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModuleDecl, List<HashCacheEntry>> RowHashCache = new();

    private sealed record HashCacheEntry(ModuleDecl[] Modules, IReadOnlyDictionary<string, ulong> Value);

    private static IReadOnlyDictionary<string, ulong> GetOrComputeCached(
        System.Runtime.CompilerServices.ConditionalWeakTable<ModuleDecl, List<HashCacheEntry>> cache,
        IReadOnlyList<ModuleDecl> modules,
        Func<IReadOnlyList<ModuleDecl>, IReadOnlyDictionary<string, ulong>> compute)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        if (modules.Count == 0) return compute(modules);
        var head = modules[0];
        if (cache.TryGetValue(head, out var entries))
        {
            lock (entries)
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    if (SameModuleSequence(entries[i].Modules, modules))
                        return entries[i].Value;
                }
            }
        }

        var computed = compute(modules);
        var snapshot = modules.ToArray();
        var list = cache.GetValue(head, static _ => []);
        lock (list)
        {
            for (var i = 0; i < list.Count; i++)
                if (SameModuleSequence(list[i].Modules, snapshot))
                    return list[i].Value;
            list.Insert(0, new HashCacheEntry(snapshot, computed));
            if (list.Count > HashCachePerHead)
                list.RemoveRange(HashCachePerHead, list.Count - HashCachePerHead);
        }
        return computed;
    }

    private static bool SameModuleSequence(ModuleDecl[] a, IReadOnlyList<ModuleDecl> b)
    {
        if (a.Length != b.Count) return false;
        for (var i = 0; i < a.Length; i++)
            if (!ReferenceEquals(a[i], b[i]))
                return false;
        return true;
    }

    public static IReadOnlyDictionary<string, ulong> ComputeTargetHashes(
        IReadOnlyList<ModuleDecl> modules) =>
        GetOrComputeCached(TargetHashCache, modules, static ms =>
        {
            var rewritten = RewriteForHashing(ms);
            var (ownHash, refs) = BuildRewrittenReferenceGraph(rewritten, PropertiesOf);
            return new SourceHashes(TransitiveHashes(ownHash, refs), rewritten);
        });

    public static IReadOnlyDictionary<string, ulong> ComputeSpecifiedHashes(
        IReadOnlyList<ModuleDecl> modules) =>
        GetOrComputeCached(SpecifiedHashCache, modules, static ms =>
        {
            var rewritten = RewriteForHashing(ms);
            var (ownHash, refs) = BuildRewrittenReferenceGraph(rewritten, SpecifiedPropertiesOf);
            return new SourceHashes(TransitiveHashes(ownHash, refs), rewritten);
        });

    public static IReadOnlyDictionary<string, ulong> ComputeRowHashes(IReadOnlyList<ModuleDecl> modules) =>
        GetOrComputeCached(RowHashCache, modules, ComputeRowHashesCore);

    private static IReadOnlyDictionary<string, ulong> ComputeRowHashesCore(IReadOnlyList<ModuleDecl> modules)
    {
        var rewritten = RewriteForHashing(modules);
        var (ownHash, refs) = BuildRewrittenReferenceGraph(rewritten, PropertiesOf);
        var targetHashes = TransitiveHashes(ownHash, refs);

        var specification = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var module in rewritten)
        {
            var analysis = ModuleAnalysis.Build(module, rewritten);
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
                    CollectBoundReferences(block, analysis, tokens, SpecifiedPropertiesOf);
                }
                specification[qualified] = FoldQualified(h, tokens, qualified, targetHashes);
            }
        }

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

    private static void CollectSpecificationBlocks(object? value, List<AstNode> blocks)
    {
        switch (value)
        {
            case AstNode node:
                foreach (var property in ReadablePropertiesOf(node.GetType()))
                {
                    var child = property.Get(node);
                    if (property.IsSpecification)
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
        var perModule = new DeclContribution[rewritten.Count][];
        for (var i = 0; i < rewritten.Count; i++)
            perModule[i] = ComputeModuleContributions(rewritten[i], rewritten, includeLogic: true, includeSpecified: true);
        var (ownHash, refs) = AssembleReferenceGraph(perModule, specified: false);
        var (specifiedOwnHash, specifiedRefs) = AssembleReferenceGraph(perModule, specified: true);
        return (new SourceHashes(TransitiveHashes(ownHash, refs), rewritten),
            new SourceHashes(TransitiveHashes(specifiedOwnHash, specifiedRefs), rewritten));
    }

    internal static BaselineHashState CreateBaselineHashState(IReadOnlyList<ModuleDecl> modules) =>
        new(modules);

    internal sealed class BaselineHashState
    {
        private sealed class BaselineGraph
        {
            internal readonly string[] Ordered;
            internal readonly Dictionary<string, int> IndexOf;
            internal readonly ulong[] OwnHash;
            internal readonly int[][] Adj;
            internal readonly bool[] HasCollision;

            internal BaselineGraph(
                string[] ordered,
                Dictionary<string, int> indexOf,
                ulong[] ownHash,
                int[][] adj,
                bool[] hasCollision)
            {
                Ordered = ordered;
                IndexOf = indexOf;
                OwnHash = ownHash;
                Adj = adj;
                HasCollision = hasCollision;
            }
        }

        private sealed class CachedFunctionSpec
        {
            internal readonly string NormalizedForallBlocks;
            internal readonly string NormalizedVerifyBlocks;
            internal readonly string[] SpecOnlyTokens;

            internal CachedFunctionSpec(string normalizedForallBlocks, string normalizedVerifyBlocks, string[] specOnlyTokens)
            {
                NormalizedForallBlocks = normalizedForallBlocks;
                NormalizedVerifyBlocks = normalizedVerifyBlocks;
                SpecOnlyTokens = specOnlyTokens;
            }
        }

        private readonly ModuleDecl[] _baseline;
        private readonly bool _canIncremental;
        private readonly bool[]? _moduleReachesEmit;
        private readonly IReadOnlyDictionary<string, ModuleDecl>? _baselineLookup;
        private readonly IReadOnlyDictionary<(string Module, string Function), bool>? _baselineCalleeEmits;
        private readonly ModuleDecl[]? _baselineRewritten;
        private readonly DeclContribution[][]? _baselineContributions;
        private readonly ModuleAnalysis[]? _baselineAnalyses;
        private readonly TypeDeclSignature[]? _baselineTypeSignatures;
        private readonly ulong[]? _baselineImportFingerprints;
        private readonly HashSet<(string Module, string Name)>? _baselineInjectedErrors;
        private readonly int[][]? _reverseImporters;
        private readonly BaselineGraph? _logicGraph;
        private readonly BaselineGraph? _specifiedGraph;
        private readonly ConcurrentDictionary<int, SymbolTable>? _baselineTables;
        private readonly ConcurrentDictionary<(int ModuleIndex, int DeclIndex), CachedFunctionSpec>? _functionSpecs;

        internal BaselineHashState(IReadOnlyList<ModuleDecl> modules)
        {
            if (modules is null) throw new ArgumentNullException(nameof(modules));
            _baseline = modules.ToArray();

            var indexByName = new Dictionary<string, int>(_baseline.Length, StringComparer.Ordinal);
            var uniqueNames = true;
            for (var i = 0; i < _baseline.Length; i++)
            {
                if (indexByName.ContainsKey(_baseline[i].Name))
                {
                    uniqueNames = false;
                    break;
                }
                indexByName[_baseline[i].Name] = i;
            }

            if (!uniqueNames)
            {
                _canIncremental = false;
                return;
            }

            _canIncremental = true;
            _baselineLookup = ModuleVisibility.BuildModuleLookup(_baseline);
            _baselineCalleeEmits = ModuleVisibility.BuildCalleeEmits(_baseline);
            _moduleReachesEmit = new bool[_baseline.Length];
            var emitQueue = new Queue<int>();
            foreach (var kv in _baselineCalleeEmits)
            {
                if (kv.Value && indexByName.TryGetValue(kv.Key.Module, out var idx) && !_moduleReachesEmit[idx])
                {
                    _moduleReachesEmit[idx] = true;
                    emitQueue.Enqueue(idx);
                }
            }

            _baselineRewritten = new ModuleDecl[_baseline.Length];
            if (_baseline.Length >= 4)
            {
                System.Threading.Tasks.Parallel.For(0, _baseline.Length, i =>
                {
                    _baselineRewritten[i] = PreRewriteCache.GetOrAddDefaultRewrite(
                        _baseline[i], _baseline, _baselineLookup,
                        () => UfcsRewriter.RewriteModule(
                            _baseline[i], allModules: _baseline, moduleLookup: _baselineLookup, calleeEmits: _baselineCalleeEmits));
                });
            }
            else
            {
                for (var i = 0; i < _baseline.Length; i++)
                {
                    _baselineRewritten[i] = PreRewriteCache.GetOrAddDefaultRewrite(
                        _baseline[i], _baseline, _baselineLookup,
                        () => UfcsRewriter.RewriteModule(
                            _baseline[i], allModules: _baseline, moduleLookup: _baselineLookup, calleeEmits: _baselineCalleeEmits));
                }
            }

            _baselineContributions = new DeclContribution[_baseline.Length][];
            _baselineAnalyses = new ModuleAnalysis[_baseline.Length];
            _baselineTypeSignatures = new TypeDeclSignature[_baseline.Length];
            _baselineImportFingerprints = new ulong[_baseline.Length];
            if (_baseline.Length >= 4)
            {
                System.Threading.Tasks.Parallel.For(0, _baseline.Length, i =>
                {
                    _baselineContributions[i] = ComputeModuleContributions(
                        _baselineRewritten[i], _baselineRewritten, includeLogic: true, includeSpecified: true,
                        out _baselineAnalyses[i]);
                    _baselineTypeSignatures[i] = TypeDeclSignature.Of(_baseline[i]);
                    _baselineImportFingerprints[i] = ImportFingerprint(_baseline[i]);
                });
            }
            else
            {
                for (var i = 0; i < _baseline.Length; i++)
                {
                    _baselineContributions[i] = ComputeModuleContributions(
                        _baselineRewritten[i], _baselineRewritten, includeLogic: true, includeSpecified: true,
                        out _baselineAnalyses[i]);
                    _baselineTypeSignatures[i] = TypeDeclSignature.Of(_baseline[i]);
                    _baselineImportFingerprints[i] = ImportFingerprint(_baseline[i]);
                }
            }

            _baselineInjectedErrors = ExternContracts.InjectedErrors(_baseline);

            var importers = new List<int>[_baseline.Length];
            for (var i = 0; i < _baseline.Length; i++) importers[i] = new List<int>();
            for (var i = 0; i < _baseline.Length; i++)
            {
                foreach (var import in _baseline[i].Imports)
                {
                    if (indexByName.TryGetValue(import.ModulePath, out var targetIdx) && targetIdx != i)
                    {
                        if (!importers[targetIdx].Contains(i))
                            importers[targetIdx].Add(i);
                    }
                }
            }
            _reverseImporters = new int[_baseline.Length][];
            for (var i = 0; i < _baseline.Length; i++)
                _reverseImporters[i] = importers[i].ToArray();

            while (emitQueue.Count > 0)
            {
                var cur = emitQueue.Dequeue();
                foreach (var importer in _reverseImporters[cur])
                {
                    if (!_moduleReachesEmit[importer])
                    {
                        _moduleReachesEmit[importer] = true;
                        emitQueue.Enqueue(importer);
                    }
                }
            }

            _logicGraph = BuildBaselineGraph(_baselineContributions, specified: false);
            _specifiedGraph = BuildBaselineGraph(_baselineContributions, specified: true);
            _baselineTables = new ConcurrentDictionary<int, SymbolTable>();
            _functionSpecs = new ConcurrentDictionary<(int ModuleIndex, int DeclIndex), CachedFunctionSpec>();
        }

        private SymbolTable GetBaselineTable(int moduleIndex) =>
            _baselineTables!.GetOrAdd(moduleIndex, i => PreRewriteCache.BuildSymbolTable(_baseline[i], _baselineLookup));

        private CachedFunctionSpec GetFunctionSpec(int moduleIndex, int declIndex) =>
            _functionSpecs!.GetOrAdd((moduleIndex, declIndex), key =>
            {
                var fn = (FunctionDecl)_baselineRewritten![key.ModuleIndex].Declarations[key.DeclIndex];
                var forallSb = new StringBuilder(64);
                Normalize(fn.ForallBlocks, forallSb, SpecifiedPropertiesOf);
                var verifySb = new StringBuilder(128);
                Normalize(fn.VerifyBlocks, verifySb, SpecifiedPropertiesOf);
                var tokens = new HashSet<string>(StringComparer.Ordinal);
                var analysis = _baselineAnalyses![key.ModuleIndex];
                CollectBoundReferences(fn.ForallBlocks, analysis, tokens, SpecifiedPropertiesOf);
                CollectBoundReferences(fn.VerifyBlocks, analysis, tokens, SpecifiedPropertiesOf);
                return new CachedFunctionSpec(
                    forallSb.ToString(),
                    verifySb.ToString(),
                    tokens.Count == 0 ? Array.Empty<string>() : tokens.ToArray());
            });

        private static (ulong LogicHash, ulong SpecifiedHash) HashFunctionBoth(
            FunctionDecl fn, CachedFunctionSpec spec)
        {
            var logicSb = new StringBuilder(256);
            var specSb = new StringBuilder(256 + spec.NormalizedForallBlocks.Length + spec.NormalizedVerifyBlocks.Length);
            logicSb.Append(nameof(FunctionDecl)).Append('{');
            specSb.Append(nameof(FunctionDecl)).Append('{');
            bool? logicLegacy = fn.Visibility != Visibility.Internal;
            bool? specLegacy = logicLegacy;
            foreach (var prop in SpecifiedPropertiesOf(typeof(FunctionDecl)))
            {
                if (specLegacy is { } sPub && prop.AfterLegacyIsPublic)
                {
                    specSb.Append(LegacyIsPublicName).Append('=');
                    Normalize(sPub, specSb, SpecifiedPropertiesOf);
                    specLegacy = null;
                }
                if (!prop.IsSpecification && logicLegacy is { } lPub && prop.AfterLegacyIsPublic)
                {
                    logicSb.Append(LegacyIsPublicName).Append('=');
                    Normalize(lPub, logicSb, PropertiesOf);
                    logicLegacy = null;
                }
                if (prop.IsVisibility)
                    continue;
                if (prop.IsMoreRejects && fn.MoreRejects.Count == 0)
                    continue;
                if (prop.IsSpecification)
                {
                    specSb.Append(prop.Name).Append('=');
                    if (prop.Name == nameof(FunctionDecl.ForallBlocks))
                        specSb.Append(spec.NormalizedForallBlocks);
                    else if (prop.Name == nameof(FunctionDecl.VerifyBlocks))
                        specSb.Append(spec.NormalizedVerifyBlocks);
                    else
                        Normalize(prop.Get(fn), specSb, SpecifiedPropertiesOf);
                    continue;
                }
                var start = logicSb.Length;
                logicSb.Append(prop.Name).Append('=');
                Normalize(prop.Get(fn), logicSb, PropertiesOf);
                specSb.Append(logicSb.ToString(start, logicSb.Length - start));
            }
            if (logicLegacy is { } lTrailing)
            {
                logicSb.Append(LegacyIsPublicName).Append('=');
                Normalize(lTrailing, logicSb, PropertiesOf);
            }
            if (specLegacy is { } sTrailing)
            {
                specSb.Append(LegacyIsPublicName).Append('=');
                Normalize(sTrailing, specSb, SpecifiedPropertiesOf);
            }
            logicSb.Append('}');
            specSb.Append('}');
            return (
                XxHash64(Encoding.UTF8.GetBytes(logicSb.ToString())),
                XxHash64(Encoding.UTF8.GetBytes(specSb.ToString())));
        }

        private static BaselineGraph BuildBaselineGraph(DeclContribution[][] perModule, bool specified)
        {
            var (ownHashDict, refsDict) = AssembleReferenceGraph(perModule, specified);
            var counts = new Dictionary<string, int>(ownHashDict.Count, StringComparer.Ordinal);
            for (var m = 0; m < perModule.Length; m++)
            {
                var list = perModule[m];
                for (var i = 0; i < list.Length; i++)
                {
                    var q = list[i].Qualified;
                    counts[q] = counts.TryGetValue(q, out var c) ? c + 1 : 1;
                }
            }

            var ordered = ownHashDict.Keys.OrderBy(q => q, StringComparer.Ordinal).ToArray();
            var n = ordered.Length;
            var indexOf = new Dictionary<string, int>(n, StringComparer.Ordinal);
            var ownHash = new ulong[n];
            var hasCollision = new bool[n];
            for (var i = 0; i < n; i++)
            {
                var q = ordered[i];
                indexOf[q] = i;
                ownHash[i] = ownHashDict[q];
                hasCollision[i] = counts.TryGetValue(q, out var c) && c > 1;
            }

            var adj = new int[n][];
            for (var i = 0; i < n; i++)
            {
                if (refsDict.TryGetValue(ordered[i], out var edges) && edges.Count > 0)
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

            return new BaselineGraph(ordered, indexOf, ownHash, adj, hasCollision);
        }

        internal bool TransitivelyReferences(string rootFqn, string targetFqn)
        {
            if (_logicGraph is null) return true;
            if (string.Equals(rootFqn, targetFqn, StringComparison.Ordinal)) return true;
            if (!_logicGraph.IndexOf.TryGetValue(targetFqn, out var targetIdx)) return true;

            var rootIdx = ResolveGraphNode(_logicGraph.IndexOf, rootFqn);
            if (rootIdx < 0) return true;
            if (rootIdx == targetIdx) return true;

            var visited = new bool[_logicGraph.Ordered.Length];
            var stack = new Stack<int>(16);
            visited[rootIdx] = true;
            stack.Push(rootIdx);
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                var edges = _logicGraph.Adj[cur];
                for (var i = 0; i < edges.Length; i++)
                {
                    var next = edges[i];
                    if (next == targetIdx) return true;
                    if (!visited[next])
                    {
                        visited[next] = true;
                        stack.Push(next);
                    }
                }
            }
            return false;
        }

        internal bool ModuleTransitivelyReferences(ModuleDecl module, string targetFqn)
        {
            if (_logicGraph is null) return true;
            if (!_logicGraph.IndexOf.TryGetValue(targetFqn, out var targetIdx)) return true;
            var prefix = module.Name + ".";
            for (var d = 0; d < module.Declarations.Count; d++)
            {
                var name = DeclName(module.Declarations[d]);
                if (name is null) continue;
                var fqn = prefix + name;
                if (string.Equals(fqn, targetFqn, StringComparison.Ordinal)) return true;
                if (!_logicGraph.IndexOf.TryGetValue(fqn, out var rootIdx)) return true;
                if (Reaches(_logicGraph, rootIdx, targetIdx)) return true;
            }
            return false;
        }

        private static bool Reaches(BaselineGraph graph, int startIdx, int targetIdx)
        {
            if (startIdx == targetIdx) return true;
            var visited = new bool[graph.Ordered.Length];
            var stack = new Stack<int>(16);
            visited[startIdx] = true;
            stack.Push(startIdx);
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                var edges = graph.Adj[cur];
                for (var i = 0; i < edges.Length; i++)
                {
                    var next = edges[i];
                    if (next == targetIdx) return true;
                    if (!visited[next])
                    {
                        visited[next] = true;
                        stack.Push(next);
                    }
                }
            }
            return false;
        }

        private static int ResolveGraphNode(Dictionary<string, int> indexOf, string fqn)
        {
            if (indexOf.TryGetValue(fqn, out var idx)) return idx;
            var declTarget = CheckOwners.DeclarationTarget(fqn);
            if (indexOf.TryGetValue(declTarget, out idx)) return idx;
            var dot = declTarget.LastIndexOf('.');
            if (dot > 0 && indexOf.TryGetValue(declTarget.Substring(0, dot), out idx)) return idx;
            return -1;
        }

        internal bool TryComputeSubsetForSubstituted(
            int moduleIndex,
            ModuleDecl replacement,
            string targetFqn,
            IReadOnlyList<string> selectedSubjects,
            out ulong targetHash,
            out ulong[] subjectHashes,
            PreRewriteResolutions? precomputedPre = null,
            FunctionDecl? precomputedRewrittenFn = null,
            ModuleAnalysis? precomputedAnalysis = null)
        {
            targetHash = 0UL;
            subjectHashes = Array.Empty<ulong>();
            if (!_canIncremental
                || _logicGraph is null
                || _specifiedGraph is null
                || replacement is null
                || (uint)moduleIndex >= (uint)_baseline.Length
                || _moduleReachesEmit![moduleIndex])
                return false;

            var baseMod = _baseline[moduleIndex];
            if (baseMod.IsExtern
                || replacement.IsExtern
                || !string.Equals(baseMod.Name, replacement.Name, StringComparison.Ordinal)
                || baseMod.Imports.Count != replacement.Imports.Count
                || baseMod.Declarations.Count != replacement.Declarations.Count)
                return false;

            for (var i = 0; i < baseMod.Imports.Count; i++)
                if (!Equals(baseMod.Imports[i], replacement.Imports[i])) return false;

            var changedDeclIdx = -1;
            for (var d = 0; d < baseMod.Declarations.Count; d++)
            {
                if (ReferenceEquals(baseMod.Declarations[d], replacement.Declarations[d]))
                    continue;
                if (changedDeclIdx >= 0) return false;
                changedDeclIdx = d;
            }
            if (changedDeclIdx < 0) return false;

            AstNode changedDecl;
            string changedDeclName;
            FunctionDecl? varFn = null;
            bool paramsPermuted = false;
            bool reuseBaselineFunctionSpec = false;
            if (baseMod.Declarations[changedDeclIdx] is FunctionDecl baseFn
                && replacement.Declarations[changedDeclIdx] is FunctionDecl candidateFn)
            {
                if (!string.Equals(baseFn.Name, candidateFn.Name, StringComparison.Ordinal)
                    || baseFn.Kind != candidateFn.Kind
                    || baseFn.Visibility != candidateFn.Visibility
                    || !Equals(baseFn.ReturnType, candidateFn.ReturnType)
                    || !Equals(baseFn.Rejects, candidateFn.Rejects)
                    || !baseFn.MoreRejects.SequenceEqual(candidateFn.MoreRejects)
                    || !SemanticAnalyzer.ParamsAreSameTypePermutation(baseFn.Params, candidateFn.Params, out paramsPermuted)
                    || !baseFn.Capabilities.SequenceEqual(candidateFn.Capabilities, StringComparer.Ordinal)
                    || ContainsEmitStatementNode(candidateFn))
                    return false;
                reuseBaselineFunctionSpec = !paramsPermuted
                    && ReferenceEquals(baseFn.VerifyBlocks, candidateFn.VerifyBlocks)
                    && ReferenceEquals(baseFn.ForallBlocks, candidateFn.ForallBlocks)
                    && _baselineRewritten![moduleIndex].Declarations[changedDeclIdx] is FunctionDecl;
                varFn = reuseBaselineFunctionSpec
                    ? candidateFn with { VerifyBlocks = Array.Empty<VerifyBlock>(), ForallBlocks = Array.Empty<ForallBlock>() }
                    : candidateFn;
                changedDecl = varFn;
                changedDeclName = candidateFn.Name;
            }
            else if (baseMod.Declarations[changedDeclIdx] is TypeAliasDecl baseAlias
                && replacement.Declarations[changedDeclIdx] is TypeAliasDecl varAlias
                && string.Equals(baseAlias.Name, varAlias.Name, StringComparison.Ordinal)
                && baseAlias.Visibility == varAlias.Visibility
                && Equals(baseAlias.BaseType, varAlias.BaseType))
            {
                changedDecl = varAlias;
                changedDeclName = varAlias.Name;
            }
            else if (baseMod.Declarations[changedDeclIdx] is ShapeDecl baseShape
                && replacement.Declarations[changedDeclIdx] is ShapeDecl varShape
                && string.Equals(baseShape.Name, varShape.Name, StringComparison.Ordinal)
                && baseShape.Visibility == varShape.Visibility
                && baseShape.Fields.SequenceEqual(varShape.Fields)
                && baseShape.TypeParams.SequenceEqual(varShape.TypeParams, StringComparer.Ordinal)
                && baseShape.TraitImpls.SequenceEqual(varShape.TraitImpls)
                && baseShape.Examples.SequenceEqual(varShape.Examples))
            {
                changedDecl = varShape;
                changedDeclName = varShape.Name;
            }
            else if (baseMod.Declarations[changedDeclIdx] is EntityDecl baseEntity
                && replacement.Declarations[changedDeclIdx] is EntityDecl varEntity
                && string.Equals(baseEntity.Name, varEntity.Name, StringComparison.Ordinal)
                && baseEntity.Visibility == varEntity.Visibility
                && baseEntity.Fields.SequenceEqual(varEntity.Fields)
                && baseEntity.TypeParams.SequenceEqual(varEntity.TypeParams, StringComparer.Ordinal)
                && baseEntity.TraitImpls.SequenceEqual(varEntity.TraitImpls)
                && baseEntity.Examples.SequenceEqual(varEntity.Examples))
            {
                changedDecl = varEntity;
                changedDeclName = varEntity.Name;
            }
            else if (baseMod.Declarations[changedDeclIdx] is UnionDecl baseUnion
                && replacement.Declarations[changedDeclIdx] is UnionDecl varUnion
                && string.Equals(baseUnion.Name, varUnion.Name, StringComparison.Ordinal)
                && baseUnion.Visibility == varUnion.Visibility
                && baseUnion.Variants.SequenceEqual(varUnion.Variants)
                && baseUnion.TypeParams.SequenceEqual(varUnion.TypeParams, StringComparer.Ordinal)
                && baseUnion.TypeCases.SequenceEqual(varUnion.TypeCases))
            {
                changedDecl = varUnion;
                changedDeclName = varUnion.Name;
            }
            else
            {
                return false;
            }

            var changedFqn = replacement.Name + "." + changedDeclName;
            if (!_logicGraph.IndexOf.TryGetValue(changedFqn, out var changedLogicIdx)
                || _logicGraph.HasCollision[changedLogicIdx]
                || !_specifiedGraph.IndexOf.TryGetValue(changedFqn, out var changedSpecIdx)
                || _specifiedGraph.HasCollision[changedSpecIdx]
                || !_logicGraph.IndexOf.TryGetValue(targetFqn, out var targetIdx))
                return false;

            var subjectIndices = new int[selectedSubjects.Count];
            for (var i = 0; i < selectedSubjects.Count; i++)
            {
                if (!_specifiedGraph.IndexOf.TryGetValue(selectedSubjects[i], out subjectIndices[i]))
                    return false;
            }

            var importFingerprint = _baselineImportFingerprints![moduleIndex];

            // Fast path: when SemanticAnalyzer already rewrote and analyzed this single function on a
            // codegen-path-insensitive module, reuse its rewritten AST and analysis directly.
            if (reuseBaselineFunctionSpec && precomputedRewrittenFn is not null && precomputedAnalysis is not null)
            {
                var cachedSpec = GetFunctionSpec(moduleIndex, changedDeclIdx);
                var (rawLogicHash, rawSpecHash) = HashFunctionBoth(precomputedRewrittenFn, cachedSpec);
                var fastLogicHash = Combine(rawLogicHash, importFingerprint);
                var fastSpecHash = Combine(rawSpecHash, importFingerprint);

                var fastTokens = new HashSet<string>(StringComparer.Ordinal);
                CollectBoundReferences(precomputedRewrittenFn, precomputedAnalysis, fastTokens, PropertiesOf);
                var fastLogicAdj = MapTokensToAdj(fastTokens, changedFqn, _logicGraph.IndexOf);
                if (cachedSpec.SpecOnlyTokens.Length > 0)
                {
                    foreach (var specToken in cachedSpec.SpecOnlyTokens)
                        fastTokens.Add(specToken);
                }
                var fastSpecAdj = MapTokensToAdj(fastTokens, changedFqn, _specifiedGraph.IndexOf);

                targetHash = TransitiveHashOf(_logicGraph, targetIdx, changedLogicIdx, fastLogicHash, fastLogicAdj);
                subjectHashes = new ulong[subjectIndices.Length];
                for (var i = 0; i < subjectIndices.Length; i++)
                    subjectHashes[i] = TransitiveHashOf(_specifiedGraph, subjectIndices[i], changedSpecIdx, fastSpecHash, fastSpecAdj);
                return true;
            }

            // Build a skeleton module that keeps only the mutated declaration intact.
            var skelDecls = new AstNode[replacement.Declarations.Count];
            for (var d = 0; d < skelDecls.Length; d++)
            {
                skelDecls[d] = d == changedDeclIdx
                    ? changedDecl
                    : StripDeclarationForHashing(replacement.Declarations[d]);
            }
            var skelMod = replacement with { Declarations = skelDecls };

            var skelModules = (ModuleDecl[])_baseline.Clone();
            skelModules[moduleIndex] = skelMod;
            var skelLookup = new Dictionary<string, ModuleDecl>(_baselineLookup!.Count, StringComparer.Ordinal);
            foreach (var kv in _baselineLookup) skelLookup[kv.Key] = kv.Value;
            skelLookup[skelMod.Name] = skelMod;

            var baseAnalysis = _baselineAnalyses![moduleIndex];
            var skelBaseAnalysis = varFn is not null
                ? baseAnalysis.WithRewrittenSingleFunction(skelMod, skelModules, varFn, paramsPermuted)
                : null;
            PreRewriteResolutions pre;
            if (reuseBaselineFunctionSpec && precomputedPre is not null)
            {
                pre = precomputedPre;
            }
            else
            {
                var skelTable = varFn is not null
                    ? GetBaselineTable(moduleIndex).CloneWithReplacedModuleFunctions(skelMod)
                    : null;
                pre = PreRewriteCache.ComputeUncached(
                    skelMod, skelModules, skelLookup, _baselineCalleeEmits,
                    existingTable: skelTable,
                    baseModuleAnalysis: varFn is not null ? baseAnalysis : null,
                    replacedFunction: varFn,
                    paramsPermuted: paramsPermuted,
                    onlyDeclarationIndex: changedDeclIdx);
            }
            var rewrittenSkelMod = UfcsRewriter.RewriteModuleWithAnalysis(
                skelMod, allModules: skelModules, moduleLookup: skelLookup, calleeEmits: _baselineCalleeEmits,
                bareVariantValues: pre.BareVariants,
                bareConstructions: pre.BareConstructions,
                guardedPaths: pre.GuardedPaths,
                precomputedAnalysis: skelBaseAnalysis,
                onlyDeclarationIndex: changedDeclIdx);
            var rewrittenDecl = rewrittenSkelMod.Declarations[changedDeclIdx];

            var skelRewritten = (ModuleDecl[])_baselineRewritten!.Clone();
            skelRewritten[moduleIndex] = rewrittenSkelMod;
            var analysis = varFn is not null
                ? baseAnalysis.WithRewrittenSingleFunction(
                    rewrittenSkelMod, skelRewritten, rewrittenDecl as FunctionDecl, paramsPermuted)
                : ModuleAnalysis.Build(rewrittenSkelMod, skelRewritten);

            ulong logicHash;
            ulong specifiedHash;
            int[] logicAdj;
            int[] specifiedAdj;
            if (reuseBaselineFunctionSpec && rewrittenDecl is FunctionDecl rewrittenFn)
            {
                var cachedSpec = GetFunctionSpec(moduleIndex, changedDeclIdx);
                var (rawLogicHash, rawSpecHash) = HashFunctionBoth(rewrittenFn, cachedSpec);
                logicHash = Combine(rawLogicHash, importFingerprint);
                specifiedHash = Combine(rawSpecHash, importFingerprint);

                var logicTokens = new HashSet<string>(StringComparer.Ordinal);
                CollectBoundReferences(rewrittenFn, analysis, logicTokens, PropertiesOf);
                logicAdj = MapTokensToAdj(logicTokens, changedFqn, _logicGraph.IndexOf);

                if (cachedSpec.SpecOnlyTokens.Length == 0)
                {
                    specifiedAdj = MapTokensToAdj(logicTokens, changedFqn, _specifiedGraph.IndexOf);
                }
                else
                {
                    foreach (var specToken in cachedSpec.SpecOnlyTokens)
                        logicTokens.Add(specToken);
                    specifiedAdj = MapTokensToAdj(logicTokens, changedFqn, _specifiedGraph.IndexOf);
                }
            }
            else
            {
                logicHash = Combine(NodeHash(rewrittenDecl, PropertiesOf), importFingerprint);
                var logicTokens = new HashSet<string>(StringComparer.Ordinal);
                CollectBoundReferences(rewrittenDecl, analysis, logicTokens, PropertiesOf);
                logicAdj = MapTokensToAdj(logicTokens, changedFqn, _logicGraph.IndexOf);

                specifiedHash = Combine(NodeHash(rewrittenDecl, SpecifiedPropertiesOf), importFingerprint);
                var specifiedTokens = new HashSet<string>(StringComparer.Ordinal);
                CollectBoundReferences(rewrittenDecl, analysis, specifiedTokens, SpecifiedPropertiesOf);
                specifiedAdj = MapTokensToAdj(specifiedTokens, changedFqn, _specifiedGraph.IndexOf);
            }

            targetHash = TransitiveHashOf(_logicGraph, targetIdx, changedLogicIdx, logicHash, logicAdj);
            subjectHashes = new ulong[subjectIndices.Length];
            for (var i = 0; i < subjectIndices.Length; i++)
                subjectHashes[i] = TransitiveHashOf(_specifiedGraph, subjectIndices[i], changedSpecIdx, specifiedHash, specifiedAdj);
            return true;
        }

        private static int[] MapTokensToAdj(
            HashSet<string> tokens, string selfFqn, Dictionary<string, int> indexOf)
        {
            if (tokens.Count == 0) return Array.Empty<int>();
            var list = new List<int>(tokens.Count);
            foreach (var t in tokens)
            {
                if (!string.Equals(t, selfFqn, StringComparison.Ordinal) && indexOf.TryGetValue(t, out var idx))
                    list.Add(idx);
            }
            return list.Count == 0 ? Array.Empty<int>() : list.ToArray();
        }

        private static ulong TransitiveHashOf(
            BaselineGraph graph,
            int queryIdx,
            int changedIdx,
            ulong changedOwnHash,
            int[] changedAdj)
        {
            var n = graph.Ordered.Length;
            var visited = new bool[n];
            var reached = new List<int>(16);
            var stack = new Stack<int>(16);
            visited[queryIdx] = true;
            stack.Push(queryIdx);
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                reached.Add(cur);
                var edges = cur == changedIdx ? changedAdj : graph.Adj[cur];
                for (var i = 0; i < edges.Length; i++)
                {
                    var next = edges[i];
                    if (!visited[next])
                    {
                        visited[next] = true;
                        stack.Push(next);
                    }
                }
            }
            reached.Sort();
            var acc = 0UL;
            for (var i = 0; i < reached.Count; i++)
            {
                var idx = reached[i];
                acc = Combine(acc, idx == changedIdx ? changedOwnHash : graph.OwnHash[idx]);
            }
            return acc;
        }

        private static bool ContainsEmitStatementNode(AstNode node)
        {
            if (node is EmitStatement) return true;
            foreach (var child in AstWalk.Children(node))
                if (ContainsEmitStatementNode(child)) return true;
            return false;
        }

        private static AstNode StripDeclarationForHashing(AstNode decl) => decl switch
        {
            FunctionDecl fn => fn with
            {
                Body = null,
                Checks = Array.Empty<CheckClause>(),
                VerifyBlocks = Array.Empty<VerifyBlock>(),
                ForallBlocks = Array.Empty<ForallBlock>(),
            },
            TypeAliasDecl alias => alias with
            {
                VerifyBlocks = Array.Empty<VerifyBlock>(),
            },
            ShapeDecl shape => shape with
            {
                Transitions = shape.Transitions is null ? null : shape.Transitions with
                {
                    VerifyBlocks = Array.Empty<VerifyBlock>(),
                    ForallBlocks = Array.Empty<ForallBlock>(),
                },
            },
            EntityDecl entity => entity with
            {
                Transitions = entity.Transitions is null ? null : entity.Transitions with
                {
                    VerifyBlocks = Array.Empty<VerifyBlock>(),
                    ForallBlocks = Array.Empty<ForallBlock>(),
                },
            },
            UnionDecl union => union with
            {
                Transitions = union.Transitions is null ? null : union.Transitions with
                {
                    VerifyBlocks = Array.Empty<VerifyBlock>(),
                    ForallBlocks = Array.Empty<ForallBlock>(),
                },
            },
            _ => decl,
        };

        internal (IReadOnlyDictionary<string, ulong> Target, IReadOnlyDictionary<string, ulong> Specified)
            ComputeForSubstituted(int moduleIndex, ModuleDecl replacement)
        {
            if (replacement is null) throw new ArgumentNullException(nameof(replacement));
            if (moduleIndex < 0 || moduleIndex >= _baseline.Length)
                throw new ArgumentOutOfRangeException(nameof(moduleIndex));

            var substituted = (ModuleDecl[])_baseline.Clone();
            substituted[moduleIndex] = replacement;

            if (!_canIncremental
                || !string.Equals(replacement.Name, _baseline[moduleIndex].Name, StringComparison.Ordinal)
                || !_baselineTypeSignatures![moduleIndex].Matches(TypeDeclSignature.Of(replacement))
                || !ExternContracts.InjectedErrors(substituted).SetEquals(_baselineInjectedErrors!))
            {
                return ComputeTargetAndSpecifiedHashes(substituted);
            }

            // Collect the substituted module and every module that transitively imports it.
            var isAffected = new bool[_baseline.Length];
            var affected = new List<int>();
            isAffected[moduleIndex] = true;
            affected.Add(moduleIndex);
            for (var q = 0; q < affected.Count; q++)
            {
                foreach (var importer in _reverseImporters![affected[q]])
                {
                    if (!isAffected[importer])
                    {
                        isAffected[importer] = true;
                        affected.Add(importer);
                    }
                }
            }

            var substitutedLookup = new Dictionary<string, ModuleDecl>(_baseline.Length, StringComparer.Ordinal);
            foreach (var kv in _baselineLookup!) substitutedLookup[kv.Key] = kv.Value;
            substitutedLookup[replacement.Name] = replacement;

            var substitutedCalleeEmits = new Dictionary<(string Module, string Function), bool>(_baselineCalleeEmits!.Count);
            foreach (var kv in _baselineCalleeEmits) substitutedCalleeEmits[kv.Key] = kv.Value;
            foreach (var idx in affected)
            {
                var priorModule = _baseline[idx];
                foreach (var priorFunc in priorModule.Declarations.OfType<FunctionDecl>())
                    substitutedCalleeEmits.Remove((priorModule.Name, priorFunc.Name));
                var updatedModule = substituted[idx];
                var emitting = IntentInferrer.InferEmits(updatedModule, substituted, substitutedLookup);
                foreach (var declared in updatedModule.Declarations.OfType<FunctionDecl>())
                {
                    var key = (updatedModule.Name, declared.Name);
                    if (!substitutedCalleeEmits.ContainsKey(key))
                        substitutedCalleeEmits[key] = emitting.ContainsKey(declared.Name);
                }
            }

            var rewritten = (ModuleDecl[])_baselineRewritten!.Clone();
            foreach (var idx in affected)
            {
                rewritten[idx] = UfcsRewriter.RewriteModule(
                    substituted[idx], allModules: substituted, moduleLookup: substitutedLookup, calleeEmits: substitutedCalleeEmits);
            }

            var contributions = (DeclContribution[][])_baselineContributions!.Clone();
            foreach (var idx in affected)
            {
                contributions[idx] = ComputeModuleContributions(
                    rewritten[idx], rewritten, includeLogic: true, includeSpecified: true);
            }

            var (ownHash, refs) = AssembleReferenceGraph(contributions, specified: false);
            var (specifiedOwnHash, specifiedRefs) = AssembleReferenceGraph(contributions, specified: true);
            return (new SourceHashes(TransitiveHashes(ownHash, refs), rewritten),
                new SourceHashes(TransitiveHashes(specifiedOwnHash, specifiedRefs), rewritten));
        }
    }

    private readonly struct TypeDeclSignature
    {
        private readonly string[] _aggregates;
        private readonly string[] _nonAggregates;

        private TypeDeclSignature(string[] aggregates, string[] nonAggregates)
        {
            _aggregates = aggregates;
            _nonAggregates = nonAggregates;
        }

        internal static TypeDeclSignature Of(ModuleDecl module)
        {
            var aggregates = new HashSet<string>(StringComparer.Ordinal);
            var nonAggregates = new HashSet<string>(StringComparer.Ordinal);
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case ShapeDecl s: aggregates.Add(s.Name); break;
                    case EntityDecl e: aggregates.Add(e.Name); break;
                    case UnionDecl u: nonAggregates.Add(u.Name); break;
                    case EnumDecl en: nonAggregates.Add(en.Name); break;
                    case ErrorDecl er: nonAggregates.Add(er.Name); break;
                    case TraitDecl t: nonAggregates.Add(t.Name); break;
                    case TypeAliasDecl a: nonAggregates.Add(a.Name); break;
                }
            }
            var aggArr = aggregates.ToArray();
            var nonAggArr = nonAggregates.ToArray();
            Array.Sort(aggArr, StringComparer.Ordinal);
            Array.Sort(nonAggArr, StringComparer.Ordinal);
            return new TypeDeclSignature(aggArr, nonAggArr);
        }

        internal bool Matches(TypeDeclSignature other)
        {
            if (_aggregates.Length != other._aggregates.Length
                || _nonAggregates.Length != other._nonAggregates.Length)
                return false;
            for (var i = 0; i < _aggregates.Length; i++)
                if (!string.Equals(_aggregates[i], other._aggregates[i], StringComparison.Ordinal))
                    return false;
            for (var i = 0; i < _nonAggregates.Length; i++)
                if (!string.Equals(_nonAggregates[i], other._nonAggregates[i], StringComparison.Ordinal))
                    return false;
            return true;
        }
    }

    private readonly struct DeclContribution
    {
        internal readonly string Qualified;
        internal readonly ulong LogicHash;
        internal readonly string[]? LogicTokens;
        internal readonly ulong SpecifiedHash;
        internal readonly string[]? SpecifiedTokens;

        internal DeclContribution(
            string qualified,
            ulong logicHash,
            string[]? logicTokens,
            ulong specifiedHash,
            string[]? specifiedTokens)
        {
            Qualified = qualified;
            LogicHash = logicHash;
            LogicTokens = logicTokens;
            SpecifiedHash = specifiedHash;
            SpecifiedTokens = specifiedTokens;
        }
    }

    internal static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        BuildReferenceGraph(IReadOnlyList<ModuleDecl> modules) => BuildReferenceGraph(modules, PropertiesOf);

    private static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        BuildReferenceGraph(IReadOnlyList<ModuleDecl> modules, Func<Type, PropAccessor[]> propertiesOf)
        => BuildRewrittenReferenceGraph(RewriteForHashing(modules), propertiesOf);

    private static List<ModuleDecl> RewriteForHashing(IReadOnlyList<ModuleDecl> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));

        var logicCalleeEmits = ModuleVisibility.BuildCalleeEmits(modules);
        var moduleLookup = ModuleVisibility.BuildModuleLookup(modules);
        return modules
            .Select(m => PreRewriteCache.GetOrAddDefaultRewrite(
                m, modules, moduleLookup,
                () => UfcsRewriter.RewriteModule(m, allModules: modules, moduleLookup: moduleLookup, calleeEmits: logicCalleeEmits)))
            .ToList();
    }

    private static DeclContribution[] ComputeModuleContributions(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> rewritten,
        bool includeLogic,
        bool includeSpecified) =>
        ComputeModuleContributions(module, rewritten, includeLogic, includeSpecified, out _);

    private static DeclContribution[] ComputeModuleContributions(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> rewritten,
        bool includeLogic,
        bool includeSpecified,
        out ModuleAnalysis analysis)
    {
        analysis = ModuleAnalysis.Build(module, rewritten);
        // Imports are source inputs even when their present bindings agree.
        var importFingerprint = ImportFingerprint(module);
        var contributions = new List<DeclContribution>(module.Declarations.Count);
        foreach (var decl in module.Declarations)
        {
            var name = DeclName(decl);
            if (name is null) continue;

            var qualified = module.Name + "." + name;
            var logicHash = 0UL;
            string[]? logicTokens = null;
            if (includeLogic)
            {
                logicHash = Combine(NodeHash(decl, PropertiesOf), importFingerprint);
                var tokens = new HashSet<string>(StringComparer.Ordinal);
                CollectBoundReferences(decl, analysis, tokens, PropertiesOf);
                logicTokens = tokens.Count == 0 ? Array.Empty<string>() : tokens.ToArray();
            }

            var specifiedHash = 0UL;
            string[]? specifiedTokens = null;
            if (includeSpecified)
            {
                specifiedHash = Combine(NodeHash(decl, SpecifiedPropertiesOf), importFingerprint);
                var tokens = new HashSet<string>(StringComparer.Ordinal);
                CollectBoundReferences(decl, analysis, tokens, SpecifiedPropertiesOf);
                specifiedTokens = tokens.Count == 0 ? Array.Empty<string>() : tokens.ToArray();
            }

            contributions.Add(new DeclContribution(qualified, logicHash, logicTokens, specifiedHash, specifiedTokens));
        }

        return contributions.Count == 0 ? Array.Empty<DeclContribution>() : contributions.ToArray();
    }

    private static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        AssembleReferenceGraph(DeclContribution[][] perModule, bool specified)
    {
        var ownHash = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var collidingOwnHashes = new Dictionary<string, List<ulong>>(StringComparer.Ordinal);

        for (var m = 0; m < perModule.Length; m++)
        {
            var list = perModule[m];
            for (var i = 0; i < list.Length; i++)
            {
                var c = list[i];
                var h = specified ? c.SpecifiedHash : c.LogicHash;
                if (!collidingOwnHashes.TryGetValue(c.Qualified, out var ownHashes))
                {
                    ownHashes = new List<ulong>(1);
                    collidingOwnHashes[c.Qualified] = ownHashes;
                }
                ownHashes.Add(h);
            }
        }

        foreach (var pair in collidingOwnHashes)
        {
            var qualified = pair.Key;
            var hashes = pair.Value;
            if (hashes.Count > 1) hashes.Sort();
            var folded = hashes[0];
            for (var i = 1; i < hashes.Count; i++) folded = Combine(folded, hashes[i]);
            ownHash[qualified] = folded;
        }

        // Only identities the binder resolves may enter the dependency graph.
        var refs = new Dictionary<string, HashSet<string>>(ownHash.Count, StringComparer.Ordinal);
        for (var m = 0; m < perModule.Length; m++)
        {
            var list = perModule[m];
            for (var i = 0; i < list.Length; i++)
            {
                var c = list[i];
                var tokens = specified ? c.SpecifiedTokens! : c.LogicTokens!;
                var edges = new HashSet<string>(StringComparer.Ordinal);
                var hasQualifiedCollision = collidingOwnHashes[c.Qualified].Count > 1;
                var hasSelf = false;
                for (var t = 0; t < tokens.Length; t++)
                {
                    var target = tokens[t];
                    if (string.Equals(target, c.Qualified, StringComparison.Ordinal))
                    {
                        hasSelf = true;
                    }
                    else if (ownHash.ContainsKey(target))
                    {
                        edges.Add(target);
                    }
                }
                if (hasQualifiedCollision && hasSelf)
                {
                    edges.Add(c.Qualified);
                }
                if (refs.TryGetValue(c.Qualified, out var existing)) existing.UnionWith(edges);
                else refs[c.Qualified] = edges;
            }
        }

        return (ownHash, refs);
    }

    private static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        BuildRewrittenReferenceGraph(List<ModuleDecl> rewritten, Func<Type, PropAccessor[]> propertiesOf)
    {
        var isSpecified = propertiesOf == SpecifiedPropertiesOf;
        var perModule = new DeclContribution[rewritten.Count][];
        for (var i = 0; i < rewritten.Count; i++)
            perModule[i] = ComputeModuleContributions(rewritten[i], rewritten, includeLogic: !isSpecified, includeSpecified: isSpecified);
        return AssembleReferenceGraph(perModule, specified: isSpecified);
    }

    internal static Dictionary<string, ulong> TransitiveHashes(
        Dictionary<string, ulong> ownHash,
        Dictionary<string, HashSet<string>> refs)
    {
        var ordered = ownHash.Keys.OrderBy(q => q, StringComparer.Ordinal).ToArray();
        var n = ordered.Length;
        var result = new Dictionary<string, ulong>(n, StringComparer.Ordinal);
        if (n == 0) return result;

        var indexOf = new Dictionary<string, int>(n, StringComparer.Ordinal);
        for (var i = 0; i < n; i++) indexOf[ordered[i]] = i;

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

        var (comp, componentCount) = StronglyConnectedComponents(adj);

        var members = new List<int>[componentCount];
        for (var c = 0; c < componentCount; c++) members[c] = new List<int>();
        for (var v = 0; v < n; v++) members[comp[v]].Add(v);

        var words = (n + 63) / 64;
        var reach = new ulong[componentCount][];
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

}
