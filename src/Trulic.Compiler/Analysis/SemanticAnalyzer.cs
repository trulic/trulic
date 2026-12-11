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
        IReadOnlyList<ModuleDiagnostic> Reported() => analysed is { } done
            ? done.ModuleDiagnostics
            : throw new System.InvalidOperationException("BoundModule.Diagnostics cannot be read before analysis completes.");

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
        // The typed IR reads the analysis' typing when every module is analysed as written.
        var analysedAsWritten = modules.Count == inputs.Count && modules.Select((module, i) => ReferenceEquals(module, inputs[i])).All(same => same);
        modules = TransitionDecoration.Expand(modules, shareWrittenClauses: true);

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

        var writtenAnalyses = ModuleAnalysisSet.Build(modules);
        var hir = analysedAsWritten
            ? Hir.HirBinder.Bind(inputs, modules, writtenAnalyses, Reported)
            : Hir.HirBinder.Bind(inputs, Reported);

        var slotOwnerArray = new (IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<Diagnostic> AfterTyping)[modules.Count];
        if (modules.Count >= 4)
        {
            System.Threading.Tasks.Parallel.For(0, modules.Count, i =>
            {
                var module = modules[i];
                slotOwnerArray[i] = NumericNarrowingAnalyzer.Analyze(
                    module, tables[module.Name], modules, writtenAnalyses.For(module));
            });
        }
        else
        {
            for (var i = 0; i < modules.Count; i++)
            {
                var module = modules[i];
                slotOwnerArray[i] = NumericNarrowingAnalyzer.Analyze(
                    module, tables[module.Name], modules, writtenAnalyses.For(module));
            }
        }

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name,
                SurfaceRulesAnalyzer.AliasCycles(module, writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name,
                SurfaceRulesAnalyzer.RecursiveValueLayouts(module, writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name,
                SurfaceRulesAnalyzer.RecursiveGenericGrowth(module, writtenAnalyses.For(module)));

        // Phase 3: type checking
        if (modules.Count >= 4)
        {
            var typeCheckResults = new (IReadOnlyList<Diagnostic> Diagnostics, Dictionary<Diagnostic, AstNode> Deferred)[modules.Count];
            System.Threading.Tasks.Parallel.For(0, modules.Count, i =>
            {
                var module = modules[i];
                var checker = new TypeChecker(
                    tables[module.Name], modules, tables, writtenAnalyses.For(module));
                typeCheckResults[i] = (checker.Check(module), checker.DeferredRejectionDiagnostics);
            });
            for (var i = 0; i < modules.Count; i++)
                AddModuleDiagnostics(modules[i].Name, typeCheckResults[i].Diagnostics, typeCheckResults[i].Deferred);
        }
        else
        {
            foreach (var module in modules)
            {
                var checker = new TypeChecker(
                    tables[module.Name], modules, tables, writtenAnalyses.For(module));
                AddModuleDiagnostics(module.Name, checker.Check(module), checker.DeferredRejectionDiagnostics);
            }
        }

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name,
                SurfaceRulesAnalyzer.GenericTypeArgumentSpellings(module, writtenAnalyses.For(module)));

        for (var moduleIndex = 0; moduleIndex < modules.Count; moduleIndex++)
        {
            var module = modules[moduleIndex];
            AddModuleDiagnostics(
                module.Name, UndefinedReferenceAnalyzer.Analyze(
                    module, tables[module.Name], modules,
                    writtenAnalyses.For(module).HandlingOf, precomputedAnalysis: null, precomputedEmitContext: null));
            AddModuleDiagnostics(module.Name, MemberCallAnalyzer.AnalyzeTemporalMembers(
                module, writtenAnalyses.For(modules[moduleIndex])));
        }

        // Phase 4: contract validation
        foreach (var module in modules)
        {
            var validator = new ContractValidator(tables[module.Name]);
            AddModuleDiagnostics(module.Name, validator.Validate(module, writtenAnalyses.For(module)), validator.DeferredRejectionDiagnostics);
        }

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, LandingConstantJudge.Analyze(module, writtenAnalyses.For(module)));

        var enteredReaders = modules.Select(module => TransitionTargets.EnteredBy(writtenAnalyses.For(module))).ToList();
        foreach (var (module, index) in modules.Select((module, index) => (module, index)))
        {
            var table = tables[module.Name];
            var entered = TransitionTargets.EnteredByAny(enteredReaders[index], enteredReaders);
            var analysis = writtenAnalyses.For(module);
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

        foreach (var module in modules)
        {
            var tableAnalysis = writtenAnalyses.For(module);
            foreach (var func in module.Declarations.OfType<FunctionDecl>())
                AddModuleDiagnostics(module.Name, TransitionAnalyzer.CheckTableExhaustiveness(func, tableAnalysis));
            foreach (var shape in module.Declarations.OfType<ShapeDecl>())
                AddModuleDiagnostics(module.Name, TransitionAnalyzer.CheckTableExhaustiveness(shape.Checks, tableAnalysis));
            foreach (var entity in module.Declarations.OfType<EntityDecl>())
                AddModuleDiagnostics(module.Name, TransitionAnalyzer.CheckTableExhaustiveness(entity.Checks, tableAnalysis));
        }

        foreach (var (module, index) in modules.Select((module, index) => (module, index)))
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
        foreach (var module in modules)
        {
            var table = tables[module.Name];
            AddModuleDiagnostics(module.Name, TaintAnalyzer.AnalyzeWithOwner(
                module, table, tables, writtenAnalyses));
        }

        foreach (var module in modules)
        {
            var table = tables[module.Name];
            AddModuleDiagnostics(
                module.Name,
                TransitionAnalyzer.CheckMatchExhaustiveness(
                    module, table, modules, writtenAnalyses.For(module)));
            AddModuleDiagnostics(
                module.Name,
                ForeignVariantPatternAnalyzer.Analyze(
                    module, table, modules, writtenAnalyses.For(module)));
            AddModuleDiagnostics(
                module.Name, SurfaceRulesAnalyzer.BinderSpellsCase(module, writtenAnalyses.For(module)));
            AddModuleDiagnostics(
                module.Name,
                TransitionAnalyzer.CheckTableCellTyping(
                    module, table, modules, writtenAnalyses.For(module)));
        }

        foreach (var module in modules)
        {
            var table = tables[module.Name];
            var analysis = writtenAnalyses.For(module);
            AddModuleDiagnostics(
                module.Name, TransitionAnalyzer.CheckGovernedFieldWrites(module, table, analysis));
        }

        // Phase 11: entity identity resolution
        foreach (var module in modules)
        {
            AddModuleDiagnostics(module.Name, EntityIdentityAnalyzer.Analyze(module, out _));
        }

        var anyTypeUnion = inputs.Any(HasTypeUnion);
        if (anyTypeUnion)
            for (var i = 0; i < inputs.Count; i++)
                if (HasTypeUnion(inputs[i]) || HasMultiTraitRecord(inputs[i]))
                    AddModuleDiagnostics(inputs[i].Name, TypeUnionAnalyzer.Analyze(hir[i]));

        foreach (var module in modules)
        {
            var analysis = writtenAnalyses.For(module);
            AddModuleDiagnostics(
                module.Name,
                HostMemberNameAnalyzer.Analyze(module, governedUnions, check => RejectionForms.DeclaredOwner(check, analysis)));
        }

        for (var i = 0; i < inputs.Count; i++)
            if (inputs[i].Declarations.OfType<FunctionDecl>().Any(f => f.ForallBlocks.Count > 0))
                AddModuleDiagnostics(inputs[i].Name, SurfaceRulesAnalyzer.ForallBindings(hir[i]));

        var eventUnions = IntentInferrer.InferEventUnionNames(modules, writtenAnalyses.For, out var eventUnionsKnown);
        for (var moduleIndex = 0; moduleIndex < modules.Count; moduleIndex++)
        {
            var module = modules[moduleIndex];
            var analysis = writtenAnalyses.For(module);
            AddModuleDiagnostics(module.Name, VariantConstructionAnalyzer.Analyze(module, analysis, modules));
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.EventValues(
                module, analysis, eventUnions, eventUnionsKnown));
            AddModuleDiagnostics(module.Name, RejectionRowAnalyzer.Analyze(module, modules, analysis));
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.VerifyExpectations(module));
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.SubjectKeywords(module));
            if (HasVerifyOrForallRows(inputs[moduleIndex]))
                AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.VerifyRowLabels(hir[moduleIndex]));
        }

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.ExpressionPositionMatches(module, writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, FallOffAnalyzer.Analyze(module, writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, FieldNameAnalyzer.Analyze(
                module, tables[module.Name], writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name,
                DivisionGuardAnalyzer.Analyze(module, writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, OptionPresence.Analyze(module, writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name,
                IntegerRangeAnalyzer.AnalyzeWithOwner(module, writtenAnalyses));

        foreach (var module in modules)
        {
            var analysis = writtenAnalyses.For(module);
            AddModuleDiagnostics(module.Name, MemberCallAnalyzer.AnalyzePostRewrite(module, analysis));
            AddModuleDiagnostics(module.Name, IntrinsicCallAnalyzer.Analyze(module, analysis));
        }

        foreach (var module in modules)
        {
            var refusedHeads = new HashSet<SourceLocation>(moduleDiagnostics
                .Where(d => d.ModuleName == module.Name
                    && d.Diagnostic.Code == DiagnosticCodes.ForallParameterNotBound)
                .Select(d => d.Diagnostic.Location));
            var typed = writtenAnalyses.For(module).Facts;
            var reportedMembers = new HashSet<SourceLocation>(moduleDiagnostics
                .Where(d => d.ModuleName == module.Name && d.Diagnostic.Code == DiagnosticCodes.UndeclaredMember)
                .Select(d => d.Diagnostic.Location));
            AddModuleDiagnostics(module.Name, MemberSurfaceAnalyzer.Analyze(
                module, tables[module.Name], modules, writtenAnalyses.For(module), refusedHeads,
                receiver => typed.SymbolOf(receiver) is Symbol.ArmBinder binder && typed.FollowsARefusedPattern(binder.Binder)
                    || typed.SymbolOf(receiver) is Symbol.LambdaParam parameter && typed.TypeOf(receiver) is null
                    && typed.FollowsARefusedPattern(parameter.Lambda),
                reportedMembers));
        }

        for (var moduleIndex = 0; moduleIndex < modules.Count; moduleIndex++)
            AddModuleDiagnostics(modules[moduleIndex].Name, slotOwnerArray[moduleIndex].Diagnostics);

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, GenericCheckVisibilityAnalyzer.Analyze(module, writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, GuardCapabilityAnalyzer.Analyze(module));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name,
                AliasMixingAnalyzer.Analyze(module, tables[module.Name], writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name,
                SurfaceRulesAnalyzer.ScalarLiteralSpellings(module, writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name,
                OperatorAnalyzer.Analyze(module, tables[module.Name], writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name,
                ScalarEqualityAnalyzer.Analyze(module, writtenAnalyses.For(module)));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name,
                CallCapabilityAnalyzer.Analyze(module, writtenAnalyses.For(module)));

        foreach (var module in modules)
        {
            var analysis = writtenAnalyses.For(module);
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
        foreach (var module in modules)
        {
            var reported = sourceErrors[module.Name].Concat(typingErrors
                .Where(error => error.ModuleName == module.Name)
                .Select(error => error.Diagnostic)).ToList();
            var analysis = writtenAnalyses.For(module);
            typingErrors.AddRange(analysis.Facts.DiagnosticsBeside(reported, analysis)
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
        for (var moduleIndex = 0; moduleIndex < modules.Count; moduleIndex++)
            AddModuleDiagnostics(modules[moduleIndex].Name, slotOwnerArray[moduleIndex].AfterTyping);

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
        if (config?.Complexity?.Max is { } maximum)
            for (var i = 0; i < modules.Count; i++)
            {
                var module = modules[i];
                if (!moduleDiagnostics.Any(d => d.ModuleName == module.Name && d.Diagnostic.Severity == DiagnosticSeverity.Error
                    && string.CompareOrdinal(d.Diagnostic.Code, "TRULIC3000") < 0))
                    AddModuleDiagnostics(module.Name, SurfaceRulesAnalyzer.ComplexityCeiling(
                        modules[i], maximum, writtenAnalyses.For(modules[i])));
            }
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
                    module, writtenAnalyses.For(module), writtenAnalyses, errors[module.Name].ToList());
                AddModuleDiagnostics(module.Name, findings.Select(finding => finding.Diagnostic));
                preconditionRewrites[i] = findings.Select(finding => finding.Rewrite).OfType<PreconditionRewrite>().ToList();
            }
        }

        analysed = new AnalysisResult(primaryTable, moduleDiagnostics.Select(d => d.Diagnostic).ToList(),
            moduleDiagnostics, modules) { Analyses = writtenAnalyses, PreconditionRewrites = preconditionRewrites, Inputs = inputs, Bound = hir };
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

