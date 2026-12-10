using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Lowering;

namespace Trulic.Compiler.CodeGen;

public static class CSharpEmitter
{
    public static IReadOnlyDictionary<string, ModuleDecl> BuildModuleLookup(IReadOnlyList<ModuleDecl> modules)
        => ModuleVisibility.BuildModuleLookup(modules);

    public static HashSet<string> BuildEventUnionNames(IReadOnlyList<ModuleDecl> modules)
        => IntentInferrer.InferEventUnionNames(modules);

    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        HashSet<string>? eventUnionNames = null,
        TrulicProjectConfig? config = null,
        string? sourceFile = null,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits = null) =>
        EmitCore(
            allModules is null ? Analysis.TransitionDecoration.Expand([module])[0] : module,
            allModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits);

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
        /// <summary>The module lowered to the core IR, from the written module.</summary>
        internal required CoreIr.CoreModule Core { get; init; }
        internal required CoreLocalNames LocalNames { get; init; }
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
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        bool skipDocCrefs = false)
    {
        if (!skipDocCrefs && PreparedCache.TryGetValue(module, out var cachedEntries))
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
        var docCrefs = skipDocCrefs ? EmptyDocCrefs : XmlDocMarkdown.CrefsOf(module, allModules, config);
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
        var core = CoreIr.CoreLowerer.Lower(Hir.HirBinder.Bind(source, allModules ?? [source]));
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
            module, lookupForNamespaces ?? Analysis.ModuleVisibility.BuildModuleLookup([module]));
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
            Core = core,
            LocalNames = CoreLocalNames.Of(core),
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
        if (!skipDocCrefs)
        {
            var scopeSnapshot = allModules is null ? [source] : allModules.ToArray();
            var entries = PreparedCache.GetValue(source, static _ => []);
            lock (entries)
            {
                entries.Insert(0, new PreparedCacheEntry(scopeSnapshot, config, sourceFile, eventUnionNames, prepared));
                if (entries.Count > PreparedCachePerModule)
                    entries.RemoveRange(PreparedCachePerModule, entries.Count - PreparedCachePerModule);
            }
        }
        return prepared;
    }

    internal static IEnumerable<(string HintName, string SourceText)> EmitPrepared(
        PreparedModule prepared,
        BranchTableSession? branches = null,
        bool isProductionEmit = false,
        bool keepAllCheckParameters = false) =>
        EmitPreparedCore(prepared, branches, isProductionEmit, keepAllCheckParameters);

    private static readonly IReadOnlyDictionary<string, string> EmptyDocCrefs =
        new Dictionary<string, string>(0, StringComparer.Ordinal);

    internal static (string Namespace, string ClassName, string MethodSource)? EmitSingleFunction(
        ModuleDecl module,
        string functionName,
        IReadOnlyList<ModuleDecl> allModules,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        HashSet<string>? eventUnionNames,
        TrulicProjectConfig? config,
        string? sourceFile,
        IReadOnlyDictionary<(string Module, string Function), bool> calleeEmits,
        IReadOnlyDictionary<string, string>? rejectingFunctions = null,
        EmitContext? sharedEmitContext = null,
        bool keepAllCheckParameters = false)
    {
        var prepared = Prepare(
            module, allModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits,
            skipDocCrefs: true);
        var rewritten = prepared.Module;
        var decl = rewritten.Declarations.OfType<FunctionDecl>()
            .FirstOrDefault(f => string.Equals(f.Name, functionName, StringComparison.Ordinal));
        if (decl is null) return null;

        var session = new CodeGenSession(isProductionEmit: true, keepAllCheckParameters: keepAllCheckParameters);
        var lookupForNamespaces = prepared.LookupForNamespaces;
        var boundTypeNamespaces = prepared.BoundTypeNamespaces;
        var emissionAnalysis = prepared.EmissionAnalysis;
        session.UseCore(prepared.Core, prepared.LocalNames);
        session.Expressions.SetValueHeadedQualifiedNames(prepared.ValueHeadedQualifiedNames);
        session.Expressions.SetBuiltInHeadedQualifiedNames(prepared.BuiltInHeadedQualifiedNames);
        session.Expressions.SetConstructFieldTypes(prepared.ConstructFieldTypes);
        session.Expressions.SetScalarLiteralSpellings(prepared.Spellings);
        session.Expressions.SetScalarLiteralOperandTypes(prepared.Operands);
        session.Expressions.SetTemporalMemberShapes(prepared.TimeComponents);
        session.Expressions.SetTemporalMemberRejections(prepared.TimeRejections);
        session.Expressions.SetBytesMemberShapes(prepared.BytesMembers);
        session.Expressions.SetIntrinsicOperations(prepared.SourceIntrinsicOperations);
        session.Expressions.SetNumericListElementTargets(prepared.SourceNumericListTargets);
        session.Expressions.SetExpressionTypes(
            prepared.SourceAnalysis, prepared.SourceExpressionTypes, prepared.EmissionExpressionTypes);
        session.Expressions.SetAliasCalls(prepared.SourceAliasCalls);
        session.Expressions.SetBoundTypeNamespaces(boundTypeNamespaces);
        session.Expressions.SetBuiltInNamesOwnedInCSharp(prepared.OwnedInCSharp);
        session.Common.SetBuiltInNamesOwnedInCSharp(prepared.OwnedInCSharp);
        session.Common.SetTypeAnalysis(
            emissionAnalysis, boundTypeNamespaces,
            memberNames: prepared.MemberNames);
        var visibleDeclaredTypes = ModuleVisibility.VisibleDeclarations(
                rewritten, allModules, lookupForNamespaces)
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
                group => session.Common.ResolveTypeName(group.Key),
                StringComparer.Ordinal);
        foreach (var aliasName in ModuleVisibility.VisibleDeclarations(
                     rewritten, allModules, lookupForNamespaces)
                 .Where(entry => entry.Decl is TypeAliasDecl)
                 .Select(entry => ((TypeAliasDecl)entry.Decl).Name)
                 .Distinct(StringComparer.Ordinal))
        {
            session.Common.AddAliasReachableDeclaredTypeNames(
                visibleDeclaredTypes, TypeRef.Simple(aliasName));
        }
        session.Expressions.SetDeclaredTypeNames(visibleDeclaredTypes);
        var variantScopeModules = new List<ModuleDecl> { rewritten };
        if (lookupForNamespaces is not null)
            foreach (var import in rewritten.Imports)
                if (lookupForNamespaces.TryGetValue(import.ModulePath, out var imported)
                    && !ReferenceEquals(imported, rewritten))
                    variantScopeModules.Add(imported);
        var variantIndex = session.Expressions.SetVariantScope(
            Analysis.VariantDomains.BuildIndex(rewritten, allModules, lookupForNamespaces),
            Analysis.VariantDomains.BuildIndex(allModules, owner: null),
            variantScopeModules);
        session.Expressions.SetVariantOwnerCSharpNames(
            session.Expressions.BuildVariantOwnerCSharpNames(variantIndex));
        session.Expressions.SetImportedTypesByQualifier(
            ImportQualifiers.BuildImportedTypesByQualifier(rewritten, lookupForNamespaces),
            ExpressionEmitSession.BuildHiddenTypesByQualifier(rewritten, lookupForNamespaces));
        session.Expressions.SetCalleeScope(
            ModuleVisibility.VisibleDeclarations(rewritten, allModules, lookupForNamespaces),
            rewritten, allModules, lookupForNamespaces);

        var ns = EmitNamespaceResolver.Resolve(rewritten, config);
        var emitContext = sharedEmitContext ?? EmitContext.Build(allModules);
        var tagTypeNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var moduleLookupForTags = lookupForNamespaces ?? BuildModuleLookup([rewritten]);
        foreach (var tagName in emitContext.TagDecls.Keys)
        {
            var declaring = VariantDomains.TypeDeclaringModule(rewritten, tagName, moduleLookupForTags);
            if (declaring is null) continue;
            var emittedTag = EmittedTypeNames.ForTag(tagName);
            var declaringNamespace = EmitNamespaceResolver.Resolve(declaring, config);
            tagTypeNames[tagName] = string.Equals(declaring.Name, rewritten.Name, StringComparison.Ordinal)
                ? emittedTag
                : $"global::{declaringNamespace}.{emittedTag}";
        }
        session.Common.SetTagTypeNames(tagTypeNames);

        var calleeCapabilities =
            ModuleVisibility.VisibleCalleeCapabilities(rewritten, allModules, lookupForNamespaces);
        IReadOnlyDictionary<string, string> effectiveRejecting;
        if (rejectingFunctions is not null)
        {
            effectiveRejecting = rejectingFunctions;
        }
        else
        {
            var map = new Dictionary<string, string>();
            foreach (var f in allModules.SelectMany(m => m.Declarations.OfType<FunctionDecl>()))
            {
                var effectiveRejects = ExternContracts.GetEffectiveRejects(f);
                if (effectiveRejects is not null && !map.ContainsKey(f.Name))
                    map[f.Name] = effectiveRejects.Name;
            }
            effectiveRejecting = map;
        }

        var className = EmittedTypeNames.FunctionsClass(rewritten.Name);
        var methodSource = FunctionEmitter.Emit(
            decl, effectiveRejecting, EmptyDocCrefs, emitContext, rewritten.Name, sourceFile,
            calleeCapabilities, EmptyDocCrefs, session);
        return (ns, className, methodSource);
    }

    private static IEnumerable<(string HintName, string SourceText)> EmitCore(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        HashSet<string>? eventUnionNames,
        TrulicProjectConfig? config,
        string? sourceFile,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits) =>
        EmitPreparedCore(Prepare(module, allModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits),
            branches: null, isProductionEmit: false, keepAllCheckParameters: false);

    private static IEnumerable<(string HintName, string SourceText)> EmitPreparedCore(
        PreparedModule prepared,
        BranchTableSession? branches,
        bool isProductionEmit,
        bool keepAllCheckParameters)
    {
        var session = new CodeGenSession(branches, isProductionEmit, keepAllCheckParameters);
        var module = prepared.Module;
        var allModules = prepared.AllModules;
        var lookupForNamespaces = prepared.LookupForNamespaces;
        var eventUnionNames = prepared.EventUnionNames;
        var config = prepared.Config;
        var sourceFile = prepared.SourceFile;
        var boundTypeNamespaces = prepared.BoundTypeNamespaces;
        var docCrefs = prepared.DocCrefs;
        var emissionAnalysis = prepared.EmissionAnalysis;
        session.UseCore(prepared.Core, prepared.LocalNames);
        session.Expressions.SetValueHeadedQualifiedNames(prepared.ValueHeadedQualifiedNames);
        session.Expressions.SetBuiltInHeadedQualifiedNames(prepared.BuiltInHeadedQualifiedNames);
        session.Expressions.SetConstructFieldTypes(prepared.ConstructFieldTypes);
        session.Expressions.SetScalarLiteralSpellings(prepared.Spellings);
        session.Expressions.SetScalarLiteralOperandTypes(prepared.Operands);
        session.Expressions.SetTemporalMemberShapes(prepared.TimeComponents);
        session.Expressions.SetTemporalMemberRejections(prepared.TimeRejections);
        session.Expressions.SetBytesMemberShapes(prepared.BytesMembers);
        session.Expressions.SetIntrinsicOperations(prepared.SourceIntrinsicOperations);
        session.Expressions.SetNumericListElementTargets(prepared.SourceNumericListTargets);
        session.Expressions.SetExpressionTypes(
            prepared.SourceAnalysis, prepared.SourceExpressionTypes, prepared.EmissionExpressionTypes);
        session.Expressions.SetAliasCalls(prepared.SourceAliasCalls);
        session.Expressions.SetBoundTypeNamespaces(boundTypeNamespaces);
        session.Expressions.SetBuiltInNamesOwnedInCSharp(prepared.OwnedInCSharp);
        session.Common.SetBuiltInNamesOwnedInCSharp(prepared.OwnedInCSharp);
        session.Common.SetTypeAnalysis(
            emissionAnalysis, boundTypeNamespaces,
            memberNames: prepared.MemberNames);
        var visibleDeclaredTypes = ModuleVisibility.VisibleDeclarations(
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
                group => session.Common.ResolveTypeName(group.Key),
                StringComparer.Ordinal);
        foreach (var aliasName in ModuleVisibility.VisibleDeclarations(
                     module, allModules, lookupForNamespaces)
                 .Where(entry => entry.Decl is TypeAliasDecl)
                 .Select(entry => ((TypeAliasDecl)entry.Decl).Name)
                 .Distinct(StringComparer.Ordinal))
        {
            session.Common.AddAliasReachableDeclaredTypeNames(
                visibleDeclaredTypes, TypeRef.Simple(aliasName));
        }
        session.Expressions.SetDeclaredTypeNames(visibleDeclaredTypes);
        var variantScopeModules = new List<ModuleDecl> { module };
        if (lookupForNamespaces is not null)
            foreach (var import in module.Imports)
                if (lookupForNamespaces.TryGetValue(import.ModulePath, out var imported)
                    && !ReferenceEquals(imported, module))
                    variantScopeModules.Add(imported);
        var variantModules = allModules ?? (IReadOnlyList<ModuleDecl>)[module];
        var variantIndex = session.Expressions.SetVariantScope(
            Analysis.VariantDomains.BuildIndex(module, variantModules, lookupForNamespaces),
            Analysis.VariantDomains.BuildIndex(variantModules, owner: null),
            variantScopeModules);
        session.Expressions.SetVariantOwnerCSharpNames(
            session.Expressions.BuildVariantOwnerCSharpNames(variantIndex));
        session.Expressions.SetImportedTypesByQualifier(
            ImportQualifiers.BuildImportedTypesByQualifier(module, lookupForNamespaces),
            ExpressionEmitSession.BuildHiddenTypesByQualifier(module, lookupForNamespaces));
        session.Expressions.SetCalleeScope(
            ModuleVisibility.VisibleDeclarations(module, allModules, lookupForNamespaces),
            module, allModules, lookupForNamespaces);

        var ns = EmitNamespaceResolver.Resolve(module, config);

        string Wrap(string body) =>
            CommonEmitter.WrapInNamespace(ns, body);

        // Collect all declarations by type
        var types = module.Declarations.OfType<TypeAliasDecl>().ToList();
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
        session.Common.SetTagTypeNames(tagTypeNames);
        var unions = module.Declarations.OfType<UnionDecl>().ToList();
        var enums = module.Declarations.OfType<EnumDecl>().ToList();
        var parserModules = allModules ?? (IReadOnlyList<ModuleDecl>)[module];
        var parserRegistry = ParserEmitter.Registry.Build(module, parserModules, config, session);
        var errors = module.Declarations.OfType<ErrorDecl>().ToList();
        var shapes = module.Declarations.OfType<ShapeDecl>().ToList();
        var entities = module.Declarations.OfType<EntityDecl>().ToList();
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var tags = module.Declarations.OfType<TagDecl>().ToList();

        var aliasChainLookup = lookupForNamespaces
            ?? BuildModuleLookup([module]);
        var rejectionScope = RejectionScope.For(module, traitSource);
        foreach (var decl in types)
        {
            var chainTypes = VariantDomains.AliasBaseChain(decl.Name, module, aliasChainLookup)
                .Skip(1)
                .Select(hop => session.Common.ResolveType(hop.Base, context: null, head =>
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
                boxValue: session.Expressions.TypeAnalysis is { } layout
                    && SurfaceRulesAnalyzer.HoldsItselfInline(decl, layout),
                session);
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        foreach (var decl in module.Declarations.OfType<TraitDecl>())
        {
            var body = TraitEmitter.Emit(decl, docCrefs, session);
            yield return ($"{EmittedTypeNames.ForTrait(decl.Name)}.g.cs", Wrap(body));
        }

        var eventNames = eventUnionNames
            ?? IntentInferrer.InferEventUnionNames(allModules ?? (IReadOnlyList<ModuleDecl>)[module]);

        var calleeCapabilities =
            ModuleVisibility.VisibleCalleeCapabilities(module, allModules, lookupForNamespaces);

        void WriteTransitionsClass(IndentedCodeWriter writer, Visibility visibility, string typeName, string transitionsBody)
        {
            writer.WriteLine();
            writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
            writer.WriteLine($"{visibility.CSharpAccessibility()} static class {EmittedTypeNames.ForTransitions(typeName)}");
            writer.WriteLine("{");
            writer.WriteRendered(transitionsBody);
            writer.WriteLine("}");
        }

        var governors = TransitionOwnership.Governors(allModules ?? (IReadOnlyList<ModuleDecl>)[module]);
        foreach (var decl in unions)
        {
            var qualified = module.Name + "." + decl.Name;
            var statusColumn = TransitionOwnership.IsStatusColumn(decl, governors.ContainsKey(qualified));
            var commands = session.Transitions.EmitCommands(decl.TypeParams, decl.Transitions, emitContext, decl.Name, parserRegistry);
            var writer = new IndentedCodeWriter();
            writer.WriteRendered(UnionEmitter.EmitUnion(
                decl, isDomainEvent: eventNames.Contains(qualified), parserRegistry, docCrefs,
                isTrait: type => (allModules ?? (IReadOnlyList<ModuleDecl>)[module])
                    .Any(visible => visible.Declarations.OfType<TraitDecl>()
                        .Any(trait => string.Equals(trait.Name, type.Name.Split('.')[^1], StringComparison.Ordinal))),
                statusColumn: statusColumn,
                nestedMembers: commands.Members,
                session: session));
            writer.WriteRendered(commands.Classes);
            if (decl.Transitions is not null)
                WriteTransitionsClass(writer, decl.Visibility, decl.Name, session.Transitions.Emit(decl, emitContext, calleeCapabilities));
            yield return ($"{decl.Name}.g.cs", Wrap(writer.ToString()));
        }

        // Emit enums (#353): a C# enum plus its Boundary companion.
        foreach (var decl in enums)
            yield return ($"{decl.Name}.g.cs", Wrap(EnumEmitter.Emit(decl, parserRegistry, docCrefs, session)));

        var injected = ExternContracts.InjectedErrors(allModules ?? (IReadOnlyList<ModuleDecl>)[module]);
        var errorFields = new List<FieldDecl>();
        foreach (var decl in errors)
        {
            var effective = BuildEffectiveErrorDecl(injected, module.Name, decl);
            errorFields.AddRange(effective.Variants.SelectMany(variant => variant.Fields));
            var body = UnionEmitter.EmitError(effective, docCrefs, parserRegistry, session);
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        var tagLookup = (allModules ?? (IReadOnlyList<ModuleDecl>)[module])
            .SelectMany(m => m.Declarations.OfType<TagDecl>())
            .GroupBy(t => t.Name)
            .ToDictionary(g => g.Key, g => g.First());
        string EmitRecordWithTransitions(
            string name, Visibility visibility, IReadOnlyList<string> typeParams, IReadOnlyList<FieldDecl> fields,
            TransitionsBlock? transitions, IReadOnlyDictionary<string, string> genericParameterNames,
            Func<string, string> emitBody, Func<UnionDecl?, string> emitTransitions)
        {
            var commands = session.Transitions.EmitCommands(typeParams, transitions, emitContext, name, parserRegistry);
            var writer = new IndentedCodeWriter();
            writer.WriteRendered(emitBody(commands.Members));
            writer.WriteRendered(commands.Classes);
            if (transitions is not null)
                WriteTransitionsClass(writer, visibility, name,
                    emitTransitions(TransitionSurface.GovernedUnion(fields, transitions, module, moduleLookupForTags)));
            return writer.ToString();
        }

        foreach (var decl in shapes)
        {
            var gp = GenericParameterEmission.For(decl, parserRegistry is not null);
            var body = EmitRecordWithTransitions(decl.Name, decl.Visibility, decl.TypeParams, decl.Fields, decl.Transitions, gp,
                nested => ShapeEmitter.Emit(decl, traits, tagLookup, parserRegistry, docCrefs, emitContext, gp, nested,
                    rejection => AliasRejectionKinds.CheckIdentity(rejection, module.Name, decl.Name, rejectionScope), session),
                governed => session.Transitions.Emit(decl, emitContext, calleeCapabilities, gp, governed));
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        foreach (var decl in entities)
        {
            var gp = GenericParameterEmission.For(decl, parserRegistry is not null);
            var identityFields = EntityIdentityAnalyzer.IdentityFieldsOf(decl);
            var body = EmitRecordWithTransitions(decl.Name, decl.Visibility, decl.TypeParams, decl.Fields, decl.Transitions, gp,
                nested => EntityEmitter.Emit(decl, identityFields, traits, tagLookup, parserRegistry, docCrefs, emitContext, gp, nested,
                    rejection => AliasRejectionKinds.CheckIdentity(rejection, module.Name, decl.Name, rejectionScope), session),
                governed => session.Transitions.Emit(decl, emitContext, calleeCapabilities, gp, governed));
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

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

            var writer = new IndentedCodeWriter();
            var className = EmittedTypeNames.FunctionsClass(module.Name);
            var classModifiers = module.IsExtern ? "static partial" : "static";
            writer.WriteRendered(CommonEmitter.EmitRationaleXmlDoc(module.Rationale, docCrefs));
            writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
            using (writer.Block($"public {classModifiers} class {className}"))
            {
                foreach (var decl in functions)
                {
                    if (FunctionEmitter.ChannelsOf(session, decl) is { Groups.Count: > 1 } channels)
                    {
                        RejectionUnionEmitter.Write(
                            writer,
                            FunctionEmitter.RejectionUnionName(decl),
                            channels.Groups
                                .Select(group => new RejectionUnionEmitter.Group(
                                    group.Name, session.Expressions.GroupTypeName(group, emitContext, qualified: true)))
                                .ToList(),
                            $"The rejections {decl.Name} declares: {channels.Spelling}.",
                            decl.Visibility.CSharpAccessibility(),
                            $"{session.Expressions.FunctionsClassSpelling(module.Name)}.{FunctionEmitter.RejectionUnionName(decl)}");
                        writer.WriteLine();
                    }
                    // A function renders at the class's member level.
                    writer.WriteRendered(FunctionEmitter.Emit(decl, rejectingFunctions, inferredEmits, emitContext, module.Name, sourceFile,
                        calleeCapabilities, docCrefs, session));
                    writer.WriteLine();
                }
            }
            yield return ($"{className}.g.cs", Wrap(writer.ToString()));

            var facadeBody = FacadeEmitter.Emit(
                functions, types, className, emitContext, inferredEmits, emittedNamespace: ns, session);
            if (facadeBody is not null)
                yield return ($"{EmittedTypeNames.FacadeClass(className)}.g.cs", Wrap(facadeBody));
        }

        // Emit tags as attribute classes
        foreach (var decl in tags)
        {
            var body = TagEmitter.Emit(decl, session);
            yield return ($"{EmittedTypeNames.ForTag(decl.Name)}.g.cs", Wrap(body));
        }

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

    private static HashSet<string> EmittedMemberNames(ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules)
    {
        var governors = TransitionOwnership.Governors(allModules ?? [module]);
        var injected = ExternContracts.InjectedErrors(allModules ?? [module]);
        var names = new HashSet<string>(ReservedMemberNames.ObjectMemberNames, StringComparer.Ordinal);
        names.UnionWith(TransitionEmitSession.EmittedMemberNames(module));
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

            var functionsClass = $"global::{EmitNamespaceResolver.Resolve(source, config)}.{EmittedTypeNames.FunctionsClass(import.ModulePath)}";
            var qualifiers = Analysis.ImportBindings.QualifiersOf(import);

            foreach (var fn in source.Declarations.OfType<FunctionDecl>())
            {
                if (!Analysis.ImportBindings.Brings(import, fn))
                    continue;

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
