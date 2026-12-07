using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Compiler.Analysis;

public record AnalysisResult(
    SymbolTable SymbolTable,
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics,
    IReadOnlyList<ModuleDecl> Modules)
{
    internal ModuleAnalysisSet? Analyses { get; init; }

    internal IReadOnlyList<IReadOnlyList<PreconditionRewrite>>? PreconditionRewrites { get; init; }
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
        modules = resolvedModules;
        moduleDiagnostics.AddRange(identityDiagnostics);

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, TableRowWidthAnalyzer.Analyze(module));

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
            AddModuleDiagnostics(module.Name, ReservedVariantNameAnalyzer.Analyze(module, governedUnions));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, CheckLabelAnalyzer.Analyze(module));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, VerifyLabelAnalyzer.Analyze(module));

        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, ValueNameCaseAnalyzer.Analyze(module));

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

        var moduleLookup = UfcsRewriter.BuildModuleLookup(modules);
        var calleeEmits = UfcsRewriter.BuildCalleeEmits(modules);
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
                AliasCycleAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                RecursiveValueLayoutAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 2.11: recursive generic growth (TRULIC2193).
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                RecursiveGenericGrowthAnalyzer.Analyze(module, analyses.For(module)));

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
                GenericTypeArgumentSpellingAnalyzer.Analyze(module, analyses.For(module)));

        for (var moduleIndex = 0; moduleIndex < modules.Count; moduleIndex++)
        {
            var module = modules[moduleIndex];
            AddModuleDiagnostics(
                module.Name, UndefinedReferenceAnalyzer.Analyze(
                    module, tables[module.Name], modules,
                    RejectionSites.HandlingFormsByLocation(rewrittenModules[moduleIndex])));
            AddModuleDiagnostics(module.Name, TemporalMemberAnalyzer.Analyze(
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
                module.Name, BinderSpellsCaseAnalyzer.Analyze(module, analyses.For(module)));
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

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, TypeUnionAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
        {
            var analysis = analyses.For(module);
            AddModuleDiagnostics(
                module.Name,
                HostMemberNameAnalyzer.Analyze(module, governedUnions, check => RejectionForms.DeclaredOwner(check, analysis)));
        }

        foreach (var module in rewrittenModules)
        {
            var typed = analyses.For(module).Typed;
            AddModuleDiagnostics(module.Name, PropertyVerificationAnalyzer.Analyze(
                module, binding => typed.TypeOf(binding) is not null || typed.UsedAtTwoTypes(binding)));
        }

        ModuleDecl RewrittenOf(ModuleDecl original)
        {
            for (var i = 0; i < modules.Count; i++)
                if (ReferenceEquals(modules[i], original)) return rewrittenModules[i];
            return original;
        }
        var eventUnions = IntentInferrer.InferEventUnionNames(rewrittenModules, analyses.For, out var eventUnionsKnown);
        foreach (var module in modules)
        {
            var rewrittenAnalysis = analyses.For(RewrittenOf(module));
            AddModuleDiagnostics(module.Name, VariantConstructionAnalyzer.Analyze(module, rewrittenAnalysis));
            AddModuleDiagnostics(module.Name, EventValueAnalyzer.Analyze(
                module, rewrittenAnalysis, eventUnions, eventUnionsKnown));
            AddModuleDiagnostics(module.Name, RejectionRowAnalyzer.Analyze(module, modules, rewrittenAnalysis));
            AddModuleDiagnostics(module.Name, VerifyExpectationAnalyzer.Analyze(module));
            AddModuleDiagnostics(module.Name, SubjectKeywordAnalyzer.Analyze(module));
            AddModuleDiagnostics(module.Name, VerifyRowLabelAnalyzer.Analyze(
                module, rewrittenAnalysis.Typed));
        }

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, ExpressionPositionMatchAnalyzer.Analyze(module));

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
            AddModuleDiagnostics(module.Name,
                ComparisonOperatorAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                OrderabilityAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                BytesReceiverAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                IntrinsicReceiverAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                IntrinsicCallAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                CollectionSpellingAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                CallArityAnalyzer.Analyze(module, analyses.For(module)));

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
            AddModuleDiagnostics(module.Name, TraitEqualityAnalyzer.Analyze(
                module, tables[module.Name], analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, GenericCheckVisibilityAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, GuardCapabilityAnalyzer.Analyze(module));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                AliasMixingAnalyzer.Analyze(module, tables[module.Name], analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                ImplicitRenderingAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                ScalarLiteralSpellingAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                TemporalArithmeticAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                ScalarEqualityAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                ScalarArithmeticAnalyzer.Analyze(module, analyses.For(module)));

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
                    AddModuleDiagnostics(module.Name, ComplexityCeilingAnalyzer.Analyze(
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

        return new AnalysisResult(primaryTable, moduleDiagnostics.Select(d => d.Diagnostic).ToList(),
            moduleDiagnostics, annotated) { Analyses = analyses, PreconditionRewrites = preconditionRewrites };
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
