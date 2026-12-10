using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public record AnalysisResult(
    SymbolTable SymbolTable,
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics,
    IReadOnlyList<ModuleDecl> Modules)
{
    internal ModuleAnalysisSet? Analyses { get; init; }

    internal IReadOnlyList<IReadOnlyList<PreconditionRewrite>>? PreconditionRewrites { get; init; }

    /// <summary>The modules as the caller passed them to the analysis, before any rewrite.</summary>
    internal IReadOnlyList<ModuleDecl>? Inputs { get; init; }

    private sealed record HirCache(IReadOnlyList<ModuleDecl> Inputs, IReadOnlyList<Hir.BoundModule> Bound);

    private HirCache? _hir;

    /// <summary>The typed IR the analysis bound and ran its passes over, one per module the caller passed.</summary>
    internal IReadOnlyList<Hir.BoundModule>? Bound { get; init; }

    /// <summary>The typed IR of each module the caller passed, in order, bound over the same set and built once for
    /// this result.</summary>
    internal IReadOnlyList<Hir.BoundModule> Hir
    {
        get
        {
            var inputs = Inputs ?? Modules;
            if (Bound is { } bound && ReferenceEquals(inputs, Inputs) && bound.Count == inputs.Count)
                return bound;
            var built = System.Threading.Volatile.Read(ref _hir);
            if (built is not null && ReferenceEquals(built.Inputs, inputs))
                return built.Bound;
            var fresh = new HirCache(inputs, Trulic.Compiler.Hir.HirBinder.Bind(this, inputs));
            var raced = System.Threading.Interlocked.CompareExchange(ref _hir, fresh, built);
            return !ReferenceEquals(raced, built) && raced is not null && ReferenceEquals(raced.Inputs, inputs)
                ? raced.Bound
                : fresh.Bound;
        }
    }
}

public record ModuleDiagnostic(string? ModuleName, Diagnostic Diagnostic);

public sealed class SemanticAnalyzer
{
    public static AnalysisResult Analyze(
        IReadOnlyList<ModuleDecl> modules,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? modulePaths = null,
        string? configDirectory = null) =>
        AnalyzeCore(modules, config, modulePaths, configDirectory, preconditionAdvice: true);

    internal static AnalysisResult AnalyzeWithoutPreconditionAdvice(IReadOnlyList<ModuleDecl> modules) =>
        AnalyzeCore(modules, null, null, null, preconditionAdvice: false);

    internal static AnalysisResult AnalyzeForMutation(
        IReadOnlyList<ModuleDecl> modules,
        Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? modulePaths,
        string? configDirectory) =>
        AnalyzeCore(modules, config, modulePaths, configDirectory, preconditionAdvice: PreconditionAdviceCanReject(config));

    private static bool PreconditionAdviceCanReject(Config.TrulicProjectConfig? config) =>
        config is not null && (
            (config.Diagnostics.TryGetValue(DiagnosticCodes.IfRejectShouldBePrecondition, out var s1) && s1 == Config.ConfigSeverityOverride.Error)
            || (config.Diagnostics.TryGetValue(DiagnosticCodes.LetBoundIfRejectShouldBePrecondition, out var s2) && s2 == Config.ConfigSeverityOverride.Error)
            || (config.Diagnostics.TryGetValue(DiagnosticCodes.CompoundIfRejectShouldBePrecondition, out var s3) && s3 == Config.ConfigSeverityOverride.Error)
            || (config.Diagnostics.TryGetValue(DiagnosticCodes.IfRejectChainShouldBePreconditions, out var s4) && s4 == Config.ConfigSeverityOverride.Error));

    internal sealed class ScopeMutationContext
    {
        internal bool CanUseFastPath { get; }
        internal Config.TrulicProjectConfig? Config { get; }
        internal ModuleDecl[] RawModules { get; }
        internal ModuleDecl[] BaselineModules { get; }
        internal Dictionary<string, SymbolTable> BaselineTables { get; }
        internal HashSet<(string Module, string Name)> InjectedErrors { get; }
        internal IReadOnlyDictionary<string, ModuleDecl> BaselineModuleLookup { get; }
        internal IReadOnlyDictionary<(string Module, string Function), bool> BaselineCalleeEmits { get; }
        internal CallGraph? BaselineCallGraph { get; }
        internal HashSet<string> EventUnions { get; }
        internal bool EventUnionsKnown { get; }
        internal IReadOnlyList<string> GovernedUnions { get; }
        internal bool[] ModuleCanReachEmit { get; }
        internal Naming.EmitContext? EmitContext { get; }
        private readonly ModuleAnalysis?[] _baselineAnalyses;
        private readonly object?[] _visibleAliases;
        private readonly object[] _moduleLocks;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(int ModuleIndex, int DeclIndex), System.Lazy<BaselineRewrittenEntry>> _baselineRewritten = new();

        internal sealed record BaselineRewrittenEntry(
            FunctionDecl RewrittenFunction,
            ModuleAnalysis RewrittenAnalysis,
            bool CodeGenPathSensitive);

        internal ScopeMutationContext(
            bool canUseFastPath,
            Config.TrulicProjectConfig? config,
            ModuleDecl[] rawModules,
            ModuleDecl[] baselineModules,
            Dictionary<string, SymbolTable> baselineTables,
            HashSet<(string Module, string Name)> injectedErrors,
            IReadOnlyDictionary<string, ModuleDecl> baselineModuleLookup,
            IReadOnlyDictionary<(string Module, string Function), bool> baselineCalleeEmits,
            CallGraph? baselineCallGraph,
            HashSet<string> eventUnions,
            bool eventUnionsKnown,
            IReadOnlyList<string> governedUnions,
            bool[] moduleCanReachEmit,
            Naming.EmitContext? emitContext)
        {
            CanUseFastPath = canUseFastPath;
            Config = config;
            RawModules = rawModules;
            BaselineModules = baselineModules;
            BaselineTables = baselineTables;
            InjectedErrors = injectedErrors;
            BaselineModuleLookup = baselineModuleLookup;
            BaselineCalleeEmits = baselineCalleeEmits;
            BaselineCallGraph = baselineCallGraph;
            EventUnions = eventUnions;
            EventUnionsKnown = eventUnionsKnown;
            GovernedUnions = governedUnions;
            ModuleCanReachEmit = moduleCanReachEmit;
            EmitContext = emitContext;
            _baselineAnalyses = new ModuleAnalysis?[baselineModules.Length];
            _visibleAliases = new object?[baselineModules.Length];
            _moduleLocks = new object[baselineModules.Length];
            for (var i = 0; i < _moduleLocks.Length; i++) _moduleLocks[i] = new object();
        }

        internal ModuleAnalysis GetBaselineAnalysis(int moduleIndex)
        {
            var existing = System.Threading.Volatile.Read(ref _baselineAnalyses[moduleIndex]);
            if (existing is not null) return existing;
            lock (_moduleLocks[moduleIndex])
            {
                existing = _baselineAnalyses[moduleIndex];
                if (existing is not null) return existing;
                var built = ModuleAnalysis.Build(BaselineModules[moduleIndex], BaselineModules);
                System.Threading.Volatile.Write(ref _baselineAnalyses[moduleIndex], built);
                return built;
            }
        }

        internal NumericNarrowingAnalyzer.VisibleAliases GetVisibleAliases(int moduleIndex)
        {
            var existing = System.Threading.Volatile.Read(ref _visibleAliases[moduleIndex]);
            if (existing is NumericNarrowingAnalyzer.VisibleAliases hit) return hit;
            lock (_moduleLocks[moduleIndex])
            {
                existing = _visibleAliases[moduleIndex];
                if (existing is NumericNarrowingAnalyzer.VisibleAliases hit2) return hit2;
                var built = NumericNarrowingAnalyzer.VisibleAliases.For(BaselineModules[moduleIndex], BaselineModules);
                System.Threading.Volatile.Write(ref _visibleAliases[moduleIndex], built);
                return built;
            }
        }

        internal BaselineRewrittenEntry GetBaselineRewritten(int moduleIndex, int declIndex)
        {
            var lazy = _baselineRewritten.GetOrAdd(
                (moduleIndex, declIndex),
                key => new System.Lazy<BaselineRewrittenEntry>(
                    () => BuildBaselineRewritten(key.ModuleIndex, key.DeclIndex),
                    System.Threading.LazyThreadSafetyMode.ExecutionAndPublication));
            return lazy.Value;
        }

        private BaselineRewrittenEntry BuildBaselineRewritten(int moduleIndex, int declIndex)
        {
            var baseMod = BaselineModules[moduleIndex];
            var baseAnalysis = GetBaselineAnalysis(moduleIndex);
            var targetFn = ((FunctionDecl)baseMod.Declarations[declIndex]) with
            {
                VerifyBlocks = System.Array.Empty<VerifyBlock>(),
                ForallBlocks = System.Array.Empty<ForallBlock>(),
            };
            var skelDecls = new AstNode[baseMod.Declarations.Count];
            for (var d = 0; d < skelDecls.Length; d++)
            {
                skelDecls[d] = d == declIndex
                    ? targetFn
                    : StripDeclarationForFastAnalysis(baseMod.Declarations[d]);
            }
            var skelMod = baseMod with { Declarations = skelDecls };
            var skelModules = (ModuleDecl[])BaselineModules.Clone();
            skelModules[moduleIndex] = skelMod;
            var skelLookup = new Dictionary<string, ModuleDecl>(BaselineModuleLookup.Count, System.StringComparer.Ordinal);
            foreach (var kv in BaselineModuleLookup) skelLookup[kv.Key] = kv.Value;
            skelLookup[skelMod.Name] = skelMod;
            var skelTable = BaselineTables[skelMod.Name].CloneWithReplacedModuleFunctions(skelMod);

            var pre = PreRewriteCache.ComputeUncached(
                skelMod, skelModules, skelLookup, BaselineCalleeEmits, skelTable,
                baseModuleAnalysis: baseAnalysis, replacedFunction: targetFn, paramsPermuted: false,
                onlyDeclarationIndex: declIndex);
            ModuleDecl rewrittenMod;
            bool codeGenSensitive;
            if (pre.FirstRewrittenWithSymbols is { } firstRewritten)
            {
                rewrittenMod = firstRewritten;
                codeGenSensitive = pre.FirstRewrittenCodeGenPathSensitive;
            }
            else
            {
                var preAnalysis = baseAnalysis.WithRewrittenSingleFunction(skelMod, skelModules, targetFn, paramsPermuted: false);
                rewrittenMod = UfcsRewriter.RewriteModuleWithAnalysis(
                    skelMod, skelTable, allModules: skelModules, moduleLookup: skelLookup,
                    calleeEmits: BaselineCalleeEmits,
                    bareVariantValues: pre.BareVariants,
                    bareConstructions: pre.BareConstructions,
                    guardedPaths: pre.GuardedPaths,
                    precomputedAnalysis: preAnalysis,
                    onlyDeclarationIndex: declIndex,
                    out codeGenSensitive);
            }
            var rewrittenFn = (FunctionDecl)rewrittenMod.Declarations[declIndex];
            var rewrittenModules = (ModuleDecl[])BaselineModules.Clone();
            rewrittenModules[moduleIndex] = rewrittenMod;
            var rewrittenAnalysis = baseAnalysis.WithRewrittenSingleFunction(
                rewrittenMod, rewrittenModules, rewrittenFn, paramsPermuted: false);
            _ = rewrittenAnalysis.Typed;

            return new BaselineRewrittenEntry(rewrittenFn, rewrittenAnalysis, codeGenSensitive);
        }
    }

    internal static ScopeMutationContext CreateScopeMutationContext(
        IReadOnlyList<ModuleDecl> modules,
        Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? modulePaths,
        string? configDirectory)
    {
        var emptyTables = new Dictionary<string, SymbolTable>(0);
        var emptyInjected = new HashSet<(string Module, string Name)>();
        var emptyLookup = new Dictionary<string, ModuleDecl>(0, System.StringComparer.Ordinal);
        var emptyCalleeEmits = new Dictionary<(string Module, string Function), bool>(0);
        var emptyEvents = new HashSet<string>(System.StringComparer.Ordinal);
        ScopeMutationContext Disabled() => new(false, config, System.Array.Empty<ModuleDecl>(),
            System.Array.Empty<ModuleDecl>(), emptyTables, emptyInjected, emptyLookup, emptyCalleeEmits, null,
            emptyEvents, true, System.Array.Empty<string>(), System.Array.Empty<bool>(), null);

        if (PreconditionAdviceCanReject(config))
            return Disabled();

        var (resolvedModules, identityDiagnostics) =
            ModuleIdentityResolver.Resolve(modules, modulePaths ?? System.Array.Empty<string>(), config, configDirectory);
        if (identityDiagnostics.Count > 0 || resolvedModules.Count != modules.Count)
            return Disabled();

        var seenNames = new HashSet<string>(System.StringComparer.Ordinal);
        var hasTransitions = false;
        for (var i = 0; i < resolvedModules.Count; i++)
        {
            var m = resolvedModules[i];
            if (!ReferenceEquals(m, modules[i]) || !seenNames.Add(m.Name))
                return Disabled();
            foreach (var d in m.Declarations)
            {
                if (d is ProjectionDecl or TagDecl)
                    return Disabled();
                if (d is ShapeDecl { Transitions: not null }
                    || d is EntityDecl { Transitions: not null }
                    || d is UnionDecl { Transitions: not null })
                {
                    hasTransitions = true;
                }
            }
        }

        var rawArray = new ModuleDecl[resolvedModules.Count];
        for (var i = 0; i < resolvedModules.Count; i++)
            rawArray[i] = resolvedModules[i];

        IReadOnlyList<ModuleDecl> expandedModules = resolvedModules;
        if (hasTransitions)
        {
            if (TransitionDecoration.Check(resolvedModules).Count > 0)
                return Disabled();
            expandedModules = TransitionDecoration.Expand(resolvedModules);
            if (expandedModules.Count != resolvedModules.Count)
                return Disabled();
            for (var i = 0; i < expandedModules.Count; i++)
            {
                if (expandedModules[i].Declarations.Count != resolvedModules[i].Declarations.Count)
                    return Disabled();
            }
        }

        if (InlineRejectionClash.Spans(expandedModules).Count > 0)
            return Disabled();

        var baselineCalleeEmits = ModuleVisibility.BuildCalleeEmits(expandedModules);
        var emittingModules = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var kv in baselineCalleeEmits)
        {
            if (kv.Value)
                emittingModules.Add(kv.Key.Module);
        }

        var moduleCanReachEmit = new bool[expandedModules.Count];
        if (emittingModules.Count > 0)
        {
            var changed = true;
            while (changed)
            {
                changed = false;
                for (var i = 0; i < expandedModules.Count; i++)
                {
                    if (moduleCanReachEmit[i]) continue;
                    var mod = expandedModules[i];
                    if (emittingModules.Contains(mod.Name)
                        || mod.Imports.Any(imp => emittingModules.Contains(imp.ModulePath)))
                    {
                        moduleCanReachEmit[i] = true;
                        emittingModules.Add(mod.Name);
                        changed = true;
                    }
                }
            }
        }

        var injectedErrors = ExternContracts.InjectedErrors(expandedModules);
        var tables = new Dictionary<string, SymbolTable>(expandedModules.Count, System.StringComparer.Ordinal);
        foreach (var module in expandedModules)
        {
            var table = new SymbolTable(module.Name);
            table.ShareInjectedErrors(injectedErrors);
            table.Register(module);
            tables[module.Name] = table;
        }
        foreach (var module in expandedModules)
        {
            var table = tables[module.Name];
            foreach (var import in module.Imports)
            {
                if (string.Equals(import.ModulePath, module.Name, System.StringComparison.Ordinal))
                    continue;
                if (tables.TryGetValue(import.ModulePath, out var sourceTable))
                    table.ImportFrom(sourceTable, import);
            }
        }

        var moduleLookup = ModuleVisibility.BuildModuleLookup(expandedModules);
        var callGraph = CallGraph.Build(expandedModules);
        var baselineArray = new ModuleDecl[expandedModules.Count];
        for (var i = 0; i < expandedModules.Count; i++)
            baselineArray[i] = expandedModules[i];

        var governedUnions = hasTransitions
            ? TransitionOwnership.Governors(baselineArray).Keys.ToList()
            : (IReadOnlyList<string>)System.Array.Empty<string>();
        var eventUnions = emptyEvents;
        var eventUnionsKnown = true;
        if (emittingModules.Count > 0)
        {
            var baselineRewritten = new ModuleDecl[baselineArray.Length];
            for (var i = 0; i < baselineArray.Length; i++)
                baselineRewritten[i] = UfcsRewriter.RewriteModule(
                    baselineArray[i], tables[baselineArray[i].Name], allModules: baselineArray,
                    moduleLookup: moduleLookup, calleeEmits: baselineCalleeEmits);
            var baselineAnalysisSet = ModuleAnalysisSet.Build(baselineRewritten);
            eventUnions = IntentInferrer.InferEventUnionNames(
                baselineRewritten, baselineAnalysisSet.For, out eventUnionsKnown);
        }

        var emitContext = Naming.EmitContext.Build(baselineArray);
        return new ScopeMutationContext(
            true, config, rawArray, baselineArray, tables, injectedErrors, moduleLookup, baselineCalleeEmits,
            callGraph, eventUnions, eventUnionsKnown, governedUnions, moduleCanReachEmit, emitContext);
    }

    internal static bool TryAnalyzeSingleFunctionMutation(
        ScopeMutationContext context,
        int changedModuleIndex,
        ModuleDecl variantModule,
        out IReadOnlyList<Diagnostic> diagnostics,
        out ModuleAnalysisSet? precomputedAnalyses) =>
        TryAnalyzeSingleFunctionMutation(
            context, changedModuleIndex, variantModule,
            out diagnostics, out precomputedAnalyses, out _, out _, out _);

    internal static bool TryAnalyzeSingleFunctionMutation(
        ScopeMutationContext context,
        int changedModuleIndex,
        ModuleDecl variantModule,
        out IReadOnlyList<Diagnostic> diagnostics,
        out ModuleAnalysisSet? precomputedAnalyses,
        out PreRewriteResolutions? preResolutions,
        out FunctionDecl? rewrittenFunction,
        out ModuleAnalysis? rewrittenAnalysis) =>
        TryAnalyzeSingleFunctionMutationCore(
            context, changedModuleIndex, variantModule, allowMatchReduction: true,
            out diagnostics, out precomputedAnalyses, out preResolutions, out rewrittenFunction, out rewrittenAnalysis);

    private static bool TryAnalyzeSingleFunctionMutationCore(
        ScopeMutationContext context,
        int changedModuleIndex,
        ModuleDecl variantModule,
        bool allowMatchReduction,
        out IReadOnlyList<Diagnostic> diagnostics,
        out ModuleAnalysisSet? precomputedAnalyses,
        out PreRewriteResolutions? preResolutions,
        out FunctionDecl? rewrittenFunction,
        out ModuleAnalysis? rewrittenAnalysis)
    {
        diagnostics = System.Array.Empty<Diagnostic>();
        precomputedAnalyses = null;
        preResolutions = null;
        rewrittenFunction = null;
        rewrittenAnalysis = null;
        if (!context.CanUseFastPath
            || (uint)changedModuleIndex >= (uint)context.BaselineModules.Length
            || context.ModuleCanReachEmit[changedModuleIndex])
            return false;

        var rawMod = context.RawModules[changedModuleIndex];
        var baseMod = context.BaselineModules[changedModuleIndex];
        if (rawMod.IsExtern
            || !string.Equals(rawMod.Name, variantModule.Name, System.StringComparison.Ordinal)
            || rawMod.IsExtern != variantModule.IsExtern
            || rawMod.Imports.Count != variantModule.Imports.Count
            || rawMod.ImplPaths.Count != variantModule.ImplPaths.Count
            || rawMod.Declarations.Count != variantModule.Declarations.Count)
            return false;

        for (var i = 0; i < rawMod.Imports.Count; i++)
            if (!Equals(rawMod.Imports[i], variantModule.Imports[i])) return false;
        for (var i = 0; i < rawMod.ImplPaths.Count; i++)
            if (!string.Equals(rawMod.ImplPaths[i], variantModule.ImplPaths[i], System.StringComparison.Ordinal)) return false;

        var changedDeclIdx = -1;
        for (var d = 0; d < rawMod.Declarations.Count; d++)
        {
            if (ReferenceEquals(rawMod.Declarations[d], variantModule.Declarations[d]))
                continue;
            if (changedDeclIdx >= 0) return false;
            changedDeclIdx = d;
        }
        if (changedDeclIdx < 0) return false;

        if (rawMod.Declarations[changedDeclIdx] is not FunctionDecl baseFn
            || variantModule.Declarations[changedDeclIdx] is not FunctionDecl varFn)
            return false;

        if (!string.Equals(baseFn.Name, varFn.Name, System.StringComparison.Ordinal)
            || baseFn.Kind != varFn.Kind
            || baseFn.Visibility != varFn.Visibility
            || baseFn.IsCheckOwnerProjection != varFn.IsCheckOwnerProjection
            || !Equals(baseFn.ReturnType, varFn.ReturnType)
            || !Equals(baseFn.Rejects, varFn.Rejects)
            || !baseFn.MoreRejects.SequenceEqual(varFn.MoreRejects)
            || !ParamsAreSameTypePermutation(baseFn.Params, varFn.Params, out var paramsPermuted)
            || !baseFn.Capabilities.SequenceEqual(varFn.Capabilities, System.StringComparer.Ordinal)
            || !baseFn.ReturnTags.SequenceEqual(varFn.ReturnTags)
            || !baseFn.Fulfills.SequenceEqual(varFn.Fulfills, System.StringComparer.Ordinal)
            || !string.Equals(baseFn.Because, varFn.Because, System.StringComparison.Ordinal)
            || !ReferenceEquals(baseFn.VerifyBlocks, varFn.VerifyBlocks)
            || !ReferenceEquals(baseFn.ForallBlocks, varFn.ForallBlocks))
            return false;

        if (ContainsEmitStatementNode(varFn))
            return false;

        if (context.BaselineCallGraph!.IntroducesCycle(variantModule.Name, varFn))
        {
            diagnostics = [new Diagnostic(
                DiagnosticCodes.RecursiveCallGraph,
                $"Recursion detected in `{varFn.Name}`.",
                DiagnosticSeverity.Error,
                varFn.Location)];
            return true;
        }

        // Keep verify blocks in the skeleton only when a clause-free function mutated its throwing checks.
        var keepVerifyBlocks = varFn.Rejects is null && !ReferenceEquals(baseFn.Checks, varFn.Checks);
        SingleArmMatchReduction matchReduction = default;
        var useMatchReduction = allowMatchReduction
            && !keepVerifyBlocks
            && TryReduceSingleArmMatch(baseFn, varFn, paramsPermuted, context.Config, out matchReduction);
        var analyzedVarFn = useMatchReduction ? matchReduction.ReducedFunction : varFn;

        var skelDecls = new AstNode[baseMod.Declarations.Count];
        for (var d = 0; d < skelDecls.Length; d++)
        {
            if (d == changedDeclIdx)
            {
                skelDecls[d] = analyzedVarFn with
                {
                    VerifyBlocks = keepVerifyBlocks ? varFn.VerifyBlocks : System.Array.Empty<VerifyBlock>(),
                    ForallBlocks = System.Array.Empty<ForallBlock>(),
                };
            }
            else
            {
                skelDecls[d] = StripDeclarationForFastAnalysis(baseMod.Declarations[d]);
            }
        }
        var rawSkelMod = baseMod with { Declarations = skelDecls };
        var skelModules = (ModuleDecl[])context.BaselineModules.Clone();
        skelModules[changedModuleIndex] = rawSkelMod;

        var diags = new List<Diagnostic>();
        var deferredRejectionErrors = new List<(int Index, Diagnostic Report, AstNode Head)>();
        var deferredRejectionHeads = new HashSet<SourceLocation>();

        void AddDiagnostics(IEnumerable<Diagnostic> newDiagnostics, IReadOnlyDictionary<Diagnostic, AstNode>? deferred = null)
        {
            foreach (var diagnostic in newDiagnostics)
            {
                if (deferred is not null && deferred.TryGetValue(diagnostic, out var head))
                {
                    if (deferredRejectionHeads.Add(head.Location))
                        deferredRejectionErrors.Add((diags.Count, diagnostic, head));
                    continue;
                }
                diags.Add(diagnostic);
            }
        }

        var onlyRawPreNorm = rawSkelMod with { Declarations = [rawSkelMod.Declarations[changedDeclIdx]] };
        AddDiagnostics(SurfaceRulesAnalyzer.TableRowWidths(onlyRawPreNorm));
        var (skelMod, retired) = RetiredFactBindings.Normalize(rawSkelMod, skelModules);
        if (useMatchReduction && !ReferenceEquals(skelMod, rawSkelMod))
        {
            return TryAnalyzeSingleFunctionMutationCore(
                context, changedModuleIndex, variantModule, allowMatchReduction: false,
                out diagnostics, out precomputedAnalyses, out preResolutions, out rewrittenFunction, out rewrittenAnalysis);
        }
        AddDiagnostics(retired);
        if (!ReferenceEquals(skelMod, rawSkelMod))
            skelModules[changedModuleIndex] = skelMod;
        var onlyRawMod = ReferenceEquals(skelMod, rawSkelMod)
            ? onlyRawPreNorm
            : skelMod with { Declarations = [skelMod.Declarations[changedDeclIdx]] };

        var baseAnalysis = context.GetBaselineAnalysis(changedModuleIndex);
        var skelVarFn = (FunctionDecl)skelMod.Declarations[changedDeclIdx];
        var skelBaseAnalysis = baseAnalysis.WithRewrittenSingleFunction(skelMod, skelModules, skelVarFn, paramsPermuted);

        AddDiagnostics(BytesConstructorAnalyzer.Analyze(onlyRawMod, skelModules, (_, _) => skelBaseAnalysis));
        AddDiagnostics(BuiltInConstructorAnalyzer.Analyze(onlyRawMod, skelModules, skelBaseAnalysis));
        AddDiagnostics(CheckLabelAnalyzer.Analyze(onlyRawMod));
        AddDiagnostics(SurfaceRulesAnalyzer.ValueNameCases(onlyRawMod));

        var skelTable = context.BaselineTables[skelMod.Name].CloneWithReplacedModuleFunctions(skelMod);

        var skelTables = new Dictionary<string, SymbolTable>(context.BaselineTables.Count, System.StringComparer.Ordinal);
        foreach (var kv in context.BaselineTables) skelTables[kv.Key] = kv.Value;
        skelTables[skelMod.Name] = skelTable;

        var skelLookup = new Dictionary<string, ModuleDecl>(context.BaselineModuleLookup.Count, System.StringComparer.Ordinal);
        foreach (var kv in context.BaselineModuleLookup) skelLookup[kv.Key] = kv.Value;
        skelLookup[skelMod.Name] = skelMod;

        var pre = PreRewriteCache.ComputeUncached(
            skelMod, skelModules, skelLookup, context.BaselineCalleeEmits, skelTable,
            baseModuleAnalysis: baseAnalysis, replacedFunction: skelVarFn, paramsPermuted: paramsPermuted,
            onlyDeclarationIndex: changedDeclIdx);
        ModuleDecl rewrittenSkelMod;
        bool codeGenPathSensitive;
        if (pre.FirstRewrittenWithSymbols is { } firstRewritten)
        {
            rewrittenSkelMod = firstRewritten;
            codeGenPathSensitive = pre.FirstRewrittenCodeGenPathSensitive;
        }
        else
        {
            rewrittenSkelMod = UfcsRewriter.RewriteModuleWithAnalysis(
                skelMod, skelTable, allModules: skelModules, moduleLookup: skelLookup,
                calleeEmits: context.BaselineCalleeEmits,
                bareVariantValues: pre.BareVariants,
                bareConstructions: pre.BareConstructions,
                guardedPaths: pre.GuardedPaths,
                precomputedAnalysis: skelBaseAnalysis,
                onlyDeclarationIndex: changedDeclIdx,
                out codeGenPathSensitive);
        }
        var onlyRewrittenMod = rewrittenSkelMod with { Declarations = [rewrittenSkelMod.Declarations[changedDeclIdx]] };

        var skelRewrittenModules = (ModuleDecl[])context.BaselineModules.Clone();
        skelRewrittenModules[changedModuleIndex] = rewrittenSkelMod;

        var rewrittenVarFnForAnalysis = rewrittenSkelMod.Declarations[changedDeclIdx] as FunctionDecl;
        var analysis = baseAnalysis.WithRewrittenSingleFunction(
            rewrittenSkelMod, skelRewrittenModules, rewrittenVarFnForAnalysis, paramsPermuted);
        var analysisSet = ModuleAnalysisSet.BuildSingle(skelRewrittenModules, rewrittenSkelMod, analysis, onlyRewrittenMod);

        var slotOwner = NumericNarrowingAnalyzer.Analyze(
            rewrittenSkelMod, skelTable, skelRewrittenModules, analysis,
            onlyDeclarationIndex: changedDeclIdx,
            precomputedVisibleAliases: context.GetVisibleAliases(changedModuleIndex));

        var checker = new TypeChecker(skelTable, skelRewrittenModules, skelTables, analysis);
        AddDiagnostics(checker.Check(rewrittenSkelMod, onlyDeclarationIndex: changedDeclIdx), checker.DeferredRejectionDiagnostics);

        AddDiagnostics(SurfaceRulesAnalyzer.GenericTypeArgumentSpellings(onlyRewrittenMod, analysis));
        AddDiagnostics(UndefinedReferenceAnalyzer.Analyze(
            onlyRawMod, skelTable, skelModules, RejectionSites.HandlingFormsByLocation(onlyRewrittenMod),
            precomputedAnalysis: skelBaseAnalysis, precomputedEmitContext: context.EmitContext));
        AddDiagnostics(MemberCallAnalyzer.AnalyzeTemporalMembers(onlyRawMod, analysis));

        var validator = new ContractValidator(skelTable);
        AddDiagnostics(
            validator.Validate(
                rewrittenSkelMod, analysis,
                onlyFunctionName: varFn.Name,
                originalVerifyBlocks: varFn.VerifyBlocks,
                originalForallBlocks: varFn.ForallBlocks),
            validator.DeferredRejectionDiagnostics);

        AddDiagnostics(LandingConstantJudge.Analyze(onlyRewrittenMod, analysis));

        if (rewrittenSkelMod.Declarations[changedDeclIdx] is FunctionDecl rewrittenVarFn)
            AddDiagnostics(TransitionAnalyzer.CheckTableExhaustiveness(rewrittenVarFn, analysis));

        AddDiagnostics(TaintAnalyzer.AnalyzeWithOwner(onlyRewrittenMod, skelTable, skelTables, analysisSet));

        AddDiagnostics(TransitionAnalyzer.CheckMatchExhaustiveness(onlyRewrittenMod, skelTable, skelRewrittenModules, analysis));
        AddDiagnostics(ForeignVariantPatternAnalyzer.Analyze(onlyRewrittenMod, skelTable, skelRewrittenModules, analysis));
        AddDiagnostics(SurfaceRulesAnalyzer.BinderSpellsCase(onlyRewrittenMod, analysis));
        AddDiagnostics(TransitionAnalyzer.CheckTableCellTyping(onlyRewrittenMod, skelTable, skelRewrittenModules, analysis));
        AddDiagnostics(TransitionAnalyzer.CheckGovernedFieldWrites(onlyRewrittenMod, skelTable, analysis));

        AddDiagnostics(VariantConstructionAnalyzer.Analyze(onlyRawMod, analysis, skelModules));
        AddDiagnostics(SurfaceRulesAnalyzer.EventValues(onlyRawMod, analysis, context.EventUnions, context.EventUnionsKnown));
        if (keepVerifyBlocks)
            AddDiagnostics(RejectionRowAnalyzer.Analyze(onlyRawMod, skelModules, analysis));

        AddDiagnostics(SurfaceRulesAnalyzer.ExpressionPositionMatches(onlyRewrittenMod, analysis));
        AddDiagnostics(FallOffAnalyzer.Analyze(onlyRewrittenMod, analysis));
        AddDiagnostics(FieldNameAnalyzer.Analyze(onlyRewrittenMod, skelTable, analysis));
        AddDiagnostics(DivisionGuardAnalyzer.Analyze(onlyRewrittenMod, analysis));
        AddDiagnostics(OptionPresence.Analyze(onlyRewrittenMod, analysis));
        AddDiagnostics(IntegerRangeAnalyzer.AnalyzeWithOwner(onlyRewrittenMod, analysisSet));
        AddDiagnostics(MemberCallAnalyzer.AnalyzePostRewrite(onlyRewrittenMod, analysis));
        AddDiagnostics(IntrinsicCallAnalyzer.Analyze(onlyRewrittenMod, analysis));

        var refusedHeads = new HashSet<SourceLocation>();
        var reportedMembers = new HashSet<SourceLocation>();
        foreach (var d in diags)
        {
            if (d.Code == DiagnosticCodes.ForallParameterNotBound) refusedHeads.Add(d.Location);
            else if (d.Code == DiagnosticCodes.UndeclaredMember) reportedMembers.Add(d.Location);
        }
        var typed = analysis.Typed;
        AddDiagnostics(MemberSurfaceAnalyzer.Analyze(
            onlyRewrittenMod, skelTable, skelRewrittenModules, analysis, refusedHeads,
            receiver => typed.SymbolOf(receiver) is Symbol.ArmBinder binder && typed.FollowsARefusedPattern(binder.Binder)
                || typed.SymbolOf(receiver) is Symbol.LambdaParam parameter && typed.TypeOf(receiver) is null
                && typed.FollowsARefusedPattern(parameter.Lambda),
            reportedMembers,
            precomputedEmitContext: context.EmitContext));

        AddDiagnostics(slotOwner.Diagnostics);
        AddDiagnostics(GenericCheckVisibilityAnalyzer.Analyze(onlyRewrittenMod, analysis));
        AddDiagnostics(GuardCapabilityAnalyzer.Analyze(onlyRewrittenMod));
        AddDiagnostics(AliasMixingAnalyzer.Analyze(onlyRewrittenMod, skelTable, analysis));
        AddDiagnostics(SurfaceRulesAnalyzer.ScalarLiteralSpellings(onlyRewrittenMod, analysis));
        AddDiagnostics(OperatorAnalyzer.Analyze(onlyRewrittenMod, skelTable, analysis));
        AddDiagnostics(ScalarEqualityAnalyzer.Analyze(onlyRewrittenMod, analysis));
        AddDiagnostics(CallCapabilityAnalyzer.Analyze(onlyRewrittenMod, analysis));
        AddDiagnostics(VisibilityAnalyzer.InconsistentVisibility(onlyRewrittenMod, analysis));

        var refusedAt = new HashSet<SourceLocation>();
        foreach (var d in diags)
            if (d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.DeadContractMember)
                refusedAt.Add(d.Location);
        AddDiagnostics(VisibilityAnalyzer.PrivateReferences(onlyRewrittenMod, analysis, refusedAt));

        var sourceErrors = new List<Diagnostic>();
        foreach (var d in diags)
            if (d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.DeadContractMember)
                sourceErrors.Add(d);

        var typingErrors = analysis.Typed.DiagnosticsBeside(sourceErrors, analysis).ToList();
        var replacedJoins = new List<AstNode>();
        if (deferredRejectionErrors.Count > 0)
        {
            for (var i = deferredRejectionErrors.Count - 1; i >= 0; i--)
            {
                var (index, report, head) = deferredRejectionErrors[i];
                if (sourceErrors.Any(error => RejectionHeads.ContainsLocation(head, error.Location))
                    || typingErrors.Any(error =>
                        RejectionHeads.ContainsLocation(head, error.Diagnostic.Location)
                        && (error.BranchJoin is not { } join || !ResultFlow.Reaches(head, join))))
                    continue;
                diags.Insert(index, report);
                replacedJoins.Add(head);
            }
        }
        foreach (var hole in typingErrors)
            if (hole.BranchJoin is null || !replacedJoins.Any(head => ResultFlow.Reaches(head, hole.BranchJoin)))
                diags.Add(hole.Diagnostic);
        AddDiagnostics(slotOwner.AfterTyping);

        if (context.Config?.Complexity?.Max is { } maximum
            && !diags.Any(d => d.Severity == DiagnosticSeverity.Error && string.CompareOrdinal(d.Code, "TRULIC3000") < 0))
        {
            AddDiagnostics(SurfaceRulesAnalyzer.ComplexityCeiling(onlyRewrittenMod, maximum, analysis));
        }

        diagnostics = diags;
        if (useMatchReduction && rewrittenVarFnForAnalysis is not null)
        {
            var baseEntry = context.GetBaselineRewritten(changedModuleIndex, changedDeclIdx);
            var (fullFn, primaryOnlyNodes) = SpliceReducedDispatch(
                baseEntry.RewrittenFunction,
                rewrittenVarFnForAnalysis,
                matchReduction);
            var fullDecls = new AstNode[rewrittenSkelMod.Declarations.Count];
            for (var d = 0; d < fullDecls.Length; d++)
                fullDecls[d] = d == changedDeclIdx ? fullFn : rewrittenSkelMod.Declarations[d];
            var fullRewrittenMod = rewrittenSkelMod with { Declarations = fullDecls };
            var fullRewrittenModules = (ModuleDecl[])context.BaselineModules.Clone();
            fullRewrittenModules[changedModuleIndex] = fullRewrittenMod;
            var overlayTyped = BoundFacts.CreateOverlay(
                fullRewrittenMod, analysis.Typed, baseEntry.RewrittenAnalysis.Typed, primaryOnlyNodes);
            var fullAnalysis = baseAnalysis.WithRewrittenSingleFunction(
                fullRewrittenMod, fullRewrittenModules, fullFn, paramsPermuted: false, prebuiltTyped: overlayTyped);

            precomputedAnalyses = ModuleAnalysisSet.BuildSingle(fullRewrittenModules, fullRewrittenMod, fullAnalysis);
            if (!codeGenPathSensitive && !baseEntry.CodeGenPathSensitive)
            {
                rewrittenFunction = fullFn;
                rewrittenAnalysis = fullAnalysis;
            }
            return true;
        }

        precomputedAnalyses = analysisSet;
        if (!keepVerifyBlocks && ReferenceEquals(skelMod, rawSkelMod))
        {
            preResolutions = pre;
            if (!codeGenPathSensitive && rewrittenVarFnForAnalysis is not null)
            {
                rewrittenFunction = rewrittenVarFnForAnalysis;
                rewrittenAnalysis = analysis;
            }
        }
        return true;
    }

    private readonly record struct SingleArmMatchReduction(
        FunctionDecl ReducedFunction,
        bool IsTable,
        bool IsReturnStatement,
        bool IsDeletion,
        int TargetArmIndex,
        int OriginalArmCount);

    private static bool TryExtractSoleMatch(Block? body, out MatchExpr match, out bool isReturnStatement)
    {
        if (body is { Statements.Count: 1, TrailingExpr: null }
            && body.Statements[0] is ReturnStatement { Value: MatchExpr retMatch })
        {
            match = retMatch;
            isReturnStatement = true;
            return true;
        }
        if (body is { Statements.Count: 0, TrailingExpr: MatchExpr trailMatch })
        {
            match = trailMatch;
            isReturnStatement = false;
            return true;
        }
        match = null!;
        isReturnStatement = false;
        return false;
    }

    private static bool TryExtractSoleTable(Block? body, out TableExpr table, out bool isReturnStatement)
    {
        if (body is { Statements.Count: 1, TrailingExpr: null }
            && body.Statements[0] is ReturnStatement { Value: TableExpr retTable })
        {
            table = retTable;
            isReturnStatement = true;
            return true;
        }
        if (body is { Statements.Count: 0, TrailingExpr: TableExpr trailTable })
        {
            table = trailTable;
            isReturnStatement = false;
            return true;
        }
        table = null!;
        isReturnStatement = false;
        return false;
    }

    private static bool IsSimpleLiteralOrUnitPattern(AstNode pattern) =>
        pattern is LiteralExpr { Kind: LiteralKind.String or LiteralKind.Integer or LiteralKind.Decimal or LiteralKind.Boolean or LiteralKind.HexByte }
            or QualifiedIdentifierExpr;

    private static bool IsSimpleTableCellPattern(AstNode pattern) =>
        IsSimpleLiteralOrUnitPattern(pattern) || ExpressionTypes.IsWildcard(pattern);

    private static bool IsConcreteJoinAnchor(AstNode body) =>
        body is not LiteralExpr { Kind: LiteralKind.None }
            && body is not ListExpr { Elements.Count: 0 }
            && body is not RejectStatement
            && body is not IdentifierExpr { Name: "None" };

    // When a mutation edits or deletes one simple arm/row of a large wildcard-terminated dispatch
    // match or decision table, semantic checks depend only on that branch and the wildcard anchor.
    private static bool TryReduceSingleArmMatch(
        FunctionDecl baseFn,
        FunctionDecl varFn,
        bool paramsPermuted,
        Config.TrulicProjectConfig? config,
        out SingleArmMatchReduction reduction)
    {
        reduction = default;
        if (paramsPermuted
            || config?.Complexity?.Max is not null
            || baseFn.Rejects is not null
            || baseFn.MoreRejects.Count > 0
            || baseFn.Checks.Count > 0
            || varFn.Checks.Count > 0
            || baseFn.ReturnTags.Count > 0)
        {
            return false;
        }
        for (var p = 0; p < baseFn.Params.Count; p++)
            if (baseFn.Params[p].Tags.Count > 0) return false;

        if (TryExtractSoleMatch(baseFn.Body, out var baseMatch, out var baseIsReturn)
            && TryExtractSoleMatch(varFn.Body, out var varMatch, out var varIsReturn)
            && baseIsReturn == varIsReturn)
        {
            return TryReduceMatch(baseMatch, varMatch, varFn, baseIsReturn, out reduction);
        }

        if (TryExtractSoleTable(baseFn.Body, out var baseTable, out var baseTableIsReturn)
            && TryExtractSoleTable(varFn.Body, out var varTable, out var varTableIsReturn)
            && baseTableIsReturn == varTableIsReturn)
        {
            return TryReduceTable(baseTable, varTable, varFn, baseTableIsReturn, out reduction);
        }

        return false;
    }

    private static bool TryReduceMatch(
        MatchExpr baseMatch,
        MatchExpr varMatch,
        FunctionDecl varFn,
        bool isReturnStatement,
        out SingleArmMatchReduction reduction)
    {
        reduction = default;
        if (baseMatch.Handling is not null
            || varMatch.Handling is not null
            || !ReferenceEquals(baseMatch.Subject, varMatch.Subject)
            || baseMatch.Subject is not IdentifierExpr subjectId
            || baseMatch.Arms.Count < 4)
        {
            return false;
        }

        var baseLast = baseMatch.Arms[baseMatch.Arms.Count - 1];
        var varLast = varMatch.Arms[varMatch.Arms.Count - 1];
        if (baseLast.Guard is not null
            || varLast.Guard is not null
            || baseLast.Pattern is not IdentifierExpr { Name: "_" }
            || varLast.Pattern is not IdentifierExpr { Name: "_" }
            || !IsConcreteJoinAnchor(varLast.Body))
        {
            return false;
        }

        MatchArm[] reducedArms;
        bool isDeletion;
        int targetIndex;

        if (varMatch.Arms.Count == baseMatch.Arms.Count)
        {
            targetIndex = -1;
            for (var i = 0; i < baseMatch.Arms.Count; i++)
            {
                if (ReferenceEquals(baseMatch.Arms[i], varMatch.Arms[i])) continue;
                if (targetIndex >= 0) return false;
                targetIndex = i;
            }
            if (targetIndex < 0) return false;

            var baseArm = baseMatch.Arms[targetIndex];
            var varArm = varMatch.Arms[targetIndex];
            if (!ReferenceEquals(baseArm.Pattern, varArm.Pattern)
                || !ReferenceEquals(baseArm.Guard, varArm.Guard)
                || varArm.Guard is not null
                || FreeIdentifiers.ReferencesName(varArm.Body, subjectId.Name))
            {
                return false;
            }

            if (targetIndex < baseMatch.Arms.Count - 1)
            {
                if (!IsSimpleLiteralOrUnitPattern(varArm.Pattern)) return false;
                reducedArms = [varArm, varLast];
            }
            else
            {
                var firstArm = varMatch.Arms[0];
                if (firstArm.Guard is not null || !IsSimpleLiteralOrUnitPattern(firstArm.Pattern)) return false;
                reducedArms = [firstArm, varArm];
            }
            isDeletion = false;
        }
        else if (varMatch.Arms.Count == baseMatch.Arms.Count - 1)
        {
            if (!ReferenceEquals(baseLast, varLast)) return false;
            targetIndex = -1;
            var bi = 0;
            var vi = 0;
            while (bi < baseMatch.Arms.Count && vi < varMatch.Arms.Count)
            {
                if (ReferenceEquals(baseMatch.Arms[bi], varMatch.Arms[vi]))
                {
                    bi++;
                    vi++;
                }
                else if (targetIndex < 0)
                {
                    targetIndex = bi;
                    bi++;
                }
                else
                {
                    return false;
                }
            }
            if (targetIndex < 0 || targetIndex >= baseMatch.Arms.Count - 1) return false;

            var deletedArm = baseMatch.Arms[targetIndex];
            if (deletedArm.Guard is not null || !IsSimpleLiteralOrUnitPattern(deletedArm.Pattern)) return false;
            var firstArm = varMatch.Arms[0];
            if (firstArm.Guard is not null || !IsSimpleLiteralOrUnitPattern(firstArm.Pattern)) return false;
            for (var i = targetIndex; i < varMatch.Arms.Count; i++)
                if (FreeIdentifiers.ReferencesName(varMatch.Arms[i].Body, subjectId.Name)) return false;

            reducedArms = [firstArm, varLast];
            isDeletion = true;
        }
        else
        {
            return false;
        }

        var reducedMatch = varMatch with { Arms = reducedArms };
        var reducedBody = isReturnStatement
            ? varFn.Body! with { Statements = [((ReturnStatement)varFn.Body!.Statements[0]) with { Value = reducedMatch }] }
            : varFn.Body! with { TrailingExpr = reducedMatch };
        reduction = new SingleArmMatchReduction(
            varFn with { Body = reducedBody },
            IsTable: false,
            isReturnStatement,
            isDeletion,
            targetIndex,
            baseMatch.Arms.Count);
        return true;
    }

    private static bool TryReduceTable(
        TableExpr baseTable,
        TableExpr varTable,
        FunctionDecl varFn,
        bool isReturnStatement,
        out SingleArmMatchReduction reduction)
    {
        reduction = default;
        if (baseTable.InputVars.Count == 0
            || baseTable.InputVars.Count != varTable.InputVars.Count
            || baseTable.Rows.Count < 4)
        {
            return false;
        }
        var inputNames = new string[baseTable.InputVars.Count];
        for (var c = 0; c < baseTable.InputVars.Count; c++)
        {
            if (!ReferenceEquals(baseTable.InputVars[c], varTable.InputVars[c])
                || baseTable.InputVars[c] is not IdentifierExpr id)
            {
                return false;
            }
            inputNames[c] = id.Name;
        }

        var baseLast = baseTable.Rows[baseTable.Rows.Count - 1];
        var varLast = varTable.Rows[varTable.Rows.Count - 1];
        if (baseLast.Patterns.Count != inputNames.Length
            || varLast.Patterns.Count != inputNames.Length
            || !IsConcreteJoinAnchor(varLast.Result))
        {
            return false;
        }
        for (var c = 0; c < inputNames.Length; c++)
        {
            if (!ExpressionTypes.IsWildcard(baseLast.Patterns[c])
                || !ExpressionTypes.IsWildcard(varLast.Patterns[c]))
            {
                return false;
            }
        }

        bool ReferencesAnyInput(AstNode node)
        {
            for (var c = 0; c < inputNames.Length; c++)
                if (FreeIdentifiers.ReferencesName(node, inputNames[c])) return true;
            return false;
        }

        bool AllSimpleCells(TableRow row)
        {
            if (row.Patterns.Count != inputNames.Length) return false;
            for (var c = 0; c < row.Patterns.Count; c++)
                if (!IsSimpleTableCellPattern(row.Patterns[c])) return false;
            return true;
        }

        TableRow[] reducedRows;
        bool isDeletion;
        int targetIndex;

        if (varTable.Rows.Count == baseTable.Rows.Count)
        {
            targetIndex = -1;
            for (var i = 0; i < baseTable.Rows.Count; i++)
            {
                if (ReferenceEquals(baseTable.Rows[i], varTable.Rows[i])) continue;
                if (targetIndex >= 0) return false;
                targetIndex = i;
            }
            if (targetIndex < 0) return false;

            var baseRow = baseTable.Rows[targetIndex];
            var varRow = varTable.Rows[targetIndex];
            if (baseRow.Patterns.Count != varRow.Patterns.Count || varRow.Patterns.Count != inputNames.Length)
                return false;
            for (var c = 0; c < varRow.Patterns.Count; c++)
                if (!ReferenceEquals(baseRow.Patterns[c], varRow.Patterns[c])) return false;
            if (ReferencesAnyInput(varRow.Result)) return false;

            if (targetIndex < baseTable.Rows.Count - 1)
            {
                if (!AllSimpleCells(varRow)) return false;
                reducedRows = [varRow, varLast];
            }
            else
            {
                var firstRow = varTable.Rows[0];
                if (!AllSimpleCells(firstRow)) return false;
                reducedRows = [firstRow, varRow];
            }
            isDeletion = false;
        }
        else if (varTable.Rows.Count == baseTable.Rows.Count - 1)
        {
            if (!ReferenceEquals(baseLast, varLast)) return false;
            targetIndex = -1;
            var bi = 0;
            var vi = 0;
            while (bi < baseTable.Rows.Count && vi < varTable.Rows.Count)
            {
                if (ReferenceEquals(baseTable.Rows[bi], varTable.Rows[vi]))
                {
                    bi++;
                    vi++;
                }
                else if (targetIndex < 0)
                {
                    targetIndex = bi;
                    bi++;
                }
                else
                {
                    return false;
                }
            }
            if (targetIndex < 0 || targetIndex >= baseTable.Rows.Count - 1) return false;

            var deletedRow = baseTable.Rows[targetIndex];
            if (!AllSimpleCells(deletedRow)) return false;
            var firstRow = varTable.Rows[0];
            if (!AllSimpleCells(firstRow)) return false;
            for (var i = targetIndex; i < varTable.Rows.Count; i++)
                if (ReferencesAnyInput(varTable.Rows[i].Result)) return false;

            reducedRows = [firstRow, varLast];
            isDeletion = true;
        }
        else
        {
            return false;
        }

        var reducedTable = varTable with { Rows = reducedRows };
        var reducedBody = isReturnStatement
            ? varFn.Body! with { Statements = [((ReturnStatement)varFn.Body!.Statements[0]) with { Value = reducedTable }] }
            : varFn.Body! with { TrailingExpr = reducedTable };
        reduction = new SingleArmMatchReduction(
            varFn with { Body = reducedBody },
            IsTable: true,
            isReturnStatement,
            isDeletion,
            targetIndex,
            baseTable.Rows.Count);
        return true;
    }

    private static (FunctionDecl FullFunction, HashSet<AstNode>? PrimaryOnlyNodes) SpliceReducedDispatch(
        FunctionDecl baseRewrittenFn,
        FunctionDecl reducedRewrittenFn,
        SingleArmMatchReduction reduction)
    {
        if (reduction.IsTable)
        {
            TryExtractSoleTable(baseRewrittenFn.Body, out var baseTable, out _);
            TryExtractSoleTable(reducedRewrittenFn.Body, out var reducedTable, out _);

            TableRow[] fullRows;
            HashSet<AstNode>? primaryOnlyNodes = null;
            if (reduction.IsDeletion)
            {
                fullRows = new TableRow[baseTable.Rows.Count - 1];
                var dst = 0;
                for (var i = 0; i < baseTable.Rows.Count; i++)
                {
                    if (i == reduction.TargetArmIndex) continue;
                    fullRows[dst++] = baseTable.Rows[i];
                }
            }
            else
            {
                fullRows = new TableRow[baseTable.Rows.Count];
                for (var i = 0; i < baseTable.Rows.Count; i++)
                    fullRows[i] = baseTable.Rows[i];
                var updatedRow = reduction.TargetArmIndex == baseTable.Rows.Count - 1
                    ? reducedTable.Rows[1]
                    : reducedTable.Rows[0];
                fullRows[reduction.TargetArmIndex] = updatedRow;
                primaryOnlyNodes = new HashSet<AstNode>(AstRefComparer.Instance);
                CollectSubtreeNodes(updatedRow, primaryOnlyNodes);
            }

            var fullTable = baseTable with { Rows = fullRows };
            var fullBody = reduction.IsReturnStatement
                ? baseRewrittenFn.Body! with { Statements = [((ReturnStatement)baseRewrittenFn.Body!.Statements[0]) with { Value = fullTable }] }
                : baseRewrittenFn.Body! with { TrailingExpr = fullTable };
            return (baseRewrittenFn with { Body = fullBody }, primaryOnlyNodes);
        }

        TryExtractSoleMatch(baseRewrittenFn.Body, out var baseMatch, out _);
        TryExtractSoleMatch(reducedRewrittenFn.Body, out var reducedMatch, out _);

        MatchArm[] fullArms;
        HashSet<AstNode>? matchPrimaryOnlyNodes = null;
        if (reduction.IsDeletion)
        {
            fullArms = new MatchArm[baseMatch.Arms.Count - 1];
            var dst = 0;
            for (var i = 0; i < baseMatch.Arms.Count; i++)
            {
                if (i == reduction.TargetArmIndex) continue;
                fullArms[dst++] = baseMatch.Arms[i];
            }
        }
        else
        {
            fullArms = new MatchArm[baseMatch.Arms.Count];
            for (var i = 0; i < baseMatch.Arms.Count; i++)
                fullArms[i] = baseMatch.Arms[i];
            var updatedArm = reduction.TargetArmIndex == baseMatch.Arms.Count - 1
                ? reducedMatch.Arms[1]
                : reducedMatch.Arms[0];
            fullArms[reduction.TargetArmIndex] = updatedArm;
            matchPrimaryOnlyNodes = new HashSet<AstNode>(AstRefComparer.Instance);
            CollectSubtreeNodes(updatedArm, matchPrimaryOnlyNodes);
        }

        var fullMatch = baseMatch with { Arms = fullArms };
        var fullMatchBody = reduction.IsReturnStatement
            ? baseRewrittenFn.Body! with { Statements = [((ReturnStatement)baseRewrittenFn.Body!.Statements[0]) with { Value = fullMatch }] }
            : baseRewrittenFn.Body! with { TrailingExpr = fullMatch };
        return (baseRewrittenFn with { Body = fullMatchBody }, matchPrimaryOnlyNodes);
    }

    private static void CollectSubtreeNodes(AstNode node, HashSet<AstNode> into)
    {
        into.Add(node);
        foreach (var child in AstWalk.Children(node))
            CollectSubtreeNodes(child, into);
    }

    private sealed class AstRefComparer : IEqualityComparer<AstNode>
    {
        public static readonly AstRefComparer Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    internal static bool ParamsAreSameTypePermutation(
        IReadOnlyList<ParamDecl> a, IReadOnlyList<ParamDecl> b, out bool permuted)
    {
        permuted = false;
        if (a.Count != b.Count) return false;
        var exact = true;
        for (var i = 0; i < a.Count; i++)
        {
            if (!Equals(a[i], b[i]))
            {
                exact = false;
                break;
            }
        }
        if (exact) return true;
        permuted = true;

        var byName = new Dictionary<string, ParamDecl>(a.Count, System.StringComparer.Ordinal);
        for (var i = 0; i < a.Count; i++)
        {
            if (!Equals(a[i].Type, b[i].Type) || !a[i].Tags.SequenceEqual(b[i].Tags))
                return false;
            byName[a[i].Name] = a[i];
        }
        for (var i = 0; i < b.Count; i++)
        {
            if (!byName.TryGetValue(b[i].Name, out var orig)
                || !Equals(orig.Type, b[i].Type)
                || !orig.Tags.SequenceEqual(b[i].Tags))
                return false;
        }
        return true;
    }

    private static bool ContainsEmitStatementNode(AstNode node)
    {
        if (node is EmitStatement) return true;
        foreach (var child in AstWalk.Children(node))
            if (ContainsEmitStatementNode(child)) return true;
        return false;
    }

    private static AstNode StripDeclarationForFastAnalysis(AstNode decl) => decl switch
    {
        FunctionDecl fn => fn with
        {
            Body = null,
            Checks = System.Array.Empty<CheckClause>(),
            VerifyBlocks = System.Array.Empty<VerifyBlock>(),
            ForallBlocks = System.Array.Empty<ForallBlock>(),
        },
        TypeAliasDecl alias => alias with
        {
            VerifyBlocks = System.Array.Empty<VerifyBlock>(),
        },
        ShapeDecl { Transitions: { } t } s when t.VerifyBlocks.Count > 0 || t.ForallBlocks.Count > 0 => s with
        {
            Transitions = t with { VerifyBlocks = System.Array.Empty<VerifyBlock>(), ForallBlocks = System.Array.Empty<ForallBlock>() },
        },
        EntityDecl { Transitions: { } t } e when t.VerifyBlocks.Count > 0 || t.ForallBlocks.Count > 0 => e with
        {
            Transitions = t with { VerifyBlocks = System.Array.Empty<VerifyBlock>(), ForallBlocks = System.Array.Empty<ForallBlock>() },
        },
        UnionDecl { Transitions: { } t } u when t.VerifyBlocks.Count > 0 || t.ForallBlocks.Count > 0 => u with
        {
            Transitions = t with { VerifyBlocks = System.Array.Empty<VerifyBlock>(), ForallBlocks = System.Array.Empty<ForallBlock>() },
        },
        _ => decl,
    };

    private static AnalysisResult AnalyzeCore(
        IReadOnlyList<ModuleDecl> modules, Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? modulePaths, string? configDirectory, bool preconditionAdvice)
    {
        var moduleDiagnostics = new List<ModuleDiagnostic>();
        var deferredRejectionErrors = new List<(int Index, ModuleDiagnostic Report, AstNode Head)>();
        var deferredRejectionHeads = new HashSet<(string Module, SourceLocation Location)>();

        void AddModuleDiagnostics(string moduleName, IEnumerable<Diagnostic> newDiagnostics,
            IReadOnlyDictionary<Diagnostic, AstNode>? deferred = null)
        {
            foreach (var diagnostic in newDiagnostics)
            {
                var report = new ModuleDiagnostic(moduleName, diagnostic);
                if (deferred is not null && deferred.TryGetValue(diagnostic, out var head))
                {
                    // Report the earlier head-specific error before a contract error at the same head.
                    if (deferredRejectionHeads.Add((moduleName, head.Location)))
                        deferredRejectionErrors.Add((moduleDiagnostics.Count, report, head));
                    continue;
                }
                moduleDiagnostics.Add(report);
            }
        }

        var (resolvedModules, identityDiagnostics) =
            ModuleIdentityResolver.Resolve(modules, modulePaths ?? System.Array.Empty<string>(), config, configDirectory);
        var inputs = resolvedModules;
        modules = resolvedModules;
        moduleDiagnostics.AddRange(identityDiagnostics);
        AnalysisResult? analysed = null;
        var hir = Hir.HirBinder.Bind(inputs, () => analysed is { } done
            ? done.ModuleDiagnostics
            : throw new System.InvalidOperationException("BoundModule.Diagnostics cannot be read before analysis completes."));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.TableRowWidths(module));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, module.Declarations.OfType<ProjectionDecl>()
                .Select(projection => TransitionAnalyzer.RetiredProjection(projection, module)));
        modules = [.. modules.Select(module => module.Declarations.Any(d => d is ProjectionDecl)
            ? module with { Declarations = [.. module.Declarations.Where(d => d is not ProjectionDecl)] }
            : module)];

        var written = modules;
        modules = [.. written.Select(module =>
        {
            var (normalized, retired) = RetiredFactBindings.Normalize(module, written);
            AddModuleDiagnostics(module.Name, retired);
            return normalized;
        })];

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, TransitionAnalyzer.CheckWrittenParameters(module));
        moduleDiagnostics.AddRange(TransitionDecoration.Check(modules));
        modules = TransitionDecoration.Expand(modules);

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, ExternModuleAnalyzer.Analyze(module));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, BytesConstructorAnalyzer.Analyze(module, modules));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, BuiltInConstructorAnalyzer.Analyze(module, modules));

        var governedUnions = TransitionOwnership.Governors(modules).Keys.ToList();
        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.ReservedVariantNames(module, governedUnions));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, CheckLabelAnalyzer.Analyze(module));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, VerifyLabelAnalyzer.Analyze(module));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.ValueNameCases(module));

        var nameCounts = new Dictionary<string, int>(System.StringComparer.Ordinal);
        foreach (var module in modules)
            nameCounts[module.Name] = nameCounts.TryGetValue(module.Name, out var c) ? c + 1 : 1;
        foreach (var module in modules)
        {
            if (nameCounts[module.Name] > 1)
                AddModuleDiagnostics(module.Name, [new Diagnostic(
                    DiagnosticCodes.DuplicateModule,
                    $"Module '{module.Name}' is declared more than once. Module names must be " +
                    "unique — they key the symbol table, import resolution, and the emit " +
                    "namespace. Rename one of the declarations.",
                    DiagnosticSeverity.Error,
                    module.Location)]);
        }

        // Phase 1: build a symbol table per module
        var tables = new Dictionary<string, SymbolTable>();
        var injectedErrors = ExternContracts.InjectedErrors(modules);
        foreach (var module in modules)
        {
            var table = new SymbolTable(module.Name);
            table.ShareInjectedErrors(injectedErrors);
            table.Register(module);
            tables[module.Name] = table;
            AddModuleDiagnostics(module.Name, table.Diagnostics);
        }

        // Phase 2: resolve imports across modules
        foreach (var module in modules)
        {
            var table = tables[module.Name];
            var diagsBefore = table.Diagnostics.Count;

            foreach (var import in module.Imports)
            {
                if (string.Equals(import.ModulePath, module.Name, System.StringComparison.Ordinal))
                    continue;

                if (tables.TryGetValue(import.ModulePath, out var sourceTable))
                {
                    table.ImportFrom(sourceTable, import);
                }
                else
                {
                    var diag = new Diagnostic(
                        DiagnosticCodes.UnresolvedImport,
                        $"Module '{import.ModulePath}' not found",
                        DiagnosticSeverity.Error,
                        import.Location);
                    var movedTo = FindMovedModule(import, modules, tables);
                    if (movedTo is not null)
                        diag = diag with
                        {
                            Help = $"did it move to `{movedTo}`? update the import to " +
                                $"`import {movedTo}`",
                        };
                    AddModuleDiagnostics(module.Name, [diag]);
                }
            }

            // Only collect diagnostics added during import resolution
            for (var i = diagsBefore; i < table.Diagnostics.Count; i++)
                AddModuleDiagnostics(module.Name, [table.Diagnostics[i]]);
        }

        moduleDiagnostics.AddRange(ImportGraphAnalyzer.Analyze(modules));

        moduleDiagnostics.AddRange(ExamplesImportAnalyzer.Analyze(modules));

        moduleDiagnostics.AddRange(RecursionAnalyzer.Analyze(modules));

        moduleDiagnostics.AddRange(EmitNamespaceCollisionAnalyzer.Analyze(modules, config));

        moduleDiagnostics.AddRange(BoundaryParserTypeAnalyzer.Analyze(modules));

        var moduleLookup = ModuleVisibility.BuildModuleLookup(modules);
        var calleeEmits = ModuleVisibility.BuildCalleeEmits(modules);
        var rewrittenArray = new ModuleDecl[modules.Count];
        void RewriteOne(int i)
        {
            var m = modules[i];
            var table = tables[m.Name];
            var pre = PreRewriteCache.Resolve(m, modules, moduleLookup, calleeEmits, table);
            rewrittenArray[i] = pre.FirstRewrittenWithSymbols
                ?? UfcsRewriter.RewriteModule(
                    m, table, allModules: modules, moduleLookup: moduleLookup,
                    calleeEmits: calleeEmits,
                    bareVariantValues: pre.BareVariants,
                    bareConstructions: pre.BareConstructions,
                    guardedPaths: pre.GuardedPaths);
        }
        if (modules.Count >= 4)
            System.Threading.Tasks.Parallel.For(0, modules.Count, RewriteOne);
        else
            for (var i = 0; i < modules.Count; i++)
                RewriteOne(i);
        var rewrittenModules = new List<ModuleDecl>(rewrittenArray);
        var analyses = ModuleAnalysisSet.Build(rewrittenModules);

        var slotOwnerArray = new (IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<Diagnostic> AfterTyping)[rewrittenModules.Count];
        if (rewrittenModules.Count >= 4)
        {
            System.Threading.Tasks.Parallel.For(0, rewrittenModules.Count, i =>
            {
                var module = rewrittenModules[i];
                slotOwnerArray[i] = NumericNarrowingAnalyzer.Analyze(
                    module, tables[module.Name], rewrittenModules, analyses.For(module));
            });
        }
        else
        {
            for (var i = 0; i < rewrittenModules.Count; i++)
            {
                var module = rewrittenModules[i];
                slotOwnerArray[i] = NumericNarrowingAnalyzer.Analyze(
                    module, tables[module.Name], rewrittenModules, analyses.For(module));
            }
        }

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                SurfaceRulesAnalyzer.AliasCycles(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                SurfaceRulesAnalyzer.RecursiveValueLayouts(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                SurfaceRulesAnalyzer.RecursiveGenericGrowth(module, analyses.For(module)));

        // Phase 3: type checking
        if (rewrittenModules.Count >= 4)
        {
            var typeCheckResults = new (IReadOnlyList<Diagnostic> Diagnostics, Dictionary<Diagnostic, AstNode> Deferred)[rewrittenModules.Count];
            System.Threading.Tasks.Parallel.For(0, rewrittenModules.Count, i =>
            {
                var module = rewrittenModules[i];
                var checker = new TypeChecker(
                    tables[module.Name], rewrittenModules, tables, analyses.For(module));
                typeCheckResults[i] = (checker.Check(module), checker.DeferredRejectionDiagnostics);
            });
            for (var i = 0; i < rewrittenModules.Count; i++)
                AddModuleDiagnostics(rewrittenModules[i].Name, typeCheckResults[i].Diagnostics, typeCheckResults[i].Deferred);
        }
        else
        {
            foreach (var module in rewrittenModules)
            {
                var checker = new TypeChecker(
                    tables[module.Name], rewrittenModules, tables, analyses.For(module));
                AddModuleDiagnostics(module.Name, checker.Check(module), checker.DeferredRejectionDiagnostics);
            }
        }

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                SurfaceRulesAnalyzer.GenericTypeArgumentSpellings(module, analyses.For(module)));

        for (var moduleIndex = 0; moduleIndex < modules.Count; moduleIndex++)
        {
            var module = modules[moduleIndex];
            AddModuleDiagnostics(
                module.Name, UndefinedReferenceAnalyzer.Analyze(
                    module, tables[module.Name], modules,
                    RejectionSites.HandlingFormsByLocation(rewrittenModules[moduleIndex])));
            AddModuleDiagnostics(module.Name, MemberCallAnalyzer.AnalyzeTemporalMembers(
                module, analyses.For(rewrittenModules[moduleIndex])));
        }

        // Phase 4: contract validation
        foreach (var module in rewrittenModules)
        {
            var validator = new ContractValidator(tables[module.Name]);
            AddModuleDiagnostics(module.Name, validator.Validate(module, analyses.For(module)), validator.DeferredRejectionDiagnostics);
        }

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, LandingConstantJudge.Analyze(module, analyses.For(module)));

        var enteredReaders = rewrittenModules.Select(module => TransitionTargets.EnteredBy(analyses.For(module))).ToList();
        foreach (var (module, index) in rewrittenModules.Select((module, index) => (module, index)))
        {
            var table = tables[module.Name];
            var entered = TransitionTargets.EnteredByAny(enteredReaders[index], enteredReaders);
            var analysis = analyses.For(module);
            var calls = TransitionTargets.CallsBy(analysis);
            foreach (var shape in module.Declarations.OfType<ShapeDecl>())
            {
                if (shape.Transitions is not null)
                    AddModuleDiagnostics(module.Name, TransitionAnalyzer.CheckExhaustiveness(shape, table, entered, calls, analysis));
            }
            foreach (var entity in module.Declarations.OfType<EntityDecl>())
            {
                if (entity.Transitions is not null)
                    AddModuleDiagnostics(module.Name, TransitionAnalyzer.CheckExhaustiveness(entity, table, entered, calls, analysis));
            }
            foreach (var union in module.Declarations.OfType<UnionDecl>())
            {
                if (union.Transitions is not null)
                    AddModuleDiagnostics(module.Name, TransitionAnalyzer.CheckExhaustiveness(union, table, entered, calls, analysis));
            }
        }

        foreach (var module in rewrittenModules)
        {
            var tableAnalysis = analyses.For(module);
            foreach (var func in module.Declarations.OfType<FunctionDecl>())
                AddModuleDiagnostics(module.Name, TransitionAnalyzer.CheckTableExhaustiveness(func, tableAnalysis));
            foreach (var shape in module.Declarations.OfType<ShapeDecl>())
                AddModuleDiagnostics(module.Name, TransitionAnalyzer.CheckTableExhaustiveness(shape.Checks, tableAnalysis));
            foreach (var entity in module.Declarations.OfType<EntityDecl>())
                AddModuleDiagnostics(module.Name, TransitionAnalyzer.CheckTableExhaustiveness(entity.Checks, tableAnalysis));
        }

        foreach (var (module, index) in rewrittenModules.Select((module, index) => (module, index)))
        {
            var table = tables[module.Name];
            var entered = TransitionTargets.EnteredByAny(enteredReaders[index], enteredReaders);
            foreach (var shape in module.Declarations.OfType<ShapeDecl>())
            {
                if (shape.Transitions is not null)
                    AddModuleDiagnostics(module.Name, TransitionGraphAnalyzer.Analyze(shape, table, entered));
            }
            foreach (var entity in module.Declarations.OfType<EntityDecl>())
            {
                if (entity.Transitions is not null)
                    AddModuleDiagnostics(module.Name, TransitionGraphAnalyzer.Analyze(entity, table, entered));
            }
            foreach (var union in module.Declarations.OfType<UnionDecl>())
                AddModuleDiagnostics(module.Name, TransitionGraphAnalyzer.Analyze(union, entered));
        }

        // Phase 8: taint analysis (v0.4)
        foreach (var module in rewrittenModules)
        {
            var table = tables[module.Name];
            AddModuleDiagnostics(module.Name, TaintAnalyzer.AnalyzeWithOwner(
                module, table, tables, analyses));
        }

        foreach (var module in rewrittenModules)
        {
            var table = tables[module.Name];
            AddModuleDiagnostics(
                module.Name,
                TransitionAnalyzer.CheckMatchExhaustiveness(
                    module, table, rewrittenModules, analyses.For(module)));
            AddModuleDiagnostics(
                module.Name,
                ForeignVariantPatternAnalyzer.Analyze(
                    module, table, rewrittenModules, analyses.For(module)));
            AddModuleDiagnostics(
                module.Name, SurfaceRulesAnalyzer.BinderSpellsCase(module, analyses.For(module)));
            AddModuleDiagnostics(
                module.Name,
                TransitionAnalyzer.CheckTableCellTyping(
                    module, table, rewrittenModules, analyses.For(module)));
        }

        foreach (var module in rewrittenModules)
        {
            var table = tables[module.Name];
            var analysis = analyses.For(module);
            AddModuleDiagnostics(
                module.Name, TransitionAnalyzer.CheckGovernedFieldWrites(module, table, analysis));
        }

        // Phase 11: entity identity resolution
        foreach (var module in rewrittenModules)
        {
            AddModuleDiagnostics(module.Name, EntityIdentityAnalyzer.Analyze(module, out _));
        }

        var anyTypeUnion = inputs.Any(HasTypeUnion);
        if (anyTypeUnion)
            for (var i = 0; i < inputs.Count; i++)
                if (HasTypeUnion(inputs[i]) || HasMultiTraitRecord(inputs[i]))
                    AddModuleDiagnostics(inputs[i].Name, TypeUnionAnalyzer.Analyze(hir[i]));

        foreach (var module in rewrittenModules)
        {
            var analysis = analyses.For(module);
            AddModuleDiagnostics(
                module.Name,
                HostMemberNameAnalyzer.Analyze(module, governedUnions, check => RejectionForms.DeclaredOwner(check, analysis)));
        }

        for (var i = 0; i < inputs.Count; i++)
            if (inputs[i].Declarations.OfType<FunctionDecl>().Any(f => f.ForallBlocks.Count > 0))
                AddModuleDiagnostics(inputs[i].Name, SurfaceRulesAnalyzer.ForallBindings(hir[i]));

        ModuleDecl RewrittenOf(ModuleDecl original)
        {
            for (var i = 0; i < modules.Count; i++)
                if (ReferenceEquals(modules[i], original)) return rewrittenModules[i];
            return original;
        }
        var eventUnions = IntentInferrer.InferEventUnionNames(rewrittenModules, analyses.For, out var eventUnionsKnown);
        for (var moduleIndex = 0; moduleIndex < modules.Count; moduleIndex++)
        {
            var module = modules[moduleIndex];
            var rewrittenAnalysis = analyses.For(RewrittenOf(module));
            AddModuleDiagnostics(module.Name, VariantConstructionAnalyzer.Analyze(module, rewrittenAnalysis, modules));
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.EventValues(
                module, rewrittenAnalysis, eventUnions, eventUnionsKnown));
            AddModuleDiagnostics(module.Name, RejectionRowAnalyzer.Analyze(module, modules, rewrittenAnalysis));
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.VerifyExpectations(module));
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.SubjectKeywords(module));
            if (HasVerifyOrForallRows(inputs[moduleIndex]))
                AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.VerifyRowLabels(hir[moduleIndex]));
        }

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.ExpressionPositionMatches(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, FallOffAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, FieldNameAnalyzer.Analyze(
                module, tables[module.Name], analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                DivisionGuardAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, OptionPresence.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                IntegerRangeAnalyzer.AnalyzeWithOwner(module, analyses));

        foreach (var module in rewrittenModules)
        {
            var analysis = analyses.For(module);
            AddModuleDiagnostics(module.Name, MemberCallAnalyzer.AnalyzePostRewrite(module, analysis));
            AddModuleDiagnostics(module.Name, IntrinsicCallAnalyzer.Analyze(module, analysis));
        }

        foreach (var module in rewrittenModules)
        {
            var refusedHeads = new HashSet<SourceLocation>(moduleDiagnostics
                .Where(d => d.ModuleName == module.Name
                    && d.Diagnostic.Code == DiagnosticCodes.ForallParameterNotBound)
                .Select(d => d.Diagnostic.Location));
            var typed = analyses.For(module).Typed;
            var reportedMembers = new HashSet<SourceLocation>(moduleDiagnostics
                .Where(d => d.ModuleName == module.Name && d.Diagnostic.Code == DiagnosticCodes.UndeclaredMember)
                .Select(d => d.Diagnostic.Location));
            AddModuleDiagnostics(module.Name, MemberSurfaceAnalyzer.Analyze(
                module, tables[module.Name], rewrittenModules, analyses.For(module), refusedHeads,
                receiver => typed.SymbolOf(receiver) is Symbol.ArmBinder binder && typed.FollowsARefusedPattern(binder.Binder)
                    || typed.SymbolOf(receiver) is Symbol.LambdaParam parameter && typed.TypeOf(receiver) is null
                    && typed.FollowsARefusedPattern(parameter.Lambda),
                reportedMembers));
        }

        // Slot diagnostics use the same rewritten binding map as emission.
        for (var moduleIndex = 0; moduleIndex < rewrittenModules.Count; moduleIndex++)
            AddModuleDiagnostics(rewrittenModules[moduleIndex].Name, slotOwnerArray[moduleIndex].Diagnostics);

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, GenericCheckVisibilityAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, GuardCapabilityAnalyzer.Analyze(module));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                AliasMixingAnalyzer.Analyze(module, tables[module.Name], analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                SurfaceRulesAnalyzer.ScalarLiteralSpellings(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                OperatorAnalyzer.Analyze(module, tables[module.Name], analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                ScalarEqualityAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                CallCapabilityAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
        {
            var analysis = analyses.For(module);
            AddModuleDiagnostics(module.Name, VisibilityAnalyzer.InconsistentVisibility(module, analysis));
            var refusedAt = new HashSet<SourceLocation>(moduleDiagnostics
                .Where(d => d.ModuleName == module.Name && d.Diagnostic.Severity == DiagnosticSeverity.Error
                    && d.Diagnostic.Code != DiagnosticCodes.DeadContractMember)
                .Select(d => d.Diagnostic.Location));
            AddModuleDiagnostics(module.Name, VisibilityAnalyzer.PrivateReferences(module, analysis, refusedAt));
        }

        var sourceErrors = moduleDiagnostics.Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error
            && d.Diagnostic.Code != DiagnosticCodes.DeadContractMember)
            .ToLookup(d => d.ModuleName, d => d.Diagnostic);
        var typingErrors = new List<(string ModuleName, Diagnostic Diagnostic, AstNode? BranchJoin)>();
        foreach (var module in rewrittenModules)
        {
            var reported = sourceErrors[module.Name].Concat(typingErrors
                .Where(error => error.ModuleName == module.Name)
                .Select(error => error.Diagnostic)).ToList();
            var analysis = analyses.For(module);
            typingErrors.AddRange(analysis.Typed.DiagnosticsBeside(reported, analysis)
                .Select(hole => (module.Name, hole.Diagnostic, hole.BranchJoin)));
        }

        var replacedJoins = new List<AstNode>();
        if (deferredRejectionErrors.Count > 0)
        {
            var typingByModule = typingErrors.ToLookup(error => (string?)error.ModuleName);
            for (var i = deferredRejectionErrors.Count - 1; i >= 0; i--)
            {
                var (index, report, head) = deferredRejectionErrors[i];
                if (sourceErrors[report.ModuleName].Any(error => RejectionHeads.ContainsLocation(head, error.Location))
                    || typingByModule[report.ModuleName].Any(error =>
                        RejectionHeads.ContainsLocation(head, error.Diagnostic.Location)
                        && (error.BranchJoin is not { } join || !ResultFlow.Reaches(head, join))))
                    continue;
                moduleDiagnostics.Insert(index, report);
                replacedJoins.Add(head);
            }
        }
        foreach (var (moduleName, diagnostic, branchJoin) in typingErrors)
            if (branchJoin is null || !replacedJoins.Any(head => ResultFlow.Reaches(head, branchJoin)))
                AddModuleDiagnostics(moduleName, [diagnostic]);
        for (var moduleIndex = 0; moduleIndex < rewrittenModules.Count; moduleIndex++)
            AddModuleDiagnostics(rewrittenModules[moduleIndex].Name, slotOwnerArray[moduleIndex].AfterTyping);

        var copied = TransitionDecoration.CopiedClauseSpans(modules);
        if (copied.Count > 0)
        {
            var seen = new HashSet<ModuleDiagnostic>();
            moduleDiagnostics = moduleDiagnostics
                .Where(d => d.ModuleName is null || !copied.TryGetValue(d.ModuleName, out var spans)
                    || !TransitionDecoration.Within(d.Diagnostic.Location, spans) || seen.Add(d))
                .ToList();
        }

        var clashes = InlineRejectionClash.Spans(modules);
        if (clashes.Count > 0)
        {
            moduleDiagnostics = moduleDiagnostics
                .Where(d => d.ModuleName is null || !clashes.TryGetValue(d.ModuleName, out var spans)
                    || d.Diagnostic.Code == DiagnosticCodes.DuplicateDeclaration
                    || !TransitionDecoration.Within(d.Diagnostic.Location, spans))
                .ToList();
        }

        var primaryTable = modules.Count > 0
            ? tables[modules[0].Name]
            : new SymbolTable("");
        var annotated = TransitionTargets.Annotate(modules, rewrittenModules, analyses);
        if (!ReferenceEquals(annotated, modules))
            for (var i = 0; i < annotated.Count; i++)
                PreRewriteCache.CarryOver(modules[i], modules, annotated[i], annotated);
        if (config?.Complexity?.Max is { } maximum)
            for (var i = 0; i < annotated.Count; i++)
            {
                var module = annotated[i];
                if (!moduleDiagnostics.Any(d => d.ModuleName == module.Name && d.Diagnostic.Severity == DiagnosticSeverity.Error
                    && string.CompareOrdinal(d.Diagnostic.Code, "TRULIC3000") < 0))
                    AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.ComplexityCeiling(
                        rewrittenModules[i], maximum, analyses.For(rewrittenModules[i])));
            }
        // Advice reads final refusals and renders the author's syntax before UFCS rewriting.
        IReadOnlyList<PreconditionRewrite>[]? preconditionRewrites = null;
        if (preconditionAdvice)
        {
            var names = modules.ToLookup(module => module.Name);
            var errors = moduleDiagnostics.Where(report => report.Diagnostic.Severity == DiagnosticSeverity.Error)
                .ToLookup(report => report.ModuleName, report => report.Diagnostic);
            preconditionRewrites = new IReadOnlyList<PreconditionRewrite>[modules.Count];
            for (var i = 0; i < modules.Count; i++)
            {
                var module = modules[i];
                if (names[module.Name].Skip(1).Any())
                {
                    preconditionRewrites[i] = [];
                    continue;
                }

                var findings = IfRejectPreconditionAnalyzer.CollectFile(
                    module, analyses.For(rewrittenModules[i]), analyses, errors[module.Name].ToList());
                AddModuleDiagnostics(module.Name, findings.Select(finding => finding.Diagnostic));
                preconditionRewrites[i] = findings.Select(finding => finding.Rewrite).OfType<PreconditionRewrite>().ToList();
            }
        }

        analysed = new AnalysisResult(primaryTable, moduleDiagnostics.Select(d => d.Diagnostic).ToList(),
            moduleDiagnostics, annotated) { Analyses = analyses, PreconditionRewrites = preconditionRewrites, Inputs = inputs, Bound = hir };
        return analysed;
    }

    private static bool HasTypeUnion(ModuleDecl module) =>
        module.Declarations.OfType<UnionDecl>().Any(u => u.TypeCases.Count > 0);

    private static bool HasMultiTraitRecord(ModuleDecl module) =>
        module.Declarations.Any(d => d switch
        {
            ShapeDecl s => s.TraitImpls.Count >= 2,
            EntityDecl e => e.TraitImpls.Count >= 2,
            _ => false,
        });

    private static bool HasVerifyOrForallRows(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            if (decl is FunctionDecl fn
                && (fn.VerifyBlocks.Any(b => b.Assertions.Count > 0) || fn.ForallBlocks.Any(b => b.Assertions.Count > 0)))
                return true;
            if (TransitionOwnership.BlockOf(decl) is { } transitions
                && (transitions.VerifyBlocks.Any(b => b.Assertions.Count > 0)
                    || transitions.ForallBlocks.Any(b => b.Assertions.Count > 0)))
                return true;
        }
        return false;
    }

    private static string? FindMovedModule(
        Ast.ImportDecl import,
        IReadOnlyList<ModuleDecl> modules,
        Dictionary<string, SymbolTable> tables)
    {
        var leaf = import.ModulePath.Split('.')[^1];

        string? best = null;
        foreach (var module in modules)
        {
            if (string.Equals(module.Name, import.ModulePath, System.StringComparison.Ordinal))
                continue;
            if (!string.Equals(module.Name.Split('.')[^1], leaf, System.StringComparison.Ordinal))
                continue;

            if (import.TypeList.Count > 0 && tables.TryGetValue(module.Name, out var table))
            {
                var declaresAll = import.TypeList.All(n =>
                    table.ResolveOwnType(n) is not null || table.ResolveOwnFunction(n) is not null);
                if (!declaresAll)
                    continue;
            }

            // Keep the lexicographically smallest match for determinism.
            if (best is null || string.CompareOrdinal(module.Name, best) < 0)
                best = module.Name;
        }

        return best;
    }
}
