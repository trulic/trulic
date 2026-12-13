using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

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
        /// <summary>The intrinsic operations of the module, which the manifest emitter reads its verify rows with.</summary>
        internal required IReadOnlyDictionary<IntrinsicOperations.Site, IntrinsicOperations.Found> SourceIntrinsicOperations { get; init; }
        /// <summary>The typed IR of the module.</summary>
        internal required Hir.BoundModule Hir { get; init; }
        /// <summary>The module lowered to the core IR, which every value the emitters write comes from.</summary>
        internal required CoreIr.CoreModule Core { get; init; }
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
        var sourceAnalysis = Analysis.ModuleAnalysis.Build(source, allModules ?? [source]);
        var sourceIntrinsicOperations = Analysis.IntrinsicOperations.Collect(source, sourceAnalysis);
        var hir = Hir.HirBinder.Bind(source, allModules ?? [source]);
        var core = CoreIr.CoreLowerer.Lower(hir);
        var ownedInCSharp = Analysis.VariantDomains.BuiltInNamesOwnedInCSharp(
            module, lookupForNamespaces ?? Analysis.ModuleVisibility.BuildModuleLookup([module]));
        var memberNames = EmittedMemberNames(hir, module, allModules);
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
            Hir = hir,
            Core = core,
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
        // The function emitter still reads the written function (#1651).
        if (prepared.Hir.Declaration<Hir.BoundFunctionDecl>(functionName)?.Written is not { } decl) return null;

        var session = new CodeGenSession(isProductionEmit: true, keepAllCheckParameters: keepAllCheckParameters);
        var lookupForNamespaces = prepared.LookupForNamespaces;
        var boundTypeNamespaces = prepared.BoundTypeNamespaces;
        session.UseCore(prepared.Core);
        session.Expressions.SetTypes(prepared.SourceAnalysis);
        session.Expressions.SetBoundTypeNamespaces(boundTypeNamespaces);
        session.Expressions.SetBuiltInNamesOwnedInCSharp(prepared.OwnedInCSharp);
        session.Common.SetBuiltInNamesOwnedInCSharp(prepared.OwnedInCSharp);
        session.Common.SetTypeAnalysis(
            prepared.SourceAnalysis, boundTypeNamespaces,
            memberNames: prepared.MemberNames);
        session.Expressions.SetVariantOwnerCSharpNames(
            session.Expressions.BuildVariantOwnerCSharpNames(Analysis.VariantDomains.BuildIndex(module, allModules, lookupForNamespaces)));
        session.Expressions.SetCalleeScope(
            ModuleVisibility.VisibleDeclarations(module, allModules, lookupForNamespaces),
            module, allModules, lookupForNamespaces);

        var ns = EmitNamespaceResolver.Resolve(module, config);
        var emitContext = sharedEmitContext ?? EmitContext.Build(allModules);
        var tagTypeNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var moduleLookupForTags = lookupForNamespaces ?? BuildModuleLookup([module]);
        foreach (var tagName in emitContext.TagDecls.Keys)
        {
            var declaring = VariantDomains.TypeDeclaringModule(module, tagName, moduleLookupForTags);
            if (declaring is null) continue;
            var emittedTag = EmittedTypeNames.ForTag(tagName);
            var declaringNamespace = EmitNamespaceResolver.Resolve(declaring, config);
            tagTypeNames[tagName] = string.Equals(declaring.Name, module.Name, StringComparison.Ordinal)
                ? emittedTag
                : $"global::{declaringNamespace}.{emittedTag}";
        }
        session.Common.SetTagTypeNames(tagTypeNames);

        var calleeCapabilities =
            ModuleVisibility.VisibleCalleeCapabilities(module, allModules, lookupForNamespaces);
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

        var className = EmittedTypeNames.FunctionsClass(module.Name);
        var methodSource = FunctionEmitter.Emit(
            decl, effectiveRejecting, EmptyDocCrefs, emitContext, module.Name, sourceFile,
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
        session.UseCore(prepared.Core);
        session.Expressions.SetTypes(prepared.SourceAnalysis);
        session.Expressions.SetBoundTypeNamespaces(boundTypeNamespaces);
        session.Expressions.SetBuiltInNamesOwnedInCSharp(prepared.OwnedInCSharp);
        session.Common.SetBuiltInNamesOwnedInCSharp(prepared.OwnedInCSharp);
        session.Common.SetTypeAnalysis(
            prepared.SourceAnalysis, boundTypeNamespaces,
            memberNames: prepared.MemberNames);
        var variantModules = allModules ?? (IReadOnlyList<ModuleDecl>)[module];
        session.Expressions.SetVariantOwnerCSharpNames(
            session.Expressions.BuildVariantOwnerCSharpNames(Analysis.VariantDomains.BuildIndex(module, variantModules, lookupForNamespaces)));
        session.Expressions.SetCalleeScope(
            ModuleVisibility.VisibleDeclarations(module, allModules, lookupForNamespaces),
            module, allModules, lookupForNamespaces);

        var ns = EmitNamespaceResolver.Resolve(module, config);

        string Wrap(string body) =>
            CommonEmitter.WrapInNamespace(ns, body);

        // Collect all declarations by kind, in the order the module declares them. A trait, a tag and a function of
        // another module are still read from its written declaration (#1651).
        var hir = prepared.Hir;
        var types = hir.DeclarationsOf<Hir.BoundTypeAliasDecl>().ToList();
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
        var unions = hir.DeclarationsOf<Hir.BoundUnionDecl>().ToList();
        var enums = hir.DeclarationsOf<Hir.BoundEnumDecl>().ToList();
        var parserModules = allModules ?? (IReadOnlyList<ModuleDecl>)[module];
        var parserRegistry = ParserEmitter.Registry.Build(module, parserModules, config, session);
        var errors = hir.DeclarationsOf<Hir.BoundErrorDecl>().ToList();
        var shapes = hir.DeclarationsOf<Hir.BoundShapeDecl>().ToList();
        var entities = hir.DeclarationsOf<Hir.BoundEntityDecl>().ToList();
        var functions = hir.DeclarationsOf<Hir.BoundFunctionDecl>().ToList();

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
                check => check.IdentityIn(module.Name, decl.Name, rejectionScope),
                boxValue: session.Expressions.TypeAnalysis is { } layout
                    && SurfaceRulesAnalyzer.HoldsItselfInline(decl.Written, layout),
                session);
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        foreach (var decl in hir.DeclarationsOf<Hir.BoundTraitDecl>())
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
            var statusColumn = TransitionOwnership.IsStatusColumn(decl.Written, governors.ContainsKey(qualified));
            // The transition emitter still reads the written block (#1651).
            var commands = session.Transitions.EmitCommands(decl.TypeParameters, decl.Transitions?.Written, emitContext, decl.Name, parserRegistry);
            var writer = new IndentedCodeWriter();
            writer.WriteRendered(UnionEmitter.EmitUnion(
                decl, isDomainEvent: eventNames.Contains(qualified), parserRegistry, docCrefs,
                isTrait: type => (allModules ?? (IReadOnlyList<ModuleDecl>)[module])
                    .Any(visible => visible.Declarations.OfType<TraitDecl>()
                        .Any(trait => string.Equals(trait.Name, type.Head.Split('.')[^1], StringComparison.Ordinal))),
                statusColumn: statusColumn,
                nestedMembers: commands.Members,
                session: session));
            writer.WriteRendered(commands.Classes);
            if (decl.Transitions is not null)
                WriteTransitionsClass(writer, decl.Visibility, decl.Name, session.Transitions.Emit(decl.Written, emitContext, calleeCapabilities));
            yield return ($"{decl.Name}.g.cs", Wrap(writer.ToString()));
        }

        // Emit enums (#353): a C# enum plus its Boundary companion.
        foreach (var decl in enums)
            yield return ($"{decl.Name}.g.cs", Wrap(EnumEmitter.Emit(decl, parserRegistry, docCrefs, session)));

        var errorFields = new List<Hir.BoundField>();
        foreach (var decl in errors)
        {
            var effective = hir.EffectiveVariantsOf(decl);
            errorFields.AddRange(effective.SelectMany(variant => variant.Fields));
            var body = UnionEmitter.EmitError(decl, effective, docCrefs, parserRegistry, session);
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        var tagLookup = (allModules ?? (IReadOnlyList<ModuleDecl>)[module])
            .SelectMany(m => m.Declarations.OfType<TagDecl>())
            .GroupBy(t => t.Name)
            .ToDictionary(g => g.Key, g => g.First());
        // The transition emitter and the governed union still read the written block and fields (#1651).
        string EmitRecordWithTransitions(
            Hir.BoundRecordDecl decl, Func<string, string> emitBody, Func<UnionDecl?, string> emitTransitions)
        {
            var transitions = decl.Transitions?.Written;
            var commands = session.Transitions.EmitCommands(decl.TypeParameters, transitions, emitContext, decl.Name, parserRegistry);
            var writer = new IndentedCodeWriter();
            writer.WriteRendered(emitBody(commands.Members));
            writer.WriteRendered(commands.Classes);
            if (transitions is not null)
                WriteTransitionsClass(writer, decl.Visibility, decl.Name,
                    emitTransitions(TransitionSurface.GovernedUnion(
                        [.. decl.Fields.Select(field => field.Written)], transitions, module, moduleLookupForTags)));
            return writer.ToString();
        }

        foreach (var decl in shapes)
        {
            var gp = GenericParameterEmission.For(decl, parserRegistry is not null);
            var body = EmitRecordWithTransitions(decl,
                nested => ShapeEmitter.Emit(decl, traits, tagLookup, parserRegistry, docCrefs, emitContext, gp, nested,
                    check => check.IdentityIn(module.Name, decl.Name, rejectionScope), session),
                governed => session.Transitions.Emit(decl.Written, emitContext, calleeCapabilities, gp, governed));
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        foreach (var decl in entities)
        {
            var gp = GenericParameterEmission.For(decl, parserRegistry is not null);
            var body = EmitRecordWithTransitions(decl,
                nested => EntityEmitter.Emit(decl, traits, tagLookup, parserRegistry, docCrefs, emitContext, gp, nested,
                    check => check.IdentityIn(module.Name, decl.Name, rejectionScope), session),
                governed => session.Transitions.Emit(decl.Written, emitContext, calleeCapabilities, gp, governed));
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        var allFunctions = allModules is not null
            ? allModules.SelectMany(m => m.Declarations.OfType<FunctionDecl>())
            : functions.Select(function => function.Written);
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
                // The function emitter still reads the written function (#1651).
                foreach (var decl in functions.Select(function => function.Written))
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
        foreach (var decl in hir.DeclarationsOf<Hir.BoundTagDecl>())
        {
            var body = TagEmitter.Emit(decl, session);
            yield return ($"{EmittedTypeNames.ForTag(decl.Name)}.g.cs", Wrap(body));
        }

        var hasParseable = types.Count > 0 || unions.Count > 0 || enums.Count > 0 || shapes.Count > 0 || entities.Count > 0
            || WireFormWriter.HasFieldConverters(errorFields.Select(field => field.Written), parserRegistry, timeOnly: true);
        if (hasParseable)
        {
            var usesDateOrTime =
                types.Any(t => UsesDateOrTime(t.Base))
                || shapes.SelectMany(s => s.Fields).Any(f => UsesDateOrTime(f.Type))
                || entities.SelectMany(e => e.Fields).Any(f => UsesDateOrTime(f.Type))
                || unions.SelectMany(u => u.Variants).SelectMany(v => v.Fields).Any(f => UsesDateOrTime(f.Type))
                // A union's type case is parsed as its type is (#1241, D8).
                || unions.SelectMany(u => u.TypeCases).Any(UsesDateOrTime)
                // An error's case and a transition's command read their fields (#1374).
                || errorFields.Any(f => UsesDateOrTime(f.Type))
                || shapes.Select(s => s.Transitions).Concat(entities.Select(e => e.Transitions)).Concat(unions.Select(u => u.Transitions))
                    .SelectMany(block => block?.Entries ?? []).SelectMany(entry => entry.Parameters).Any(p => UsesDateOrTime(p.Type));
            yield return ($"{EmittedTypeNames.ParseSupportClass}.g.cs", Wrap(ParserEmitter.EmitSupportClass(usesDateOrTime)));
        }
    }

    private static bool UsesDateOrTime(Hir.BoundTypeRef type) =>
        type.WrittenNames.Any(name => name is "Date" or "Time");

    private static HashSet<string> EmittedMemberNames(Hir.BoundModule hir, ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules)
    {
        var governors = TransitionOwnership.Governors(allModules ?? [module]);
        var names = new HashSet<string>(ReservedMemberNames.ObjectMemberNames, StringComparer.Ordinal);
        names.UnionWith(TransitionEmitSession.EmittedMemberNames(module));
        foreach (var declaration in hir.Declarations)
            names.UnionWith(declaration switch
            {
                // The function emitter still reads the written function (#1651).
                Hir.BoundFunctionDecl function => FunctionEmitter.EmittedMemberNames(function.Written),
                Hir.BoundTypeAliasDecl alias => TypeEmitter.EmittedMemberNames(alias),
                Hir.BoundShapeDecl shape => ShapeEmitter.EmittedMemberNames(shape),
                Hir.BoundEntityDecl entity => EntityEmitter.EmittedMemberNames(entity),
                Hir.BoundUnionDecl union => UnionEmitter.EmittedMemberNames(
                    union, TransitionOwnership.IsStatusColumn(union.Written, governors.ContainsKey(module.Name + "." + union.Name))),
                Hir.BoundErrorDecl error => UnionEmitter.EmittedMemberNames(hir.EffectiveVariantsOf(error)),
                Hir.BoundEnumDecl => EnumEmitter.EmittedMemberNames,
                _ => [],
            });
        return names;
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
