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
    /// Generates C# source files from a parsed Trulic module.
    /// Returns (HintName, SourceText) pairs suitable for source generation or file output.
    /// </summary>
    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        HashSet<string>? eventUnionNames = null,
        TrulicProjectConfig? config = null,
        string? sourceFile = null,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits = null) =>
        CommonEmitter.EnumerateWithOwnedContext(EmitCore(
            // Alone, the module is the whole program: a shape that decorates
            // its union's graph (#744, Q5) emits the field machine it makes,
            // as EmitProject emits it.
            allModules is null ? Analysis.TransitionDecoration.Expand([module])[0] : module,
            allModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits));

    internal sealed class PreparedModule
    {
        internal required ModuleDecl Module { get; init; }
        internal required IReadOnlyList<ModuleDecl>? AllModules { get; init; }
        internal required IReadOnlyDictionary<string, ModuleDecl>? LookupForNamespaces { get; init; }
        internal required HashSet<string>? EventUnionNames { get; init; }
        internal required TrulicProjectConfig? Config { get; init; }
        internal required string? SourceFile { get; init; }
        internal required IReadOnlyDictionary<string, string>? ImportedFunctionClasses { get; init; }
        internal required IReadOnlyDictionary<(string Alias, string Function), string>? AliasQualifiedFunctionClasses { get; init; }
        internal required Dictionary<string, string> BoundTypeNamespaces { get; init; }
        internal required IReadOnlyDictionary<string, string> DocCrefs { get; init; }
        internal required ModuleAnalysis SourceAnalysis { get; init; }
        internal required IReadOnlyDictionary<IntrinsicOperations.Site, IntrinsicOperations.Found> SourceIntrinsicOperations { get; init; }
        internal required IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType> SourceNumericListTargets { get; init; }
        internal required IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType> SourceExpressionTypes { get; init; }
        internal required IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundAliasCall> SourceAliasCalls { get; init; }
        internal required IReadOnlyDictionary<LetStatement, string> SourceBindingNames { get; init; }
        internal required ModuleAnalysis EmissionAnalysis { get; init; }
        internal required IReadOnlyCollection<Analysis.Binding.ValueHeadedQualifiedNames.Site> ValueHeadedQualifiedNames { get; init; }
        internal required IReadOnlyCollection<Analysis.Binding.ValueHeadedQualifiedNames.Site> BuiltInHeadedQualifiedNames { get; init; }
        internal required Dictionary<string, IReadOnlyList<FieldDecl>> ConstructFieldTypes { get; init; }
        internal required IReadOnlyDictionary<SourceLocation, string> Spellings { get; init; }
        internal required IReadOnlyDictionary<SourceLocation, string> Operands { get; init; }
        internal required IReadOnlyDictionary<TemporalMembers.Site, string> TimeComponents { get; init; }
        internal required IReadOnlyDictionary<TemporalMembers.Site, string> TimeRejections { get; init; }
        internal required IReadOnlyDictionary<BytesMembers.Site, string> BytesMembers { get; init; }
        internal required IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType> EmissionExpressionTypes { get; init; }
        internal required IReadOnlyCollection<string> OwnedInCSharp { get; init; }
        internal required IReadOnlyCollection<string> MemberNames { get; init; }
    }

    private const int PreparedCachePerModule = 4;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModuleDecl, List<PreparedCacheEntry>> PreparedCache = new();

    private sealed record PreparedCacheEntry(
        ModuleDecl[] Scope,
        TrulicProjectConfig? Config,
        string? SourceFile,
        HashSet<string>? EventUnionNames,
        PreparedModule Value);

    private static bool SameModuleRefs(ModuleDecl[] cached, IReadOnlyList<ModuleDecl>? current, ModuleDecl single)
    {
        if (current is null)
            return cached.Length == 1 && ReferenceEquals(cached[0], single);
        if (cached.Length != current.Count)
            return false;
        for (var i = 0; i < cached.Length; i++)
            if (!ReferenceEquals(cached[i], current[i]))
                return false;
        return true;
    }

    internal static PreparedModule Prepare(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        HashSet<string>? eventUnionNames,
        TrulicProjectConfig? config,
        string? sourceFile,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits)
    {
        if (PreparedCache.TryGetValue(module, out var cachedEntries))
        {
            lock (cachedEntries)
            {
                for (var i = 0; i < cachedEntries.Count; i++)
                {
                    var entry = cachedEntries[i];
                    if (SameModuleRefs(entry.Scope, allModules, module)
                        && ReferenceEquals(entry.Config, config)
                        && string.Equals(entry.SourceFile, sourceFile, StringComparison.Ordinal)
                        && ReferenceEquals(entry.EventUnionNames, eventUnionNames))
                    {
                        return entry.Value;
                    }
                }
            }
        }

        var lookupForNamespaces = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);
        var (importedFunctionClasses, aliasQualifiedFunctionClasses) =
            BuildCrossModuleFunctionContext(module, allModules, lookupForNamespaces, config);
        var boundTypeNamespaces = (allModules ?? [module])
            .GroupBy(scoped => scoped.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => EmitNamespaceResolver.Resolve(group.First(), config),
                StringComparer.Ordinal);
        var docCrefs = XmlDocMarkdown.CrefsOf(module, allModules, config);
        var source = module;
        module = UfcsRewriter.RewriteModule(
            module,
            allModules: allModules,
            moduleLookup: lookupForNamespaces,
            importedFunctionClasses: importedFunctionClasses,
            aliasQualifiedFunctionClasses: aliasQualifiedFunctionClasses,
            declaringNamespaces: boundTypeNamespaces,
            csharpEmission: true,
            calleeEmits: calleeEmits);
        var sourceAnalysis = Analysis.ModuleAnalysis.Build(source, allModules ?? [source]);
        sourceAnalysis.HandlingForms = Analysis.RejectionSites.HandlingFormsByLocation(module);
        var sourceIntrinsicOperations = Analysis.IntrinsicOperations.Collect(source, sourceAnalysis);
        var sourceNumericListTargets = Analysis.Binding.ExpressionTypes.NumericListElementTargets(
            source, sourceAnalysis);
        var sourceExpressionTypes = Analysis.Binding.ExpressionTypes.ForEmission(source, sourceAnalysis);
        var sourceAliasCalls = Analysis.Binding.ExpressionTypes.AliasCallsForEmission(source, sourceAnalysis);
        var bindingRewrite = Analysis.Binding.MatchBindingShadowRenamer.RewriteModuleWithProvenance(module);
        module = bindingRewrite.Module;
        var emissionScope = (allModules ?? [module])
            .Where(candidate => !string.Equals(candidate.Name, module.Name, StringComparison.Ordinal))
            .Prepend(module)
            .ToList();
        var emissionAnalysis = Analysis.ModuleAnalysis.Build(module, emissionScope);
        var valueHeaded = Analysis.Binding.ValueHeadedQualifiedNames.Collect(module, emissionAnalysis);
        var builtInHeaded = Analysis.Binding.BuiltInHeadedQualifiedNames.Collect(module, emissionAnalysis);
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
        var (spellings, operands, timeComponents, timeRejections, bytesMembers, _) =
            Analysis.ScalarLiteralOperands.EmitMaps(module, emissionAnalysis);
        var emissionExpressionTypes = Analysis.Binding.ExpressionTypes.ForEmission(module, emissionAnalysis);
        var ownedInCSharp = Analysis.VariantDomains.BuiltInNamesOwnedInCSharp(
            module, lookupForNamespaces ?? Analysis.UfcsRewriter.BuildModuleLookup([module]));
        var memberNames = EmittedMemberNames(module, allModules);
        var prepared = new PreparedModule
        {
            Module = module,
            AllModules = allModules,
            LookupForNamespaces = lookupForNamespaces,
            EventUnionNames = eventUnionNames,
            Config = config,
            SourceFile = sourceFile,
            ImportedFunctionClasses = importedFunctionClasses,
            AliasQualifiedFunctionClasses = aliasQualifiedFunctionClasses,
            BoundTypeNamespaces = boundTypeNamespaces,
            DocCrefs = docCrefs,
            SourceAnalysis = sourceAnalysis,
            SourceIntrinsicOperations = sourceIntrinsicOperations,
            SourceNumericListTargets = sourceNumericListTargets,
            SourceExpressionTypes = sourceExpressionTypes,
            SourceAliasCalls = sourceAliasCalls,
            SourceBindingNames = bindingRewrite.SourceBindingNames,
            EmissionAnalysis = emissionAnalysis,
            ValueHeadedQualifiedNames = valueHeaded,
            BuiltInHeadedQualifiedNames = builtInHeaded,
            ConstructFieldTypes = constructFieldTypes,
            Spellings = spellings,
            Operands = operands,
            TimeComponents = timeComponents,
            TimeRejections = timeRejections,
            BytesMembers = bytesMembers,
            EmissionExpressionTypes = emissionExpressionTypes,
            OwnedInCSharp = ownedInCSharp,
            MemberNames = memberNames,
        };
        var scopeSnapshot = allModules is null ? [source] : allModules.ToArray();
        var entries = PreparedCache.GetValue(source, static _ => []);
        lock (entries)
        {
            entries.Insert(0, new PreparedCacheEntry(scopeSnapshot, config, sourceFile, eventUnionNames, prepared));
            if (entries.Count > PreparedCachePerModule)
                entries.RemoveRange(PreparedCachePerModule, entries.Count - PreparedCachePerModule);
        }
        return prepared;
    }

    internal static IEnumerable<(string HintName, string SourceText)> EmitPrepared(PreparedModule prepared) =>
        CommonEmitter.EnumerateWithOwnedContext(EmitPreparedCore(prepared));

    private static IEnumerable<(string HintName, string SourceText)> EmitCore(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        HashSet<string>? eventUnionNames,
        TrulicProjectConfig? config,
        string? sourceFile,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits) =>
        EmitPreparedCore(Prepare(module, allModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits));

    private static IEnumerable<(string HintName, string SourceText)> EmitPreparedCore(PreparedModule prepared)
    {
        // Deterministic per-emit temp naming (`__seqN`) — reset so golden output
        // does not depend on how many emits ran earlier on this thread.
        ExpressionEmitter.ResetSeqCounter();
        var module = prepared.Module;
        var allModules = prepared.AllModules;
        var lookupForNamespaces = prepared.LookupForNamespaces;
        var eventUnionNames = prepared.EventUnionNames;
        var config = prepared.Config;
        var sourceFile = prepared.SourceFile;
        var boundTypeNamespaces = prepared.BoundTypeNamespaces;
        var docCrefs = prepared.DocCrefs;
        var emissionAnalysis = prepared.EmissionAnalysis;
        ExpressionEmitter.SetSourceBindingNames(prepared.SourceBindingNames);
        ExpressionEmitter.SetValueHeadedQualifiedNames(prepared.ValueHeadedQualifiedNames);
        ExpressionEmitter.SetBuiltInHeadedQualifiedNames(prepared.BuiltInHeadedQualifiedNames);
        ExpressionEmitter.SetConstructFieldTypes(prepared.ConstructFieldTypes);
        ExpressionEmitter.SetScalarLiteralSpellings(prepared.Spellings);
        ExpressionEmitter.SetScalarLiteralOperandTypes(prepared.Operands);
        ExpressionEmitter.SetTemporalMemberShapes(prepared.TimeComponents);
        ExpressionEmitter.SetTemporalMemberRejections(prepared.TimeRejections);
        ExpressionEmitter.SetBytesMemberShapes(prepared.BytesMembers);
        ExpressionEmitter.SetIntrinsicOperations(prepared.SourceIntrinsicOperations);
        ExpressionEmitter.SetNumericListElementTargets(prepared.SourceNumericListTargets);
        ExpressionEmitter.SetExpressionTypes(
            prepared.SourceAnalysis, prepared.SourceExpressionTypes, prepared.EmissionExpressionTypes);
        ExpressionEmitter.SetAliasCalls(prepared.SourceAliasCalls);
        ExpressionEmitter.SetBoundTypeNamespaces(boundTypeNamespaces);
        ExpressionEmitter.SetBuiltInNamesOwnedInCSharp(prepared.OwnedInCSharp);
        CommonEmitter.SetBuiltInNamesOwnedInCSharp(prepared.OwnedInCSharp);
        CommonEmitter.SetTypeAnalysis(
            emissionAnalysis, boundTypeNamespaces,
            memberNames: prepared.MemberNames);
        var visibleDeclaredTypes = UfcsRewriter.VisibleDeclarations(
                module, allModules, lookupForNamespaces)
            .Where(entry => entry.Decl is TypeAliasDecl or ShapeDecl or EntityDecl)
            .GroupBy(entry => entry.Decl switch
            {
                TypeAliasDecl alias => alias.Name,
                ShapeDecl shape => shape.Name,
                EntityDecl entity => entity.Name,
                _ => string.Empty,
            }, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => CommonEmitter.ResolveTypeName(group.Key),
                StringComparer.Ordinal);
        foreach (var aliasName in UfcsRewriter.VisibleDeclarations(
                     module, allModules, lookupForNamespaces)
                 .Where(entry => entry.Decl is TypeAliasDecl)
                 .Select(entry => ((TypeAliasDecl)entry.Decl).Name)
                 .Distinct(StringComparer.Ordinal))
        {
            CommonEmitter.AddAliasReachableDeclaredTypeNames(
                visibleDeclaredTypes, TypeRef.Simple(aliasName));
        }
        ExpressionEmitter.SetDeclaredTypeNames(visibleDeclaredTypes);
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
        var variantModules = allModules ?? (IReadOnlyList<ModuleDecl>)[module];
        var variantIndex = ExpressionEmitter.SetVariantScope(
            Analysis.VariantDomains.BuildIndex(module, variantModules, lookupForNamespaces),
            Analysis.VariantDomains.BuildIndex(variantModules, owner: null),
            variantScopeModules);
        ExpressionEmitter.SetVariantOwnerCSharpNames(
            ExpressionEmitter.BuildVariantOwnerCSharpNames(variantIndex));
        // #593: an import qualifier (alias / module short name / full module
        // path) names a Trulic module, which has no C# counterpart — register
        // what each spelling brings into scope so a qualified reference lowers
        // to exactly what the unqualified spelling lowers to.
        ExpressionEmitter.SetImportedTypesByQualifier(
            ExpressionEmitter.BuildImportedTypesByQualifier(module, lookupForNamespaces),
            ExpressionEmitter.BuildHiddenTypesByQualifier(module, lookupForNamespaces));
        // Declared parameter types of every callable in view, so a body call's
        // arguments are coerced to the callee's declared types through the
        // same EmitCoerced path verify inputs use — an all-integer-literal
        // list against a List<Decimal> parameter must pin the declared element
        // width, not EmitList's untargeted long (CS1503). Registered before
        // the entity/transition emission below: transition arrows make the
        // same calls function bodies do. The
        // visibility walk is the one the capability registry uses, handed the
        // lookup this method already computed.
        // The declaring module rides along: a callee's `rejects` clause names a
        // type in ITS module's scope, and only that scope can say which
        // declaration a shared spelling means (#634).
        ExpressionEmitter.SetCalleeParams(ExpressionEmitter.BuildCalleeParams(
            UfcsRewriter.VisibleDeclarations(module, allModules, lookupForNamespaces),
            module, allModules, lookupForNamespaces));

        // The emit namespace (#306, ADR-0006): file-level `namespace` clause,
        // else trulic.json namespace_prefix, else the module name unchanged.
        var ns = EmitNamespaceResolver.Resolve(module, config);

        string Wrap(string body) =>
            CommonEmitter.WrapInNamespace(ns, body);

        // Collect all declarations by type
        var types = module.Declarations.OfType<TypeAliasDecl>().ToList();
        // Collect traits from all visible modules so imported traits resolve for
        // conformance and alias emission (the lookups ShapeEmitter / EntityEmitter
        // and EmitContext need). Emission is a separate concern: each trait
        // interface is emitted exactly once, by its declaring module (below).
        var traitSource = allModules ?? (IReadOnlyList<ModuleDecl>)[module];
        var traits = traitSource.SelectMany(m => m.Declarations.OfType<TraitDecl>()).ToList();
        var emitContext = EmitContext.Build(traitSource);
        var tagTypeNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var moduleLookupForTags = lookupForNamespaces ?? BuildModuleLookup([module]);
        foreach (var tagName in emitContext.TagDecls.Keys)
        {
            var declaring = VariantDomains.TypeDeclaringModule(module, tagName, moduleLookupForTags);
            if (declaring is null)
                continue;
            var emittedTag = EmittedTypeNames.ForTag(tagName);
            var declaringNamespace = EmitNamespaceResolver.Resolve(declaring, config);
            tagTypeNames[tagName] = string.Equals(declaring.Name, module.Name, StringComparison.Ordinal)
                ? emittedTag
                : $"global::{declaringNamespace}.{emittedTag}";
        }
        CommonEmitter.SetTagTypeNames(tagTypeNames);
        var unions = module.Declarations.OfType<UnionDecl>().ToList();
        var enums = module.Declarations.OfType<EnumDecl>().ToList();
        // Registry of all visible parseable types so a field whose type is
        // imported still resolves to the right parser (#269/#270).
        var parserModules = allModules ?? (IReadOnlyList<ModuleDecl>)[module];
        var parserRegistry = ParserEmitter.Registry.Build(module, parserModules, config);
        var errors = module.Declarations.OfType<ErrorDecl>().ToList();
        var shapes = module.Declarations.OfType<ShapeDecl>().ToList();
        var entities = module.Declarations.OfType<EntityDecl>().ToList();
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var tags = module.Declarations.OfType<TagDecl>().ToList();

        // Emit type aliases. Each struct also gets one implicit conversion per
        // DEEPER type on its base chain (#641): C# never chains two
        // user-defined conversions, so without these an alias-of-alias is not
        // constructible from its chain's end at any call seam (verify-row
        // inputs, function arguments, field initializers). The chain comes
        // from the alias owner's walk — termination and scope continuation are
        // its rules, not re-derived here — and EVERY user-typed component of a
        // hop's TypeRef (head and nested type arguments alike) is resolved in
        // the hop's OWNER scope and spelled `global::`-qualified unless it
        // lands in this module's own namespace. Never bare-through-a-using: a
        // using is not a binding — a same-named local declaration outranks it
        // and silently changes which type the conversion converts (measured
        // CS0030); and a built-in generic head reports no declaring
        // module while its foreign ARGUMENT still needs the owner's answer
        // (measured CS0246).
        var aliasChainLookup = lookupForNamespaces
            ?? BuildModuleLookup([module]);
        var rejectionScope = RejectionScope.For(module, traitSource);
        foreach (var decl in types)
        {
            var chainTypes = VariantDomains.AliasBaseChain(decl.Name, module, aliasChainLookup)
                .Skip(1)
                .Select(hop => CommonEmitter.ResolveType(hop.Base, context: null, head =>
                {
                    var declaring = VariantDomains.TypeDeclaringModule(
                        hop.Scope, head, aliasChainLookup);
                    if (declaring is null)
                        return null; // built-in (or unresolvable): standard mapping
                    var headNs = EmitNamespaceResolver.Resolve(declaring, config);
                    return string.Equals(headNs, ns, StringComparison.Ordinal)
                        ? null // local: today's bare spelling, byte-identical
                        : $"global::{headNs}.{head}";
                }))
                .ToList();
            var body = TypeEmitter.Emit(
                decl,
                parserRegistry,
                docCrefs,
                chainTypes,
                rejection => AliasRejectionKinds.CheckIdentity(rejection, module.Name, decl.Name, rejectionScope),
                boxValue: ExpressionEmitter.TypeAnalysis is { } layout
                    && RecursiveValueLayoutAnalyzer.HoldsItselfInline(decl, layout));
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        // Emit this module's own traits as interfaces — exactly once, in the
        // declaring module's namespace. Modules that implement or reference an
        // imported trait resolve the single interface through its bound
        // declaration identity. (Emitting every visible trait
        // into every module's namespace — the previous behavior — both broke
        // compilation when a module didn't import the trait's type
        // dependencies, and split one trait into N incompatible CLR types,
        // making cross-module trait polymorphism inexpressible. #255.)
        foreach (var decl in module.Declarations.OfType<TraitDecl>())
        {
            var body = TraitEmitter.Emit(decl, docCrefs);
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

        var calleeCapabilities =
            UfcsRewriter.VisibleCalleeCapabilities(module, allModules, lookupForNamespaces);

        // Emit unions, each with its own transitions class when it declares
        // a graph (#744).
        var governors = TransitionOwnership.Governors(allModules ?? (IReadOnlyList<ModuleDecl>)[module]);
        foreach (var decl in unions)
        {
            var qualified = module.Name + "." + decl.Name;
            var statusColumn = TransitionOwnership.IsStatusColumn(decl, governors.ContainsKey(qualified));
            var commands = TransitionEmitter.EmitCommands(decl.TypeParams, decl.Transitions, emitContext, decl.Name, parserRegistry);
            var body = UnionEmitter.EmitUnion(
                decl, isDomainEvent: eventNames.Contains(qualified), parserRegistry, docCrefs,
                isTrait: type => (allModules ?? (IReadOnlyList<ModuleDecl>)[module])
                    .Any(visible => visible.Declarations.OfType<TraitDecl>()
                        .Any(trait => string.Equals(trait.Name, type.Name.Split('.')[^1], StringComparison.Ordinal))),
                statusColumn: statusColumn,
                nestedMembers: commands.Members) + commands.Classes;
            if (decl.Transitions is not null)
            {
                var sb = new StringBuilder(body);
                sb.AppendLine();
                sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
                sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} static class {EmittedTypeNames.ForTransitions(decl.Name)}");
                sb.AppendLine("{");
                sb.Append(TransitionEmitter.Emit(decl, emitContext, calleeCapabilities));
                sb.AppendLine("}");
                body = sb.ToString();
            }
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        // Emit enums (#353): a C# enum plus its Boundary companion.
        foreach (var decl in enums)
            yield return ($"{decl.Name}.g.cs", Wrap(EnumEmitter.Emit(decl, parserRegistry, docCrefs)));

        // Emit errors (same structure as unions). The effective declaration
        // scans externs across all visible modules — an extern in another
        // module whose Result<_, ThisError> resolves to this declaration
        // injects `Unexpected` here, as the analyzers judge it.
        var injected = ExternContracts.InjectedErrors(allModules ?? (IReadOnlyList<ModuleDecl>)[module]);
        // The fields of the errors' cases, whose JSON converters call the
        // shared helpers (#1374).
        var errorFields = new List<FieldDecl>();
        foreach (var decl in errors)
        {
            var effective = BuildEffectiveErrorDecl(injected, module.Name, decl);
            errorFields.AddRange(effective.Variants.SelectMany(variant => variant.Fields));
            var body = UnionEmitter.EmitError(effective, docCrefs, parserRegistry);
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        // Emit shapes
        // Build a tag lookup from all visible modules (first declaration wins for duplicate names)
        var tagLookup = (allModules ?? (IReadOnlyList<ModuleDecl>)[module])
            .SelectMany(m => m.Declarations.OfType<TagDecl>())
            .GroupBy(t => t.Name)
            .ToDictionary(g => g.Key, g => g.First());
        foreach (var decl in shapes)
        {
            var genericParameterNames = GenericParameterEmission.For(decl, parserRegistry is not null);
            var commands = TransitionEmitter.EmitCommands(decl.TypeParams, decl.Transitions, emitContext, decl.Name, parserRegistry);
            var sb = new StringBuilder();
            sb.Append(ShapeEmitter.Emit(decl, traits, tagLookup, parserRegistry,
                docCrefs, emitContext, genericParameterNames,
                commands.Members,
                rejection => AliasRejectionKinds.CheckIdentity(rejection, module.Name, decl.Name, rejectionScope)));
            sb.Append(commands.Classes);

            // Append transition methods if present
            if (decl.Transitions is not null)
            {
                sb.AppendLine();
                sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
                sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} static class {EmittedTypeNames.ForTransitions(decl.Name)}");
                sb.AppendLine("{");
                sb.Append(TransitionEmitter.Emit(
                    decl, emitContext, calleeCapabilities, genericParameterNames,
                    TransitionEmitter.GovernedUnion(decl.Fields, decl.Transitions, module, moduleLookupForTags)));
                sb.AppendLine("}");
            }

            yield return ($"{decl.Name}.g.cs", Wrap(sb.ToString()));
        }

        // Emit entities with identity-based equality
        foreach (var decl in entities)
        {
            var genericParameterNames = GenericParameterEmission.For(decl, parserRegistry is not null);
            // Resolve identity fields via the shared analyzer helper (single source of truth)
            var identityFields = EntityIdentityAnalyzer.ResolveForCodeGen(decl);

            var commands = TransitionEmitter.EmitCommands(decl.TypeParams, decl.Transitions, emitContext, decl.Name, parserRegistry);
            var sb = new StringBuilder();
            sb.Append(EntityEmitter.Emit(
                decl, identityFields, traits, tagLookup, parserRegistry,
                docCrefs, emitContext, genericParameterNames,
                commands.Members,
                rejection => AliasRejectionKinds.CheckIdentity(rejection, module.Name, decl.Name, rejectionScope)));
            sb.Append(commands.Classes);

            // Append transition methods if present
            if (decl.Transitions is not null)
            {
                sb.AppendLine();
                sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
                sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} static class {EmittedTypeNames.ForTransitions(decl.Name)}");
                sb.AppendLine("{");
                sb.Append(TransitionEmitter.Emit(
                    decl, emitContext, calleeCapabilities, genericParameterNames,
                    TransitionEmitter.GovernedUnion(decl.Fields, decl.Transitions, module, moduleLookupForTags)));
                sb.AppendLine("}");
            }

            yield return ($"{decl.Name}.g.cs", Wrap(sb.ToString()));
        }

        // Map of function name → rejection type, passed to function bodies
        // (#370). A non-null map enables the
        // propagation; the callee registry set above decides each call (#704).
        var allFunctions = allModules is not null
            ? allModules.SelectMany(m => m.Declarations.OfType<FunctionDecl>())
            : functions;
        var rejectingFunctions = new Dictionary<string, string>();
        foreach (var f in allFunctions)
        {
            var effectiveRejects = ExternContracts.GetEffectiveRejects(f);
            if (effectiveRejects is not null && !rejectingFunctions.ContainsKey(f.Name))
                rejectingFunctions[f.Name] = effectiveRejects.Name;
        }

        // Emit functions as a static class per module
        if (functions.Count > 0)
        {
            // Infer emit types from function bodies and transitive calls
            var inferredEmits = IntentInferrer.InferEmits(module, allModules, lookupForNamespaces);

            var sb = new StringBuilder();
            var className = EmittedTypeNames.FunctionsClass(module.Name);
            // Extern modules emit a `partial` wrapper so the library author can
            // supply the extern bodies in a same-class partial (ADR-0005).
            var classModifiers = module.IsExtern ? "static partial" : "static";
            sb.Append(CommonEmitter.EmitRationaleXmlDoc(module.Rationale, docCrefs));
            sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
            sb.AppendLine($"public {classModifiers} class {className}");
            sb.AppendLine("{");
            foreach (var decl in functions)
            {
                // A clause naming more than one owner rejects with a union of
                // its own, nested beside the function (#751).
                if (FunctionEmitter.ChannelsOf(decl) is { Groups.Count: > 1 } channels)
                {
                    sb.Append(RejectionUnionEmitter.Emit(
                        FunctionEmitter.RejectionUnionName(decl),
                        channels.Groups
                            .Select(group => new RejectionUnionEmitter.Group(
                                group.Name, ExpressionEmitter.GroupTypeName(group, emitContext, qualified: true)))
                            .ToList(),
                        $"The rejections {decl.Name} declares: {channels.Spelling}.",
                        "    ",
                        decl.Visibility.CSharpAccessibility(),
                        $"{ExpressionEmitter.FunctionsClassSpelling(module.Name)}.{FunctionEmitter.RejectionUnionName(decl)}"));
                    sb.AppendLine();
                }
                sb.Append(FunctionEmitter.Emit(decl, rejectingFunctions, inferredEmits, emitContext, module.Name, sourceFile,
                    calleeCapabilities, docCrefs));
                sb.AppendLine();
            }
            sb.AppendLine("}");
            yield return ($"{className}.g.cs", Wrap(sb.ToString()));

            // Emit input binding facade if any functions have typed-alias parameters.
            // Pass the inferred-emits map so facades over emitting functions carry the
            // DomainOutcome<T> success shape those functions actually return (#501).
            var facadeBody = FacadeEmitter.Emit(
                functions, types, className, emitContext, inferredEmits, emittedNamespace: ns);
            if (facadeBody is not null)
                yield return ($"{EmittedTypeNames.FacadeClass(className)}.g.cs", Wrap(facadeBody));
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
        var hasParseable = types.Count > 0 || unions.Count > 0 || enums.Count > 0 || shapes.Count > 0 || entities.Count > 0
            || WireFormWriter.HasFieldConverters(errorFields, parserRegistry, timeOnly: true);
        if (hasParseable)
        {
            var usesDateOrTime =
                types.Any(t => TypeRefUsesDateOrTime(t.BaseType))
                || shapes.SelectMany(s => s.Fields).Any(f => TypeRefUsesDateOrTime(f.Type))
                || entities.SelectMany(e => e.Fields).Any(f => TypeRefUsesDateOrTime(f.Type))
                || unions.SelectMany(u => u.Variants).SelectMany(v => v.Fields).Any(f => TypeRefUsesDateOrTime(f.Type))
                // A union's type case is parsed as its type is (#1241, D8).
                || unions.SelectMany(u => u.TypeCases).Any(TypeRefUsesDateOrTime)
                // An error's case and a transition's command read their fields (#1374).
                || errorFields.Any(f => TypeRefUsesDateOrTime(f.Type))
                || shapes.Select(s => s.Transitions).Concat(entities.Select(e => e.Transitions)).Concat(unions.Select(u => u.Transitions))
                    .SelectMany(block => block?.Entries ?? []).SelectMany(entry => entry.Params).Any(p => TypeRefUsesDateOrTime(p.Type));
            yield return ($"{EmittedTypeNames.ParseSupportClass}.g.cs", Wrap(ParserEmitter.EmitSupportClass(usesDateOrTime)));
        }
    }

    private static bool TypeRefUsesDateOrTime(TypeRef type) =>
        type.Name is "Date" or "Time"
        || type.TypeArgs.Any(TypeRefUsesDateOrTime);

    /// <summary>
    /// The member names the classes emitted for <paramref name="module"/>
    /// declare or inherit. Inside such a class a type of the same bare name
    /// means the member, so a type of the module with one of these names is
    /// spelled from <c>global::</c> wherever it is named.
    /// </summary>
    private static HashSet<string> EmittedMemberNames(ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules)
    {
        var governors = TransitionOwnership.Governors(allModules ?? [module]);
        var injected = ExternContracts.InjectedErrors(allModules ?? [module]);
        var names = new HashSet<string>(CommonEmitter.ObjectMemberNames, StringComparer.Ordinal);
        names.UnionWith(TransitionEmitter.EmittedMemberNames(module));
        foreach (var declaration in module.Declarations)
            names.UnionWith(declaration switch
            {
                FunctionDecl function => FunctionEmitter.EmittedMemberNames(function),
                TypeAliasDecl alias => TypeEmitter.EmittedMemberNames(alias),
                ShapeDecl shape => ShapeEmitter.EmittedMemberNames(shape),
                EntityDecl entity => EntityEmitter.EmittedMemberNames(entity),
                UnionDecl union => UnionEmitter.EmittedMemberNames(
                    union, TransitionOwnership.IsStatusColumn(union, governors.ContainsKey(module.Name + "." + union.Name))),
                ErrorDecl error => UnionEmitter.EmittedMemberNames(BuildEffectiveErrorDecl(injected, module.Name, error)),
                EnumDecl => EnumEmitter.EmittedMemberNames,
                _ => [],
            });
        return names;
    }

    private static ErrorDecl BuildEffectiveErrorDecl(
        HashSet<(string Module, string Name)> injected,
        string declaringModule,
        ErrorDecl decl)
    {
        if (!ExternContracts.HasUnexpectedVariant(declaringModule, decl.Name, injected))
            return decl;

        return decl with
        {
            Variants = ExternContracts.GetEffectiveErrorVariants(declaringModule, decl.Name, decl.Variants, injected),
        };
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
    internal static (
        IReadOnlyDictionary<string, string>? FunctionToClass,
        IReadOnlyDictionary<(string Alias, string Function), string>? AliasQualifiedToClass)
        BuildCrossModuleFunctionContext(
            ModuleDecl module,
            IReadOnlyList<ModuleDecl>? allModules,
            IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
            TrulicProjectConfig? config)
    {
        var localFunctions = new HashSet<string>(
            module.Declarations.OfType<FunctionDecl>().Select(f => f.Name),
            StringComparer.Ordinal);

        var importedFunctionClasses = new Dictionary<string, string>(StringComparer.Ordinal);
        var aliasQualifiedFunctionClasses = new Dictionary<(string, string), string>();

        // The module's own full path qualifies its own functions, as it does
        // in `ModuleAnalysis.CallParameterSlots`. Written as is, the path names
        // a namespace and the call is CS0234.
        var ownClass = $"global::{EmitNamespaceResolver.Resolve(module, config)}.{EmittedTypeNames.FunctionsClass(module.Name)}";
        foreach (var name in localFunctions)
            aliasQualifiedFunctionClasses[(module.Name, name)] = ownClass;

        if (allModules is null || module.Imports.Count == 0)
            return (null, aliasQualifiedFunctionClasses.Count > 0 ? aliasQualifiedFunctionClasses : null);

        var moduleByName = moduleLookup ?? BuildModuleLookup(allModules);

        foreach (var import in module.Imports)
        {
            if (!moduleByName.TryGetValue(import.ModulePath, out var source))
                continue;

            // Qualified with the imported module's resolved emit namespace so
            // the reference is unambiguous even when two imported modules
            // share a last path segment (and therefore emit a
            // `<ShortName>Functions` class of the same simple name) — and
            // still correct when a namespace prefix moves the module (#306).
            var functionsClass = $"global::{EmitNamespaceResolver.Resolve(source, config)}.{EmittedTypeNames.FunctionsClass(import.ModulePath)}";
            // The same spellings the symbol table binds, from the same owner.
            // A qualifier the analyzer resolves and the emitter does not is a
            // program analysis accepts and no C# compiler does:
            // `Lib.Risky(n)` under `import Rq.Lib as Vendor` would reach
            // emit as written and name a namespace, not the functions class.
            var qualifiers = Analysis.ImportBindings.QualifiersOf(import);

            foreach (var fn in source.Declarations.OfType<FunctionDecl>())
            {
                // An import brings in the functions its list names, less
                // another module's private ones (#1247).
                if (!Analysis.ImportBindings.Brings(import, fn))
                    continue;

                // A qualified form names the module explicitly, so it is
                // registered even when a local function shadows the name.
                foreach (var qualifier in qualifiers)
                    aliasQualifiedFunctionClasses[(qualifier, fn.Name)] = functionsClass;

                if (!localFunctions.Contains(fn.Name))
                    importedFunctionClasses[fn.Name] = functionsClass;
            }
        }

        return (
            importedFunctionClasses.Count > 0 ? importedFunctionClasses : null,
            aliasQualifiedFunctionClasses.Count > 0 ? aliasQualifiedFunctionClasses : null);
    }
}
