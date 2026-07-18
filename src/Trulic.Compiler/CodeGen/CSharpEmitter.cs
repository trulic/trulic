using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Main orchestrator for C# code generation from a Trulic module AST.
/// Dispatches to sub-emitters for each declaration type and produces
/// named source files wrapped in the module namespace.
/// </summary>
public static class CSharpEmitter
{
    /// <summary>
    /// Generates C# source files from a parsed Trulic module.
    /// Returns (HintName, SourceText) pairs suitable for source generation or file output.
    /// </summary>
    /// <summary>
    /// Build a reusable module-name lookup that orchestrators can pass to
    /// <see cref="Emit"/> via <c>moduleLookup</c>. Computing this once and
    /// reusing it across per-module Emit calls avoids the O(N²) cost of
    /// rebuilding the lookup on every invocation.
    /// </summary>
    public static IReadOnlyDictionary<string, ModuleDecl> BuildModuleLookup(IReadOnlyList<ModuleDecl> modules)
        => UfcsRewriter.BuildModuleLookup(modules);

    /// <summary>
    /// Build a reusable set of union names that are referenced from any
    /// <c>emit</c> statement across <paramref name="modules"/>. Computing
    /// this once and reusing it across per-module <see cref="Emit"/> calls
    /// avoids the O(N²) cost of rebuilding it per module.
    /// </summary>
    public static HashSet<string> BuildEventUnionNames(IReadOnlyList<ModuleDecl> modules)
        => IntentInferrer.InferEventUnionNames(modules);

    /// <summary>
    /// Built-in error types the compiler accepts in <c>rejects</c> clauses
    /// without an explicit declaration, mapped to their variant names. When
    /// referenced but undeclared, code gen synthesizes the type.
    /// </summary>
    private static readonly (string Error, string[] Variants)[] BuiltInErrorVariants =
    [
        ("DivisionError", ["DivideByZero"]),
    ];

    /// <summary>True when any function or alias in the module rejects the named error.</summary>
    private static bool ModuleRejects(ModuleDecl module, string errorName) =>
        module.Declarations.OfType<FunctionDecl>()
            .Any(f => f.Rejects is not null && string.Equals(f.Rejects.Name, errorName, StringComparison.Ordinal))
        || module.Declarations.OfType<TypeAliasDecl>()
            .Any(a => a.RejectsType is not null && string.Equals(a.RejectsType.Name, errorName, StringComparison.Ordinal));

    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        HashSet<string>? eventUnionNames = null,
        TrulicProjectConfig? config = null,
        string? sourceFile = null)
    {
        // Deterministic per-emit temp naming (`__seqN`) — reset so golden output
        // does not depend on how many emits ran earlier on this thread (#465).
        ExpressionEmitter.ResetSeqCounter();
        var lookupForNamespaces = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);
        var (importedFunctionClasses, aliasQualifiedFunctionClasses) =
            BuildCrossModuleFunctionContext(module, allModules, lookupForNamespaces, config);
        module = UfcsRewriter.RewriteModule(
            module,
            allModules: allModules,
            moduleLookup: lookupForNamespaces,
            importedFunctionClasses: importedFunctionClasses,
            aliasQualifiedFunctionClasses: aliasQualifiedFunctionClasses,
            csharpEmission: true);
        // #502: register every visible shape/entity's fields so construct
        // expressions coerce field values to their declared types (first
        // declaration wins on a cross-module name collision, matching the tag
        // lookup below).
        var constructFieldTypes = new Dictionary<string, IReadOnlyList<FieldDecl>>(StringComparer.Ordinal);
        foreach (var m in allModules ?? (IReadOnlyList<ModuleDecl>)[module])
        {
            foreach (var d in m.Declarations)
            {
                var (fieldOwner, ownedFields) = d switch
                {
                    ShapeDecl s => (s.Name, (IReadOnlyList<FieldDecl>?)s.Fields),
                    EntityDecl e => (e.Name, e.Fields),
                    _ => (null, null),
                };
                if (fieldOwner is not null && ownedFields is not null && !constructFieldTypes.ContainsKey(fieldOwner))
                    constructFieldTypes[fieldOwner] = ownedFields;
            }
        }
        ExpressionEmitter.SetConstructFieldTypes(constructFieldTypes);
        // ADR-0013: register every union/error variant VISIBLE to this module —
        // itself plus its imports, not the whole project. Two modules can
        // legitimately declare a same-named union with a different payload order;
        // a project-wide registry keyed by the bare `U.Variant` would let one
        // module's factory reorder the other's fields, reintroducing the very
        // argument-order corruption ADR-0013 prevents.
        var variantScopeModules = new List<ModuleDecl> { module };
        if (lookupForNamespaces is not null)
            foreach (var import in module.Imports)
                if (lookupForNamespaces.TryGetValue(import.ModulePath, out var imported)
                    && !ReferenceEquals(imported, module))
                    variantScopeModules.Add(imported);
        ExpressionEmitter.SetVariantFactories(ExpressionEmitter.BuildVariantFactories(variantScopeModules));

        // The emit namespace (#306, ADR-0006): file-level `namespace` clause,
        // else trulic.json namespace_prefix, else the module name unchanged.
        var ns = EmitNamespaceResolver.Resolve(module, config);

        // Imported modules become C# namespaces; emit a `using` for each so
        // imported types (and the `<Module>Functions` classes that imported
        // functions resolve through) are visible in this module's files.
        // Each directive targets the imported module's *resolved* emit
        // namespace; an import whose module isn't in the compilation falls
        // back to the module path (today's behavior for unresolved imports).
        // An import that co-locates into this module's own emit namespace
        // needs no using at all.
        var importNamespaces = module.Imports
            .Select(i => i.ModulePath)
            .Where(p => !string.Equals(p, module.Name, StringComparison.Ordinal))
            .Select(p => ResolveImportedNamespace(p, lookupForNamespaces, config))
            .Where(resolved => !string.Equals(resolved, ns, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        string Wrap(string body) =>
            CommonEmitter.WrapInNamespace(ns, body, importNamespaces);

        // Collect all declarations by type
        var types = module.Declarations.OfType<TypeAliasDecl>().ToList();
        // Collect traits from all visible modules so imported traits resolve for
        // conformance and alias emission (the lookups ShapeEmitter / EntityEmitter
        // and EmitContext need). Emission is a separate concern: each trait
        // interface is emitted exactly once, by its declaring module (below).
        var traitSource = allModules ?? (IReadOnlyList<ModuleDecl>)[module];
        var traits = traitSource.SelectMany(m => m.Declarations.OfType<TraitDecl>()).ToList();
        var emitContext = EmitContext.Build(traitSource);
        var unions = module.Declarations.OfType<UnionDecl>().ToList();
        // Registry of all visible parseable types so a field whose type is
        // imported still resolves to the right parser (#269/#270).
        var parserRegistry = ParserEmitter.Registry.Build(allModules ?? (IReadOnlyList<ModuleDecl>)[module]);
        var errors = module.Declarations.OfType<ErrorDecl>().ToList();
        var shapes = module.Declarations.OfType<ShapeDecl>().ToList();
        var entities = module.Declarations.OfType<EntityDecl>().ToList();
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var projections = module.Declarations.OfType<ProjectionDecl>().ToList();
        var tags = module.Declarations.OfType<TagDecl>().ToList();

        // Emit type aliases
        foreach (var decl in types)
        {
            var body = TypeEmitter.Emit(decl, parserRegistry);
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        // Emit this module's own traits as interfaces — exactly once, in the
        // declaring module's namespace. Modules that implement or reference an
        // imported trait resolve the single interface through their import
        // usings, like any other imported type. (Emitting every visible trait
        // into every module's namespace — the previous behavior — both broke
        // compilation when a module didn't import the trait's type
        // dependencies, and split one trait into N incompatible CLR types,
        // making cross-module trait polymorphism inexpressible. #255.)
        foreach (var decl in module.Declarations.OfType<TraitDecl>())
        {
            var body = TraitEmitter.Emit(decl);
            yield return ($"{EmittedTypeNames.ForTrait(decl.Name)}.g.cs", Wrap(body));
        }

        // Determine which unions are referenced from any `emit` statement
        // (across all visible modules) so they can be marked IDomainEvent.
        // Keys are fully-qualified (Module.Union) so a same-named union in
        // an unrelated module doesn't pick up a false positive marker.
        // Orchestrators emitting many modules should pre-compute this via
        // BuildEventUnionNames and pass it in to avoid O(N²) rescans.
        var eventNames = eventUnionNames
            ?? IntentInferrer.InferEventUnionNames(allModules ?? (IReadOnlyList<ModuleDecl>)[module]);

        // Emit unions
        foreach (var decl in unions)
        {
            var qualified = module.Name + "." + decl.Name;
            var body = UnionEmitter.EmitUnion(decl, isDomainEvent: eventNames.Contains(qualified), parserRegistry);
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        // Emit errors (same structure as unions). The effective declaration
        // scans externs across all visible modules — an extern in another
        // module returning Result<_, ThisError> injects `Unexpected` here,
        // matching the cross-module function set the analyzers use.
        var visibleModules = allModules ?? (IReadOnlyList<ModuleDecl>)[module];
        // #415: the set of transition-rejection unions is the same for every
        // error in the compilation — collect it once rather than re-walking all
        // modules per error declaration.
        var transitionUnions = TransitionRejections.CollectQualifiedUnions(visibleModules);
        foreach (var decl in errors)
        {
            var body = UnionEmitter.EmitError(BuildEffectiveErrorDecl(visibleModules, transitionUnions, module.Name, decl));
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        // Synthesize built-in error types (e.g. DivisionError) that a
        // `rejects` clause references but no module declares. Emitted once —
        // by the first visible module that needs it — to avoid a duplicate
        // type across the compilation.
        var declaredErrorNames = new HashSet<string>(
            visibleModules
                .SelectMany(m => m.Declarations.OfType<ErrorDecl>())
                .Select(e => e.Name),
            StringComparer.Ordinal);
        foreach (var (errorName, variantNames) in BuiltInErrorVariants)
        {
            if (declaredErrorNames.Contains(errorName))
                continue;
            var canonical = visibleModules.FirstOrDefault(m => ModuleRejects(m, errorName));
            if (canonical is null || !string.Equals(canonical.Name, module.Name, StringComparison.Ordinal))
                continue;
            var variants = variantNames
                .Select(v => new UnionVariant(v, [], null, module.Location))
                .ToList();
            var synthetic = new ErrorDecl(errorName, variants, null, module.Location);
            yield return ($"{errorName}.g.cs", Wrap(UnionEmitter.EmitError(synthetic)));
        }

        // Emit shapes
        // Build a tag lookup from all visible modules (first declaration wins for duplicate names)
        var tagLookup = (allModules ?? (IReadOnlyList<ModuleDecl>)[module])
            .SelectMany(m => m.Declarations.OfType<TagDecl>())
            .GroupBy(t => t.Name)
            .ToDictionary(g => g.Key, g => g.First());
        foreach (var decl in shapes)
        {
            var sb = new StringBuilder();
            sb.Append(ShapeEmitter.Emit(decl, traits, tagLookup, parserRegistry));

            // Append transition methods if present
            if (decl.Transitions is not null)
            {
                sb.AppendLine();
                sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
                sb.AppendLine($"public static class {EmittedTypeNames.ForTransitions(decl.Name)}");
                sb.AppendLine("{");
                sb.Append(TransitionEmitter.Emit(decl));
                sb.AppendLine("}");
            }

            yield return ($"{decl.Name}.g.cs", Wrap(sb.ToString()));
        }

        // Emit entities with identity-based equality
        foreach (var decl in entities)
        {
            // Resolve identity fields via the shared analyzer helper (single source of truth)
            var identityFields = EntityIdentityAnalyzer.ResolveForCodeGen(decl);

            var sb = new StringBuilder();
            sb.Append(EntityEmitter.Emit(decl, identityFields, traits, tagLookup, parserRegistry));

            // Append transition methods if present
            if (decl.Transitions is not null)
            {
                sb.AppendLine();
                sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
                sb.AppendLine($"public static class {EmittedTypeNames.ForTransitions(decl.Name)}");
                sb.AppendLine("{");
                sb.Append(TransitionEmitter.Emit(decl));
                sb.AppendLine("}");
            }

            yield return ($"{decl.Name}.g.cs", Wrap(sb.ToString()));
        }

        // Emit functions as a static class per module
        if (functions.Count > 0)
        {
            // Build a map of function name → rejection type for auto-propagation codegen
            var allFunctions = allModules is not null
                ? allModules.SelectMany(m => m.Declarations.OfType<FunctionDecl>())
                : functions;
            var rejectingFunctions = new Dictionary<string, string>();
            foreach (var f in allFunctions)
            {
                var effectiveRejects = ExternContracts.GetEffectiveRejects(f);
                if (effectiveRejects is not null && !rejectingFunctions.ContainsKey(f.Name))
                    rejectingFunctions[f.Name] = CommonEmitter.ResolveType(effectiveRejects);
            }

            // Infer emit types from function bodies and transitive calls
            var inferredEmits = IntentInferrer.InferEmits(module, allModules);

            var sb = new StringBuilder();
            var className = EmittedTypeNames.FunctionsClass(module.Name);
            // Extern modules emit a `partial` wrapper so the library author can
            // supply the extern bodies in a same-class partial (ADR-0005).
            var classModifiers = module.IsExtern ? "static partial" : "static";
            sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
            sb.AppendLine($"public {classModifiers} class {className}");
            sb.AppendLine("{");
            foreach (var decl in functions)
            {
                sb.Append(FunctionEmitter.Emit(decl, rejectingFunctions, inferredEmits, emitContext, module.Name, sourceFile));
                sb.AppendLine();
            }
            sb.AppendLine("}");
            yield return ($"{className}.g.cs", Wrap(sb.ToString()));

            // Emit input binding facade if any functions have typed-alias parameters.
            // Pass the inferred-emits map so facades over emitting functions carry the
            // DomainOutcome<T> success shape those functions actually return (#501).
            var facadeBody = FacadeEmitter.Emit(functions, types, className, emitContext, inferredEmits);
            if (facadeBody is not null)
                yield return ($"{EmittedTypeNames.FacadeClass(className)}.g.cs", Wrap(facadeBody));
        }

        // Emit projections. The hint name carries the `Projection` suffix so
        // it does not collide with the state shape's file — a projection and
        // its state shape share a name by convention.
        foreach (var decl in projections)
        {
            var body = ProjectionEmitter.Emit(decl);
            yield return ($"{EmittedTypeNames.ForProjection(decl.Name)}.g.cs", Wrap(body));
        }

        // Emit tags as attribute classes
        foreach (var decl in tags)
        {
            var body = TagEmitter.Emit(decl);
            yield return ($"{EmittedTypeNames.ForTag(decl.Name)}.g.cs", Wrap(body));
        }

        // Accumulating boundary parsers (#269/#270) are emitted as members on
        // each type (spliced by the type emitters above). The shared untyped-
        // input coercion helpers are emitted once per module that has any
        // parseable type; the DateOnly/TimeOnly helpers ride along only when a
        // parseable type actually uses `Date`/`Time` (netstandard2.0 hosts).
        var hasParseable = types.Count > 0 || unions.Count > 0 || shapes.Count > 0 || entities.Count > 0;
        if (hasParseable)
        {
            var usesDateOrTime =
                types.Any(t => TypeRefUsesDateOrTime(t.BaseType))
                || shapes.SelectMany(s => s.Fields).Any(f => TypeRefUsesDateOrTime(f.Type))
                || entities.SelectMany(e => e.Fields).Any(f => TypeRefUsesDateOrTime(f.Type))
                || unions.SelectMany(u => u.Variants).SelectMany(v => v.Fields).Any(f => TypeRefUsesDateOrTime(f.Type));
            yield return ($"{EmittedTypeNames.ParseSupportClass}.g.cs", Wrap(ParserEmitter.EmitSupportClass(usesDateOrTime)));
        }
    }

    private static bool TypeRefUsesDateOrTime(TypeRef type) =>
        type.Name is "Date" or "Time"
        || type.TypeArgs.Any(TypeRefUsesDateOrTime);

    private static ErrorDecl BuildEffectiveErrorDecl(
        IReadOnlyList<ModuleDecl> visibleModules,
        HashSet<(string Module, string Union)> transitionUnions,
        string declaringModule,
        ErrorDecl decl)
    {
        var functions = visibleModules
            .SelectMany(m => m.Declarations.OfType<FunctionDecl>())
            .ToList();
        // #415: a union used as a transition rejection type gains an injected
        // InvalidState variant (mirrors the extern Unexpected injection) so the
        // generated `<Union>.InvalidState` the transition fallback constructs
        // actually exists on the emitted type. Membership is qualified by the
        // declaring module so a same-named union in an unrelated namespace is
        // not falsely injected.
        var injectInvalidState = transitionUnions.Contains((declaringModule, decl.Name));
        if (!ExternContracts.HasUnexpectedVariant(decl.Name, functions) && !injectInvalidState)
            return decl;

        return new ErrorDecl(
            decl.Name,
            ExternContracts.GetEffectiveErrorVariants(decl.Name, decl.Variants, functions, injectInvalidState),
            decl.Doc,
            decl.Location);
    }

    /// <summary>
    /// Resolves the C# namespace a <c>using</c> directive (or qualified
    /// reference) for the imported module path must target: the imported
    /// module's resolved emit namespace when the module is part of the
    /// compilation, else the module path verbatim.
    /// </summary>
    private static string ResolveImportedNamespace(
        string modulePath,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        TrulicProjectConfig? config)
    {
        return moduleLookup is not null && moduleLookup.TryGetValue(modulePath, out var imported)
            ? EmitNamespaceResolver.Resolve(imported, config)
            : modulePath;
    }

    /// <summary>
    /// Builds the cross-module call-qualification context for <paramref name="module"/>.
    /// The class is the namespace-qualified
    /// <c><![CDATA[<EmitNamespace>.<ShortName>Functions]]></c> so the reference
    /// stays unambiguous even when two imported modules share a last path
    /// segment. The first map keys imported function names to that class, for
    /// bare calls; functions declared locally are excluded because a local
    /// declaration shadows an import. The second map keys
    /// <c>(import-alias, function-name)</c> to the same class so an
    /// alias-qualified call resolves to the module that alias actually names —
    /// distinct modules exporting a same-named function do not collide. The
    /// alias is the explicit <c>as</c> name or, when none is given, the module
    /// path's last segment (matching the analyzer). Returns <c>(null, null)</c>
    /// when there is nothing to qualify.
    /// </summary>
    private static (
        IReadOnlyDictionary<string, string>? FunctionToClass,
        IReadOnlyDictionary<(string Alias, string Function), string>? AliasQualifiedToClass)
        BuildCrossModuleFunctionContext(
            ModuleDecl module,
            IReadOnlyList<ModuleDecl>? allModules,
            IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
            TrulicProjectConfig? config)
    {
        if (allModules is null || module.Imports.Count == 0)
            return (null, null);

        var moduleByName = moduleLookup ?? BuildModuleLookup(allModules);

        var localFunctions = new HashSet<string>(
            module.Declarations.OfType<FunctionDecl>().Select(f => f.Name),
            StringComparer.Ordinal);

        var importedFunctionClasses = new Dictionary<string, string>(StringComparer.Ordinal);
        var aliasQualifiedFunctionClasses = new Dictionary<(string, string), string>();

        foreach (var import in module.Imports)
        {
            if (!moduleByName.TryGetValue(import.ModulePath, out var source))
                continue;

            var shortName = import.ModulePath.Split('.')[^1];
            // Qualified with the imported module's resolved emit namespace so
            // the reference is unambiguous even when two imported modules
            // share a last path segment (and therefore emit a
            // `<ShortName>Functions` class of the same simple name) — and
            // still correct when a namespace prefix moves the module (#306).
            var functionsClass = $"{EmitNamespaceResolver.Resolve(source, config)}.{EmittedTypeNames.FunctionsClass(import.ModulePath)}";
            var alias = import.Alias ?? shortName;

            // An import with an explicit `{ ... }` list only brings in the
            // listed names; an empty list imports everything.
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;

            foreach (var fn in source.Declarations.OfType<FunctionDecl>())
            {
                if (selected is not null && !selected.Contains(fn.Name))
                    continue;

                // The alias-qualified form names the module explicitly, so it
                // is registered even when a local function shadows the name.
                aliasQualifiedFunctionClasses[(alias, fn.Name)] = functionsClass;

                if (!localFunctions.Contains(fn.Name))
                    importedFunctionClasses[fn.Name] = functionsClass;
            }
        }

        return (
            importedFunctionClasses.Count > 0 ? importedFunctionClasses : null,
            aliasQualifiedFunctionClasses.Count > 0 ? aliasQualifiedFunctionClasses : null);
    }
}
