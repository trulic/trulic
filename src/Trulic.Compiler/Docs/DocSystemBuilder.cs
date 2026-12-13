using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

public sealed record DocRunFacts
{
    public DocClaimRun? Claims { get; init; }

    public IReadOnlyDictionary<string, DocModuleBadge>? ModuleBadges { get; init; }

    public IReadOnlyList<ModuleTrustEntry>? BuildTrust { get; init; }

    public IReadOnlyDictionary<string, DocCallerCredit>? CallerCredit { get; init; }

    public IReadOnlyDictionary<string, DocOwnerFigures>? OwnerFigures { get; init; }

    public DocEvidenceReport? Evidence { get; init; }
}

public sealed record DocClaimRun(
    IReadOnlyDictionary<string, ClaimResult> Results,
    IReadOnlyCollection<string> UncertifiedArrows);

public sealed record DocDiagnostic(string Module, Diagnostic Diagnostic);

public sealed record DocBuild(DocSystem System, IReadOnlyList<DocDiagnostic> Diagnostics)
{
    /// <summary>The modules the build links to but renders no page for, with the links this build's modules make
    /// to them; a workspace merges them into the member that renders them (ADR-0050).</summary>
    public IReadOnlyList<DocModule> Linked { get; init; } = [];
}

public static partial class DocSystemBuilder
{
    /// <param name="documented">The modules the build renders, by name, or null for every module. The others
    /// still decide what a rendered page shows, such as which fields a tag redacts (ADR-0050).</param>
    /// <param name="linkable">The modules, by name, that a page links to beside the documented ones: in a
    /// workspace, the modules another member renders. Null for the documented ones only.</param>
    public static DocBuild Build(
        IReadOnlyList<ModuleDecl> modules,
        AnalysisResult? analysis = null,
        TrulicProjectConfig? config = null,
        DocRunFacts? run = null,
        ISet<string>? documented = null,
        ISet<string>? linkable = null) =>
        Build(modules, analysis is null ? DocInferredTypes.None : DocInferredTypes.From(analysis), analysis, config, run, documented, linkable);

    internal static DocBuild Build(
        IReadOnlyList<ModuleDecl> modules,
        DocInferredTypes inferred,
        TrulicProjectConfig? config,
        DocRunFacts? run) =>
        Build(modules, inferred, analysis: null, config, run, documented: null, linkable: null);

    private static DocBuild Build(
        IReadOnlyList<ModuleDecl> modules,
        DocInferredTypes inferred,
        AnalysisResult? analysis,
        TrulicProjectConfig? config,
        DocRunFacts? run,
        ISet<string>? documented,
        ISet<string>? linkable)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var analysed = analysis ?? SemanticAnalyzer.Analyze(modules, config);
        var context = new Context(modules, inferred, DocOutcomeOwners.Complexities(analysed),
            HirOver(analysed, modules), config ?? TrulicProjectConfig.Empty, run ?? new DocRunFacts());

        var diagnostics = new List<DocDiagnostic>();
        var built = new List<DocModule>();
        foreach (var module in modules)
            built.Add(BuildModule(context, module, diagnostics));

        built = Relationships(modules, built, context.HirOf);
        var compiled = modules;
        List<DocModule> linked = [];
        if (documented is not null)
        {
            // A declaration of a module the artifact has no page for is shown, not linked.
            bool Links(string module) => documented.Contains(module) || linkable?.Contains(module) == true;
            DocDeclarationTarget? Kept(DocDeclarationTarget? target) =>
                target is not null && Links(target.Module) ? target : null;
            DocModule Pruned(DocModule m) => m with
            {
                UsedBy = [.. m.UsedBy.Where(Links)],
                DeclarationLinks = [.. m.DeclarationLinks.Select(links => links with
                {
                    UsedBy = [.. links.UsedBy.Where(Links)],
                    Calls = [.. links.Calls.Where(t => Kept(t) is not null)],
                    CalledBy = [.. links.CalledBy.Where(t => Kept(t) is not null)],
                    Types = [.. links.Types.Select(type => type with
                    {
                        Parts = [.. type.Parts.Select(part => part with { Target = Kept(part.Target) })],
                    })],
                })],
            };
            linked = [.. built.Where(m => !documented.Contains(m.Name) && Links(m.Name)).Select(Pruned)];
            built = [.. built.Where(m => documented.Contains(m.Name)).Select(Pruned)];
            diagnostics.RemoveAll(d => !documented.Contains(d.Module));
            modules = [.. modules.Where(m => documented.Contains(m.Name))];
        }
        var system = new DocSystem(
            DocSystem.ArtifactVersion,
            DocSystem.ExactNumericModel,
            context.Run.Evidence?.Total(),
            built,
            ReferenceIndex(built),
            [.. GovernanceViews.BuildRequirements(modules, module => context.EnteredOf(module)).Select(entry => Requirement(entry, built))],
            // A tag a referenced project declares still propagates through this project's functions.
            [.. GovernanceViews.BuildTagGovernance(modules, compiled).Select(TagGovernance)],
            context.Config.Trackers);
        return new DocBuild(system, diagnostics) { Linked = linked };
    }

    private static List<DocReferenceEdge> ReferenceIndex(IEnumerable<DocModule> built) =>
    [
        .. built.SelectMany(m => m.DeclarationLinks).Where(d => d.UsedBy.Count > 0)
            .OrderBy(d => d.Target.Module, StringComparer.Ordinal).ThenBy(d => d.Target.Kind, StringComparer.Ordinal)
            .ThenBy(d => d.Target.Name, StringComparer.Ordinal)
            .Select(d => new DocReferenceEdge(d.Target.Module, d.Target.Name, d.UsedBy, d.Target.Kind)),
    ];

    /// <summary>The typed IR of <paramref name="modules"/>: the analysis's own when it analysed these very modules,
    /// else bound once here over them.</summary>
    private static IReadOnlyList<BoundModule> HirOver(AnalysisResult analysis, IReadOnlyList<ModuleDecl> modules)
    {
        var inputs = analysis.Inputs ?? analysis.Modules;
        return inputs.Count == modules.Count && inputs.Select((module, i) => ReferenceEquals(module, modules[i])).All(same => same)
            ? analysis.Hir
            : HirBinder.Bind(modules);
    }

    private sealed class Context(
        IReadOnlyList<ModuleDecl> modules, DocInferredTypes inferred, IReadOnlyDictionary<string, int> complexities,
        IReadOnlyList<BoundModule> hir, TrulicProjectConfig config, DocRunFacts run)
    {
        public IReadOnlyList<ModuleDecl> Modules { get; } = modules;

        public IReadOnlyDictionary<string, int> Complexities { get; } = complexities;
        public TrulicProjectConfig Config { get; } = config;
        public DocRunFacts Run { get; } = run;
        public DocInferredTypes Inferred { get; } = inferred;

        public ExternTaintAnalyzer ExternTaint { get; } = ExternTaintAnalyzer.Analyze(modules);

        public HashSet<(string Module, string Name)> Injected { get; } = ExternContracts.InjectedErrors(modules);

        public HashSet<string> RedactingTagNames { get; } = DocRedaction.CollectRedactingTagNames(modules);

        public DocTaggedFields TaggedFields { get; } = DocTaggedFields.Of(modules, DocRedaction.CollectRedactingTagNames(modules));

        public Func<AstNode, string?> RejectionErrors { get; } = inferred.RejectionErrors(modules);

        public HashSet<string> RedactingFunctions { get; } = RedactingReturns(modules, DocRedaction.CollectRedactingTagNames(modules));

        public IReadOnlyDictionary<string, ModuleDecl> ModuleLookup { get; } = ModuleVisibility.BuildModuleLookup(modules);

        private readonly Dictionary<AstNode, BoundModule> _hirOf = HirByModule(modules, hir);

        /// <summary>The typed IR of <paramref name="module"/> over this build's modules, which every page, trust entry
        /// and relationship of the build reads.</summary>
        public BoundModule HirOf(ModuleDecl module) =>
            _hirOf.TryGetValue(module, out var known) ? known : _hirOf[module] = HirBinder.Bind(module, Modules);

        /// <summary>The state each transition arrow of <paramref name="module"/> enters, as its typing reads it.</summary>
        public TransitionTargets.EnteredCases EnteredOf(ModuleDecl module) => TransitionTargets.EnteredCasesOf(HirOf(module).Analysis);

        private static Dictionary<AstNode, BoundModule> HirByModule(IReadOnlyList<ModuleDecl> modules, IReadOnlyList<BoundModule> hir)
        {
            var byModule = new Dictionary<AstNode, BoundModule>(ByReference.Instance);
            for (var i = 0; i < modules.Count; i++)
                if (!byModule.ContainsKey(modules[i]))
                    byModule[modules[i]] = hir[i];
            return byModule;
        }
    }

    private sealed class ModuleScope(Context context, ModuleDecl module, BoundModule hir)
    {
        public Context Context { get; } = context;
        public ModuleDecl Module { get; } = module;
        public BoundModule Hir { get; } = hir;
        public ModuleAnalysis Analysis => Hir.Analysis;
        public string Name => Module.Name;

        public Dictionary<AstNode, List<Diagnostic>> Diagnostics { get; } = new(ByReference.Instance);

        public List<Diagnostic> DiagnosticsOf(AstNode declaration)
        {
            if (!Diagnostics.TryGetValue(declaration, out var list))
                Diagnostics[declaration] = list = [];
            return list;
        }

        public string? TypeOf(AstNode value) => Context.Inferred.TypeOf(Name, value);

        public string? InferredOf(AstNode value) => Context.Inferred.InferredOf(Name, value);

        public string TargetOf(string declaration) => Name.Length == 0 ? declaration : Name + "." + declaration;

        public List<int>? ProtectedArguments(CallExpr call) =>
            DocRowDisclosure.ProtectedArguments(call, Analysis, Context.RedactingTagNames);
    }

    private static DocModule BuildModule(Context context, ModuleDecl module, List<DocDiagnostic> diagnostics)
    {
        var scope = new ModuleScope(context, module, context.HirOf(module));
        var run = context.Run;
        var evidence = run.Evidence;
        var declarations = module.Declarations;

        // What the page calls each transition and fact owner on its declaration (#1382).
        var transitionNames = TransitionOwners.Of(module).ToDictionary(owner => owner.Target, owner => owner.Command is { } command
            ? owner.Block.Entries.Count(entry => entry.Name == command.Name) > 1
                ? $"{command.Name}({string.Join(", ", command.Params.Select(p => $"{p.Name}: {p.Type.Format()}"))})"
                : command.Name
            : owner.Facts!.Union.Format(), StringComparer.Ordinal);
        var owners = DocOutcomeOwners.Of(module, scope.Analysis).Select(owner =>
        {
            var figures = run.OwnerFigures is not null && run.OwnerFigures.TryGetValue(owner.Target, out var measured) ? measured : null;
            return new DocOutcomeOwner(
                owner.Target,
                OwnerKind(owner.Kind),
                owner.Declaration,
                transitionNames.TryGetValue(owner.Target, out var name) ? name : null,
                DocOutcomeOwners.ComplexityOf(context.Complexities, owner.Target),
                evidence is not null && evidence.Owners.TryGetValue(owner.Target, out var details) ? details : null,
                figures?.Lines,
                figures?.Outcomes);
        }).ToList();

        var emitNamespace = EmitNamespaceResolver.Resolve(scope.Hir, context.Config);
        var obligations = DocCallerCredit.ObligationsOf(module, scope.Analysis, run.CallerCredit);

        var built = new DocModule(
            module.Name,
            module.IsExtern,
            evidence is not null && evidence.Modules.TryGetValue(module.Name, out var total) ? total : null,
            owners,
            string.Equals(emitNamespace, module.Name, StringComparison.Ordinal) ? null : emitNamespace,
            module.ImplPaths.ToList(),
            module.Rationale?.Text.Trim(),
            [.. module.Imports.Select(import => new DocImport(import.ModulePath, import.Alias, import.TypeList.ToList()))],
            [.. declarations.OfType<TagDecl>().Select(tag => Tag(context, tag))],
            [.. declarations.OfType<TypeAliasDecl>().Select(alias => TypeAlias(scope, alias))],
            [.. declarations.OfType<TraitDecl>().Select(trait => Trait(context, trait))],
            [.. declarations.OfType<UnionDecl>().Select(union => Union(scope, union))],
            [.. declarations.OfType<EnumDecl>().Select(Enum)],
            [.. declarations.OfType<ErrorDecl>().Select(error => Error(scope, error))],
            [.. declarations.OfType<ShapeDecl>().Select(shape => Shape(scope, shape))],
            [.. declarations.OfType<EntityDecl>().Select(entity => Entity(scope, entity))],
            [.. declarations.OfType<FunctionDecl>().Select(function => Function(
                scope, function, obligations.TryGetValue(function.Name, out var owed) ? owed : null))],
            TrustReport.For(scope.Hir, context.ExternTaint, run.BuildTrust),
            // #407: a module the rollup leaves out declares no claim.
            run.ModuleBadges is null ? null
                : run.ModuleBadges.TryGetValue(module.Name, out var badge) ? badge : DocModuleBadge.NoClaims);

        foreach (var isPrivate in new[] { false, true })
            foreach (var kind in isPrivate ? PageKinds : PublicPageKinds)
                foreach (var declaration in declarations.Where(d => d.GetType() == kind
                             && (VisibilityRules.Of(d) == Visibility.Private) == isPrivate))
                    if (scope.Diagnostics.TryGetValue(declaration, out var found))
                        diagnostics.AddRange(found.Select(diagnostic => new DocDiagnostic(module.Name, diagnostic)));

        return built;
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static readonly Type[] PageKinds =
    [
        typeof(TypeAliasDecl), typeof(TraitDecl), typeof(UnionDecl), typeof(EnumDecl),
        typeof(ErrorDecl), typeof(ShapeDecl), typeof(EntityDecl), typeof(FunctionDecl),
    ];

    private static readonly Type[] PublicPageKinds = [typeof(FunctionDecl), .. PageKinds.Where(kind => kind != typeof(FunctionDecl))];

    private static DocOutcomeOwnerKind OwnerKind(string kind) => kind switch
    {
        "function" => DocOutcomeOwnerKind.Function,
        "check" => DocOutcomeOwnerKind.Check,
        "facts" => DocOutcomeOwnerKind.Facts,
        "transition" => DocOutcomeOwnerKind.Transition,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "not an outcome owner kind"),
    };

    private static DocVisibility VisibilityOf(Visibility visibility) => visibility switch
    {
        Visibility.Public => DocVisibility.Public,
        Visibility.Internal => DocVisibility.Internal,
        Visibility.Private => DocVisibility.Private,
        _ => throw new ArgumentOutOfRangeException(nameof(visibility), visibility, "not a visibility"),
    };

    private static string? Docs(DocComment? doc)
    {
        if (doc is null) return null;
        var cleaned = DocCommentNormalizer.Normalize(doc.Text);
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static DocTagUse TagUse(Context context, TagApplication tag) =>
        new(tag.Name, TrulicExpressionFormatter.FormatTag(context.TaggedFields.Redact(tag)));

    private static List<DocTagUse> TagUses(Context context, IReadOnlyList<TagApplication> tags) =>
        [.. tags.Select(tag => TagUse(context, tag))];

    private static DocField Field(Context context, FieldDecl field) =>
        new(field.Name, field.Type.Format(), Docs(field.Doc), TagUses(context, field.Tags));

    private static DocTag Tag(Context context, TagDecl tag) =>
        new(tag.Name, tag.Propagates, tag.Blocks.ToList(), [.. tag.Fields.Select(field => Field(context, field))]);

    private static DocTrait Trait(Context context, TraitDecl trait) =>
        new(trait.Name, VisibilityOf(trait.Visibility), Docs(trait.Doc), [.. trait.Fields.Select(field => Field(context, field))]);

    private static DocTypeAlias TypeAlias(ModuleScope scope, TypeAliasDecl alias)
    {
        var target = CheckOwners.CheckTarget(scope.Name, alias.Name);
        var diagnostics = scope.DiagnosticsOf(alias);
        foreach (var block in alias.VerifyBlocks)
            CheckTrackers(scope.Context, block.Fulfills, block.Location, diagnostics);
        return new DocTypeAlias(
            alias.Name,
            VisibilityOf(alias.Visibility),
            Docs(alias.Doc),
            alias.BaseType.Format(),
            Checks(scope.Context, alias.Checks, "/types/" + alias.Name, alias.Name),
            [.. alias.VerifyBlocks.Select(block => Verification(
                scope, block, new RowHost(target, alias.Name, VerifyEntryNaming.AliasEntryName, TransitionRows: false), redaction: null, notAllowed: null))]);
    }

    private static DocVariant Variant(Context context, UnionVariant variant, bool injected) =>
        new(variant.Name, Docs(variant.Doc), [.. variant.Fields.Select(field => Field(context, field))], injected);

    private static DocUnion Union(ModuleScope scope, UnionDecl union)
    {
        var cases = union.TypeCases
            .Select(typeCase => new DocUnionCase(UnionCases.NameOf(typeCase), DocUnionCaseKind.Type, typeCase.Format(), null, []))
            .Concat(union.Variants.Select(variant => new DocUnionCase(
                variant.Name, DocUnionCaseKind.Inline, null, Docs(variant.Doc), [.. variant.Fields.Select(field => Field(scope.Context, field))])))
            .ToList();
        var (graph, coverage) = union.Transitions is { } transitions
            ? Transitions(scope, union, transitions, union, "/unions/" + union.Name, scope.TargetOf(union.Name), owner: null)
            : (null, null);
        return new DocUnion(
            union.Name,
            VisibilityOf(union.Visibility),
            Docs(union.Doc),
            union.TypeParams.ToList(),
            [.. union.Variants.Select(variant => Variant(scope.Context, variant, injected: false))],
            cases,
            graph,
            coverage);
    }

    private static DocEnumeration Enum(EnumDecl en) =>
        new(en.Name, VisibilityOf(en.Visibility), Docs(en.Doc),
            [.. en.EffectiveDiscriminants().Select(pair => new DocEnumMember(pair.Member.Name, Docs(pair.Member.Doc), pair.Value, pair.Member.Alias))]);

    private static DocError Error(ModuleScope scope, ErrorDecl error)
    {
        var declared = new HashSet<string>(error.Variants.Select(v => v.Name), StringComparer.Ordinal);
        var effective = ExternContracts.GetEffectiveErrorVariants(scope.Name, error.Name, error.Variants, scope.Context.Injected);
        return new DocError(
            error.Name,
            VisibilityOf(error.Visibility),
            Docs(error.Doc),
            [.. effective.Select(variant => Variant(scope.Context, variant, injected: !declared.Contains(variant.Name)))]);
    }

    private static DocShape Shape(ModuleScope scope, ShapeDecl shape)
    {
        var (graph, coverage) = shape.Transitions is { } transitions
            ? HostTransitions(scope, shape, transitions, shape.Fields, "/shapes/" + shape.Name, shape.Name)
            : (null, null);
        return new DocShape(
            shape.Name,
            VisibilityOf(shape.Visibility),
            Docs(shape.Doc),
            shape.TypeParams.ToList(),
            [.. shape.TraitImpls.Select(t => t.Format())],
            TagUses(scope.Context, shape.Tags),
            [.. shape.Fields.Select(field => Field(scope.Context, field))],
            Checks(scope.Context, shape.Checks, "/shapes/" + shape.Name, shape.Name),
            ImplementBlocks(shape.ImplementBlocks),
            [.. shape.Examples.Select(example => Example(scope, example, shape.Fields))],
            graph,
            coverage);
    }

    private static DocEntity Entity(ModuleScope scope, EntityDecl entity)
    {
        var (graph, coverage) = entity.Transitions is { } transitions
            ? HostTransitions(scope, entity, transitions, entity.Fields, "/entities/" + entity.Name, entity.Name)
            : (null, null);
        return new DocEntity(
            entity.Name,
            VisibilityOf(entity.Visibility),
            Docs(entity.Doc),
            entity.TypeParams.ToList(),
            [.. entity.TraitImpls.Select(t => t.Format())],
            TagUses(scope.Context, entity.Tags),
            ((BoundEntityDecl)scope.Hir.Node(entity)!).Identity.ToList(),
            [.. entity.Fields.Select(field => Field(scope.Context, field))],
            Checks(scope.Context, entity.Checks, "/entities/" + entity.Name, entity.Name),
            ImplementBlocks(entity.ImplementBlocks),
            [.. entity.Examples.Select(example => Example(scope, example, entity.Fields))],
            graph,
            coverage);
    }

    private static (DocTransitionGraph?, DocTransitionCoverage?) HostTransitions(
        ModuleScope scope, AstNode host, TransitionsBlock transitions, IReadOnlyList<FieldDecl> fields, string anchorBase, string name)
    {
        var lookup = scope.Context.ModuleLookup;
        var statusUnion = TransitionSurface.GovernedUnion(fields, transitions, scope.Module, lookup)
            ?? new UnionDecl("__unknown__", Array.Empty<string>(), Array.Empty<UnionVariant>(), null, transitions.Location);
        return Transitions(scope, host, transitions, statusUnion, anchorBase, scope.TargetOf(name),
            TransitionCoverage.UnionOwner(statusUnion, scope.Module, lookup));
    }

    private static List<DocImplementBlock> ImplementBlocks(IReadOnlyList<ImplementBlock> blocks) =>
        [.. blocks.Select(block => new DocImplementBlock(
            block.TraitName,
            [.. block.Mappings.Select(m => new DocTraitMapping(m.TraitField, string.Join(".", m.SourcePath)))]))];

    private static DocExample Example(ModuleScope scope, ExampleBlock example, IReadOnlyList<FieldDecl> fields)
    {
        var redacting = scope.Context.RedactingTagNames;
        var assignments = example.Assignments.Select(assignment =>
        {
            var field = assignment.Path.Count > 0 ? fields.FirstOrDefault(f => f.Name == assignment.Path[0]) : null;
            var path = string.Join(".", assignment.Path);
            return field is not null && DocRedaction.ShouldRedact(field.Tags, redacting)
                ? new DocExampleAssignment(path, new DocValue.Redacted(), null)
                : new DocExampleAssignment(path,
                    Value(scope, scope.Context.TaggedFields.Redact(assignment.Value)),
                    scope.InferredOf(assignment.Value));
        }).ToList();
        return new DocExample(example.Name, example.Type?.Format(), Docs(example.Doc), assignments);
    }

    private static DocFunction Function(ModuleScope scope, FunctionDecl function, FunctionObligations? obligations)
    {
        var target = scope.TargetOf(function.Name);
        var diagnostics = scope.DiagnosticsOf(function);
        var run = scope.Context.Run;
        var redaction = new RowRedaction(
            assertion => DocRowDisclosure.RedactedInputs(
                function, scope.Context.RedactingTagNames, assertion, scope.Hir.Row(assertion)),
            DocRowDisclosure.RedactsResult(function, scope.Context.RedactingTagNames));

        var effectiveRejects = ExternContracts.GetEffectiveRejects(function);
        var channels = effectiveRejects is null ? []
            : function.Kind == FunctionKind.Extern ? [effectiveRejects.Format()]
            : function.RejectsChannels.Select(c => c.Format()).ToList();

        var fulfills = function.Fulfills
            .Concat(function.VerifyBlocks.SelectMany(v => v.Fulfills))
            .Concat(function.ForallBlocks.SelectMany(p => p.Fulfills))
            .Distinct()
            .ToList();
        CheckTrackers(scope.Context, fulfills, function.Location, diagnostics);

        var verifications = function.VerifyBlocks.Select(block =>
        {
            CheckTrackers(scope.Context, block.Fulfills, block.Location, diagnostics);
            return Verification(scope, block, new RowHost(target, function.Name, VerifyEntryNaming.EntryName, TransitionRows: false), redaction, notAllowed: null);
        }).ToList();
        var foralls = function.ForallBlocks.Select(block =>
        {
            CheckTrackers(scope.Context, block.Fulfills, block.Location, diagnostics);
            return Forall(scope, block, target, redaction);
        }).ToList();

        var credit = run.CallerCredit is not null && run.CallerCredit.TryGetValue(target, out var measured) ? measured : null;
        return new DocFunction(
            function.Name,
            Docs(function.Doc),
            function.Kind switch
            {
                FunctionKind.Pure => DocFunctionKind.Pure,
                FunctionKind.Contextual => DocFunctionKind.Contextual,
                _ => DocFunctionKind.Extern,
            },
            VisibilityOf(function.Visibility),
            // #1046: a blank `because` states no reason (TRULIC3019).
            function.Because is { } because && !string.IsNullOrWhiteSpace(because) ? because : null,
            scope.Context.ExternTaint.ReachesExtern(scope.Name + "." + function.Name),
            function.ReturnType.Format(),
            obligations is null ? null : new DocObligations(
                obligations.DocumentationSummary,
                obligations.HappyPathsMet,
                obligations.RequiredHappyPaths,
                obligations.Rejections.ToList(),
                obligations.Missing.ToList()),
            TagUses(scope.Context, function.ReturnTags),
            [.. function.Params.Select(p => new DocParam(p.Name, p.Type.Format(), TagUses(scope.Context, p.Tags)))],
            effectiveRejects is null ? null : string.Join(" | ", channels),
            channels,
            function.Capabilities.ToList(),
            Checks(scope.Context, function.Checks, "/functions/" + function.Name, aliasName: null),
            fulfills,
            Rule(scope, function, target),
            verifications,
            foralls,
            credit is null ? null : new DocCallerRows(credit.Summary, credit.Quotes.ToList()));
    }

    private static DocRequirement Requirement(GovernanceViews.RequirementEntry entry, IReadOnlyList<DocModule> built) =>
        new(entry.Id, [.. entry.FulfilledBy.Select(anchor => new DocRequirementAnchor(
            anchor.Module,
            anchor.Kind switch
            {
                "function" => DocRequirementKind.Function,
                "verification" => DocRequirementKind.Verification,
                "transition" => DocRequirementKind.Transition,
                _ => throw new ArgumentOutOfRangeException(nameof(entry), anchor.Kind, "not a requirement anchor kind"),
            },
            anchor.Function.Length > 0 ? anchor.Function : null,
            anchor.Verification,
            anchor.Shape,
            anchor.TypeAlias,
            anchor.Transition,
            AnchorResult(anchor, built)))]);

    private static ClaimResult? AnchorResult(GovernanceViews.Anchor anchor, IReadOnlyList<DocModule> built)
    {
        if (anchor.Verification is not { } block)
            return null;
        var module = built.First(m => m.Name == anchor.Module);
        IEnumerable<(string Name, ClaimResult Result)> blocks =
            anchor.Function.Length > 0
                ? module.Functions.Where(f => f.Name == anchor.Function).SelectMany(f =>
                    f.Verifications.Select(v => (v.Name, v.Result)).Concat(f.ForallClaims.Select(c => (c.Name, c.Result))))
            : anchor.TypeAlias is { } alias
                ? module.Types.Where(t => t.Name == alias).SelectMany(t => t.Verifications.Select(v => (v.Name, v.Result)))
            : module.Shapes.Where(s => s.Name == anchor.Shape).Select(s => s.TransitionGraph)
                .Concat(module.Entities.Where(e => e.Name == anchor.Shape).Select(e => e.TransitionGraph))
                .Concat(module.Unions.Where(u => u.Name == anchor.Shape).Select(u => u.TransitionGraph))
                .OfType<DocTransitionGraph>().SelectMany(g =>
                    g.Verifications.Select(v => (v.Name, v.Result)).Concat(g.ForallClaims.Select(c => (c.Name, c.Result))));
        return blocks.First(b => b.Name == block).Result;
    }

    private static DocTagGovernance TagGovernance(GovernanceViews.TagEntry entry) =>
        new(entry.Name,
            [.. entry.DeclaredIn.Select(d => new DocTagDeclaration(d.Module, d.Propagates, d.Blocks.ToList()))],
            [.. entry.AppliedTo.Select(site => new DocTagApplicationSite(
                site.Module,
                site.Target switch
                {
                    "field" => DocTagTarget.Field,
                    "variantField" => DocTagTarget.VariantField,
                    "param" => DocTagTarget.Param,
                    "return" => DocTagTarget.Return,
                    "shape" => DocTagTarget.Shape,
                    "entity" => DocTagTarget.Entity,
                    "assertion" => DocTagTarget.Assertion,
                    _ => throw new ArgumentOutOfRangeException(nameof(entry), site.Target, "not a tag application target"),
                },
                site.Owner,
                site.Field))],
            entry.PropagatesThrough.ToList());

    private static void CheckTrackers(Context context, IEnumerable<string> ids, SourceLocation location, List<Diagnostic> diagnostics)
    {
        var trackers = context.Config.Trackers;
        foreach (var id in ids)
        {
            if (!string.Equals(TrackerLinkSubstitution.Apply(id, trackers), id, StringComparison.Ordinal))
                continue;
            if (TrackerLinkSubstitution.LooksLikeTrackerRef(id, out var prefix) && !trackers.ContainsKey(prefix!))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.FulfillsUnknownTracker,
                    $"Fulfills reference '{id}' uses prefix '{prefix}' but no tracker is configured for it. " +
                    $"Add a '{prefix}' entry to the 'trackers' map in trulic.json to enable linking.",
                    DiagnosticSeverity.Warning,
                    location));
            }
        }
    }
}
