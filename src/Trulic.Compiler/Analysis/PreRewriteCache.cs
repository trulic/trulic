using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal sealed record PreRewriteResolutions(
    IReadOnlyDictionary<SourceLocation, BareVariantValue> BareVariants,
    IReadOnlyDictionary<SourceLocation, string> BareConstructions,
    IReadOnlyDictionary<SourceLocation, GuardedPaths.Expansion> GuardedPaths,
    ModuleDecl? FirstRewrittenWithSymbols = null,
    bool FirstRewrittenCodeGenPathSensitive = true);

internal static class PreRewriteCache
{
    private const int PerModule = 8;

    private static readonly ConditionalWeakTable<ModuleDecl, List<ResolutionEntry>> ResolutionsByModule = new();
    private static readonly ConditionalWeakTable<ModuleDecl, List<RewriteEntry>> DefaultRewritesByModule = new();

    private sealed record ResolutionEntry(ModuleDecl[] Scope, PreRewriteResolutions Value);
    private sealed record RewriteEntry(ModuleDecl[] Scope, ModuleDecl Value);

    internal static PreRewriteResolutions Resolve(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        SymbolTable? existingTable = null)
    {
        var lookup = moduleLookup
            ?? (allModules is not null ? UfcsRewriter.BuildModuleLookup(allModules) : null);
        var scope = NormalizeScope(module, allModules, lookup);

        if (TryGet(ResolutionsByModule, module, scope, static e => e.Scope, out var cached))
            return cached.Value;

        var computed = ComputeResolutions(module, scope, lookup, calleeEmits, existingTable);
        return Keep(ResolutionsByModule, module, scope, static e => e.Scope,
            new ResolutionEntry(scope, computed)).Value;
    }

    internal static PreRewriteResolutions ComputeUncached(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        SymbolTable? existingTable = null,
        ModuleAnalysis? baseModuleAnalysis = null,
        FunctionDecl? replacedFunction = null,
        bool paramsPermuted = false,
        int onlyDeclarationIndex = -1)
    {
        var lookup = moduleLookup
            ?? (allModules is not null ? UfcsRewriter.BuildModuleLookup(allModules) : null);
        var scope = NormalizeScope(module, allModules, lookup);
        return ComputeResolutions(
            module, scope, lookup, calleeEmits, existingTable, baseModuleAnalysis, replacedFunction, paramsPermuted,
            onlyDeclarationIndex);
    }

    internal static void CarryOver(
        ModuleDecl from,
        IReadOnlyList<ModuleDecl> fromModules,
        ModuleDecl to,
        IReadOnlyList<ModuleDecl> toModules)
    {
        if (ReferenceEquals(from, to)) return;
        var fromScope = NormalizeScope(from, fromModules, null);
        if (!TryGet(ResolutionsByModule, from, fromScope, static e => e.Scope, out var cached))
            return;
        var toScope = NormalizeScope(to, toModules, null);
        Keep(ResolutionsByModule, to, toScope, static e => e.Scope,
            new ResolutionEntry(toScope, cached.Value with { FirstRewrittenWithSymbols = null }));
    }

    internal static ModuleDecl GetOrAddDefaultRewrite(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        Func<ModuleDecl> build)
    {
        var scope = NormalizeScope(module, allModules, moduleLookup);
        if (TryGet(DefaultRewritesByModule, module, scope, static e => e.Scope, out var cached))
            return cached.Value;

        var built = build();
        return Keep(DefaultRewritesByModule, module, scope, static e => e.Scope,
            new RewriteEntry(scope, built)).Value;
    }

    private static PreRewriteResolutions ComputeResolutions(
        ModuleDecl module,
        ModuleDecl[] scope,
        IReadOnlyDictionary<string, ModuleDecl>? lookup,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        SymbolTable? existingTable,
        ModuleAnalysis? baseModuleAnalysis = null,
        FunctionDecl? replacedFunction = null,
        bool paramsPermuted = false,
        int onlyDeclarationIndex = -1)
    {
        var scanModule = onlyDeclarationIndex >= 0
            ? module with { Declarations = [module.Declarations[onlyDeclarationIndex]] }
            : module;
        var hasBareVariants = TypeChecker.HasBareVariantCandidate(scanModule, scope, lookup, baseModuleAnalysis);
        var hasBareConstructs = BareConstructions.HasCandidates(scanModule);
        var guardedCandidates = GuardedPaths.FindCandidates(scanModule, scope);

        if (!hasBareVariants && !hasBareConstructs && guardedCandidates.Count == 0)
        {
            return new PreRewriteResolutions(
                BareVariants.None, BareConstructions.None, GuardedPaths.None);
        }

        var table = existingTable ?? BuildSymbolTable(module, lookup);
        var preAnalysis = baseModuleAnalysis?.WithRewrittenSingleFunction(module, scope, replacedFunction, paramsPermuted);
        var firstRewritten = UfcsRewriter.RewriteModuleWithAnalysis(
            module, table, allModules: scope, moduleLookup: lookup,
            calleeEmits: calleeEmits,
            precomputedAnalysis: preAnalysis,
            onlyDeclarationIndex: onlyDeclarationIndex);
        var firstCodeGenSensitive = UfcsRewriter.LastRewriteWasCodeGenPathSensitive;
        var scopeWithFirst = ReplaceInScope(scope, module, firstRewritten);
        var firstAnalysis = baseModuleAnalysis is not null
            ? baseModuleAnalysis.WithRewrittenSingleFunction(firstRewritten, scopeWithFirst, replacedFunction, paramsPermuted)
            : ModuleAnalysis.Build(firstRewritten, scopeWithFirst);

        var firstScanMod = onlyDeclarationIndex >= 0
            ? firstRewritten with { Declarations = [firstRewritten.Declarations[onlyDeclarationIndex]] }
            : firstRewritten;

        var bareVariants = hasBareVariants
            ? BareVariants.Read(firstScanMod, firstAnalysis)
            : BareVariants.None;

        var guarded = guardedCandidates.Count > 0
            ? GuardedPaths.Typed(firstScanMod, firstAnalysis, guardedCandidates)
            : GuardedPaths.None;

        IReadOnlyDictionary<SourceLocation, string> bareConstructs;
        if (!hasBareConstructs)
        {
            bareConstructs = BareConstructions.None;
        }
        else if (bareVariants.Count == 0)
        {
            bareConstructs = BareConstructions.Read(firstScanMod, scanModule, firstAnalysis);
        }
        else
        {
            var secondRewritten = UfcsRewriter.RewriteModuleWithAnalysis(
                module, table, allModules: scope, moduleLookup: lookup,
                calleeEmits: calleeEmits,
                bareVariantValues: bareVariants,
                precomputedAnalysis: preAnalysis,
                onlyDeclarationIndex: onlyDeclarationIndex);
            var scopeWithSecond = ReplaceInScope(scope, module, secondRewritten);
            var secondAnalysis = baseModuleAnalysis is not null
                ? baseModuleAnalysis.WithRewrittenSingleFunction(secondRewritten, scopeWithSecond, replacedFunction, paramsPermuted)
                : ModuleAnalysis.Build(secondRewritten, scopeWithSecond);
            var secondScanMod = onlyDeclarationIndex >= 0
                ? secondRewritten with { Declarations = [secondRewritten.Declarations[onlyDeclarationIndex]] }
                : secondRewritten;
            bareConstructs = BareConstructions.Read(secondScanMod, scanModule, secondAnalysis);
        }

        var reusableFirst = bareVariants.Count == 0 && bareConstructs.Count == 0 && guarded.Count == 0
            ? firstRewritten
            : null;
        return new PreRewriteResolutions(
            bareVariants, bareConstructs, guarded, reusableFirst,
            reusableFirst is null || firstCodeGenSensitive);
    }

    internal static SymbolTable BuildSymbolTable(
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl>? lookup)
    {
        var table = new SymbolTable(module.Name);
        table.Register(module);
        if (lookup is not null)
        {
            foreach (var import in module.Imports)
            {
                if (string.Equals(import.ModulePath, module.Name, StringComparison.Ordinal)
                    || !lookup.TryGetValue(import.ModulePath, out var imported))
                {
                    continue;
                }
                var source = new SymbolTable(imported.Name);
                source.Register(imported);
                table.ImportFrom(source, import);
            }
        }
        return table;
    }

    private static ModuleDecl[] NormalizeScope(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? lookup)
    {
        IReadOnlyList<ModuleDecl> raw = allModules
            ?? (lookup is not null ? lookup.Values.ToArray() : (IReadOnlyList<ModuleDecl>)[module]);
        for (var i = 0; i < raw.Count; i++)
        {
            if (ReferenceEquals(raw[i], module))
                return raw is ModuleDecl[] arr ? arr : raw.ToArray();
        }
        var result = new List<ModuleDecl>(raw.Count + 1) { module };
        for (var i = 0; i < raw.Count; i++)
            if (!string.Equals(raw[i].Name, module.Name, StringComparison.Ordinal))
                result.Add(raw[i]);
        return result.ToArray();
    }

    private static ModuleDecl[] ReplaceInScope(ModuleDecl[] scope, ModuleDecl original, ModuleDecl replacement)
    {
        var updated = new ModuleDecl[scope.Length];
        for (var i = 0; i < scope.Length; i++)
            updated[i] = ReferenceEquals(scope[i], original) ? replacement : scope[i];
        return updated;
    }

    private static bool TryGet<TEntry>(
        ConditionalWeakTable<ModuleDecl, List<TEntry>> table,
        ModuleDecl module,
        ModuleDecl[] scope,
        Func<TEntry, ModuleDecl[]> scopeOf,
        out TEntry hit) where TEntry : class
    {
        if (table.TryGetValue(module, out var entries))
        {
            lock (entries)
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    if (SameModules(scopeOf(entries[i]), scope))
                    {
                        hit = entries[i];
                        if (i > 0)
                        {
                            entries.RemoveAt(i);
                            entries.Insert(0, hit);
                        }
                        return true;
                    }
                }
            }
        }
        hit = null!;
        return false;
    }

    private static TEntry Keep<TEntry>(
        ConditionalWeakTable<ModuleDecl, List<TEntry>> table,
        ModuleDecl module,
        ModuleDecl[] scope,
        Func<TEntry, ModuleDecl[]> scopeOf,
        TEntry created) where TEntry : class
    {
        var entries = table.GetValue(module, static _ => []);
        lock (entries)
        {
            for (var i = 0; i < entries.Count; i++)
                if (SameModules(scopeOf(entries[i]), scope))
                    return entries[i];
            entries.Insert(0, created);
            if (entries.Count > PerModule)
                entries.RemoveRange(PerModule, entries.Count - PerModule);
            return created;
        }
    }

    private static bool SameModules(ModuleDecl[] a, ModuleDecl[] b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
            if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }
}
