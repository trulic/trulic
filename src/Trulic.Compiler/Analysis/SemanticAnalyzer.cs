using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Compiler.Analysis;

/// <summary>Result of semantic analysis.</summary>
/// <param name="Modules">
/// The analysed modules, with identities resolved (ADR-0014). In folder mode
/// each <see cref="ModuleDecl.Name"/> is the derived FQN; in declared mode
/// this is the input list unchanged. Emit and doc generation must consume this
/// list, not the pre-analysis input, so they key on the same identity analysis
/// used.
/// </param>
public record AnalysisResult(
    SymbolTable SymbolTable,
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics,
    IReadOnlyList<ModuleDecl> Modules)
{
    /// <summary>The analysis of each rewritten module, the tree every
    /// analyzer reads, with its typed table (<see cref="Binding.Typer"/>).</summary>
    internal ModuleAnalysisSet? Analyses { get; init; }

    internal IReadOnlyList<IReadOnlyList<PreconditionRewrite>>? PreconditionRewrites { get; init; }
}

/// <summary>A semantic diagnostic with the module that produced it, when known.</summary>
public record ModuleDiagnostic(string? ModuleName, Diagnostic Diagnostic);

/// <summary>
/// Orchestrator that builds symbol tables and runs all analysis passes.
/// </summary>
public sealed class SemanticAnalyzer
{
    /// <summary>
    /// Run semantic analysis over one or more modules.
    /// Returns the combined symbol table and diagnostics.
    /// <paramref name="config"/> supplies project-wide settings the analysis
    /// depends on: the <c>namespace_prefix</c> (#306) feeding the emit-namespace
    /// collision check, and <c>module_names</c> (ADR-0014) governing identity
    /// derivation. <paramref name="modulePaths"/> (positionally aligned with
    /// <paramref name="modules"/>) and <paramref name="configDirectory"/> (the
    /// directory holding <c>trulic.json</c>) are consumed only by folder-mode
    /// derivation; both may be null in declared mode.
    /// </summary>
    public static AnalysisResult Analyze(
        IReadOnlyList<ModuleDecl> modules,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? modulePaths = null,
        string? configDirectory = null) =>
        AnalyzeCore(modules, config, modulePaths, configDirectory, preconditionAdvice: true);

    internal static AnalysisResult AnalyzeWithoutPreconditionAdvice(
        IReadOnlyList<ModuleDecl> modules, Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? modulePaths = null, string? configDirectory = null) =>
        AnalyzeCore(modules, config, modulePaths, configDirectory, preconditionAdvice: false);

    private static readonly string[] PreconditionAdviceCodes =
    [
        DiagnosticCodes.IfRejectShouldBePrecondition,
        DiagnosticCodes.LetBoundIfRejectShouldBePrecondition,
        DiagnosticCodes.CompoundIfRejectShouldBePrecondition,
        DiagnosticCodes.IfRejectChainShouldBePreconditions,
    ];

    // Effective build errors can include advice promoted by the project.
    internal static AnalysisResult AnalyzeForBuildErrors(
        IReadOnlyList<ModuleDecl> modules, Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? modulePaths = null, string? configDirectory = null) =>
        AnalyzeCore(modules, config, modulePaths, configDirectory,
            preconditionAdvice: config is not null && PreconditionAdviceCodes.Any(code =>
                config.Diagnostics.TryGetValue(code, out var severity) && severity == Config.ConfigSeverityOverride.Error));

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

        // Phase -1: resolve module identities before any pass keys on a name
        // (ADR-0014). In declared mode this is a pass-through; in folder mode it
        // rewrites each module's Name to its derived FQN, so TRULIC2060, import
        // resolution, the emit namespace base, and doc identity all operate on
        // the derived name with no special cases. Derivation is a pure function
        // of (mode × source tree), independent of module order (#469).
        var (resolvedModules, identityDiagnostics) =
            ModuleIdentityResolver.Resolve(modules, modulePaths ?? System.Array.Empty<string>(), config, configDirectory);
        modules = resolvedModules;
        moduleDiagnostics.AddRange(identityDiagnostics);

        // Phase -0.6: `projection` is retired (#744, D4 A): a read model is a
        // shape's `transitions` block that `handles` its union. Each
        // declaration is TRULIC2160, and no later pass reads it: the parser
        // keeps the declaration only so this error and `compile fix`'s merge
        // can name it.
        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, module.Declarations.OfType<ProjectionDecl>()
                .Select(projection => TransitionAnalyzer.RetiredProjection(projection, module)));
        modules = [.. modules.Select(module => module.Declarations.Any(d => d is ProjectionDecl)
            ? module with { Declarations = [.. module.Declarations.Where(d => d is not ProjectionDecl)] }
            : module)];

        // Phase -0.55: a fact's head is a pattern (#744, #1241 D16), and a
        // head in the retired spelling, `Captured(c)` for the whole value
        // where a pattern binds otherwise, is TRULIC2160. Every later pass
        // reads it as the binding it meant, `Captured c`, so nothing else is
        // reported for it.
        var written = modules;
        modules = [.. written.Select(module =>
        {
            var (normalized, retired) = RetiredFactBindings.Normalize(module, written);
            AddModuleDiagnostics(module.Name, retired);
            return normalized;
        })];

        // Phase -0.5: a union's graph is declared once (#744, Q5). A shape's
        // or an entity's block over a union that declares its own adds
        // clauses only; what it may not hold is reported on the blocks as
        // written, and every later pass reads the field machine the union's
        // graph and those clauses make.
        moduleDiagnostics.AddRange(TransitionDecoration.Check(modules));
        modules = TransitionDecoration.Expand(modules);

        // Phase 0: ADR-0001 — extern declarations are only legal inside an
        // 'extern module', and an extern module may contain only extern
        // declarations plus their supporting error and union types.
        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, ExternModuleAnalyzer.Analyze(module));

        // Phase 0.1: validate Bytes compile-time constructors (TRULIC2042).
        // Runs on the original AST — these are literal forms, independent of
        // UFCS lowering.
        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, BytesConstructorAnalyzer.Analyze(module, modules));

        // Phase 0.1b: close the built-in constructor surfaces (TRULIC2110,
        // ADR-0029). A built-in type name is one nothing else reports a member
        // of, so `Zone.Named` and `CalendarDuration.OfMonths` would otherwise
        // reach the emitter. `Zone.Of` also takes a string literal, and the
        // bundled release answers whether that text names a zone — so a
        // misspelt zone fails the build rather than throwing from a rule that
        // passed every gate.
        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, BuiltInConstructorAnalyzer.Analyze(module, modules));

        // Phase 0.2: reserve the variant name 'Variants' (TRULIC2058). Codegen
        // nests each variant's backing record in a 'Variants' holder, so a
        // user variant of that name would collide in the generated C#.
        var governedUnions = TransitionOwnership.Governors(modules).Keys.ToList();
        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, ReservedVariantNameAnalyzer.Analyze(module, governedUnions));

        // Phase 0.25: validate optional check-clause labels (#210, TRULIC2074/
        // TRULIC2075) — uniqueness within the containing declaration and label
        // format. Runs on the original AST: labels are surface syntax, unaffected
        // by UFCS lowering, and omitting a label is never a diagnostic.
        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, CheckLabelAnalyzer.Analyze(module));

        // Phase 0.26: every verify label names its own entry (#922,
        // TRULIC2156): no label twice on one declaration, and no two labels
        // that the entry naming collapses to one name.
        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, VerifyLabelAnalyzer.Analyze(module));

        // Phase 0.27: a value name starts lowercase (#1241, D16,
        // TRULIC2165). Surface syntax, so it runs on the original AST, and the
        // reads keep resolving, so a PascalCase parameter is one error.
        foreach (var module in modules)
            AddModuleDiagnostics(module.Name, ValueNameCaseAnalyzer.Analyze(module));

        // Phase 0.3: reject duplicate module names (TRULIC2060). Module name is
        // the identity every later pass keys on — the symbol-table map, import
        // resolution, and the emit namespace — so two modules sharing a name
        // silently shadow one another (the table map below is last-wins) and
        // their diagnostics misroute. Flag every colliding declaration so both
        // files point the author at the clash.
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
                // Self-import is an import cycle (TRULIC2081, below); the
                // ImportGraphAnalyzer owns it. Skip the self-registration here so
                // it doesn't also spew a duplicate-declaration per own type.
                if (string.Equals(import.ModulePath, module.Name, System.StringComparison.Ordinal))
                    continue;

                if (tables.TryGetValue(import.ModulePath, out var sourceTable))
                {
                    table.ImportFrom(sourceTable, import);
                }
                else
                {
                    // Moved-module hint (ADR-0014): an unresolved import whose
                    // leaf and requested names match an existing module usually
                    // means the module moved (folder-derived rename, or a manual
                    // move outside the editor). Point at the likely new path.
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

        // Phase 2.05: the module import graph must be acyclic (#401,
        // TRULIC2081). Runs after import resolution so the graph reflects the
        // resolved module identities; an import of an unknown module is left to
        // TRULIC2009 and contributes no edge.
        moduleDiagnostics.AddRange(ImportGraphAnalyzer.Analyze(modules));

        // Phase 2.1: examples-tier boundary (#277, TRULIC2051). A module
        // outside the Examples.* namespace may not import from it — examples
        // are teaching artifacts, not a dependency surface.
        moduleDiagnostics.AddRange(ExamplesImportAnalyzer.Analyze(modules));

        // Phase 2.5: recursion detection on the original AST so the call
        // targets are still bare IdentifierExpr / QualifiedIdentifierExpr
        // before UFCS rewrites them into static method calls.
        moduleDiagnostics.AddRange(RecursionAnalyzer.Analyze(modules));

        // Phase 2.6: cross-module type-name collisions within a shared
        // resolved emit namespace (#306, TRULIC2045). Runs on the original
        // AST — collision identity is declaration-level, not body-level.
        moduleDiagnostics.AddRange(EmitNamespaceCollisionAnalyzer.Analyze(modules, config));

        // Phase 2.7: field types whose boundary parser can't be generated
        // (non-composable generic instantiation, TRULIC2052) — fail in Trulic
        // rather than as a downstream C# #error from the emitter.
        moduleDiagnostics.AddRange(BoundaryParserTypeAnalyzer.Analyze(modules));

        // The module set goes in alongside the symbol table. The rewrite
        // records each match subject's resolved type, and
        // `MatchArmSubsumption.ClosingArmIndex` reads it — so without the set,
        // a subject typed by an IMPORTED alias over Boolean stays unresolved
        // and the analyzers read arms codegen removes. Every
        // index the rewrite builds from it — the alias scope, the field map and
        // the variant domains — is built from this same set on both paths
        // (#622), so the analyzers and the emitters read one rewritten program.
        // The lookup is precomputed rather than rebuilt per module: without it
        // `RewriteModule` calls `BuildModuleLookup` once for each, which is
        // O(n^2) over the module set. Same
        // function over the same list, so it is the identical map.
        var moduleLookup = UfcsRewriter.BuildModuleLookup(modules);
        // Once per project, not once per module: this is a WHOLE-PROJECT
        // inference, and running it per rewrite is quadratic in the module
        // count.
        var calleeEmits = UfcsRewriter.BuildCalleeEmits(modules);
        // A bare variant value takes its union from its slot (#1116). The
        // resolution runs the type checker's slot walk over a first rewrite, and
        // this rewrite writes each resolved union in, so the phases below read a
        // bare variant exactly as its qualified spelling.
        // A `{ Field: … }` takes its shape from its slot the same way (#1241,
        // D14).
        var rewrittenArray = new ModuleDecl[modules.Count];
        if (modules.Count >= 4)
        {
            System.Threading.Tasks.Parallel.For(0, modules.Count, i =>
            {
                var m = modules[i];
                var pre = PreRewriteCache.Resolve(m, modules, moduleLookup, calleeEmits);
                rewrittenArray[i] = UfcsRewriter.RewriteModule(
                    m, tables[m.Name], allModules: modules, moduleLookup: moduleLookup,
                    calleeEmits: calleeEmits,
                    bareVariantValues: pre.BareVariants,
                    bareConstructions: pre.BareConstructions,
                    guardedPaths: pre.GuardedPaths);
            });
        }
        else
        {
            for (var i = 0; i < modules.Count; i++)
            {
                var m = modules[i];
                var pre = PreRewriteCache.Resolve(m, modules, moduleLookup, calleeEmits);
                rewrittenArray[i] = UfcsRewriter.RewriteModule(
                    m, tables[m.Name], allModules: modules, moduleLookup: moduleLookup,
                    calleeEmits: calleeEmits,
                    bareVariantValues: pre.BareVariants,
                    bareConstructions: pre.BareConstructions,
                    guardedPaths: pre.GuardedPaths);
            }
        }
        var rewrittenModules = new List<ModuleDecl>(rewrittenArray);
        // One full analysis owner for this run. Every post-rewrite phase reads
        // the same instance for a module. The original-root temporal pass uses
        // the corresponding rewritten instance; the constructor and undefined-
        // reference passes use the lower tier. ModuleAnalysisSetTests and
        // BinderTierIndependenceTests hold those contracts.
        var analyses = ModuleAnalysisSet.Build(rewrittenModules);

        // The slot owner runs first, because it publishes the slot each
        // targeted `fold` accumulates at, and the binder gives every later
        // analyzer that accumulator (#1217). Its diagnostics are reported at
        // Phase 18.
        var slotOwnerArray = new IReadOnlyList<Diagnostic>[rewrittenModules.Count];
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
        var slotOwnerDiagnostics = new List<IReadOnlyList<Diagnostic>>(slotOwnerArray);

        // Phase 2.9: an alias chain must end (#968, TRULIC2127). The emitters
        // and later phases assume it does.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                AliasCycleAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 2.10: an emitted value type cannot contain itself through
        // alias, Option, or Result storage (#1076, TRULIC2129).
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                RecursiveValueLayoutAnalyzer.Analyze(module, analyses.For(module)));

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

        // Phase 3.1: an example of a generic shape or entity spells its type
        // arguments (#700, TRULIC2145), and a construction names no alias
        // (TRULIC2148).
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                GenericTypeArgumentSpellingAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 3.5: undefined function/value references (#391, TRULIC2002).
        // Runs on the original AST — the user's surface syntax — because UFCS
        // lowering rewrites member calls into static calls and would shift
        // diagnostics off the names the author actually wrote.
        for (var moduleIndex = 0; moduleIndex < modules.Count; moduleIndex++)
        {
            var module = modules[moduleIndex];
            AddModuleDiagnostics(
                module.Name, UndefinedReferenceAnalyzer.Analyze(
                    module, tables[module.Name], modules,
                    RejectionSites.HandlingFormsByLocation(rewrittenModules[moduleIndex])));
            // `in` is a reserved member-call name, so every receiver reaches
            // the emitter and only an `Instant` has a projection to lower
            // (TRULIC2111, ADR-0029). Runs on the original AST for the reason
            // above.
            AddModuleDiagnostics(module.Name, TemporalMemberAnalyzer.Analyze(
                module, analyses.For(rewrittenModules[moduleIndex])));
        }

        // Phase 4: contract validation
        foreach (var module in rewrittenModules)
        {
            var validator = new ContractValidator(tables[module.Name]);
            AddModuleDiagnostics(module.Name, validator.Validate(module, analyses.For(module)), validator.DeferredRejectionDiagnostics);
        }

        // Phase 4.1: a numeric constant that fails its alias's check fails on
        // every path (#751, TRULIC2173). Judged here, without Z3, so the build
        // and the editor report it.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, LandingConstantJudge.Analyze(module, analyses.For(module)));

        // Phase 5: transition exhaustiveness. A target that enters a type case
        // is a value, and the typed table reads which case (#744 with #1241,
        // D8), read as Phase 7 reads it.
        var enteredReaders = rewrittenModules.Select(module => TransitionTargets.EnteredBy(analyses.For(module))).ToList();
        foreach (var (module, index) in rewrittenModules.Select((module, index) => (module, index)))
        {
            var table = tables[module.Name];
            var entered = TransitionTargets.EnteredByAny(enteredReaders[index], enteredReaders);
            // A target's call is a function's as the typed table resolved its
            // head (Codex 4408041126); an inherited arrow's target is checked
            // in its union's module.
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

        // Phase 6: decision table exhaustiveness and reachability. #498: this
        // reaches every position codegen lowers a table from — function bodies
        // and their check clauses, and declaration-level check expressions —
        // not just top-level function bodies, so a shadowed or non-exhaustive
        // table nested in a match arm, if-expression, or shape/entity check is
        // diagnosed.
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

        // Phase 7: transition graph analysis (v0.4)
        // A target that enters a type case is a value of its type, and the
        // typed table reads which case (#744 with #1241, D8). An arrow a
        // decorating block inherits from a union of another module is typed
        // in that module's table, so its target is read there too, as
        // TransitionTargets.Annotate reads it.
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

        // Phase 10: match expression exhaustiveness. Like phase 6 this
        // reaches function bodies and their check clauses, and shape/entity
        // check expressions, so a
        // non-exhaustive match in any of those positions gets TRULIC2030.
        foreach (var module in rewrittenModules)
        {
            var table = tables[module.Name];
            // Driven by ExpressionRootEnumerator.EmittedRoots so refined-alias
            // checks, transition-arrow checks / payloads / with-updates, verify
            // rows, example values and tag arguments are walked too; a guarded
            // closing arm in one of those positions would otherwise ship
            // undiagnosed and throw at runtime (#600).
            // #603: the analysis set is passed so a subject typed across the
            // import boundary (a call to an imported function, a field of an
            // imported shape) resolves rather than declining — and so the alias
            // walk (#592) can continue each hop in the module that declared it.
            // The REWRITTEN set, so the module being walked and its entry in the
            // lookup are the same tree.
            AddModuleDiagnostics(
                module.Name,
                TransitionAnalyzer.CheckMatchExhaustiveness(
                    module, table, rewrittenModules, analyses.For(module)));
            // #597: a match arm / table row pattern naming a variant of some
            // OTHER union than the subject's. Same roots, same positively-typed
            // subject discipline — but a hard error, because the branch is dead
            // and the verification tier would otherwise discharge it vacuously.
            AddModuleDiagnostics(
                module.Name,
                ForeignVariantPatternAnalyzer.Analyze(
                    module, table, rewrittenModules, analyses.For(module)));
            // #1364: a lowercase name in a pattern that spells a case of its
            // position binds every value; warn at the name.
            AddModuleDiagnostics(
                module.Name, BinderSpellsCaseAnalyzer.Analyze(module, analyses.For(module)));
            // #678: the same literal-typing rule (TRULIC2101) over decision-table
            // input cells. A cell lowers to a constant or relational pattern
            // exactly as a match arm does, so it needs the same check against the
            // type of what it matches — its column.
            AddModuleDiagnostics(
                module.Name,
                TransitionAnalyzer.CheckTableCellTyping(
                    module, table, rewrittenModules, analyses.For(module)));
        }

        // Phase 10b: `with` writes to transitions-governed fields (#365,
        // TRULIC2092). A plain `with { Status: … }` — or a deep-path
        // `with { Items[0].Status: … }` — bypasses the transition graph, so a
        // edge a `never` claim rules out would be trivially re-enterable. Runs over the same
        // positions as phase 10. An arrow's own FieldAssignment updates are the
        // sanctioned path and are not flagged, but the EXPRESSIONS inside an
        // arrow (check conditions, payloads, with-update values) are walked so
        // a nested `with` writing another declaration's governed field is still
        // caught. Construction is exempt (initial state, not an edge).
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

        // Phase 11b: a union of types lists cases one value cannot fill alike
        // (#1241, D8b, TRULIC2166, TRULIC2167). It reads the conversion
        // lattice, so it runs once the typing pass has its analysis.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, TypeUnionAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 11c: a declaration named after a member of the C# type it
        // emits as, or a field named after its own type (#1241, TRULIC2169).
        foreach (var module in rewrittenModules)
        {
            var analysis = analyses.For(module);
            AddModuleDiagnostics(
                module.Name,
                HostMemberNameAnalyzer.Analyze(module, governedUnions, check => RejectionForms.DeclaredOwner(check, analysis)));
        }

        // Phase 12: property-based verification — validate forall
        // bindings resolve to a parameter or carry an explicit type annotation
        // (#200, TRULIC3009).
        foreach (var module in rewrittenModules)
        {
            var typed = analyses.For(module).Typed;
            AddModuleDiagnostics(module.Name, PropertyVerificationAnalyzer.Analyze(
                module, binding => typed.TypeOf(binding) is not null || typed.UsedAtTwoTypes(binding)));
        }

        // Phase 12b: verify-surface grammar (ADR-0012 / ADR-0013). Named-record
        // construction required for variants at arity ≥ 2 (TRULIC2067), and the
        // colon binder required for single-field `is { … }` expectations
        // (TRULIC2068). Runs on the original AST so positions match the source
        // the `compile fix` migrations rewrite.
        // The rewritten tree of an original module, whose analysis holds the
        // typed table this phase reads by place.
        ModuleDecl RewrittenOf(ModuleDecl original)
        {
            for (var i = 0; i < modules.Count; i++)
                if (ReferenceEquals(modules[i], original)) return rewrittenModules[i];
            return original;
        }
        // The event unions of the whole program, as codegen and the manifest
        // read them, from this run's tables (#1374).
        var eventUnions = IntentInferrer.InferEventUnionNames(rewrittenModules, analyses.For, out var eventUnionsKnown);
        foreach (var module in modules)
        {
            var rewrittenAnalysis = analyses.For(RewrittenOf(module));
            AddModuleDiagnostics(module.Name, VariantConstructionAnalyzer.Analyze(module, rewrittenAnalysis));
            AddModuleDiagnostics(module.Name, EventValueAnalyzer.Analyze(
                module, rewrittenAnalysis, eventUnions, eventUnionsKnown));
            // The PROJECT set, for the reason `RejectionRowAnalyzer.Analyze`
            // states; probes/989-injected-member-named-in-its-declaring-module
            // holds it.
            AddModuleDiagnostics(module.Name, RejectionRowAnalyzer.Analyze(module, modules, rewrittenAnalysis));
            AddModuleDiagnostics(module.Name, VerifyExpectationAnalyzer.Analyze(module));
            AddModuleDiagnostics(module.Name, SubjectKeywordAnalyzer.Analyze(module));
            AddModuleDiagnostics(module.Name, VerifyRowLabelAnalyzer.Analyze(
                module, rewrittenAnalysis.Typed));
        }

        // Phase 14: reject matches used in expression position with a
        // non-expression (block / statement) arm body — code generation cannot
        // lower them, so fail with a located diagnostic rather than a codegen
        // throw (#340, TRULIC2050). Runs on the rewritten AST that codegen sees.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, ExpressionPositionMatchAnalyzer.Analyze(module));

        // Phase 14b: a function body with a path that ends without a value
        // (#1355). Runs on the rewritten AST, whose match arms the emitter
        // lowers, so the rule sees the live arms the host sees.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, FallOffAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 14b: a field name set twice in one list of assignments, or
        // one the record does not declare (#1353, TRULIC2036, TRULIC2010).
        // The rewritten tree is the one whose typed table gives each list its
        // record, and the one codegen lowers.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, FieldNameAnalyzer.Analyze(
                module, tables[module.Name], analyses.For(module)));

        // Phase 15: every divisor must be provably non-zero (#355). `/` is total
        // in codegen; the author guards the divisor (check / if / early-return)
        // and the rejection carries their chosen error. Runs on the rewritten
        // AST that codegen sees, so guard conditions match the emitted divisions.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                DivisionGuardAnalyzer.Analyze(module, analyses.For(module)));

        // An `Option` read as its payload needs a guard the same walk proves
        // (#1360).
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, OptionPresence.Analyze(module, analyses.For(module)));

        // Phase 16: integer-literal ranges in emitted comparisons (#372,
        // #1172). Refuse a literal the host integer cannot represent. Retain
        // the advisory diagnostic for a dead bounded-integer check.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                IntegerRangeAnalyzer.AnalyzeWithOwner(module, analyses));

        // Phase 17: an ordering operator written as a verify ROW,
        // with or without forall (#404, #908). A row states a comparison without
        // writing one — its operator lives in the expectation — so the two
        // rules that own the operator tables never see it. This phase lowers
        // each row to the comparison it states and hands that to them, so a row
        // and its `where` twin report one diagnostic. It raises none of its own.
        //
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                ComparisonOperatorAnalyzer.Analyze(module, analyses.For(module)));

        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                OrderabilityAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 17b: an intrinsic member a `Bytes` receiver does not carry
        // (TRULIC2118). `BytesMembers` owns the table both this rule and the
        // emitter read, so a byte string's refusal and its lowering come from
        // one place. Runs on the rewritten AST, which is the text codegen
        // lowers.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                BytesReceiverAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 17c: an intrinsic member the receiver's TYPE does not carry
        // (TRULIC2122, #810). `IntrinsicReceivers` owns the receiver axis and
        // subtracts the receivers and spellings the two rules above own.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                IntrinsicReceiverAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 17d: an intrinsic call whose receiver SHAPE, arity, argument
        // type or call form the contract table refuses (TRULIC2120). A member
        // the receiver's kind does not carry stays TRULIC2122's.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                IntrinsicCallAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 17d1: advisory collection spellings (#745). Typed: a
        // suggestion fires only where `filter` resolved to the intrinsic on
        // a List or a Map receiver, on the code roots this analysis was
        // built over.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                CollectionSpellingAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 17d2: a call to a declared function with another argument
        // count (TRULIC2128, #1036). The rewritten program is the one codegen
        // lowers, so a call written on a receiver counts its receiver.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                CallArityAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 17e: close value-member access to the language surface (#739).
        // The binder supplies every root, scope and receiver type. The intrinsic
        // analyzers above retain their more specific diagnostics.
        foreach (var module in rewrittenModules)
        {
            var refusedHeads = new HashSet<SourceLocation>(moduleDiagnostics
                .Where(d => d.ModuleName == module.Name
                    && d.Diagnostic.Code == DiagnosticCodes.ForallParameterNotBound)
                .Select(d => d.Diagnostic.Location));
            // A name a refused pattern leaves unread (§3.5.3) has no type to
            // read a member of: the typed table answers, and the refusal is
            // the one mistake.
            var typed = analyses.For(module).Typed;
            var reportedMembers = new HashSet<SourceLocation>(moduleDiagnostics
                .Where(d => d.ModuleName == module.Name && d.Diagnostic.Code == DiagnosticCodes.UndeclaredMember)
                .Select(d => d.Diagnostic.Location));
            AddModuleDiagnostics(module.Name, MemberSurfaceAnalyzer.Analyze(
                module, tables[module.Name], rewrittenModules, analyses.For(module), refusedHeads,
                receiver => typed.SymbolOf(receiver) is Symbol.ArmBinder binder
                    && typed.FollowsARefusedPattern(binder.Binder),
                reportedMembers));
        }

        // Slot diagnostics use the same rewritten binding map as emission.
        for (var moduleIndex = 0; moduleIndex < rewrittenModules.Count; moduleIndex++)
            AddModuleDiagnostics(rewrittenModules[moduleIndex].Name, slotOwnerDiagnostics[moduleIndex]);

        // Phase 19: forbid `==` / `!=` on a trait-typed operand (#397 case 4).
        // Traits lower to bare interfaces with no declared equality, so the
        // comparison would silently degrade to reference equality — a third
        // equality the author never declared. Surfaced as a located TRULIC2079
        // (the #404 fail-closed pattern) rather than shipping the surprise. Runs
        // on the rewritten AST with the module's symbol table so operand types
        // resolve as codegen sees them.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, TraitEqualityAnalyzer.Analyze(
                module, tables[module.Name], analyses.For(module)));

        // Phase 20: enforce type-parameter parametricity in generic shape/entity
        // checks (#399 case 1). A value whose declared type is one of the
        // declaration's type parameters is opaque in a check: ordering,
        // arithmetic, member access, and indexing on it are TRULIC2089. This is
        // the load-bearing rule that lets a generic envelope's check discharge its
        // verification obligation once per declaration (case 4) with T encoded as
        // one uninterpreted sort. Runs on the rewritten AST that codegen and
        // verification see, matching the other check-analyzing phases.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, GenericCheckVisibilityAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 21: forbid capability access (`Moment`, `CauseId`) inside a
        // `match` arm's `when` guard (#377, TRULIC2085). The ratified ordered
        // first-match semantics make arm order a specification detail, which is
        // sound only while guards are pure functions of already-bound values; a
        // capability read inside a guard would make arm order observable. Bind
        // the capability in a `let` before the match. Runs on the rewritten AST so
        // guards are analyzed exactly as codegen lowers them.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name, GuardCapabilityAnalyzer.Analyze(module));

        // Phase 22: nominal isolation of constrained aliases (#374,
        // TRULIC2093/2094). `==`/`!=` mixing two distinct aliases or an alias
        // with its own base, and DIRECT-call arguments passing one alias where
        // a distinct alias is declared, are refused per the §3.3.1 coercion
        // lattice; alias→base widening stays implicit. Runs on the rewritten
        // AST that codegen sees, consuming the binder (CodeRootEnumerator /
        // BoundSites / ExpressionTypes / ModuleAnalysis) for scope and typing.
        // A member-call whose alias-typed receiver mismatches the callee's
        // first parameter is NOT argument-checked: UfcsRewriter refuses to
        // lower it (the receiver type must match params[0]), so it fails
        // closed at generated-code compile rather than silently coercing.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                AliasMixingAnalyzer.Analyze(module, tables[module.Name], analyses.For(module)));

        // Phase 23: no implicit rendering (#724, TRULIC2106). `String + T`
        // emits `checked(a + b)`, which C# resolves to the host's `ToString()`
        // under the ambient culture — a format the domain never chose, and a
        // machine-dependent answer out of a `pure` function. Runs on the
        // rewritten AST that codegen sees, over EVERY expression the module
        // carries (verify rows and example values lower through the same
        // ExpressionEmitter as a function body).
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                ImplicitRenderingAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 24: literal spellings (ADR-0029). `Instant("…")` and its
        // siblings carry a text. That text answers to the same accepted set as
        // a literal in a declared position. Runs on the rewritten AST for the
        // same reason phase 23 does: the spelling lowers wherever an expression
        // lowers.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                ScalarLiteralSpellingAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 25: temporal arithmetic (#675, #793, TRULIC2107).
        // `ExpressionTypes.ClassifyTemporalArithmetic` owns which combinations
        // over a temporal operand are defined. The rest either compile through
        // an implicit host conversion the domain never stated, or reach the
        // author as a raw CS0019 or CS0023. Runs after phase 23, so
        // `String + Duration` keeps ONE cause.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                TemporalArithmeticAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 26: mismatched scalar equality (#789, TRULIC2116).
        // See ScalarEqualityAnalyzer / ConversionLattice.EqualityAccepts.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                ScalarEqualityAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 27: the rest of the scalar arithmetic table (#882,
        // TRULIC2117). `ExpressionTypes.ClassifyScalarArithmetic` owns which
        // operators the non-temporal governed names define. The rest reached
        // the host as CS0019 or CS0030 naming a C# type, or — `Uuid < Uuid` —
        // compiled into an ordering the language never defined. Runs after
        // phases 23, 25 and 26, and its table declines each of their pairs, so
        // one fault keeps one cause.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                ScalarArithmeticAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 28: a call whose contextual callee needs a capability the
        // calling function does not hold (#655 last paragraph, #657,
        // TRULIC2119). `FunctionEmitter` appends one required parameter per
        // declared capability, and only the caller's own `using [...]` list can
        // fill them, so the emitted call reached Roslyn as CS7036 with
        // analysis clean. Runs on the rewritten AST that codegen sees:
        // the UFCS lowering moves a primitive-receiver call between spellings,
        // and the rule must read the one the emitter lowers.
        foreach (var module in rewrittenModules)
            AddModuleDiagnostics(module.Name,
                CallCapabilityAnalyzer.Analyze(module, analyses.For(module)));

        // Phase 29: the `private` modifier (#1247). A declaration other modules
        // reach names no private type (TRULIC2177), and no name here resolves
        // to another module's private declaration where no rule has refused
        // it yet (TRULIC2176).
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

        // The typing pass builds each module's table once (#1241) and every
        // phase reads it. Its errors stand at the holes, except in a root
        // where another rule has already reported the cause. A dead member
        // does not explain why a rejection payload has no type.
        var sourceErrors = moduleDiagnostics.Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error
            && d.Diagnostic.Code != DiagnosticCodes.DeadContractMember)
            .ToLookup(d => d.ModuleName, d => d.Diagnostic);
        var typingErrors = new List<(string ModuleName, Diagnostic Diagnostic, AstNode? BranchJoin)>();
        foreach (var module in rewrittenModules)
        {
            var reported = sourceErrors[module.Name].Concat(typingErrors
                .Where(error => error.ModuleName == module.Name)
                .Select(error => error.Diagnostic)).ToList();
            typingErrors.AddRange(analyses.For(module).Typed.DiagnosticsBeside(reported)
                .Select(hole => (module.Name, hole.Diagnostic, hole.BranchJoin)));
        }

        // A join on the path to a rejection result yields to the channel error.
        // Errors in other positions, such as a condition, can still explain the failure.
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

        // A decorating block's clause stands on every arrow and overload of
        // its transition (#744, Q5), each a copy at the clause's position, so
        // a pass that reads every arrow reports one fault once per copy. The
        // clause is written once: so is what is reported at it.
        var copied = TransitionDecoration.CopiedClauseSpans(modules);
        if (copied.Count > 0)
        {
            var seen = new HashSet<ModuleDiagnostic>();
            moduleDiagnostics = moduleDiagnostics
                .Where(d => d.ModuleName is null || !copied.TryGetValue(d.ModuleName, out var spans)
                    || !TransitionDecoration.Within(d.Diagnostic.Location, spans) || seen.Add(d))
                .ToList();
        }

        // An inline rejection named like a function the module calls bare
        // reads as a call to it (review N7): the clash (TRULIC2003) is the
        // fault, and what a pass that types the call reports in the
        // rejection is that clash read again.
        var clashes = InlineRejectionClash.Spans(modules);
        if (clashes.Count > 0)
        {
            moduleDiagnostics = moduleDiagnostics
                .Where(d => d.ModuleName is null || !clashes.TryGetValue(d.ModuleName, out var spans)
                    || d.Diagnostic.Code == DiagnosticCodes.DuplicateDeclaration
                    || !TransitionDecoration.Within(d.Diagnostic.Location, spans))
                .ToList();
        }

        // Return the symbol table for the first module in input order, or
        // an empty one when there are no modules to analyze (callers like
        // VerifyRunner pass empty lists when the input directory has no
        // .trulic files).
        var primaryTable = modules.Count > 0
            ? tables[modules[0].Name]
            : new SymbolTable("");
        // An arrow whose target is a value of a type case's type carries the
        // case it enters, read off the typed table, for every reader after
        // analysis: the emitter, the docs, the diagram and the editor
        // (#744 with #1241, D8).
        var annotated = TransitionTargets.Annotate(modules, rewrittenModules, analyses);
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

    /// <summary>
    /// Best-effort "did it move?" match for an unresolved import (ADR-0014): an
    /// existing module whose leaf (last dotted segment) equals the import's leaf
    /// and which declares every explicitly-imported name. Returns the derived
    /// FQN of the match, or null. Candidates are ordered by name so the result
    /// is independent of module-processing order (#469).
    /// </summary>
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

            // Declaration-shape match: the candidate must own every name the
            // import explicitly requests (a wildcard import matches on leaf
            // alone).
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
