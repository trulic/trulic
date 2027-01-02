using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public record AnalysisResult(
    SymbolTable SymbolTable,
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics,
    IReadOnlyList<ParsedModule> Modules)
{
    internal DecisionIndex Decisions { get; init; } = DecisionIndex.Empty;

    internal ModuleAnalysisSet? Analyses { get; init; }

    internal IReadOnlyList<IReadOnlyList<PreconditionRewrite>>? PreconditionRewrites { get; init; }

    /// <summary>What a full analysis decided over the whole program, which an incremental analysis of a change to one
    /// function body reuses.</summary>
    internal ProgramFacts? Program { get; init; }

    /// <summary>The modules the analysis typed, in the order they were passed.</summary>
    internal IReadOnlyList<ParsedModule>? Expanded { get; init; }

    /// <summary>The modules as the caller passed them to the analysis, before any rewrite.</summary>
    internal IReadOnlyList<ParsedModule>? Inputs { get; init; }

    private sealed record HirCache(IReadOnlyList<ParsedModule> Inputs, IReadOnlyList<Hir.BoundModule> Bound);

    private HirCache? _hir;

    private IReadOnlyDictionary<string, int>? _complexities;

    internal IReadOnlyDictionary<string, int> GetOrComputeComplexities(Func<IReadOnlyDictionary<string, int>> build)
    {
        if (System.Threading.Volatile.Read(ref _complexities) is { } cached)
            return cached;
        var built = build();
        return System.Threading.Interlocked.CompareExchange(ref _complexities, built, null) ?? built;
    }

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

/// <summary>The symbol tables, governed unions and event unions a full analysis decided over its program.</summary>
internal sealed record ProgramFacts(
    IReadOnlyDictionary<string, SymbolTable> Tables,
    IReadOnlyList<string> GovernedUnions,
    HashSet<string> EventUnions,
    bool EventUnionsKnown);

public sealed class SemanticAnalyzer
{
    public static AnalysisResult Analyze(
        IReadOnlyList<ParsedModule> modules,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? modulePaths = null,
        string? configDirectory = null,
        ProjectBoundaries? projects = null) =>
        AnalyzeCore(modules, config, modulePaths, configDirectory, preconditionAdvice: true, projects: projects, bindDecisions: true);

    internal static AnalysisResult AnalyzeProject(IReadOnlyList<ParsedModule> modules, bool complete,
        Config.TrulicProjectConfig? config, IReadOnlyList<string>? modulePaths, string? configDirectory, ProjectBoundaries? projects,
        int? ownModuleCount = null) =>
        AnalyzeCore(modules, config, modulePaths, configDirectory, preconditionAdvice: true, projects: projects, bindDecisions: complete, ownModuleCount: ownModuleCount);

    // An executable dependency closure can omit both definitions and targets of business decisions.
    internal static AnalysisResult AnalyzeComponent(IReadOnlyList<ParsedModule> modules, Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? modulePaths = null, string? configDirectory = null, ProjectBoundaries? projects = null) =>
        AnalyzeCore(modules, config, modulePaths, configDirectory, preconditionAdvice: true, projects: projects);

    internal static (IReadOnlyList<ParsedModule> Modules, IReadOnlyList<ModuleDiagnostic> Diagnostics) ResolveIdentities(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<string> paths, Config.TrulicProjectConfig? config,
        string? configDirectory, ProjectBoundaries? projects) =>
        projects is null
            ? ModuleIdentityResolver.Resolve(modules, paths, config, configDirectory)
            : projects.ResolveIdentities(modules, paths);

    internal static AnalysisResult AnalyzeWithoutPreconditionAdvice(IReadOnlyList<ParsedModule> modules) =>
        AnalyzeCore(modules, null, null, null, preconditionAdvice: false);

    internal static AnalysisResult AnalyzeForMutation(
        IReadOnlyList<ParsedModule> modules,
        Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? modulePaths,
        string? configDirectory) =>
        AnalyzeCore(modules, config, modulePaths, configDirectory, preconditionAdvice: PreconditionAdviceCanReject(config));

    /// <summary>The analysis of <paramref name="program"/>, a full analysis's program with one function body
    /// changed, over the changed module only (<see cref="IncrementalAnalysis"/>).</summary>
    internal static AnalysisResult AnalyzeChange(
        IReadOnlyList<ParsedModule> program, Config.TrulicProjectConfig? config, IncrementalAnalysis.Change change,
        bool preconditionAdvice = false, IReadOnlyList<string>? modulePaths = null, ProjectBoundaries? projects = null) =>
        AnalyzeCore(program, config, modulePaths, null, preconditionAdvice: preconditionAdvice, change, projects);

    internal static bool PreconditionAdviceCanReject(Config.TrulicProjectConfig? config) =>
        config is not null && (
            (config.Diagnostics.TryGetValue(DiagnosticCodes.IfRejectShouldBePrecondition, out var s1) && s1 == Config.ConfigSeverityOverride.Error)
            || (config.Diagnostics.TryGetValue(DiagnosticCodes.LetBoundIfRejectShouldBePrecondition, out var s2) && s2 == Config.ConfigSeverityOverride.Error)
            || (config.Diagnostics.TryGetValue(DiagnosticCodes.CompoundIfRejectShouldBePrecondition, out var s3) && s3 == Config.ConfigSeverityOverride.Error)
            || (config.Diagnostics.TryGetValue(DiagnosticCodes.IfRejectChainShouldBePreconditions, out var s4) && s4 == Config.ConfigSeverityOverride.Error));

    internal static bool ParamsAreSameTypePermutation(
        IReadOnlyList<ParameterSyntax> a, IReadOnlyList<ParameterSyntax> b, out bool permuted)
    {
        permuted = false;
        if (a.Count != b.Count) return false;
        var exact = true;
        for (var i = 0; i < a.Count; i++)
        {
            if (!SameParameter(a[i], b[i]))
            {
                exact = false;
                break;
            }
        }
        if (exact) return true;
        permuted = true;

        var byName = new Dictionary<string, ParameterSyntax>(a.Count, System.StringComparer.Ordinal);
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Name is not { } nameA
                || !SameTokens(a[i].Type?.Node, b[i].Type?.Node)
                || !SameTagLists(a[i].Tags, b[i].Tags))
                return false;
            byName[nameA] = a[i];
        }
        for (var i = 0; i < b.Count; i++)
        {
            if (b[i].Name is not { } nameB
                || !byName.TryGetValue(nameB, out var orig)
                || !SameTokens(orig.Type?.Node, b[i].Type?.Node)
                || !SameTagLists(orig.Tags, b[i].Tags))
                return false;
        }
        return true;

        static bool SameParameter(ParameterSyntax left, ParameterSyntax right) =>
            string.Equals(left.Name, right.Name, System.StringComparison.Ordinal)
            && SameTokens(left.Type?.Node, right.Type?.Node)
            && SameTagLists(left.Tags, right.Tags);

        static bool SameTagLists(IReadOnlyList<TagApplicationSyntax> left, IReadOnlyList<TagApplicationSyntax> right)
        {
            if (left.Count != right.Count) return false;
            for (var i = 0; i < left.Count; i++)
                if (!SameTokens(left[i].Node, right[i].Node))
                    return false;
            return true;
        }

        static bool SameTokens(SyntaxNode? left, SyntaxNode? right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left is null || right is null) return false;
            using var le = left.DescendantTokens().GetEnumerator();
            using var re = right.DescendantTokens().GetEnumerator();
            while (true)
            {
                var lm = le.MoveNext();
                var rm = re.MoveNext();
                if (lm != rm) return false;
                if (!lm) return true;
                if (le.Current.Kind != re.Current.Kind
                    || !string.Equals(le.Current.Text, re.Current.Text, System.StringComparison.Ordinal))
                    return false;
            }
        }
    }

    private static AnalysisResult AnalyzeCore(
        IReadOnlyList<ParsedModule> modules, Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? modulePaths, string? configDirectory, bool preconditionAdvice,
        IncrementalAnalysis.Change? change = null, ProjectBoundaries? projects = null, bool bindDecisions = false,
        int? ownModuleCount = null)
    {
        var moduleDiagnostics = new List<ModuleDiagnostic>();
        var deferredRejectionErrors = new List<(int Index, ModuleDiagnostic Report, SyntaxNode Head)>();
        var deferredRejectionHeads = new HashSet<(string Module, SourceLocation Location)>();

        // An incremental analysis (ADR-0049) runs these same steps, in this order, over a program where only the
        // changed module is a target: a step over each module runs over the targets, and a step over the whole program
        // that a change to one function body does not reach keeps the baseline's result.
        // When ownModuleCount is set (e.g. a project referencing other projects whose diagnostics are reported by their
        // own compile per ADR-0050), single-module diagnostic passes only inspect indices [0, ownModuleCount).
        var diagCount = change is null && ownModuleCount is { } ownCount && ownCount >= 0 && ownCount < modules.Count
            ? ownCount
            : modules.Count;
        int[] targetIndices;
        if (change is not null)
        {
            targetIndices = [change.ModuleIndex];
        }
        else
        {
            targetIndices = new int[diagCount];
            for (var idx = 0; idx < diagCount; idx++)
                targetIndices[idx] = idx;
        }
        IReadOnlyList<int> TargetIndices() => targetIndices;
        IReadOnlyList<ParsedModule> Targets()
        {
            if (change is not null) return [modules[change.ModuleIndex]];
            if (diagCount == modules.Count) return modules;
            var subset = new ParsedModule[diagCount];
            for (var idx = 0; idx < diagCount; idx++)
                subset[idx] = modules[idx];
            return subset;
        }

        void AddModuleDiagnostics(string moduleName, IEnumerable<Diagnostic> newDiagnostics,
            IReadOnlyDictionary<Diagnostic, SyntaxNode>? deferred = null)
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

        var (resolvedModules, identityDiagnostics) = change is not null
            ? (modules, System.Array.Empty<ModuleDiagnostic>())
            : ResolveIdentities(modules, modulePaths ?? System.Array.Empty<string>(), config, configDirectory, projects);
        var projectOf = change is not null ? change.Scope.ProjectOf : projects?.ByModule(resolvedModules, modulePaths);
        if (change is not null)
            config = change.Scope.EffectiveConfig;
        else if (projects is not null)
            config = projects.WithReferencePrefixes(config, resolvedModules, modulePaths);
        var inputs = resolvedModules;
        modules = resolvedModules;
        moduleDiagnostics.AddRange(identityDiagnostics);
        AnalysisResult? analysed = null;
        IReadOnlyList<ModuleDiagnostic> Reported() => analysed is { } done
            ? done.ModuleDiagnostics
            : throw new System.InvalidOperationException("BoundModule.Diagnostics cannot be read before analysis completes.");

        if (projectOf is not null)
            foreach (var module in Targets())
                AddModuleDiagnostics(module.Name, ProjectBoundaries.UnreferencedImports(module, projectOf));

        var scopeFeatures = change is not null ? change.Scope.ScopeFeatures : (IncrementalAnalysis.ScopeFeatureFlags)(-1);

        if (change is null || !change.StripKeptVerify)
            foreach (var module in Targets())
                AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.VerificationBeforeBody(module));

        foreach (var module in Targets())
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.TableRowWidths(module));

        if (change is null)
        {
            foreach (var module in Targets())
                if (VariantDomains.TryModuleSyntax(module) is { } moduleSyntax)
                    AddModuleDiagnostics(module.Name, moduleSyntax.Declarations.OfType<ProjectionDeclarationSyntax>()
                        .Select(projection => TransitionAnalyzer.RetiredProjection(projection, module)));

            foreach (var module in Targets())
                AddModuleDiagnostics(module.Name, RetiredFactBindings.Decide(module, modules));

            foreach (var module in Targets())
                AddModuleDiagnostics(module.Name, TransitionAnalyzer.CheckWrittenParameters(module));
        }
        foreach (var module in Targets())
            AddModuleDiagnostics(module.Name, SelfBinderAnalyzer.Analyze(module));
        if (change is null)
            moduleDiagnostics.AddRange(TransitionDecoration.Check(modules));

        var writtenAnalyses = change is null
            ? ModuleAnalysisSet.Build(modules)
            : change.Scope.AnalysesWith(modules, change);
        if (change is null && modules.Count >= 4)
        {
            System.Threading.Tasks.Parallel.For(0, modules.Count, i => _ = writtenAnalyses.For(modules[i]));
        }

        if (change is null)
            foreach (var module in Targets())
                AddModuleDiagnostics(module.Name, ExternModuleAnalyzer.Analyze(module));

        foreach (var module in Targets())
            AddModuleDiagnostics(module.Name, BytesConstructorAnalyzer.Analyze(
                module, modules, (m, _) => writtenAnalyses.For(m)));

        foreach (var module in Targets())
            AddModuleDiagnostics(module.Name, BuiltInConstructorAnalyzer.Analyze(
                module, modules, writtenAnalyses.For(module)));

        var governedUnions = change?.Scope.GovernedUnions ?? TransitionOwnership.Governors(modules).Keys.ToList();
        if (change is null)
            foreach (var module in Targets())
                AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.ReservedVariantNames(module, governedUnions));

        foreach (var module in Targets())
            AddModuleDiagnostics(module.Name, CheckLabelAnalyzer.Analyze(module));

        if (change is null || !change.StripKeptVerify)
        {
            foreach (var module in Targets())
                AddModuleDiagnostics(module.Name, VerifyLabelAnalyzer.Analyze(module));

            foreach (var module in Targets())
                if (module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
                    AddModuleDiagnostics(module.Name, RetiredRowForms.Analyze(syntax).ToList());
        }

        foreach (var module in Targets())
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.ValueNameCases(module));

        Dictionary<string, int>? nameCounts = null;
        if (change is null)
        {
            nameCounts = new Dictionary<string, int>(modules.Count, System.StringComparer.Ordinal);
            foreach (var module in modules)
                nameCounts[module.Name] = nameCounts.TryGetValue(module.Name, out var c) ? c + 1 : 1;
            foreach (var i in TargetIndices())
            {
                var module = modules[i];
                if (nameCounts[module.Name] > 1)
                    AddModuleDiagnostics(module.Name, [new Diagnostic(
                        DiagnosticCodes.DuplicateModule,
                        $"Module '{module.Name}' is declared more than once. Module names must be " +
                        "unique — they key the symbol table, import resolution, and the emit " +
                        "namespace. Rename one of the declarations.",
                        DiagnosticSeverity.Error,
                        module.Location) { SourceFile = i < modulePaths?.Count ? modulePaths[i] : null }]);
            }
        }

        Dictionary<string, SymbolTable> tables;
        if (change is not null)
        {
            tables = change.Scope.TablesWith(modules[change.ModuleIndex], change.DeclarationIndex);
        }
        else
        {
            // Phase 1: build a symbol table per module
            tables = new Dictionary<string, SymbolTable>();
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
                var moduleImports = VariantDomains.TryModuleSyntax(module)?.Imports ?? [];

                foreach (var import in moduleImports)
                {
                    if (string.Equals(import.ModulePath, module.Name, System.StringComparison.Ordinal))
                        continue;

                    if (import.ModulePath is { } importPath && tables.TryGetValue(importPath, out var sourceTable))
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
        }

        // A changed function body changes no import, name or type; a call it adds that closes a cycle is a change the
        // incremental analysis does not take (IncrementalAnalysis.Analyze).
        if (change is null)
        {
            moduleDiagnostics.AddRange(ImportGraphAnalyzer.Analyze(modules));

            moduleDiagnostics.AddRange(ExamplesImportAnalyzer.Analyze(modules));

            var byName = ModuleVisibility.BuildModuleLookup(modules);
            foreach (var module in Targets())
                AddModuleDiagnostics(module.Name, UnusedImportAnalyzer.Analyze(module, byName));

            moduleDiagnostics.AddRange(EmitNamespaceCollisionAnalyzer.Analyze(modules, config));

            moduleDiagnostics.AddRange(BoundaryParserTypeAnalyzer.Analyze(
                modules, (m, _) => writtenAnalyses.For(m)));

            moduleDiagnostics.AddRange(BoundaryWireNameAnalyzer.Analyze(modules, config));
        }

        // The typed IR reads the analysis' typing: every module is analysed as written, without cloning.
        IReadOnlyList<Hir.BoundModule> hir;
        if (change is not null && change.Scope.Baseline.Bound is { Count: > 0 } baseBound && baseBound.Count == inputs.Count)
        {
            var mergedHir = new Hir.BoundModule[inputs.Count];
            for (var m = 0; m < inputs.Count; m++)
                mergedHir[m] = m == change.ModuleIndex
                    ? Hir.HirBinder.BindSingleFunction(
                        inputs[m], writtenAnalyses.For(inputs[m]), baseBound[m],
                        change.Scope.StrippedBaselineDeclarationsOf(m), change.DeclarationIndex, Reported)
                    : baseBound[m];
            hir = mergedHir;
        }
        else
        {
            hir = Hir.HirBinder.Bind(inputs, writtenAnalyses, Reported);
        }

        var slotOwnerArray = new IReadOnlyList<Diagnostic>[modules.Count];
        if (TargetIndices().Count >= 4)
        {
            System.Threading.Tasks.Parallel.ForEach(TargetIndices(), i =>
            {
                slotOwnerArray[i] = NumericNarrowingAnalyzer.Analyze(
                    hir[i], tables[inputs[i].Name],
                    precomputedVisibleAliases: change?.Scope.VisibleAliasesOf(i));
            });
        }
        else
        {
            foreach (var i in TargetIndices())
            {
                slotOwnerArray[i] = NumericNarrowingAnalyzer.Analyze(
                    hir[i], tables[inputs[i].Name],
                    precomputedVisibleAliases: change?.Scope.VisibleAliasesOf(i));
            }
        }

        if (change is null)
        {
            moduleDiagnostics.AddRange(RecursionAnalyzer.Analyze(modules, hir));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, SurfaceRulesAnalyzer.AliasCycles(hir[i]));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, SurfaceRulesAnalyzer.RecursiveValueLayouts(hir[i]));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, SurfaceRulesAnalyzer.RecursiveGenericGrowth(hir[i]));
        }

        // Phase 3: type checking
        if (TargetIndices().Count >= 4)
        {
            var typeCheckResults = new (IReadOnlyList<Diagnostic> Diagnostics, Dictionary<Diagnostic, SyntaxNode> Deferred)[modules.Count];
            System.Threading.Tasks.Parallel.ForEach(TargetIndices(), i =>
            {
                var checker = new TypeChecker(
                    tables[inputs[i].Name], modules, tables, hir[i].Analysis);
                typeCheckResults[i] = (checker.Check(hir[i]), checker.DeferredRejectionDiagnostics);
            });
            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, typeCheckResults[i].Diagnostics, typeCheckResults[i].Deferred);
        }
        else
        {
            foreach (var i in TargetIndices())
            {
                var checker = new TypeChecker(
                    tables[inputs[i].Name], modules, tables, hir[i].Analysis);
                AddModuleDiagnostics(inputs[i].Name, checker.Check(hir[i]), checker.DeferredRejectionDiagnostics);
            }
        }

        foreach (var i in TargetIndices())
            AddModuleDiagnostics(inputs[i].Name, SurfaceRulesAnalyzer.GenericTypeArgumentSpellings(hir[i]));

        var sharedEmitContext = change?.Scope.EmitContext ?? Naming.EmitContext.Build(modules);
        if (targetIndices.Length >= 4)
        {
            var judge = change?.Scope.Judge ?? CoreIr.Evaluation.CoreJudge.Over(writtenAnalyses);
            var stageAResults = new (List<Diagnostic> Direct, List<Diagnostic> ContractDiags, Dictionary<Diagnostic, SyntaxNode> ContractDeferred, List<Diagnostic> PostContract)[targetIndices.Length];
            System.Threading.Tasks.Parallel.For(0, targetIndices.Length, t =>
            {
                var i = targetIndices[t];
                var moduleName = inputs[i].Name;
                var table = tables[moduleName];
                var direct = new List<Diagnostic>();
                direct.AddRange(UndefinedReferenceAnalyzer.Analyze(hir[i], table, precomputedEmitContext: sharedEmitContext));
                direct.AddRange(MemberCallAnalyzer.AnalyzeTemporalMembers(hir[i]));
                var validator = new ContractValidator(table);
                var contractDiags = new List<Diagnostic>(validator.Validate(hir[i]));
                var post = new List<Diagnostic>();
                post.AddRange(SureLandingAnalyzer.Analyze(hir[i], judge));
                stageAResults[t] = (direct, contractDiags, validator.DeferredRejectionDiagnostics, post);
            });
            for (var t = 0; t < targetIndices.Length; t++)
            {
                var i = targetIndices[t];
                AddModuleDiagnostics(inputs[i].Name, stageAResults[t].Direct);
            }
            for (var t = 0; t < targetIndices.Length; t++)
            {
                var i = targetIndices[t];
                AddModuleDiagnostics(inputs[i].Name, stageAResults[t].ContractDiags, stageAResults[t].ContractDeferred);
            }
            for (var t = 0; t < targetIndices.Length; t++)
            {
                var i = targetIndices[t];
                AddModuleDiagnostics(inputs[i].Name, stageAResults[t].PostContract);
            }
        }
        else
        {
            foreach (var moduleIndex in TargetIndices())
            {
                var moduleName = inputs[moduleIndex].Name;
                AddModuleDiagnostics(
                    moduleName, UndefinedReferenceAnalyzer.Analyze(
                        hir[moduleIndex], tables[moduleName], precomputedEmitContext: sharedEmitContext));
                AddModuleDiagnostics(moduleName, MemberCallAnalyzer.AnalyzeTemporalMembers(hir[moduleIndex]));
            }

            // Phase 4: contract validation
            foreach (var i in TargetIndices())
            {
                var moduleName = inputs[i].Name;
                var validator = new ContractValidator(tables[moduleName]);
                if (change is not null
                    && change.DeclarationIndex < hir[i].Declarations.Length
                    && hir[i].Declarations[change.DeclarationIndex] is Hir.BoundFunctionDecl changedFn)
                {
                    if (change.StripKeptVerify
                        && change.Scope.Baseline.Bound is { Count: > 0 } baseHirList
                        && i < baseHirList.Count
                        && change.DeclarationIndex < baseHirList[i].Declarations.Length
                        && baseHirList[i].Declarations[change.DeclarationIndex] is Hir.BoundFunctionDecl baseFn
                        && (!baseFn.Verify.IsEmpty || !baseFn.Forall.IsEmpty))
                    {
                        changedFn = changedFn with { Verify = baseFn.Verify, Forall = baseFn.Forall };
                    }
                    AddModuleDiagnostics(moduleName, validator.ValidateSingleFunction(hir[i], changedFn), validator.DeferredRejectionDiagnostics);
                }
                else
                {
                    AddModuleDiagnostics(moduleName, validator.Validate(hir[i]), validator.DeferredRejectionDiagnostics);
                }
            }

            if (change is null || (scopeFeatures & IncrementalAnalysis.ScopeFeatureFlags.HasCheckedType) != 0)
            {
                var judge = change?.Scope.Judge ?? CoreIr.Evaluation.CoreJudge.Over(writtenAnalyses);
                foreach (var i in TargetIndices())
                    AddModuleDiagnostics(inputs[i].Name, SureLandingAnalyzer.Analyze(hir[i], judge));
            }
        }

        var boundEnteredReaders = change is null ? hir.Select(TransitionTargets.EnteredBy).ToList() : [];
        if (change is null)
            foreach (var index in TargetIndices())
            {
                var moduleName = inputs[index].Name;
                var entered = TransitionTargets.EnteredByAny(boundEnteredReaders[index], boundEnteredReaders);
                AddModuleDiagnostics(moduleName, TransitionFacts.Participants(hir[index], config));
                AddModuleDiagnostics(moduleName, TransitionAnalyzer.CheckExhaustiveness(
                    hir[index], tables[moduleName], entered, TransitionTargets.CallsBy(hir[index])));
            }

        if (targetIndices.Length >= 4)
        {
            var midResults = new List<Diagnostic>[targetIndices.Length];
            System.Threading.Tasks.Parallel.For(0, targetIndices.Length, t =>
            {
                var i = targetIndices[t];
                var h = hir[i];
                var table = tables[inputs[i].Name];
                var list = new List<Diagnostic>();
                list.AddRange(TransitionAnalyzer.CheckTableExhaustiveness(h));
                if (change is null)
                {
                    var entered = TransitionTargets.EnteredByAny(boundEnteredReaders[i], boundEnteredReaders);
                    list.AddRange(TransitionGraphAnalyzer.Analyze(h, entered));
                }
                if (change is null || (scopeFeatures & IncrementalAnalysis.ScopeFeatureFlags.HasTag) != 0)
                    list.AddRange(TaintAnalyzer.AnalyzeWithOwner(h, tables));
                list.AddRange(TransitionAnalyzer.CheckMatchExhaustiveness(h, table));
                list.AddRange(ForeignVariantPatternAnalyzer.Analyze(h, table));
                list.AddRange(TransitionAnalyzer.CheckTableCellTyping(h, table));
                list.AddRange(ExampleIsolationAnalyzer.Analyze(h));
                if (change is null)
                {
                    list.AddRange(ExampleCycleAnalyzer.Analyze(h));
                    list.AddRange(TransitionAnalyzer.CheckGovernedFieldWrites(h));
                    list.AddRange(TransitionAnalyzer.CheckGovernedCreations(h));
                    list.AddRange(EntityIdentityAnalyzer.Analyze(h, out _));
                    list.AddRange(HostMemberNameAnalyzer.Analyze(h, governedUnions));
                }
                midResults[t] = list;
            });
            for (var t = 0; t < targetIndices.Length; t++)
                AddModuleDiagnostics(inputs[targetIndices[t]].Name, midResults[t]);
            if (change is null)
            {
                var anyTypeUnion = inputs.Any(HasTypeUnion);
                if (anyTypeUnion)
                    foreach (var i in TargetIndices())
                        if (HasTypeUnion(inputs[i]) || HasMultiTraitRecord(inputs[i]))
                            AddModuleDiagnostics(inputs[i].Name, TypeUnionAnalyzer.Analyze(hir[i]));
            }
        }
        else
        {
            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, TransitionAnalyzer.CheckTableExhaustiveness(hir[i]));

            if (change is null)
                foreach (var index in TargetIndices())
                {
                    var entered = TransitionTargets.EnteredByAny(boundEnteredReaders[index], boundEnteredReaders);
                    AddModuleDiagnostics(inputs[index].Name, TransitionGraphAnalyzer.Analyze(hir[index], entered));
                }

            // Phase 8: taint analysis (v0.4)
            if (change is null || (scopeFeatures & IncrementalAnalysis.ScopeFeatureFlags.HasTag) != 0)
                foreach (var i in TargetIndices())
                {
                    AddModuleDiagnostics(inputs[i].Name, TaintAnalyzer.AnalyzeWithOwner(hir[i], tables));
                }

            foreach (var i in TargetIndices())
            {
                var moduleName = inputs[i].Name;
                var table = tables[moduleName];
                AddModuleDiagnostics(moduleName, TransitionAnalyzer.CheckMatchExhaustiveness(hir[i], table));
                AddModuleDiagnostics(moduleName, ForeignVariantPatternAnalyzer.Analyze(hir[i], table));
                AddModuleDiagnostics(moduleName, TransitionAnalyzer.CheckTableCellTyping(hir[i], table));
            }

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, ExampleIsolationAnalyzer.Analyze(hir[i]));

            if (change is null)
            {
                foreach (var i in TargetIndices())
                {
                    AddModuleDiagnostics(inputs[i].Name, ExampleCycleAnalyzer.Analyze(hir[i]));
                    AddModuleDiagnostics(inputs[i].Name, TransitionAnalyzer.CheckGovernedFieldWrites(hir[i]));
                    AddModuleDiagnostics(inputs[i].Name, TransitionAnalyzer.CheckGovernedCreations(hir[i]));
                }
            }

            if (change is null)
            {
                // Phase 11: entity identity resolution
                foreach (var i in TargetIndices())
                {
                    AddModuleDiagnostics(inputs[i].Name, EntityIdentityAnalyzer.Analyze(hir[i], out _));
                }

                var anyTypeUnion = inputs.Any(HasTypeUnion);
                if (anyTypeUnion)
                    foreach (var i in TargetIndices())
                        if (HasTypeUnion(inputs[i]) || HasMultiTraitRecord(inputs[i]))
                            AddModuleDiagnostics(inputs[i].Name, TypeUnionAnalyzer.Analyze(hir[i]));

                foreach (var i in TargetIndices())
                {
                    AddModuleDiagnostics(
                        inputs[i].Name,
                        HostMemberNameAnalyzer.Analyze(hir[i], governedUnions));
                }
            }
        }

        if (change is null || !change.StripKeptVerify)
            foreach (var i in TargetIndices())
                if (VariantDomains.TryModuleSyntax(inputs[i])?.Declarations.OfType<FunctionDeclarationSyntax>().Any(f => f.ForallBlocks.Count > 0) == true)
                    AddModuleDiagnostics(inputs[i].Name, SurfaceRulesAnalyzer.ForallBindings(hir[i]));

        HashSet<string> eventUnions;
        bool eventUnionsKnown;
        if (change is null)
            eventUnions = IntentInferrer.InferEventUnionNames(modules, writtenAnalyses.For, out eventUnionsKnown);
        else
            (eventUnions, eventUnionsKnown) = (change.Scope.EventUnions, change.Scope.EventUnionsKnown);
        var contracts = config?.ReferenceProjects is { Count: > 0 }
            ? IntentInferrer.EventContracts(modules, writtenAnalyses.For, config)
            : null;
        // A help that quotes a row or a definition hides what the guide hides (§9.6).
        // IncrementalAnalysis declines programs with tag declarations, so only the changed module needs inspection.
        var hiddenSource = change is null
            ? new Docs.DocHiddenSource(hir)
            : new Docs.DocHiddenSource([hir[change.ModuleIndex]]);
        // The retired row forms quote the row's expected value, which the binding shows to be hidden or not.
        foreach (var i in TargetIndices())
        {
            var name = inputs[i].Name;
            var retired = Enumerable.Range(0, moduleDiagnostics.Count).Where(at => moduleDiagnostics[at].ModuleName == name
                && moduleDiagnostics[at].Diagnostic.Code is DiagnosticCodes.RetiredIsComparison or DiagnosticCodes.RowTagClaim).ToList();
            if (retired.Count == 0 || inputs[i].SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
                continue;
            var hidden = hiddenSource.Of(inputs[i]);
            if (hidden.Count == 0)
                continue;
            var shown = RetiredRowForms.Analyze(syntax, node => Docs.DocHiddenSource.Hides(hidden, node)).ToList();
            if (shown.Count == retired.Count)
                for (var at = 0; at < retired.Count; at++)
                    moduleDiagnostics[retired[at]] = moduleDiagnostics[retired[at]] with { Diagnostic = shown[at] };
        }
        if (targetIndices.Length >= 4)
        {
            var stageBResults = new List<Diagnostic>[targetIndices.Length];
            System.Threading.Tasks.Parallel.For(0, targetIndices.Length, t =>
            {
                var i = targetIndices[t];
                var h = hir[i];
                var list = new List<Diagnostic>();
                list.AddRange(VariantConstructionAnalyzer.Analyze(h, hiddenSource));
                list.AddRange(SurfaceRulesAnalyzer.EventValues(h, eventUnions, eventUnionsKnown, contracts));
                list.AddRange(h.Facts.CallLabelErrors);
                list.AddRange(DecisionSpellingAnalyzer.Analyze(h));
                list.AddRange(RejectionRowAnalyzer.Analyze(h, hiddenSource));
                list.AddRange(SurfaceRulesAnalyzer.VerifyExpectations(h));
                list.AddRange(SurfaceRulesAnalyzer.SubjectKeywords(h));
                list.AddRange(RowVacuityAnalyzer.Analyze(h, hiddenSource));
                list.AddRange(EntityExpectationAnalyzer.Analyze(h, hiddenSource));
                if (HasVerifyOrForallRows(inputs[i]))
                    list.AddRange(SurfaceRulesAnalyzer.VerifyRowLabels(h, hiddenSource));
                list.AddRange(SurfaceRulesAnalyzer.ExpressionPositionMatches(h));
                list.AddRange(FallOffAnalyzer.Analyze(h));
                list.AddRange(FieldNameAnalyzer.Analyze(h));
                list.AddRange(DivisionGuardAnalyzer.Analyze(h));
                list.AddRange(OptionPresence.Analyze(h));
                list.AddRange(IntegerRangeAnalyzer.Analyze(h, slotOwnerArray[i]));
                list.AddRange(MemberCallAnalyzer.AnalyzePostRewrite(h));
                list.AddRange(IntrinsicCallAnalyzer.Analyze(h));
                stageBResults[t] = list;
            });
            for (var t = 0; t < targetIndices.Length; t++)
                AddModuleDiagnostics(inputs[targetIndices[t]].Name, stageBResults[t]);
        }
        else
        {
            foreach (var moduleIndex in TargetIndices())
            {
                var moduleName = inputs[moduleIndex].Name;
                AddModuleDiagnostics(moduleName, VariantConstructionAnalyzer.Analyze(hir[moduleIndex], hiddenSource));
                AddModuleDiagnostics(moduleName, SurfaceRulesAnalyzer.EventValues(
                    hir[moduleIndex], eventUnions, eventUnionsKnown, contracts));
                AddModuleDiagnostics(moduleName, hir[moduleIndex].Facts.CallLabelErrors);
                AddModuleDiagnostics(moduleName, DecisionSpellingAnalyzer.Analyze(hir[moduleIndex]));
                if (change is null || !change.StripKeptVerify)
                {
                    AddModuleDiagnostics(moduleName, RejectionRowAnalyzer.Analyze(hir[moduleIndex], hiddenSource));
                    AddModuleDiagnostics(moduleName, SurfaceRulesAnalyzer.VerifyExpectations(hir[moduleIndex]));
                    AddModuleDiagnostics(moduleName, SurfaceRulesAnalyzer.SubjectKeywords(hir[moduleIndex]));
                    AddModuleDiagnostics(moduleName, RowVacuityAnalyzer.Analyze(hir[moduleIndex], hiddenSource));
                    AddModuleDiagnostics(moduleName, EntityExpectationAnalyzer.Analyze(hir[moduleIndex], hiddenSource));
                    if (HasVerifyOrForallRows(inputs[moduleIndex]))
                        AddModuleDiagnostics(moduleName, SurfaceRulesAnalyzer.VerifyRowLabels(hir[moduleIndex], hiddenSource));
                }
            }

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, SurfaceRulesAnalyzer.ExpressionPositionMatches(hir[i]));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, FallOffAnalyzer.Analyze(hir[i]));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, FieldNameAnalyzer.Analyze(hir[i]));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, DivisionGuardAnalyzer.Analyze(hir[i]));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, OptionPresence.Analyze(hir[i]));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, IntegerRangeAnalyzer.Analyze(hir[i], slotOwnerArray[i]));

            foreach (var i in TargetIndices())
            {
                AddModuleDiagnostics(inputs[i].Name, MemberCallAnalyzer.AnalyzePostRewrite(hir[i]));
                AddModuleDiagnostics(inputs[i].Name, IntrinsicCallAnalyzer.Analyze(hir[i]));
            }
        }

        if (targetIndices.Length >= 4)
        {
            var diagLookupForSurface = moduleDiagnostics.ToLookup(d => d.ModuleName, d => d.Diagnostic);
            var surfaceResults = new IReadOnlyList<Diagnostic>[targetIndices.Length];
            System.Threading.Tasks.Parallel.For(0, targetIndices.Length, t =>
            {
                var i = targetIndices[t];
                var moduleName = inputs[i].Name;
                var ownDiags = diagLookupForSurface[moduleName];
                var refusedHeads = new HashSet<SourceLocation>();
                var reportedMembers = new HashSet<SourceLocation>();
                foreach (var d in ownDiags)
                {
                    if (d.Code == DiagnosticCodes.ForallParameterNotBound) refusedHeads.Add(d.Location);
                    else if (d.Code == DiagnosticCodes.UndeclaredMember) reportedMembers.Add(d.Location);
                }
                var typed = hir[i].Facts;
                surfaceResults[t] = MemberSurfaceAnalyzer.Analyze(
                    hir[i], tables[moduleName], refusedHeads,
                    receiver => Hir.BoundModule.SymbolOf(receiver) is Hir.BoundPatternBinderSymbol binder
                            && typed.FollowsARefusedPattern(binder.Binder)
                        || Hir.BoundModule.SymbolOf(receiver) is Hir.BoundLambdaParameterSymbol parameter
                            && receiver.Type is null && typed.FollowsARefusedPattern(parameter.Lambda),
                    reportedMembers,
                    precomputedEmitContext: sharedEmitContext);
            });
            for (var t = 0; t < targetIndices.Length; t++)
                AddModuleDiagnostics(inputs[targetIndices[t]].Name, surfaceResults[t]);
        }
        else
        {
            foreach (var i in TargetIndices())
            {
                var moduleName = inputs[i].Name;
                var refusedHeads = new HashSet<SourceLocation>(moduleDiagnostics
                    .Where(d => d.ModuleName == moduleName
                        && d.Diagnostic.Code == DiagnosticCodes.ForallParameterNotBound)
                    .Select(d => d.Diagnostic.Location));
                var typed = hir[i].Facts;
                var reportedMembers = new HashSet<SourceLocation>(moduleDiagnostics
                    .Where(d => d.ModuleName == moduleName && d.Diagnostic.Code == DiagnosticCodes.UndeclaredMember)
                    .Select(d => d.Diagnostic.Location));
                AddModuleDiagnostics(moduleName, MemberSurfaceAnalyzer.Analyze(
                    hir[i], tables[moduleName], refusedHeads,
                    receiver => Hir.BoundModule.SymbolOf(receiver) is Hir.BoundPatternBinderSymbol binder
                            && typed.FollowsARefusedPattern(binder.Binder)
                        || Hir.BoundModule.SymbolOf(receiver) is Hir.BoundLambdaParameterSymbol parameter
                            && receiver.Type is null && typed.FollowsARefusedPattern(parameter.Lambda),
                    reportedMembers,
                    precomputedEmitContext: sharedEmitContext));
            }
        }

        foreach (var moduleIndex in TargetIndices())
            AddModuleDiagnostics(modules[moduleIndex].Name, slotOwnerArray[moduleIndex]);

        if (change is null)
            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, GenericCheckVisibilityAnalyzer.Analyze(hir[i],
                    [.. moduleDiagnostics
                        .Where(d => d.ModuleName == inputs[i].Name
                            && d.Diagnostic.Code is DiagnosticCodes.UndeclaredMember or DiagnosticCodes.UndefinedSymbol)
                        .Select(d => d.Diagnostic.Location)]));

        if (targetIndices.Length >= 4)
        {
            var stageCResults = new List<Diagnostic>[targetIndices.Length];
            System.Threading.Tasks.Parallel.For(0, targetIndices.Length, t =>
            {
                var i = targetIndices[t];
                var h = hir[i];
                var list = new List<Diagnostic>();
                list.AddRange(GuardCapabilityAnalyzer.Analyze(h));
                list.AddRange(AliasMixingAnalyzer.Analyze(h));
                list.AddRange(SurfaceRulesAnalyzer.ScalarLiteralSpellings(h));
                list.AddRange(OperatorAnalyzer.Analyze(h));
                list.AddRange(ScalarEqualityAnalyzer.Analyze(h));
                list.AddRange(CallCapabilityAnalyzer.Analyze(h));
                stageCResults[t] = list;
            });
            for (var t = 0; t < targetIndices.Length; t++)
                AddModuleDiagnostics(inputs[targetIndices[t]].Name, stageCResults[t]);
        }
        else
        {
            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, GuardCapabilityAnalyzer.Analyze(hir[i]));

            if (change is null || (scopeFeatures & IncrementalAnalysis.ScopeFeatureFlags.HasAlias) != 0)
                foreach (var i in TargetIndices())
                    AddModuleDiagnostics(inputs[i].Name, AliasMixingAnalyzer.Analyze(hir[i]));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, SurfaceRulesAnalyzer.ScalarLiteralSpellings(hir[i]));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, OperatorAnalyzer.Analyze(hir[i]));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, ScalarEqualityAnalyzer.Analyze(hir[i]));

            foreach (var i in TargetIndices())
                AddModuleDiagnostics(inputs[i].Name, CallCapabilityAnalyzer.Analyze(hir[i]));
        }

        if (change is null || (scopeFeatures & IncrementalAnalysis.ScopeFeatureFlags.HasPrivateDecl) != 0)
            foreach (var i in TargetIndices())
            {
                var moduleName = inputs[i].Name;
                if (change is null)
                    AddModuleDiagnostics(moduleName, VisibilityAnalyzer.InconsistentVisibility(hir[i]));
                var refusedAt = new HashSet<SourceLocation>(moduleDiagnostics
                    .Where(d => d.ModuleName == moduleName && d.Diagnostic.Severity == DiagnosticSeverity.Error
                        && d.Diagnostic.Code != DiagnosticCodes.DeadContractMember)
                    .Select(d => d.Diagnostic.Location));
                AddModuleDiagnostics(moduleName, VisibilityAnalyzer.PrivateReferences(hir[i], refusedAt, projectOf));
            }

        var sourceErrors = moduleDiagnostics.Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error
            && d.Diagnostic.Code != DiagnosticCodes.DeadContractMember)
            .ToLookup(d => d.ModuleName, d => d.Diagnostic);
        var typingErrors = new List<(string ModuleName, Diagnostic Diagnostic, SyntaxNode? BranchJoin)>();
        foreach (var module in Targets())
        {
            var reported = sourceErrors[module.Name].Concat(typingErrors
                .Where(error => error.ModuleName == module.Name)
                .Select(error => error.Diagnostic)).ToList();
            var analysis = writtenAnalyses.For(module);
            typingErrors.AddRange(analysis.Facts.DiagnosticsBeside(reported, analysis)
                .Select(hole => (module.Name, hole.Diagnostic, hole.BranchJoin)));
        }

        var replacedJoins = new List<SyntaxView>();
        if (deferredRejectionErrors.Count > 0)
        {
            var typingByModule = typingErrors.ToLookup(error => (string?)error.ModuleName);
            for (var i = deferredRejectionErrors.Count - 1; i >= 0; i--)
            {
                var (index, report, head) = deferredRejectionErrors[i];
                var headView = SyntaxView.Of(head);
                if (sourceErrors[report.ModuleName].Any(error => RejectionHeads.ContainsLocation(head, error.Location))
                    || typingByModule[report.ModuleName].Any(error =>
                        RejectionHeads.ContainsLocation(head, error.Diagnostic.Location)
                        && (error.BranchJoin is not { } join
                            || headView is null
                            || SyntaxView.Of(join) is not { } joinView
                            || !ResultFlow.Reaches(headView, joinView))))
                    continue;
                moduleDiagnostics.Insert(index, report);
                if (headView is not null)
                    replacedJoins.Add(headView);
            }
        }
        foreach (var (moduleName, diagnostic, branchJoin) in typingErrors)
            if (branchJoin is null
                || SyntaxView.Of(branchJoin) is not { } branchJoinView
                || !replacedJoins.Any(head => ResultFlow.Reaches(head, branchJoinView)))
                AddModuleDiagnostics(moduleName, [diagnostic]);
        // A missing row is no reason to leave a mistake unreported, so a coverage error does not count here.
        var refusedModules = new HashSet<string?>(moduleDiagnostics
            .Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error
                && (string.CompareOrdinal(d.Diagnostic.Code, "TRULIC3000") < 0
                    || d.Diagnostic.Code == DiagnosticCodes.ClosedRejectionSetViolation)).Select(d => d.ModuleName));
        foreach (var moduleIndex in TargetIndices().Where(index => !refusedModules.Contains(modules[index].Name)))
            AddModuleDiagnostics(modules[moduleIndex].Name, UnreportedMisfitAnalyzer.Analyze(hir[moduleIndex]));
        // A change keeps its module's other functions as signatures only, so a constant there has no body to run;
        // the variant's rows evaluate each constant they read.
        static bool Within(SourceLocation at, SourceLocation from, SourceLocation to) =>
            (at.Line, at.Column).CompareTo((from.Line, from.Column)) >= 0 && (at.Line, at.Column).CompareTo((to.Line, to.Column)) <= 0;
        if (change is null)
            foreach (var (moduleName, diagnostic) in ConstantAnalyzer.Analyze(hir, TargetIndices(), (moduleName, from, to) =>
                moduleDiagnostics.Any(report => report.Diagnostic.Severity == DiagnosticSeverity.Error
                    && string.Equals(report.ModuleName, moduleName, StringComparison.Ordinal)
                    && Within(report.Diagnostic.Location, from, to))))
                AddModuleDiagnostics(moduleName, [diagnostic]);
        // After typing errors: a binding under an error, or in an arm that cannot match, gets no second report.
        var diagsByMod = moduleDiagnostics.ToLookup(d => d.ModuleName, d => d.Diagnostic);
        var unreachableElsewhere = change?.Scope.Baseline.ModuleDiagnostics.Where(d => d.ModuleName != modules[change.ModuleIndex].Name)
            .ToLookup(d => d.ModuleName, d => d.Diagnostic);
        HashSet<SourceLocation> Unreachable(string moduleName) =>
            UnreachableArms([.. diagsByMod[moduleName], .. unreachableElsewhere?[moduleName] ?? []]);
        if (targetIndices.Length >= 4)
        {
            var stageDResults = new List<Diagnostic>[targetIndices.Length];
            System.Threading.Tasks.Parallel.For(0, targetIndices.Length, t =>
            {
                var moduleIndex = targetIndices[t];
                var moduleName = modules[moduleIndex].Name;
                var own = diagsByMod[moduleName].ToList();
                var errorsAt = new HashSet<SourceLocation>(own.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Location));
                var reportedAt = new HashSet<SourceLocation>(own.Where(d => d.Severity == DiagnosticSeverity.Error
                        || d.Code is DiagnosticCodes.UnreachableMatchArm or DiagnosticCodes.RedundantVariantMatchArm
                            or DiagnosticCodes.UnreachableTableRow)
                    .Select(d => d.Location));
                var list = new List<Diagnostic>();
                list.AddRange(TagArguments.Analyze(hir[moduleIndex], errorsAt));
                list.AddRange(BindingUseAnalyzer.Analyze(hir[moduleIndex], reportedAt, errorsAt, writtenAnalyses, Unreachable));
                stageDResults[t] = list;
            });
            for (var t = 0; t < targetIndices.Length; t++)
                AddModuleDiagnostics(modules[targetIndices[t]].Name, stageDResults[t]);
        }
        else
        {
            foreach (var moduleIndex in TargetIndices())
            {
                var moduleName = modules[moduleIndex].Name;
                var own = diagsByMod[moduleName].ToList();
                var errorsAt = new HashSet<SourceLocation>(own.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Location));
                var reportedAt = new HashSet<SourceLocation>(own.Where(d => d.Severity == DiagnosticSeverity.Error
                        || d.Code is DiagnosticCodes.UnreachableMatchArm or DiagnosticCodes.RedundantVariantMatchArm
                            or DiagnosticCodes.UnreachableTableRow)
                    .Select(d => d.Location));
                if (change is null)
                    AddModuleDiagnostics(moduleName, TagArguments.Analyze(hir[moduleIndex], errorsAt));
                AddModuleDiagnostics(moduleName, BindingUseAnalyzer.Analyze(hir[moduleIndex], reportedAt, errorsAt, writtenAnalyses, Unreachable));
            }
        }

        var copied = change is null
            ? TransitionDecoration.OverloadedClauseSpans(writtenAnalyses.TransitionFold)
            : new Dictionary<string, IReadOnlyList<(SourceLocation Start, SourceLocation End)>>();
        if (copied.Count > 0)
        {
            var seen = new HashSet<ModuleDiagnostic>();
            moduleDiagnostics = moduleDiagnostics
                .Where(d => d.ModuleName is null || !copied.TryGetValue(d.ModuleName, out var spans)
                    || !TransitionDecoration.Within(d.Diagnostic.Location, spans) || seen.Add(d))
                .ToList();
        }

        var clashes = change is null
            ? InlineRejectionClash.Spans(modules)
            : new Dictionary<string, IReadOnlyList<(SourceLocation Start, SourceLocation End)>>();
        if (clashes.Count > 0)
        {
            moduleDiagnostics = moduleDiagnostics
                .Where(d => d.ModuleName is null || !clashes.TryGetValue(d.ModuleName, out var spans)
                    || d.Diagnostic.Code == DiagnosticCodes.DuplicateDeclaration
                    || !TransitionDecoration.Within(d.Diagnostic.Location, spans))
                .ToList();
        }

        // A finding names its module, not its file, so one in a module declared twice could point into the wrong copy.
        if (nameCounts is not null)
        {
            moduleDiagnostics.RemoveAll(d => d.Diagnostic.Code != DiagnosticCodes.DuplicateModule
                && d.ModuleName is { } name && nameCounts.TryGetValue(name, out var copies) && copies > 1);
        }

        var primaryTable = modules.Count > 0
            ? tables[modules[0].Name]
            : new SymbolTable("");
        if (config?.Complexity?.Max is { } maximum)
            foreach (var i in TargetIndices())
            {
                var module = modules[i];
                if (!moduleDiagnostics.Any(d => d.ModuleName == module.Name && d.Diagnostic.Severity == DiagnosticSeverity.Error
                    && string.CompareOrdinal(d.Diagnostic.Code, "TRULIC3000") < 0))
                    AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.ComplexityCeiling(hir[i], maximum));
            }
        IReadOnlyList<PreconditionRewrite>[]? preconditionRewrites = null;
        if (preconditionAdvice)
        {
            var names = modules.ToLookup(module => module.Name);
            var errors = moduleDiagnostics.Where(report => report.Diagnostic.Severity == DiagnosticSeverity.Error)
                .ToLookup(report => report.ModuleName, report => report.Diagnostic);
            preconditionRewrites = new IReadOnlyList<PreconditionRewrite>[modules.Count];
            for (var k = 0; k < preconditionRewrites.Length; k++)
                preconditionRewrites[k] = [];
            if (targetIndices.Length >= 4)
            {
                var precondDiags = new List<Diagnostic>?[targetIndices.Length];
                System.Threading.Tasks.Parallel.For(0, targetIndices.Length, t =>
                {
                    var i = targetIndices[t];
                    var module = modules[i];
                    if (names[module.Name].Skip(1).Any())
                    {
                        preconditionRewrites[i] = [];
                        return;
                    }
                    var findings = IfRejectPreconditionAnalyzer.CollectFile(
                        hir[i], writtenAnalyses, errors[module.Name].ToList(), hiddenSource);
                    precondDiags[t] = findings.Select(finding => finding.Diagnostic).ToList();
                    preconditionRewrites[i] = findings.Select(finding => finding.Rewrite).OfType<PreconditionRewrite>().ToList();
                });
                for (var t = 0; t < targetIndices.Length; t++)
                    if (precondDiags[t] is { Count: > 0 } ds)
                        AddModuleDiagnostics(modules[targetIndices[t]].Name, ds);
            }
            else
            {
                foreach (var i in TargetIndices())
                {
                    var module = modules[i];
                    if (names[module.Name].Skip(1).Any())
                    {
                        preconditionRewrites[i] = [];
                        continue;
                    }

                    var findings = IfRejectPreconditionAnalyzer.CollectFile(
                        hir[i], writtenAnalyses, errors[module.Name].ToList(), hiddenSource);
                    AddModuleDiagnostics(module.Name, findings.Select(finding => finding.Diagnostic));
                    preconditionRewrites[i] = findings.Select(finding => finding.Rewrite).OfType<PreconditionRewrite>().ToList();
                }
            }
        }

        var decisions = bindDecisions
            ? DecisionIndex.Bind(inputs, hir, config, configDirectory, projectOf, moduleDiagnostics)
            : DecisionIndex.Empty;
        analysed = new AnalysisResult(primaryTable, moduleDiagnostics.Select(d => d.Diagnostic).ToList(),
            moduleDiagnostics, inputs)
        {
            Decisions = decisions,
            Expanded = modules,
            Analyses = writtenAnalyses.AnsweringFor(inputs), PreconditionRewrites = preconditionRewrites, Inputs = inputs, Bound = hir,
            Program = change is null ? new ProgramFacts(tables, governedUnions, eventUnions, eventUnionsKnown) : null,
        };
        if (change is null && inputs.Count > 0 && analysed.Analyses is { } sharedAnalyses)
            Hir.HirBinder.RegisterAnalyzed(inputs, sharedAnalyses, moduleDiagnostics.Count == 0 ? hir : null);
        return analysed;
    }

    /// <summary>The locations of the arms and rows that <paramref name="reports"/> call unreachable, without those under
    /// an error.</summary>
    internal static HashSet<SourceLocation> UnreachableArms(IReadOnlyCollection<Diagnostic> reports)
    {
        var errorLocations = new HashSet<SourceLocation>(reports.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Location));
        return new HashSet<SourceLocation>(reports.Where(d => d.Code is DiagnosticCodes.UnreachableMatchArm
                or DiagnosticCodes.RedundantVariantMatchArm or DiagnosticCodes.UnreachableTableRow)
            .Select(d => d.Location).Where(location => !errorLocations.Contains(location)));
    }

    private static bool HasTypeUnion(ParsedModule module) =>
        VariantDomains.TryModuleSyntax(module)?.Declarations.OfType<UnionDeclarationSyntax>().Any(u => u.TypeCases.Count > 0) == true;

    private static bool HasMultiTraitRecord(ParsedModule module) =>
        VariantDomains.TryModuleSyntax(module)?.Declarations.OfType<RecordDeclarationSyntax>().Any(r => r.TraitImpls.Count >= 2) == true;

    private static bool HasVerifyOrForallRows(ParsedModule module)
    {
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            return false;
        foreach (var decl in syntax.Declarations)
        {
            if (decl is FunctionDeclarationSyntax fn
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
        ImportSyntax import,
        IReadOnlyList<ParsedModule> modules,
        Dictionary<string, SymbolTable> tables)
    {
        if (import.ModulePath is not { } modulePath)
            return null;
        var leaf = modulePath.Split('.')[^1];

        string? best = null;
        foreach (var module in modules)
        {
            if (string.Equals(module.Name, modulePath, System.StringComparison.Ordinal))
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

    /// <summary>Whether <paramref name="function"/> divides, or reads the value an option holds.</summary>
    internal static bool RequiresGuardAnalysis(BoundFunctionDecl function) =>
        HirWalk.DescendantsAndSelf(function).Any(node => DivisionGuardAnalyzer.HasDivisor(node) || node switch
        {
            BoundPresentRead or BoundMemberAccess { Member: "Value" } or BoundFieldReference { Name: "Value" } => true,
            BoundPath path => path.Parts.Contains("Value"),
            _ => false,
        });
}
