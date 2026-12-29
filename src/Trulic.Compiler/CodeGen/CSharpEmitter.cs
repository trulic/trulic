using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

public static class CSharpEmitter
{
    public static IReadOnlyDictionary<string, ParsedModule> BuildModuleLookup(IReadOnlyList<ParsedModule> modules)
        => ModuleVisibility.BuildModuleLookup(modules);

    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ParsedModule module,
        IReadOnlyList<ParsedModule>? allModules = null,
        IReadOnlyDictionary<string, ParsedModule>? moduleLookup = null,
        HashSet<string>? eventUnionNames = null,
        TrulicProjectConfig? config = null,
        string? sourceFile = null,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits = null) =>
        EmitCore(
            module, allModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits,
            foldDecorations: allModules is null);

    internal sealed class PreparedModule
    {
        internal required ParsedModule Module { get; init; }
        internal required IReadOnlyList<ParsedModule>? AllModules { get; init; }
        internal required IReadOnlyDictionary<string, ParsedModule>? LookupForNamespaces { get; init; }
        internal required HashSet<string>? EventUnionNames { get; init; }
        internal required TrulicProjectConfig? Config { get; init; }
        internal required string? SourceFile { get; init; }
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
        internal bool FoldDecorations { get; init; }
        internal EmitContext? SharedEmitContext { get; init; }
        internal HashSet<string>? SharedRedactingTags { get; init; }
        internal IReadOnlyDictionary<string, IReadOnlyList<TransitionOwnership.Governor>>? SharedGovernors { get; init; }
        internal Dictionary<string, string>? SharedRejectingFunctions { get; init; }
    }

    private const int PreparedCachePerModule = 4;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ParsedModule, List<PreparedCacheEntry>> PreparedCache = new();

    private sealed record PreparedCacheEntry(
        ParsedModule[] Scope,
        TrulicProjectConfig? Config,
        string? SourceFile,
        HashSet<string>? EventUnionNames,
        bool FoldDecorations,
        PreparedModule Value);

    private static bool SameModuleRefs(ParsedModule[] cached, IReadOnlyList<ParsedModule>? current, ParsedModule single)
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
        ParsedModule module,
        IReadOnlyList<ParsedModule>? allModules,
        IReadOnlyDictionary<string, ParsedModule>? moduleLookup,
        HashSet<string>? eventUnionNames,
        TrulicProjectConfig? config,
        string? sourceFile,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        ModuleAnalysis? precomputedAnalysis = null,
        bool foldDecorations = false,
        Dictionary<string, string>? precomputedNamespaces = null,
        EmitContext? precomputedEmitContext = null,
        HashSet<string>? precomputedRedactingTags = null,
        IReadOnlyDictionary<string, IReadOnlyList<TransitionOwnership.Governor>>? precomputedGovernors = null,
        Dictionary<string, string>? precomputedRejectingFunctions = null)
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
                        && ReferenceEquals(entry.EventUnionNames, eventUnionNames)
                        && entry.FoldDecorations == foldDecorations)
                    {
                        return entry.Value;
                    }
                }
            }
        }

        var lookupForNamespaces = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);
        var boundTypeNamespaces = precomputedNamespaces
            ?? (allModules ?? [module])
                .GroupBy(scoped => scoped.Name, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => EmitNamespaceResolver.Resolve(group.First(), config),
                    StringComparer.Ordinal);
        var source = module;
        var scope = allModules ?? [source];
        ModuleAnalysis sourceAnalysis;
        if (precomputedAnalysis is not null)
        {
            sourceAnalysis = precomputedAnalysis;
        }
        else
        {
            var analysisScope = scope.Any(other => ReferenceEquals(other, source))
                ? scope
                : [source, .. scope];
            sourceAnalysis = Analysis.ModuleAnalysis.Build(source, analysisScope);
        }
        var sourceIntrinsicOperations = Analysis.IntrinsicOperations.Collect(source, sourceAnalysis);
        var hir = (!sourceAnalysis.ReadsShadowedSubjectsByName && sourceAnalysis.HeadReadWhole is null
                   && sourceAnalysis.OwnerSet?.TryGetBound(source) is { } existingBound)
            ? existingBound
            : Hir.HirBinder.BindOver(source, sourceAnalysis);
        var docCrefs = XmlDocMarkdown.CrefsOf(hir, allModules, config);
        var core = CoreIr.CoreLowerer.Lower(hir);
        var ownedInCSharp = Analysis.VariantDomains.BuiltInNamesOwnedInCSharp(
            module, lookupForNamespaces ?? Analysis.ModuleVisibility.BuildModuleLookup([module]));
        var governors = precomputedGovernors ?? TransitionOwnership.Governors(allModules ?? [module]);
        var memberNames = EmittedMemberNames(hir, module, governors);
        var prepared = new PreparedModule
        {
            Module = module,
            AllModules = allModules,
            LookupForNamespaces = lookupForNamespaces,
            EventUnionNames = eventUnionNames,
            Config = config,
            SourceFile = sourceFile,
            BoundTypeNamespaces = boundTypeNamespaces,
            DocCrefs = docCrefs,
            SourceAnalysis = sourceAnalysis,
            SourceIntrinsicOperations = sourceIntrinsicOperations,
            Hir = hir,
            Core = core,
            OwnedInCSharp = ownedInCSharp,
            MemberNames = memberNames,
            FoldDecorations = foldDecorations,
            SharedEmitContext = precomputedEmitContext,
            SharedRedactingTags = precomputedRedactingTags,
            SharedGovernors = governors,
            SharedRejectingFunctions = precomputedRejectingFunctions,
        };
        var scopeSnapshot = allModules is null ? [source] : allModules.ToArray();
        var entries = PreparedCache.GetValue(source, static _ => []);
        lock (entries)
        {
            entries.Insert(0, new PreparedCacheEntry(scopeSnapshot, config, sourceFile, eventUnionNames, foldDecorations, prepared));
            if (entries.Count > PreparedCachePerModule)
                entries.RemoveRange(PreparedCachePerModule, entries.Count - PreparedCachePerModule);
        }
        return prepared;
    }

    internal static IEnumerable<(string HintName, string SourceText)> EmitPrepared(
        PreparedModule prepared,
        BranchTableSession? branches = null,
        bool isProductionEmit = false,
        bool keepAllCheckParameters = false,
        bool? emitVerificationBridge = null) =>
        EmitPreparedCore(prepared, branches, isProductionEmit, keepAllCheckParameters, emitVerificationBridge ?? !isProductionEmit);

    private static IEnumerable<(string HintName, string SourceText)> EmitCore(
        ParsedModule module,
        IReadOnlyList<ParsedModule>? allModules,
        IReadOnlyDictionary<string, ParsedModule>? moduleLookup,
        HashSet<string>? eventUnionNames,
        TrulicProjectConfig? config,
        string? sourceFile,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        bool foldDecorations = false) =>
        EmitPreparedCore(Prepare(module, allModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits,
                foldDecorations: foldDecorations),
            branches: null, isProductionEmit: false, keepAllCheckParameters: false, emitVerificationBridge: true);

    private static IEnumerable<(string HintName, string SourceText)> EmitPreparedCore(
        PreparedModule prepared,
        BranchTableSession? branches,
        bool isProductionEmit,
        bool keepAllCheckParameters,
        bool emitVerificationBridge)
    {
        var session = new CodeGenSession(branches, isProductionEmit, keepAllCheckParameters, prepared.FoldDecorations, emitVerificationBridge);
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
        var variantModules = allModules ?? (IReadOnlyList<ParsedModule>)[module];
        session.Expressions.SetVariantOwnerCSharpNames(
            session.Expressions.BuildVariantOwnerCSharpNames(
                prepared.SourceAnalysis.DomainsOfModule(module.Name)
                ?? Analysis.VariantDomains.BuildIndex(module, variantModules, lookupForNamespaces)));
        session.Expressions.SetCalleeScope(prepared.Hir, allModules, lookupForNamespaces);

        var hir = prepared.Hir;
        var ns = EmitNamespaceResolver.Resolve(hir, config);

        string Wrap(string body) =>
            CommonEmitter.WrapInNamespace(ns, body);

        // Collect all declarations by kind, in the order the module declares them. A trait and a function of
        // another module are read from the summaries of the module set: its EmitContext, ModuleAnalysis.TraitFieldTypes
        // and ExternContracts.RejectingFunctions.
        var types = hir.DeclarationsOf<Hir.BoundTypeAliasDecl>().ToList();
        var traitSource = allModules ?? (IReadOnlyList<ParsedModule>)[module];
        var emitContext = prepared.SharedEmitContext ?? EmitContext.Build(traitSource);
        var redactingTags = prepared.SharedRedactingTags ?? CollectRedactingTags(traitSource);
        session.RedactingTags = redactingTags;
        session.SetProjectConfig(config);
        var unions = hir.DeclarationsOf<Hir.BoundUnionDecl>().ToList();
        var enums = hir.DeclarationsOf<Hir.BoundEnumDecl>().ToList();
        var parserModules = allModules ?? (IReadOnlyList<ParsedModule>)[module];
        var parserRegistry = ParserEmitter.Registry.Build(
            module, parserModules, config, session,
            prepared.SourceAnalysis, boundTypeNamespaces, redactingTags);
        var errors = hir.DeclarationsOf<Hir.BoundErrorDecl>().ToList();
        var shapes = hir.DeclarationsOf<Hir.BoundShapeDecl>().ToList();
        var entities = hir.DeclarationsOf<Hir.BoundEntityDecl>().ToList();
        if (entities.Count > 0 && TransitionFacts.Participates(VariantDomains.TryModuleSyntax(module)))
        {
            var flow = EmitNamespaceResolver.FlowOf(module, variantModules, config);
            session.FlowNamespace = flow.Namespace;
            if (flow.Owner.Name == module.Name)
                yield return ($"__TrulicFlow.{module.Name}.g.cs", FlowEmitter.Emit(prepared, session));
        }
        var functions = hir.DeclarationsOf<Hir.BoundFunctionDecl>().ToList();
        var constants = hir.DeclarationsOf<Hir.BoundConstDecl>().ToList();

        var moduleLookup = lookupForNamespaces
            ?? BuildModuleLookup([module]);
        var rejectionScope = RejectionScope.For(module, traitSource);
        foreach (var decl in types)
        {
            var chainTypes = VariantDomains.AliasBaseChain(decl.Name, module, moduleLookup)
                .Skip(1)
                // An alias chain is still read from the written aliases (#1651).
                .Select(hop => session.Common.ResolveWrittenType(hop.Base, context: null, head =>
                {
                    var declaring = VariantDomains.TypeDeclaringModule(
                        hop.Scope, head, moduleLookup);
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
                    && SurfaceRulesAnalyzer.HoldsItselfInline(decl, layout),
                session,
                redactingTags);
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        foreach (var decl in hir.DeclarationsOf<Hir.BoundTraitDecl>())
        {
            var body = TraitEmitter.Emit(decl, docCrefs, session);
            yield return ($"{EmittedTypeNames.ForTrait(decl.Name)}.g.cs", Wrap(body));
        }

        var eventNames = eventUnionNames
            ?? IntentInferrer.EventContracts(variantModules, m => prepared.SourceAnalysis.InModule(m), config);

        var calleeCapabilities =
            ModuleVisibility.VisibleCalleeCapabilities(module, allModules, lookupForNamespaces);

        void WriteTransitionsClass(
            IndentedCodeWriter writer, Visibility visibility, string typeName, string transitionsBody,
            Hir.BoundTransitions block, BoundTypeDeclaration? stateUnion)
        {
            var startStates = stateUnion is null ? [] : block.StartStatesOf(stateUnion, prepared.SourceAnalysis);
            var entry = startStates.Select(UnionEmitter.Quote)
                .Prepend(block.TargetField is { } field ? UnionEmitter.Quote(field) : "null");
            writer.WriteLine();
            writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
            writer.WriteLine(CommonEmitter.GeneratedTypeAttribute);
            writer.WriteLine($"[{EmittedTypeNames.TrulicEntryStatesAttribute}({string.Join(", ", entry)})]");
            writer.WriteLine($"{visibility.CSharpAccessibility()} static class {EmittedTypeNames.ForTransitions(typeName)}");
            writer.WriteLine("{");
            writer.WriteRendered(transitionsBody);
            writer.WriteLine("}");
        }

        var governors = prepared.SharedGovernors ?? TransitionOwnership.Governors(allModules ?? (IReadOnlyList<ParsedModule>)[module]);
        foreach (var decl in unions)
        {
            using var typeParameters = session.Common.EmittingTypeParameters(decl.Name, GenericParameterEmission.For(decl));
            var qualified = module.Name + "." + decl.Name;
            var statusColumn = decl.IsStatusColumn(governors.ContainsKey(qualified));
            var commands = session.Transitions.EmitCommands(decl.TypeParameters, decl.Transitions, emitContext, decl.Name, parserRegistry);
            var (nestedTransitions, forwardingTransitions) = decl.Transitions is not null
                ? session.Transitions.EmitPair(decl, emitContext, calleeCapabilities)
                : ("", "");
            var nested = CombineNested(commands.Members, nestedTransitions);
            var writer = new IndentedCodeWriter();
            writer.WriteRendered(UnionEmitter.EmitUnion(
                decl, isDomainEvent: eventNames.Contains(qualified), parserRegistry, docCrefs,
                isTrait: typeCase => prepared.SourceAnalysis.TypeNamedBy(typeCase) is { } caseType
                    && prepared.SourceAnalysis.DeclarationOf(caseType) is { Kind: Analysis.TypeDeclarationKind.Trait },
                statusColumn: statusColumn,
                nestedMembers: nested,
                session: session));
            writer.WriteRendered(commands.Classes);
            if (decl.Transitions is not null)
                WriteTransitionsClass(writer, decl.Visibility, decl.Name, forwardingTransitions,
                    decl.Transitions, prepared.Core.Source.TypeDeclarationOf(decl));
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

        static string CombineNested(string a, string b) =>
            string.IsNullOrEmpty(a) ? b : string.IsNullOrEmpty(b) ? a : a.TrimEnd() + "\n\n" + b;

        string EmitRecordWithTransitions(
            Hir.BoundRecordDecl decl, Func<string, string> emitBody, Func<BoundTypeDeclaration?, (string Nested, string Forwarding)> emitTransitions)
        {
            var transitions = decl.Transitions;
            var commands = session.Transitions.EmitCommands(decl.TypeParameters, transitions, emitContext, decl.Name, parserRegistry);
            var stateUnion = transitions is null ? null : TransitionSurface.GovernedUnion(decl, module, moduleLookup);
            var (nestedTransitions, forwardingTransitions) = transitions is not null ? emitTransitions(stateUnion) : ("", "");
            var writer = new IndentedCodeWriter();
            writer.WriteRendered(emitBody(CombineNested(commands.Members, nestedTransitions)));
            writer.WriteRendered(commands.Classes);
            if (transitions is not null)
                WriteTransitionsClass(writer, decl.Visibility, decl.Name, forwardingTransitions, transitions, stateUnion);
            return writer.ToString();
        }

        foreach (var decl in shapes)
        {
            var gp = GenericParameterEmission.For(decl, parserRegistry is not null);
            var body = EmitRecordWithTransitions(decl,
                nested => ShapeEmitter.Emit(decl, parserRegistry, docCrefs, emitContext, gp, nested,
                    check => check.IdentityIn(module.Name, decl.Name, rejectionScope), session),
                governed => session.Transitions.EmitPair(decl, emitContext, calleeCapabilities, gp, governed));
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        foreach (var decl in entities)
        {
            var gp = GenericParameterEmission.For(decl, parserRegistry is not null);
            var body = EmitRecordWithTransitions(decl,
                nested => EntityEmitter.Emit(decl, parserRegistry, docCrefs, emitContext, gp, nested,
                    check => check.IdentityIn(module.Name, decl.Name, rejectionScope), session),
                governed => session.Transitions.EmitPair(decl, emitContext, calleeCapabilities, gp, governed));
            yield return ($"{decl.Name}.g.cs", Wrap(body));
        }

        var rejectingFunctions = prepared.SharedRejectingFunctions ?? ExternContracts.RejectingFunctions(traitSource);

        // Emit functions and constants as a static class per module
        if (functions.Count > 0 || constants.Count > 0)
        {
            // Infer emit types from function bodies and transitive calls
            var inferredEmits = IntentInferrer.InferEmits(module, allModules, lookupForNamespaces);

            var writer = new IndentedCodeWriter();
            var className = EmittedTypeNames.FunctionsClass(module.Name);
            var classModifiers = hir.IsExtern ? "static partial" : "static";
            writer.WriteRendered(CommonEmitter.EmitRationaleXmlDoc(hir.Rationale, docCrefs));
            writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
            writer.WriteLine(CommonEmitter.GeneratedTypeAttribute);
            using (writer.Block($"public {classModifiers} class {className}"))
            {
                foreach (var decl in constants)
                {
                    writer.WriteRendered(ConstantEmitter.Emit(decl, emitContext, docCrefs, session));
                    writer.WriteLine();
                }
                foreach (var decl in functions)
                {
                    if (FunctionEmitter.ChannelsOf(session, decl) is { Groups.Count: > 1 } channels)
                    {
                        RejectionUnionEmitter.Write(
                            writer,
                            FunctionEmitter.RejectionUnionName(decl.Name),
                            channels.Groups
                                .Select(group => new RejectionUnionEmitter.Group(
                                    group.Name, session.Expressions.GroupTypeName(group, emitContext, qualified: true)))
                                .ToList(),
                            $"The rejections {decl.Name} declares: {channels.Spelling}.",
                            decl.Visibility.CSharpAccessibility(),
                            $"{session.Expressions.FunctionsClassSpelling(module.Name)}.{FunctionEmitter.RejectionUnionName(decl.Name)}");
                        writer.WriteLine();
                    }
                    // A function renders at the class's member level.
                    writer.WriteRendered(FunctionEmitter.Emit(decl, rejectingFunctions, inferredEmits, emitContext, module.Name, sourceFile,
                        calleeCapabilities, docCrefs, session));
                    writer.WriteLine();
                }
            }
            yield return ($"{className}.g.cs", Wrap(writer.ToString()));
        }

        // Emit tags as attribute classes
        foreach (var decl in hir.DeclarationsOf<Hir.BoundTagDecl>())
        {
            var body = TagEmitter.Emit(decl, session);
            yield return ($"{EmittedTypeNames.ForTag(decl.Name)}.g.cs", Wrap(body));
        }

        var hasParseable = types.Count > 0 || unions.Count > 0 || enums.Count > 0 || shapes.Count > 0 || entities.Count > 0 || errors.Count > 0
            || WireFormWriter.HasFieldConverters(errorFields.Select(WireFormWriter.WireField.Of), parserRegistry, timeOnly: true);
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
                    .SelectMany(block => block is null ? Enumerable.Empty<Hir.BoundParameter>()
                        : block.Decorating ? block.Lent.SelectMany(lent => lent.BoundParameters)
                        : block.Entries.SelectMany(entry => entry.Parameters))
                    .Any(p => UsesDateOrTime(p.Type));
            yield return ($"{EmittedTypeNames.ParseSupportClass}.g.cs", Wrap(ParserEmitter.EmitSupportClass(usesDateOrTime)));
        }
    }

    private static bool UsesDateOrTime(Hir.BoundTypeRef type) =>
        type.WrittenNames.Any(name => name is "Date" or "Time");

    internal static HashSet<string> CollectRedactingTags(IReadOnlyList<ParsedModule> modules)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal) { "PII", "Secret" };
        foreach (var module in modules)
        {
            if (module.SyntaxTree is not { } tree || Syntax.Views.ModuleSyntax.Of(tree) is not { } syntax)
                continue;
            foreach (var decl in syntax.Declarations)
                if (decl is Syntax.Views.TagDeclarationSyntax { Name: { Length: > 0 } name, Redacts: true })
                    tags.Add(name);
        }
        return tags;
    }

    private static HashSet<string> EmittedMemberNames(
        Hir.BoundModule hir, ParsedModule module, IReadOnlyDictionary<string, IReadOnlyList<TransitionOwnership.Governor>> governors)
    {
        var names = new HashSet<string>(ReservedMemberNames.ObjectMemberNames, StringComparer.Ordinal);
        names.UnionWith(TransitionEmitSession.EmittedMemberNames(hir));
        foreach (var declaration in hir.Declarations)
            names.UnionWith(declaration switch
            {
                Hir.BoundFunctionDecl function => FunctionEmitter.EmittedMemberNames(function),
                Hir.BoundConstDecl constant => [constant.Name, ConstantEmitter.HolderName(constant.Name)],
                Hir.BoundTypeAliasDecl alias => TypeEmitter.EmittedMemberNames(alias),
                Hir.BoundShapeDecl shape => ShapeEmitter.EmittedMemberNames(shape),
                Hir.BoundEntityDecl entity => EntityEmitter.EmittedMemberNames(entity),
                Hir.BoundUnionDecl union => UnionEmitter.EmittedMemberNames(
                    union, union.IsStatusColumn(governors.ContainsKey(module.Name + "." + union.Name))),
                Hir.BoundErrorDecl error => UnionEmitter.EmittedMemberNames(hir.EffectiveVariantsOf(error)),
                Hir.BoundEnumDecl => EnumEmitter.EmittedMemberNames,
                _ => [],
            });
        return names;
    }
}
