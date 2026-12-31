using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static partial class LogicHasher
{
    private static readonly ConditionalWeakTable<ModuleAnalysis, BoundModule> AnalysisBoundCache = new();

    private sealed class SourceHashes : Dictionary<string, ulong>
    {
        internal ParsedModule[] Modules { get; }
        internal Dictionary<string, ParsedModule>? ModulesByName { get; }
        internal ModuleAnalysisSet? AnalysisSet { get; }
        internal ConcurrentDictionary<string, ModuleAnalysis> Analyses { get; } = new(StringComparer.Ordinal);
        internal ConcurrentDictionary<string, BoundModule> BoundModules { get; } = new(StringComparer.Ordinal);

        internal SourceHashes(Dictionary<string, ulong> values, IReadOnlyList<ParsedModule> modules, ModuleAnalysisSet? analysisSet = null)
            : base(values, StringComparer.Ordinal)
        {
            Modules = modules.ToArray();
            AnalysisSet = analysisSet is not null && analysisSet.CoversExactModuleSet(Modules) ? analysisSet : null;
            if (Modules.Length > 0)
            {
                var byName = new Dictionary<string, ParsedModule>(Modules.Length, StringComparer.Ordinal);
                for (var i = 0; i < Modules.Length; i++)
                    if (!byName.ContainsKey(Modules[i].Name))
                        byName[Modules[i].Name] = Modules[i];
                ModulesByName = byName;
            }
        }

        internal SourceHashes(Dictionary<string, ulong> values, IReadOnlyList<BoundModule> modules)
            : base(values, StringComparer.Ordinal)
        {
            for (var i = 0; i < modules.Count; i++)
            {
                var bound = modules[i];
                Analyses.TryAdd(bound.Name, bound.Analysis);
                BoundModules.TryAdd(bound.Name, bound);
            }
            Modules = [];
        }
    }

    private static BoundModule BoundOf(ModuleAnalysis analysis) =>
        AnalysisBoundCache.GetValue(analysis, static a => HirBinder.BindOver(a.Module, a));

    private static ulong FoldBoundReferences(ulong seed, BoundNode block, string self, SourceHashes hashes)
    {
        if (BoundFor(self, hashes) is not { } bound) return seed;
        var references = new HashSet<string>(StringComparer.Ordinal);
        CollectBoundReferences(block, bound.Analysis, references);
        return FoldQualified(seed, references, self, hashes);
    }

    /// <summary>The bound module that declares <paramref name="self"/>, or null when none does.</summary>
    private static BoundModule? BoundFor(string self, SourceHashes hashes)
    {
        var lastDot = self.LastIndexOf('.');
        if (lastDot > 0)
        {
            var prefix = self.Substring(0, lastDot);
            if (hashes.BoundModules.TryGetValue(prefix, out var fastBound))
                return fastBound;
            if (hashes.ModulesByName is { } byName && byName.TryGetValue(prefix, out var fastModule))
                return GetOrBind(fastModule, hashes);
        }
        if (hashes.Modules.Length == 0)
        {
            BoundModule? best = null;
            foreach (var bound in hashes.BoundModules.Values)
            {
                if (IsModulePrefix(self, bound.Name) && (best is null || bound.Name.Length > best.Name.Length))
                    best = bound;
            }
            return best;
        }
        ParsedModule? module = null;
        for (var i = 0; i < hashes.Modules.Length; i++)
        {
            var candidate = hashes.Modules[i];
            if (IsModulePrefix(self, candidate.Name) && (module is null || candidate.Name.Length > module.Name.Length))
                module = candidate;
        }
        return module is null ? null : GetOrBind(module, hashes);
    }

    private static bool IsModulePrefix(string self, string moduleName) =>
        self.Length > moduleName.Length
        && self[moduleName.Length] == '.'
        && self.StartsWith(moduleName, StringComparison.Ordinal);

    private static BoundModule GetOrBind(ParsedModule module, SourceHashes hashes) =>
        hashes.BoundModules.GetOrAdd(module.Name, name =>
        {
            if (hashes.AnalysisSet is { } set)
            {
                if (set.TryGetBound(module) is { } existingBound)
                {
                    hashes.Analyses.TryAdd(name, existingBound.Analysis);
                    return existingBound;
                }
                if (set.TryFor(module) is { } existingAnalysis)
                {
                    hashes.Analyses.TryAdd(name, existingAnalysis);
                    return BoundOf(existingAnalysis);
                }
            }
            var analysis = hashes.Analyses.GetOrAdd(name, _ => ModuleAnalysis.Build(module, hashes.Modules));
            return BoundOf(analysis);
        });

    private static ulong FoldQualified(ulong seed, HashSet<string> references, string self, IReadOnlyDictionary<string, ulong> hashes)
    {
        foreach (var name in references.OrderBy(name => name, StringComparer.Ordinal))
            if (name != self && hashes.TryGetValue(name, out var hash)) seed = Combine(seed, hash);
        return seed;
    }

    internal static ModuleAnalysisSet ReferenceAnalyses(IReadOnlyList<ParsedModule> modules) =>
        ModuleAnalysisSet.Build(Written(modules));

    internal static HashSet<string> ExecutableReferences(BoundNode node, ModuleAnalysis analysis)
    {
        var references = new HashSet<string>(StringComparer.Ordinal);
        new HirForm(analysis, new StringBuilder(256), references).Node(node);
        return references;
    }

    internal static HashSet<string> BoundReferences(BoundNode node, ModuleAnalysis analysis)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        if (analysis is null) throw new ArgumentNullException(nameof(analysis));
        var references = new HashSet<string>(StringComparer.Ordinal);
        if (node is BoundVerifyRow { Query: not null } row)
        {
            // Mutation checks need the dependencies of the oracle apart from the query it judges.
            foreach (var input in row.Inputs.Skip(1)) CollectBoundReferences(input.Value, analysis, references, includeSlotLandings: false);
            CollectBoundReferences(row.Expectation, analysis, references, includeSlotLandings: false);
        }
        else
            CollectBoundReferences(node, analysis, references);
        return references;
    }

    /// <summary>The declarations that <paramref name="nodes"/> refer to, with each named example and each transition as
    /// <c>Module.Owner.Name</c>.</summary>
    internal static HashSet<string> NamedReferences(IEnumerable<BoundNode> nodes, ModuleAnalysis analysis)
    {
        var references = new HashSet<string>(StringComparer.Ordinal);
        var form = new HirForm(analysis, new StringBuilder(256), references) { NamesMembers = true };
        foreach (var node in nodes) form.Node(node);
        return references;
    }

    internal static HashSet<string> NamedReferences(BoundType? type)
    {
        var references = new HashSet<string>(StringComparer.Ordinal);
        AddDeclaredType(type, references);
        return references;
    }

    /// <summary>Adds the declarations <paramref name="root"/> and every node below it refer to, specification
    /// blocks included, as the typing of <paramref name="analysis"/> resolves them.</summary>
    private static void CollectBoundReferences(BoundNode root, ModuleAnalysis analysis, HashSet<string> references, bool includeSlotLandings = true,
        HashSet<string>? examples = null)
    {
        var form = new HirForm(analysis, new StringBuilder(256), references, includeSlotLandings: includeSlotLandings && root is not BoundVerifyRow)
        {
            ExampleOwners = examples,
        };
        form.Node(root);
        if (root is BoundDecl declaration)
        {
            form.Specification(declaration);
        }
        else if (root is BoundTransitions transitions)
        {
            foreach (var verify in transitions.Verify)
                form.Node(verify);
            foreach (var forall in transitions.Forall)
                form.Node(forall);
        }
    }
}
