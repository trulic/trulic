using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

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

    /// <summary>The Logic Hash of the lossless CST <paramref name="node"/>, ignoring trivia, layout, doc comments,
    /// <c>because</c>, <c>rationale</c>, <c>fulfills</c>, and visibility.</summary>
    public static ulong SyntaxNodeHash(SyntaxNode node)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        return HashText(SyntaxNormalForm(node));
    }

    /// <summary>The canonical text <see cref="SyntaxNodeHash"/> hashes.</summary>
    internal static string SyntaxNormalForm(SyntaxNode node)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        var sb = new StringBuilder(256);
        WriteSyntaxNode(node, new LogicText(sb));
        return sb.ToString();
    }

    internal static string DecisionForm(SyntaxNode node, Func<SyntaxElement, bool> omit)
    {
        var sb = new StringBuilder(256);
        WriteSyntaxNode(node, new LogicText(sb), omit);
        return sb.ToString();
    }

    private static void WriteSyntaxNode(SyntaxNode node, LogicText output, Func<SyntaxElement, bool>? omit = null)
    {
        output.Open(node.Kind.ToString());
        var children = node.ChildrenArray;
        for (var i = 0; i < children.Length; i++)
        {
            if (omit?.Invoke(children[i]) == true) continue;
            switch (children[i])
            {
                case SyntaxNode child:
                    if (child.Kind is SyntaxKind.DocComment or SyntaxKind.Rationale
                        or SyntaxKind.BecauseClause or SyntaxKind.FulfillsClause
                        or SyntaxKind.DecisionGroup or SyntaxKind.DecisionDefinition)
                        continue;
                    WriteSyntaxNode(child, output, omit);
                    break;
                case SyntaxToken token:
                    if (token.Kind is TokenKind.Newline or TokenKind.Eof
                        or TokenKind.Public or TokenKind.Private or TokenKind.DocComment)
                        continue;
                    if (token.Kind == TokenKind.Comma && IsTrailingComma(children, i))
                        continue;
                    output.Number((long)token.Kind);
                    output.Text(token.Value);
                    break;
            }
        }
        output.Close();
    }

    private static bool IsTrailingComma(SyntaxElement[] children, int commaIndex)
    {
        for (var j = commaIndex + 1; j < children.Length; j++)
        {
            if (children[j] is SyntaxNode)
                return false;
            if (children[j] is SyntaxToken next)
            {
                if (next.Kind is TokenKind.Newline or TokenKind.DocComment)
                    continue;
                return next.Kind is TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace;
            }
        }
        return false;
    }

    private static ulong HashText(string text) => XxHash64(Encoding.UTF8.GetBytes(text));

    internal static ulong FoldReferencedDependencies(
        ulong seed,
        BoundNode block,
        string self,
        IReadOnlyDictionary<string, ulong>? targetHashes)
    {
        if (block is null) throw new ArgumentNullException(nameof(block));
        if (targetHashes is null) return seed;

        if (targetHashes is SourceHashes source)
            return FoldBoundReferences(seed, block, self, source);

        throw new ArgumentException("Dependency folding requires source-bound hashes from ComputeTargetHashes.", nameof(targetHashes));
    }

    /// <summary>The logic and the specification of one declaration in typed HIR, each with the declarations it
    /// refers to.</summary>
    private sealed class DeclarationForm
    {
        internal DeclarationForm(string logic, HashSet<string> logicReferences, string? specification, HashSet<string>? specificationReferences)
        {
            Logic = logic;
            LogicReferences = logicReferences;
            Specification = specification;
            SpecificationReferences = specificationReferences;
        }

        internal string Logic { get; }

        internal HashSet<string> LogicReferences { get; }

        /// <summary>The specification blocks, written after <see cref="Logic"/> in the specified form; null when not asked for.</summary>
        internal string? Specification { get; }

        internal HashSet<string>? SpecificationReferences { get; }
    }

    private static DeclarationForm FormOf(BoundDecl declaration, ModuleAnalysis analysis, bool specification)
    {
        var text = new StringBuilder(256);
        var logicReferences = new HashSet<string>(StringComparer.Ordinal);
        var form = new HirForm(analysis, text, logicReferences);
        form.Logic(declaration);
        var logic = text.ToString();
        if (!specification)
            return new DeclarationForm(logic, logicReferences, null, null);
        text.Clear();
        var specificationReferences = new HashSet<string>(StringComparer.Ordinal);
        form.ReferTo(specificationReferences);
        form.Specification(declaration);
        return new DeclarationForm(logic, logicReferences, text.ToString(), specificationReferences);
    }

    private static string[] Tokens(HashSet<string> references, HashSet<string>? more = null)
    {
        if (more is { Count: > 0 })
        {
            var union = new HashSet<string>(references, StringComparer.Ordinal);
            union.UnionWith(more);
            references = union;
        }
        return references.Count == 0 ? Array.Empty<string>() : references.ToArray();
    }

    /// <summary>The typed HIR of each declaration of <paramref name="module"/> that has a Logic Hash, with its name.</summary>
    private static List<(BoundDecl Bound, string Name)> NamedDeclarations(BoundModule module)
    {
        var result = new List<(BoundDecl, string)>(module.Declarations.Length);
        foreach (var declaration in module.Declarations)
            if (DeclName(declaration) is { } name)
                result.Add((declaration, name));
        return result;
    }

    /// <summary>The typed HIR of each declaration of <paramref name="module"/> that has a Logic Hash, with its name.</summary>
    private static List<(BoundDecl Bound, string Name)> NamedDeclarations(ParsedModule module, ModuleAnalysis analysis)
    {
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            return [];
        var declarations = syntax.Declarations;
        var named = new List<(DeclarationSyntax Declaration, string Name)>(declarations.Count);
        for (var i = 0; i < declarations.Count; i++)
        {
            var declaration = declarations[i];
            if (DeclName(declaration) is { } name)
                named.Add((declaration, name));
        }
        var bound = HirBinder.BindDeclarationsOver(module, analysis, named.Select(entry => entry.Declaration));
        var result = new List<(BoundDecl, string)>(named.Count);
        for (var i = 0; i < named.Count; i++)
            result.Add((bound[i], named[i].Name));
        return result;
    }

    private const int HashCachePerHead = 4;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ParsedModule, List<HashCacheEntry>> TargetHashCache = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ParsedModule, List<HashCacheEntry>> SpecifiedHashCache = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ParsedModule, List<HashCacheEntry>> RowHashCache = new();

    private sealed record HashCacheEntry(ParsedModule[] Modules, IReadOnlyDictionary<string, ulong> Value);

    private static IReadOnlyDictionary<string, ulong> GetOrComputeCached(
        System.Runtime.CompilerServices.ConditionalWeakTable<ParsedModule, List<HashCacheEntry>> cache,
        IReadOnlyList<ParsedModule> modules,
        Func<IReadOnlyList<ParsedModule>, IReadOnlyDictionary<string, ulong>> compute)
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

    private static bool SameModuleSequence(ParsedModule[] a, IReadOnlyList<ParsedModule> b)
    {
        if (a.Length != b.Count) return false;
        for (var i = 0; i < a.Length; i++)
            if (!ReferenceEquals(a[i], b[i]))
                return false;
        return true;
    }

    internal static (IReadOnlyDictionary<string, ulong> TargetHashes, DeclContribution[][] PerModule)
        ComputeTargetHashesWithContributions(IReadOnlyList<ParsedModule> modules, ModuleAnalysisSet analyses)
    {
        var written = Written(modules);
        var perModule = new DeclContribution[written.Count][];
        if (written.Count >= 4)
        {
            System.Threading.Tasks.Parallel.For(0, written.Count, i =>
                perModule[i] = ComputeModuleContributions(
                    written[i], analyses.For(written[i]), includeLogic: true, includeSpecified: false));
        }
        else
        {
            for (var i = 0; i < written.Count; i++)
                perModule[i] = ComputeModuleContributions(
                    written[i], analyses.For(written[i]), includeLogic: true, includeSpecified: false);
        }
        var (ownHash, refs) = AssembleReferenceGraph(perModule, specified: false);
        return (new SourceHashes(TransitiveHashes(ownHash, refs), written, analyses), perModule);
    }

    internal static (IReadOnlyDictionary<string, ulong> TargetHashes, DeclContribution[][] PerModule)
        ComputeTargetHashesForSingleBodyEdit(
            IReadOnlyList<ParsedModule> modules,
            int changedIndex,
            ModuleAnalysis changedAnalysis,
            DeclContribution[][] baselinePerModule)
    {
        var written = Written(modules);
        var perModule = (DeclContribution[][])baselinePerModule.Clone();
        perModule[changedIndex] = ComputeModuleContributions(
            written[changedIndex], changedAnalysis, includeLogic: true, includeSpecified: false);
        var (ownHash, refs) = AssembleReferenceGraph(perModule, specified: false);
        return (new SourceHashes(TransitiveHashes(ownHash, refs), written, changedAnalysis.OwnerSet), perModule);
    }

    public static IReadOnlyDictionary<string, ulong> ComputeTargetHashes(
        IReadOnlyList<ParsedModule> modules) =>
        ComputeTargetHashes(modules, precomputedAnalyses: null);

    internal static IReadOnlyDictionary<string, ulong> ComputeTargetHashes(
        IReadOnlyList<ParsedModule> modules, ModuleAnalysisSet? precomputedAnalyses)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        if (precomputedAnalyses is not null && precomputedAnalyses.CoversExactModuleSet(modules))
        {
            if (precomputedAnalyses.CachedTargetHashes is { } cachedBySet)
                return cachedBySet;
            if (precomputedAnalyses.CachedDeclarationGraph is { } graph)
            {
                precomputedAnalyses.CacheTargetHashes(graph.TargetHashes);
                return graph.TargetHashes;
            }
        }
        Dictionary<string, ulong>? computedOwn = null;
        Dictionary<string, HashSet<string>>? computedRefs = null;
        var computed = GetOrComputeCached(TargetHashCache, modules, ms =>
        {
            var written = Written(ms);
            if (precomputedAnalyses is null && HirBinder.TryGetCachedBound(ms) is { } cachedBound)
            {
                var (boundOwn, boundRefs) = BuildBoundReferenceGraphCore(cachedBound, specified: false);
                computedOwn = boundOwn;
                computedRefs = boundRefs;
                return new SourceHashes(TransitiveHashes(boundOwn, boundRefs), written);
            }
            var (ownHash, refs) = BuildWrittenReferenceGraph(written, specified: false, precomputedAnalyses);
            computedOwn = ownHash;
            computedRefs = refs;
            return new SourceHashes(TransitiveHashes(ownHash, refs), written, precomputedAnalyses);
        });
        if (precomputedAnalyses is not null && precomputedAnalyses.CoversExactModuleSet(modules))
        {
            precomputedAnalyses.CacheTargetHashes(computed);
            if (computedOwn is not null && computedRefs is not null)
                precomputedAnalyses.CacheDeclarationGraph(new DeclarationGraph(computedOwn, computed, computedRefs));
        }
        return computed;
    }

    public static IReadOnlyDictionary<string, ulong> ComputeSpecifiedHashes(
        IReadOnlyList<ParsedModule> modules) =>
        GetOrComputeCached(SpecifiedHashCache, modules, static ms =>
        {
            var written = Written(ms);
            var (ownHash, refs) = BuildWrittenReferenceGraph(written, specified: true);
            return new SourceHashes(TransitiveHashes(ownHash, refs), written);
        });

    public static IReadOnlyDictionary<string, ulong> ComputeRowHashes(IReadOnlyList<ParsedModule> modules) =>
        GetOrComputeCached(RowHashCache, modules, ComputeRowHashesCore);

    internal static IReadOnlyDictionary<string, ulong> ComputeBoundTargetHashes(
        IReadOnlyList<BoundModule> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var ownerSet = TrySharedOwnerSet(modules);
        if (ownerSet is not null)
        {
            if (ownerSet.CachedTargetHashes is { } cached)
                return cached;
            if (ownerSet.CachedDeclarationGraph is { } cachedGraph)
            {
                ownerSet.CacheTargetHashes(cachedGraph.TargetHashes);
                return cachedGraph.TargetHashes;
            }
        }
        var graph = BuildBoundDeclarationGraph(modules);
        return graph.TargetHashes;
    }

    internal static IReadOnlyDictionary<string, ulong> ComputeBoundSpecifiedHashes(
        IReadOnlyList<BoundModule> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var (ownHash, refs) = BuildBoundReferenceGraphCore(modules, specified: true);
        return new SourceHashes(TransitiveHashes(ownHash, refs), modules);
    }

    internal static IReadOnlyDictionary<string, ulong> ComputeBoundRowHashes(IReadOnlyList<BoundModule> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var ownerSet = TrySharedOwnerSet(modules);
        if (ownerSet?.CachedRowHashes is { } cachedRows)
            return cachedRows;
        var graph = BuildBoundDeclarationGraph(modules);
        var targetHashes = graph.TargetHashes;
        var refs = graph.References;

        var specification = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var examples = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var analysis = module.Analysis;
            foreach (var (bound, name) in NamedDeclarations(module))
                RecordDeclarationRowHashes(module.Name, name, bound, analysis, targetHashes, specification, examples);
        }
        var computed = AssembleRowHashes(targetHashes, refs, specification, examples);
        ownerSet?.CacheRowHashes(computed);
        return computed;
    }

    private static ModuleAnalysisSet? TrySharedOwnerSet(IReadOnlyList<BoundModule> modules)
    {
        if (modules.Count == 0) return null;
        var set = modules[0].Analysis.OwnerSet;
        if (set is null || set.Modules.Count != modules.Count) return null;
        for (var i = 0; i < modules.Count; i++)
        {
            if (!ReferenceEquals(modules[i].Analysis.OwnerSet, set) || modules[i].Analysis.ReadsShadowedSubjectsByName)
                return null;
            if (set.TryGetBound(modules[i].Syntax) is not { } registered || !ReferenceEquals(registered, modules[i]))
                return null;
        }
        return set;
    }

    internal static (IReadOnlyDictionary<string, ulong> Target, IReadOnlyDictionary<string, ulong> Specified)
        ComputeBoundTargetAndSpecifiedHashes(IReadOnlyList<BoundModule> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var perModule = new DeclContribution[modules.Count][];
        for (var i = 0; i < modules.Count; i++)
            perModule[i] = ComputeModuleContributions(modules[i], includeLogic: true, includeSpecified: true);
        var (ownHash, refs) = AssembleReferenceGraph(perModule, specified: false);
        var (specifiedOwnHash, specifiedRefs) = AssembleReferenceGraph(perModule, specified: true);
        return (new SourceHashes(TransitiveHashes(ownHash, refs), modules),
            new SourceHashes(TransitiveHashes(specifiedOwnHash, specifiedRefs), modules));
    }

    internal sealed record DeclarationGraph(
        IReadOnlyDictionary<string, ulong> OwnHashes,
        IReadOnlyDictionary<string, ulong> TargetHashes,
        IReadOnlyDictionary<string, HashSet<string>> References);

    internal static DeclarationGraph BuildBoundDeclarationGraph(IReadOnlyList<BoundModule> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var ownerSet = TrySharedOwnerSet(modules);
        if (ownerSet?.CachedDeclarationGraph is { } cached)
            return cached;
        var (ownHash, refs) = BuildBoundReferenceGraphCore(modules, specified: false);
        var transitive = TransitiveHashes(ownHash, refs);
        var graph = new DeclarationGraph(ownHash, new SourceHashes(transitive, modules), refs);
        if (ownerSet is not null)
        {
            ownerSet.CacheDeclarationGraph(graph);
            ownerSet.CacheTargetHashes(graph.TargetHashes);
        }
        return graph;
    }

    internal static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        BuildBoundReferenceGraph(IReadOnlyList<BoundModule> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        return BuildBoundReferenceGraphCore(modules, specified: false);
    }

    private static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        BuildBoundReferenceGraphCore(IReadOnlyList<BoundModule> modules, bool specified)
    {
        var perModule = new DeclContribution[modules.Count][];
        if (modules.Count >= 4)
        {
            System.Threading.Tasks.Parallel.For(0, modules.Count, i =>
                perModule[i] = ComputeModuleContributions(modules[i], includeLogic: !specified, includeSpecified: specified));
        }
        else
        {
            for (var i = 0; i < modules.Count; i++)
                perModule[i] = ComputeModuleContributions(modules[i], includeLogic: !specified, includeSpecified: specified);
        }
        return AssembleReferenceGraph(perModule, specified);
    }

    private static IReadOnlyDictionary<string, ulong> ComputeRowHashesCore(IReadOnlyList<ParsedModule> modules)
    {
        var written = Written(modules);
        var analyses = ModuleAnalysisSet.Build(written);
        var (ownHash, refs) = BuildWrittenReferenceGraph(written, specified: false, analyses);
        var targetHashes = TransitiveHashes(ownHash, refs);

        var specification = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var examples = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var module in written)
        {
            var analysis = analyses.For(module);
            foreach (var (bound, name) in NamedDeclarations(module, analysis))
                RecordDeclarationRowHashes(module.Name, name, bound, analysis, targetHashes, specification, examples);
        }

        return AssembleRowHashes(targetHashes, refs, specification, examples);
    }

    private static void RecordDeclarationRowHashes(
        string moduleName,
        string name,
        BoundDecl bound,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, ulong> targetHashes,
        Dictionary<string, ulong> specification,
        Dictionary<string, HashSet<string>> examples)
    {
        var qualified = moduleName + "." + name;
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        if (!examples.TryGetValue(qualified, out var used)) used = new HashSet<string>(StringComparer.Ordinal);
        var h = specification.TryGetValue(qualified, out var earlier) ? earlier : 0UL;
        var any = false;
        foreach (var block in HirForm.SpecificationBlocks(bound))
        {
            var text = new StringBuilder(256);
            new HirForm(analysis, text, tokens) { ExampleOwners = used }.Node(block);
            h = Combine(h, HashText(text.ToString()));
            any = true;
        }
        if (any)
            specification[qualified] = FoldQualified(h, tokens, qualified, targetHashes);
        if (used.Count != 0)
            examples[qualified] = used;
    }

    private static Dictionary<string, ulong> AssembleRowHashes(
        IReadOnlyDictionary<string, ulong> targetHashes,
        IReadOnlyDictionary<string, HashSet<string>> refs,
        Dictionary<string, ulong> specification,
        Dictionary<string, HashSet<string>> examples)
    {
        static HashSet<string> Reachable(string start, IReadOnlyDictionary<string, HashSet<string>> graph)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { start };
            var pending = new Stack<string>();
            pending.Push(start);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!graph.TryGetValue(current, out var edges)) continue;
                foreach (var next in edges)
                    if (seen.Add(next)) pending.Push(next);
            }
            return seen;
        }

        var judges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var rows = new Dictionary<string, ulong>(specification, StringComparer.Ordinal);
        foreach (var judge in specification.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            // Named examples are specification data and may themselves use other examples.
            if (examples.ContainsKey(judge))
                rows[judge] = FoldQualified(specification[judge], Reachable(judge, examples), judge, specification);
            foreach (var judged in Reachable(judge, refs))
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
        foreach (var target in targetHashes.Keys)
        {
            var h = 0UL;
            if (judges.TryGetValue(target, out var list))
            {
                foreach (var judge in list)
                {
                    h = Combine(Combine(h, XxHash64(Encoding.UTF8.GetBytes(judge))), rows[judge]);
                    // A caller can change which inputs reach this target without changing a single row.
                    if (judge != target)
                        h = Combine(h, targetHashes[judge]);
                }
            }
            result[target] = h;
        }
        return result;
    }

    internal static (IReadOnlyDictionary<string, ulong> Target, IReadOnlyDictionary<string, ulong> Specified)
        ComputeTargetAndSpecifiedHashes(IReadOnlyList<ParsedModule> modules)
    {
        var written = Written(modules);
        var analyses = ModuleAnalysisSet.Build(written);
        var perModule = new DeclContribution[written.Count][];
        for (var i = 0; i < written.Count; i++)
            perModule[i] = ComputeModuleContributions(written[i], analyses.For(written[i]), includeLogic: true, includeSpecified: true);
        var (ownHash, refs) = AssembleReferenceGraph(perModule, specified: false);
        var (specifiedOwnHash, specifiedRefs) = AssembleReferenceGraph(perModule, specified: true);
        return (new SourceHashes(TransitiveHashes(ownHash, refs), written),
            new SourceHashes(TransitiveHashes(specifiedOwnHash, specifiedRefs), written));
    }

    internal static BaselineHashState CreateBaselineHashState(IReadOnlyList<ParsedModule> modules) =>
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
            internal readonly string Specification;
            internal readonly HashSet<string> References;

            internal CachedFunctionSpec(string specification, HashSet<string> references)
            {
                Specification = specification;
                References = references;
            }
        }

        private readonly ParsedModule[] _baseline;
        private readonly bool _canIncremental;
        private readonly bool[]? _moduleReachesEmit;
        private readonly DeclContribution[][]? _baselineContributions;
        private readonly ModuleAnalysis[]? _baselineAnalyses;
        private readonly TypeDeclSignature[]? _baselineTypeSignatures;
        private readonly ulong[]? _baselineImportFingerprints;
        private readonly HashSet<(string Module, string Name)>? _baselineInjectedErrors;
        private readonly int[][]? _reverseImporters;
        private readonly BaselineGraph? _logicGraph;
        private readonly BaselineGraph? _specifiedGraph;
        private readonly ConcurrentDictionary<(int ModuleIndex, int DeclIndex), CachedFunctionSpec>? _functionSpecs;

        internal BaselineHashState(IReadOnlyList<ParsedModule> modules)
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
            var calleeEmits = ModuleVisibility.BuildCalleeEmits(_baseline);
            _moduleReachesEmit = new bool[_baseline.Length];
            var emitQueue = new Queue<int>();
            foreach (var kv in calleeEmits)
            {
                if (kv.Value && indexByName.TryGetValue(kv.Key.Module, out var idx) && !_moduleReachesEmit[idx])
                {
                    _moduleReachesEmit[idx] = true;
                    emitQueue.Enqueue(idx);
                }
            }

            var sharedAnalyses = ModuleAnalysisSet.Build(_baseline);
            _baselineContributions = new DeclContribution[_baseline.Length][];
            _baselineAnalyses = new ModuleAnalysis[_baseline.Length];
            _baselineTypeSignatures = new TypeDeclSignature[_baseline.Length];
            _baselineImportFingerprints = new ulong[_baseline.Length];
            if (_baseline.Length >= 4)
            {
                System.Threading.Tasks.Parallel.For(0, _baseline.Length, i =>
                {
                    var analysis = sharedAnalyses.For(_baseline[i]);
                    _baselineAnalyses[i] = analysis;
                    _baselineContributions[i] = ComputeModuleContributions(
                        _baseline[i], analysis, includeLogic: true, includeSpecified: true);
                    _baselineTypeSignatures[i] = TypeDeclSignature.Of(_baseline[i]);
                    _baselineImportFingerprints[i] = ImportFingerprint(_baseline[i]);
                });
            }
            else
            {
                for (var i = 0; i < _baseline.Length; i++)
                {
                    var analysis = sharedAnalyses.For(_baseline[i]);
                    _baselineAnalyses[i] = analysis;
                    _baselineContributions[i] = ComputeModuleContributions(
                        _baseline[i], analysis, includeLogic: true, includeSpecified: true);
                    _baselineTypeSignatures[i] = TypeDeclSignature.Of(_baseline[i]);
                    _baselineImportFingerprints[i] = ImportFingerprint(_baseline[i]);
                }
            }

            _baselineInjectedErrors = ExternContracts.InjectedErrors(_baseline);

            var importers = new List<int>[_baseline.Length];
            for (var i = 0; i < _baseline.Length; i++) importers[i] = new List<int>();
            for (var i = 0; i < _baseline.Length; i++)
            {
                if (VariantDomains.TryModuleSyntax(_baseline[i]) is not { } modSyntax)
                    continue;
                foreach (var import in modSyntax.Imports)
                {
                    if (import.ModulePath is { } path && indexByName.TryGetValue(path, out var targetIdx) && targetIdx != i)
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
            _functionSpecs = new ConcurrentDictionary<(int ModuleIndex, int DeclIndex), CachedFunctionSpec>();
        }

        private CachedFunctionSpec GetFunctionSpec(int moduleIndex, int declIndex) =>
            _functionSpecs!.GetOrAdd((moduleIndex, declIndex), key =>
            {
                var module = _baseline[key.ModuleIndex];
                var analysis = _baselineAnalyses![key.ModuleIndex];
                var decl = VariantDomains.TryModuleSyntax(module)!.Declarations[key.DeclIndex];
                var bound = HirBinder.BindDeclarationsOver(module, analysis, [decl])[0];
                var form = FormOf(bound, analysis, specification: true);
                return new CachedFunctionSpec(form.Specification!, form.SpecificationReferences!);
            });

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

        internal bool ModuleTransitivelyReferences(BoundModule module, string targetFqn)
        {
            if (_logicGraph is null) return true;
            if (!_logicGraph.IndexOf.TryGetValue(targetFqn, out var targetIdx)) return true;
            var prefix = module.Name + ".";
            for (var d = 0; d < module.Declarations.Length; d++)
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

        internal bool ModuleTransitivelyReferences(ParsedModule module, string targetFqn)
        {
            if (_logicGraph is null) return true;
            if (!_logicGraph.IndexOf.TryGetValue(targetFqn, out var targetIdx)) return true;
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax) return false;
            var prefix = module.Name + ".";
            var declarations = syntax.Declarations;
            for (var d = 0; d < declarations.Count; d++)
            {
                var name = DeclName(declarations[d]);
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
            ParsedModule replacement,
            string targetFqn,
            IReadOnlyList<string> selectedSubjects,
            out ulong targetHash,
            out ulong[] subjectHashes)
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
                || baseMod.SyntaxTree is not { } baseTree
                || replacement.SyntaxTree is not { } replTree
                || ModuleSyntax.Of(baseTree) is not { } baseSyntax
                || ModuleSyntax.Of(replTree) is not { } replSyntax
                || baseSyntax.Imports.Count != replSyntax.Imports.Count
                || baseSyntax.Declarations.Count != replSyntax.Declarations.Count)
                return false;

            for (var i = 0; i < baseSyntax.Imports.Count; i++)
                if (!SameImport(baseSyntax.Imports[i], replSyntax.Imports[i])) return false;

            var baseText = baseTree.Text;
            var replText = replTree.Text;
            var baseDecls = baseSyntax.Declarations;
            var replDecls = replSyntax.Declarations;

            var changedDeclIdx = -1;
            for (var d = 0; d < baseDecls.Count; d++)
            {
                if (SameSyntax(baseDecls[d], baseText, replDecls[d], replText))
                    continue;
                if (changedDeclIdx >= 0) return false;
                changedDeclIdx = d;
            }
            if (changedDeclIdx < 0) return false;

            string changedDeclName;
            bool isFunction = false;
            bool paramsPermuted = false;
            bool reuseBaselineFunctionSpec = false;
            if (baseDecls[changedDeclIdx] is FunctionDeclarationSyntax baseFn
                && replDecls[changedDeclIdx] is FunctionDeclarationSyntax candidateFn)
            {
                if (candidateFn.Name is not { } fnName
                    || !string.Equals(baseFn.Name, fnName, StringComparison.Ordinal)
                    || baseFn.FunctionKind != candidateFn.FunctionKind
                    || baseFn.Visibility != candidateFn.Visibility
                    || !SameSyntax(baseFn.ReturnType, baseText, candidateFn.ReturnType, replText)
                    || !SameSyntaxList(baseFn.RejectsChannels, baseText, candidateFn.RejectsChannels, replText)
                    || !SameSyntaxList(baseFn.Tags, baseText, candidateFn.Tags, replText)
                    || !SameSyntaxList(baseFn.ReturnTags, baseText, candidateFn.ReturnTags, replText)
                    || !SemanticAnalyzer.ParamsAreSameTypePermutation(baseFn.Params, candidateFn.Params, out paramsPermuted)
                    || !baseFn.Capabilities.SequenceEqual(candidateFn.Capabilities, StringComparer.Ordinal))
                    return false;
                reuseBaselineFunctionSpec = !paramsPermuted
                    && SameSyntaxList(baseFn.VerifyBlocks, baseText, candidateFn.VerifyBlocks, replText)
                    && SameSyntaxList(baseFn.ForallBlocks, baseText, candidateFn.ForallBlocks, replText);
                isFunction = true;
                changedDeclName = fnName;
            }
            else if (baseDecls[changedDeclIdx] is TypeAliasDeclarationSyntax baseAlias
                && replDecls[changedDeclIdx] is TypeAliasDeclarationSyntax varAlias
                && varAlias.Name is { } aliasName
                && string.Equals(baseAlias.Name, aliasName, StringComparison.Ordinal)
                && baseAlias.Visibility == varAlias.Visibility
                && SameCheckRejections(baseAlias.Checks, baseText, varAlias.Checks, replText)
                && SameSyntax(baseAlias.BaseType, baseText, varAlias.BaseType, replText))
            {
                changedDeclName = aliasName;
            }
            else if (baseDecls[changedDeclIdx] is ShapeDeclarationSyntax baseShape
                && replDecls[changedDeclIdx] is ShapeDeclarationSyntax varShape
                && varShape.Name is { } shapeName
                && string.Equals(baseShape.Name, shapeName, StringComparison.Ordinal)
                && baseShape.Visibility == varShape.Visibility
                && SameCheckRejections(baseShape.Checks, baseText, varShape.Checks, replText)
                && SameSyntaxList(baseShape.Fields, baseText, varShape.Fields, replText)
                && baseShape.TypeParams.SequenceEqual(varShape.TypeParams, StringComparer.Ordinal)
                && SameSyntaxList(baseShape.TraitImpls, baseText, varShape.TraitImpls, replText)
                && SameSyntaxList(baseShape.Examples, baseText, varShape.Examples, replText))
            {
                changedDeclName = shapeName;
            }
            else if (baseDecls[changedDeclIdx] is EntityDeclarationSyntax baseEntity
                && replDecls[changedDeclIdx] is EntityDeclarationSyntax varEntity
                && varEntity.Name is { } entityName
                && string.Equals(baseEntity.Name, entityName, StringComparison.Ordinal)
                && baseEntity.Visibility == varEntity.Visibility
                && SameCheckRejections(baseEntity.Checks, baseText, varEntity.Checks, replText)
                && SameSyntaxList(baseEntity.Fields, baseText, varEntity.Fields, replText)
                && baseEntity.TypeParams.SequenceEqual(varEntity.TypeParams, StringComparer.Ordinal)
                && SameSyntaxList(baseEntity.TraitImpls, baseText, varEntity.TraitImpls, replText)
                && SameSyntaxList(baseEntity.Examples, baseText, varEntity.Examples, replText)
                && SameOptionalStringList(baseEntity.ExplicitIdentityFields, varEntity.ExplicitIdentityFields))
            {
                changedDeclName = entityName;
            }
            else if (baseDecls[changedDeclIdx] is UnionDeclarationSyntax baseUnion
                && replDecls[changedDeclIdx] is UnionDeclarationSyntax varUnion
                && varUnion.Name is { } unionName
                && string.Equals(baseUnion.Name, unionName, StringComparison.Ordinal)
                && baseUnion.Visibility == varUnion.Visibility
                && SameSyntaxList(baseUnion.Variants, baseText, varUnion.Variants, replText)
                && baseUnion.TypeParams.SequenceEqual(varUnion.TypeParams, StringComparer.Ordinal)
                && SameSyntaxList(baseUnion.TypeCases, baseText, varUnion.TypeCases, replText))
            {
                changedDeclName = unionName;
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

            // Build a skeleton tree that keeps only the mutated declaration intact.
            var skelTree = BuildSkeletonTree(replTree, changedDeclIdx, stripKeptFunctionSpecs: reuseBaselineFunctionSpec);
            var skelMod = replacement with { SyntaxTree = skelTree };
            var skelDecl = ModuleSyntax.Of(skelTree)!.Declarations[changedDeclIdx];

            var skelModules = (ParsedModule[])_baseline.Clone();
            skelModules[moduleIndex] = skelMod;
            var analysis = isFunction
                ? _baselineAnalyses![moduleIndex].WithSingleFunction(skelMod, skelModules, (FunctionDeclarationSyntax)skelDecl, paramsPermuted)
                : ModuleAnalysis.Build(skelMod, skelModules);

            DeclarationForm form;
            string specification;
            HashSet<string>? specificationReferences;
            var changed = HirBinder.BindDeclarationsOver(skelMod, analysis, [skelDecl])[0];
            if (changed is BoundFunctionDecl { Body: { } changedBody } && ContainsEmitStatement(changedBody))
                return false;
            if (reuseBaselineFunctionSpec)
            {
                var cachedSpec = GetFunctionSpec(moduleIndex, changedDeclIdx);
                form = FormOf(changed, analysis, specification: false);
                specification = cachedSpec.Specification;
                specificationReferences = cachedSpec.References;
            }
            else
            {
                form = FormOf(changed, analysis, specification: true);
                specification = form.Specification!;
                specificationReferences = form.SpecificationReferences;
            }
            var logicHash = Combine(HashText(form.Logic), importFingerprint);
            var specifiedHash = Combine(HashText(form.Logic + specification), importFingerprint);
            var logicAdj = MapTokensToAdj(form.LogicReferences, changedFqn, _logicGraph.IndexOf);
            var specifiedAdj = MapTokensToAdj(
                specificationReferences is { Count: > 0 }
                    ? new HashSet<string>(form.LogicReferences.Concat(specificationReferences), StringComparer.Ordinal)
                    : form.LogicReferences,
                changedFqn, _specifiedGraph.IndexOf);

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

        // Other declarations bind against the rejections a type's checks declare and land values in an alias only while
        // it has checks, so a change there moves their forms and the subset must be computed in full.
        private static bool SameCheckRejections(
            IReadOnlyList<CheckClauseSyntax> baseline, string baseText,
            IReadOnlyList<CheckClauseSyntax> variant, string variantText)
        {
            if (baseline.Count != variant.Count) return false;
            for (var i = 0; i < baseline.Count; i++)
                if (!SameSyntax(baseline[i].RejectsExpr, baseText, variant[i].RejectsExpr, variantText))
                    return false;
            return true;
        }

        private static bool SameImport(ImportSyntax left, ImportSyntax right) =>
            string.Equals(left.ModulePath, right.ModulePath, StringComparison.Ordinal)
            && string.Equals(left.Alias, right.Alias, StringComparison.Ordinal)
            && left.TypeList.SequenceEqual(right.TypeList, StringComparer.Ordinal);

        private static bool SameOptionalStringList(IReadOnlyList<string>? left, IReadOnlyList<string>? right) =>
            (left is null && right is null)
            || (left is not null && right is not null && left.SequenceEqual(right, StringComparer.Ordinal));

        private static bool SameSyntax(SyntaxView? left, string leftText, SyntaxView? right, string rightText)
        {
            if (left is null && right is null) return true;
            if (left is null || right is null) return false;
            if (ReferenceEquals(left.Node, right.Node)) return true;
            var leftSpan = left.Node.Span;
            var rightSpan = right.Node.Span;
            if (left.Node.Kind != right.Node.Kind || leftSpan.Length != rightSpan.Length)
                return false;
            if (leftSpan.End <= leftText.Length && rightSpan.End <= rightText.Length)
                return string.CompareOrdinal(leftText, leftSpan.Start, rightText, rightSpan.Start, leftSpan.Length) == 0;
            return string.Equals(left.Node.ToString(), right.Node.ToString(), StringComparison.Ordinal);
        }

        private static bool SameSyntaxList<T>(
            IReadOnlyList<T> left, string leftText,
            IReadOnlyList<T> right, string rightText) where T : SyntaxView
        {
            if (left.Count != right.Count) return false;
            for (var i = 0; i < left.Count; i++)
                if (!SameSyntax(left[i], leftText, right[i], rightText))
                    return false;
            return true;
        }

        private static bool ContainsEmitStatement(BoundNode node) =>
            HirWalk.DescendantsAndSelf(node).Any(static n => n is BoundEmit);

        private static SyntaxTree BuildSkeletonTree(SyntaxTree source, int keptDeclarationIndex, bool stripKeptFunctionSpecs)
        {
            var rootChildren = source.Green.Children;
            var newRootChildren = new GreenElement[rootChildren.Length];
            for (var i = 0; i < rootChildren.Length; i++)
            {
                if (rootChildren[i] is GreenNode { Kind: SyntaxKind.Module } moduleNode)
                    newRootChildren[i] = StripModuleGreen(moduleNode, keptDeclarationIndex, stripKeptFunctionSpecs);
                else
                    newRootChildren[i] = rootChildren[i];
            }
            return new SyntaxTree(source.Text, new GreenNode(source.Green.Kind, newRootChildren), source.Diagnostics);
        }

        private static GreenNode StripModuleGreen(GreenNode moduleNode, int keptDeclarationIndex, bool stripKeptFunctionSpecs)
        {
            var children = moduleNode.Children;
            var updated = new GreenElement[children.Length];
            var declIndex = 0;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i] is GreenNode child && IsDeclarationKind(child.Kind))
                {
                    updated[i] = declIndex == keptDeclarationIndex
                        ? (stripKeptFunctionSpecs && child.Kind == SyntaxKind.FunctionDeclaration
                            ? StripFunctionVerification(child)
                            : child)
                        : StripSiblingDeclarationGreen(child);
                    declIndex++;
                }
                else
                {
                    updated[i] = children[i];
                }
            }
            return new GreenNode(moduleNode.Kind, updated);
        }

        // A function's verification sits before its body (TRULIC2212) or last inside it.
        private static GreenNode StripFunctionVerification(GreenNode function)
        {
            static bool IsVerification(SyntaxKind k) => k is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock;
            var stripped = StripChildNodes(function, IsVerification);
            var children = stripped.Children;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i] is GreenNode { Kind: SyntaxKind.Block } body && StripChildNodes(body, IsVerification) is var kept && !ReferenceEquals(kept, body))
                {
                    var updated = (GreenElement[])children.Clone();
                    updated[i] = kept;
                    return new GreenNode(stripped.Kind, updated);
                }
            }
            return stripped;
        }

        private static bool IsDeclarationKind(SyntaxKind kind) => kind is
            SyntaxKind.TypeAliasDeclaration or SyntaxKind.TraitDeclaration or SyntaxKind.UnionDeclaration
            or SyntaxKind.EnumDeclaration or SyntaxKind.ErrorDeclaration or SyntaxKind.ShapeDeclaration
            or SyntaxKind.EntityDeclaration or SyntaxKind.FunctionDeclaration or SyntaxKind.TagDeclaration
            or SyntaxKind.ProjectionDeclaration or SyntaxKind.ConstDeclaration;

        private static GreenNode StripSiblingDeclarationGreen(GreenNode declaration) => declaration.Kind switch
        {
            SyntaxKind.FunctionDeclaration => StripChildNodes(
                declaration,
                static k => k is SyntaxKind.Block or SyntaxKind.CheckClause or SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock),
            SyntaxKind.TypeAliasDeclaration => StripChildNodes(declaration, static k => k == SyntaxKind.VerifyBlock),
            SyntaxKind.ShapeDeclaration or SyntaxKind.EntityDeclaration or SyntaxKind.UnionDeclaration =>
                StripTransitionsSpecs(declaration),
            _ => declaration,
        };

        private static GreenNode StripTransitionsSpecs(GreenNode declaration)
        {
            var children = declaration.Children;
            GreenElement[]? updated = null;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i] is GreenNode { Kind: SyntaxKind.TransitionsBlock } transitions)
                {
                    updated ??= (GreenElement[])children.Clone();
                    updated[i] = StripChildNodes(
                        transitions, static k => k is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock);
                }
            }
            return updated is null ? declaration : new GreenNode(declaration.Kind, updated);
        }

        private static GreenNode StripChildNodes(GreenNode parent, Func<SyntaxKind, bool> shouldStrip)
        {
            var children = parent.Children;
            var any = false;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i] is GreenNode node && shouldStrip(node.Kind))
                {
                    any = true;
                    break;
                }
            }
            if (!any) return parent;

            var kept = new List<GreenElement>(children.Length);
            StringBuilder? pending = null;
            foreach (var child in children)
            {
                if (child is GreenNode node && shouldStrip(node.Kind))
                {
                    pending ??= new StringBuilder();
                    node.WriteTo(pending, leading: true, trailing: true);
                    continue;
                }

                if (pending is { Length: > 0 })
                {
                    var trivia = new GreenTrivia(SyntaxTriviaKind.Whitespace, pending.ToString());
                    pending.Clear();
                    if (!TryAttachTrailing(kept, trivia))
                        kept.Add(AttachLeading(child, trivia));
                    else
                        kept.Add(child);
                }
                else
                {
                    kept.Add(child);
                }
            }

            if (pending is { Length: > 0 })
                TryAttachTrailing(kept, new GreenTrivia(SyntaxTriviaKind.Whitespace, pending.ToString()));

            return new GreenNode(parent.Kind, [.. kept]);
        }

        private static bool TryAttachTrailing(List<GreenElement> kept, GreenTrivia trivia)
        {
            for (var i = kept.Count - 1; i >= 0; i--)
            {
                if (kept[i].HasToken)
                {
                    kept[i] = AttachTrailing(kept[i], trivia);
                    return true;
                }
            }
            return false;
        }

        private static GreenElement AttachTrailing(GreenElement element, GreenTrivia trivia)
        {
            if (element is GreenToken token)
                return new GreenToken(token.Kind, token.Text, token.Value, token.Leading, [.. token.Trailing, trivia]);
            var node = (GreenNode)element;
            var children = (GreenElement[])node.Children.Clone();
            for (var i = children.Length - 1; i >= 0; i--)
            {
                if (children[i].HasToken)
                {
                    children[i] = AttachTrailing(children[i], trivia);
                    break;
                }
            }
            return new GreenNode(node.Kind, children);
        }

        private static GreenElement AttachLeading(GreenElement element, GreenTrivia trivia)
        {
            if (element is GreenToken token)
                return new GreenToken(token.Kind, token.Text, token.Value, [trivia, .. token.Leading], token.Trailing);
            var node = (GreenNode)element;
            var children = (GreenElement[])node.Children.Clone();
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i].HasToken)
                {
                    children[i] = AttachLeading(children[i], trivia);
                    break;
                }
            }
            return new GreenNode(node.Kind, children);
        }

        internal (IReadOnlyDictionary<string, ulong> Target, IReadOnlyDictionary<string, ulong> Specified)
            ComputeForSubstituted(int moduleIndex, ParsedModule replacement)
        {
            if (replacement is null) throw new ArgumentNullException(nameof(replacement));
            if (moduleIndex < 0 || moduleIndex >= _baseline.Length)
                throw new ArgumentOutOfRangeException(nameof(moduleIndex));

            var substituted = (ParsedModule[])_baseline.Clone();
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

            var contributions = (DeclContribution[][])_baselineContributions!.Clone();
            foreach (var idx in affected)
            {
                contributions[idx] = ComputeModuleContributions(
                    substituted[idx], substituted, includeLogic: true, includeSpecified: true);
            }

            var (ownHash, refs) = AssembleReferenceGraph(contributions, specified: false);
            var (specifiedOwnHash, specifiedRefs) = AssembleReferenceGraph(contributions, specified: true);
            return (new SourceHashes(TransitiveHashes(ownHash, refs), substituted),
                new SourceHashes(TransitiveHashes(specifiedOwnHash, specifiedRefs), substituted));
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

        internal static TypeDeclSignature Of(BoundModule module)
        {
            var aggregates = new HashSet<string>(StringComparer.Ordinal);
            var nonAggregates = new HashSet<string>(StringComparer.Ordinal);
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case BoundRecordDecl r: aggregates.Add(r.Name); break;
                    case BoundUnionDecl u: nonAggregates.Add(u.Name); break;
                    case BoundEnumDecl en: nonAggregates.Add(en.Name); break;
                    case BoundErrorDecl er: nonAggregates.Add(er.Name); break;
                    case BoundTraitDecl t: nonAggregates.Add(t.Name); break;
                    case BoundTypeAliasDecl a: nonAggregates.Add(a.Name); break;
                }
            }
            var aggArr = aggregates.ToArray();
            var nonAggArr = nonAggregates.ToArray();
            Array.Sort(aggArr, StringComparer.Ordinal);
            Array.Sort(nonAggArr, StringComparer.Ordinal);
            return new TypeDeclSignature(aggArr, nonAggArr);
        }

        internal static TypeDeclSignature Of(ParsedModule module)
        {
            var aggregates = new HashSet<string>(StringComparer.Ordinal);
            var nonAggregates = new HashSet<string>(StringComparer.Ordinal);
            if (VariantDomains.TryModuleSyntax(module) is { } syntax)
            {
                foreach (var decl in syntax.Declarations)
                {
                    switch (decl)
                    {
                        case ShapeDeclarationSyntax { Name: { } name }: aggregates.Add(name); break;
                        case EntityDeclarationSyntax { Name: { } name }: aggregates.Add(name); break;
                        case UnionDeclarationSyntax { Name: { } name }: nonAggregates.Add(name); break;
                        case EnumDeclarationSyntax { Name: { } name }: nonAggregates.Add(name); break;
                        case ErrorDeclarationSyntax { Name: { } name }: nonAggregates.Add(name); break;
                        case TraitDeclarationSyntax { Name: { } name }: nonAggregates.Add(name); break;
                        case TypeAliasDeclarationSyntax { Name: { } name }: nonAggregates.Add(name); break;
                    }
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

    internal readonly struct DeclContribution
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
        BuildReferenceGraph(IReadOnlyList<ParsedModule> modules) => BuildWrittenReferenceGraph(Written(modules), specified: false);

    internal static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        BuildReferenceGraph(IReadOnlyList<BoundModule> modules) => BuildBoundReferenceGraphCore(modules, specified: false);

    private static List<ParsedModule> Written(IReadOnlyList<ParsedModule> modules) =>
        modules?.ToList() ?? throw new ArgumentNullException(nameof(modules));

    private static DeclContribution[] ComputeModuleContributions(
        BoundModule module,
        bool includeLogic,
        bool includeSpecified) =>
        ComputeContributions(
            module.Name, NamedDeclarations(module), module.Analysis, ImportFingerprint(module),
            includeLogic, includeSpecified);

    private static DeclContribution[] ComputeModuleContributions(
        ParsedModule module,
        IReadOnlyList<ParsedModule> modules,
        bool includeLogic,
        bool includeSpecified) =>
        ComputeModuleContributions(module, modules, includeLogic, includeSpecified, out _);

    private static DeclContribution[] ComputeModuleContributions(
        ParsedModule module,
        ModuleAnalysis analysis,
        bool includeLogic,
        bool includeSpecified) =>
        ComputeContributions(
            module.Name, NamedDeclarations(module, analysis), analysis, ImportFingerprint(module),
            includeLogic, includeSpecified);

    private static DeclContribution[] ComputeModuleContributions(
        ParsedModule module,
        IReadOnlyList<ParsedModule> modules,
        bool includeLogic,
        bool includeSpecified,
        out ModuleAnalysis analysis)
    {
        analysis = ModuleAnalysis.Build(module, modules);
        // Imports are source inputs even when their present bindings agree.
        return ComputeContributions(
            module.Name, NamedDeclarations(module, analysis), analysis, ImportFingerprint(module),
            includeLogic, includeSpecified);
    }

    private static DeclContribution[] ComputeContributions(
        string moduleName,
        List<(BoundDecl Bound, string Name)> named,
        ModuleAnalysis analysis,
        ulong importFingerprint,
        bool includeLogic,
        bool includeSpecified)
    {
        var contributions = new DeclContribution[named.Count];
        for (var i = 0; i < named.Count; i++)
        {
            var (bound, name) = named[i];
            var form = FormOf(bound, analysis, specification: includeSpecified);
            var logicHash = 0UL;
            string[]? logicTokens = null;
            if (includeLogic)
            {
                logicHash = Combine(HashText(form.Logic), importFingerprint);
                logicTokens = Tokens(form.LogicReferences);
            }

            var specifiedHash = 0UL;
            string[]? specifiedTokens = null;
            if (includeSpecified)
            {
                specifiedHash = Combine(HashText(form.Logic + form.Specification), importFingerprint);
                specifiedTokens = Tokens(form.LogicReferences, form.SpecificationReferences);
            }

            contributions[i] = new DeclContribution(moduleName + "." + name, logicHash, logicTokens, specifiedHash, specifiedTokens);
        }

        return contributions;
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
        BuildWrittenReferenceGraph(List<ParsedModule> modules, bool specified, ModuleAnalysisSet? precomputedAnalyses = null)
    {
        var isSpecified = specified;
        var analyses = precomputedAnalyses ?? ModuleAnalysisSet.Build(modules);
        var perModule = new DeclContribution[modules.Count][];
        if (modules.Count >= 4)
        {
            System.Threading.Tasks.Parallel.For(0, modules.Count, i =>
                perModule[i] = ComputeModuleContributions(
                    modules[i], analyses.For(modules[i]), includeLogic: !isSpecified, includeSpecified: isSpecified));
        }
        else
        {
            for (var i = 0; i < modules.Count; i++)
                perModule[i] = ComputeModuleContributions(
                    modules[i], analyses.For(modules[i]), includeLogic: !isSpecified, includeSpecified: isSpecified);
        }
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

    private static ulong ImportFingerprint(BoundModule module)
    {
        var entries = module.Imports
            .Select(i =>
            {
                var alias = string.IsNullOrEmpty(i.Alias)
                    ? i.Module.Split('.').Last()
                    : i.Alias!;
                var types = i.Types.Length == 0
                    ? ""
                    : "(" + string.Join(",", i.Types.OrderBy(t => t, StringComparer.Ordinal)) + ")";
                return $"{alias}=>{i.Module}{types}";
            })
            .OrderBy(s => s, StringComparer.Ordinal);
        return XxHash64(Encoding.UTF8.GetBytes(string.Join(";", entries)));
    }

    private static ulong ImportFingerprint(ParsedModule module)
    {
        var imports = VariantDomains.TryModuleSyntax(module)?.Imports ?? [];
        var entries = imports
            .Select(i =>
            {
                var path = i.ModulePath ?? "";
                var alias = string.IsNullOrEmpty(i.Alias)
                    ? path.Split('.').Last()
                    : i.Alias!;
                var types = i.TypeList.Count == 0
                    ? ""
                    : "(" + string.Join(",", i.TypeList.OrderBy(t => t, StringComparer.Ordinal)) + ")";
                return $"{alias}=>{path}{types}";
            })
            .OrderBy(s => s, StringComparer.Ordinal);
        return XxHash64(Encoding.UTF8.GetBytes(string.Join(";", entries)));
    }

    internal static string? DeclName(BoundDecl decl) => decl switch
    {
        BoundFunctionDecl or BoundShapeDecl or BoundEntityDecl or BoundUnionDecl
            or BoundEnumDecl or BoundErrorDecl or BoundTraitDecl or BoundTypeAliasDecl or BoundConstDecl => decl.Name,
        _ => null,
    };

    internal static string? DeclName(DeclarationSyntax decl) => decl switch
    {
        FunctionDeclarationSyntax or ShapeDeclarationSyntax or EntityDeclarationSyntax or UnionDeclarationSyntax
            or EnumDeclarationSyntax or ErrorDeclarationSyntax or TraitDeclarationSyntax or TypeAliasDeclarationSyntax
            or ConstDeclarationSyntax => decl.Name,
        _ => null,
    };

}
