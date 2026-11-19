using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Docs;

/// <summary>What a build measured for the docs. Each part is null when the build did not measure it.</summary>
public sealed record DocRunFacts
{
    /// <summary>What the build's run answered for each claim; null when the build ran no claims.</summary>
    public DocClaimRun? Claims { get; init; }

    /// <summary>The module rollup: the badge of each module that declares a claim (#407, #787).</summary>
    public IReadOnlyDictionary<string, DocModuleBadge>? ModuleBadges { get; init; }

    /// <summary>The trust entries only a build knows.</summary>
    public IReadOnlyList<ModuleTrustEntry>? BuildTrust { get; init; }

    /// <summary>The callers' rows that took each function's outcomes, keyed by <c>Module.Function</c>.</summary>
    public IReadOnlyDictionary<string, DocCallerCredit>? CallerCredit { get; init; }

    /// <summary>The measured lines and outcomes of each outcome owner.</summary>
    public IReadOnlyDictionary<string, DocOwnerFigures>? OwnerFigures { get; init; }

    /// <summary>The measured coverage and mutation evidence.</summary>
    public DocEvidenceReport? Evidence { get; init; }
}

/// <summary>
/// What a run answered for the claims of a system, keyed by
/// <see cref="DocVerificationStatus.KeyFor"/>. A claim the run declares and
/// <see cref="Results"/> does not hold got no result.
/// </summary>
/// <param name="Results">The result of each answered claim under its <see cref="DocVerificationStatus.Verify"/> or <see cref="DocVerificationStatus.Forall"/> key.</param>
/// <param name="UncertifiedArrows">The arrows whose chain the solver could not state (#744), each under its <see cref="DocVerificationStatus.Arrow"/> key.</param>
public sealed record DocClaimRun(
    IReadOnlyDictionary<string, ClaimResult> Results,
    IReadOnlyCollection<string> UncertifiedArrows);

/// <summary>A diagnostic the docs found in a module's source.</summary>
public sealed record DocDiagnostic(string Module, Diagnostic Diagnostic);

/// <summary>The doc model of a system, and the diagnostics building it found.</summary>
public sealed record DocBuild(DocSystem System, IReadOnlyList<DocDiagnostic> Diagnostics);

/// <summary>
/// Builds the <see cref="DocSystem"/> of a system from its modules, once per
/// build (#1381). It owns every fact a docs format shows: the badges,
/// redaction (ADR-0017), trust entries, obligations, evidence and transition
/// graphs, so each format renders the model and no format reads the AST.
/// It also reports what the docs find wrong in the source: an unknown
/// tracker prefix (<see cref="DiagnosticCodes.FulfillsUnknownTracker"/>) and a transition state that is not a case of
/// the governed union.
/// </summary>
public static partial class DocSystemBuilder
{
    /// <summary>Builds the model of <paramref name="modules"/>.</summary>
    /// <param name="modules">Every module of the system.</param>
    /// <param name="analysis">The analysis, which gives each row and example value its type and each outcome
    /// owner its complexity; null renders no types, and the build analyzes the modules for the complexities.</param>
    /// <param name="config">The system's <c>trulic.json</c>, for the namespace prefix and the trackers.</param>
    /// <param name="run">What the build measured; null for a build that ran no claims.</param>
    public static DocBuild Build(
        IReadOnlyList<ModuleDecl> modules,
        AnalysisResult? analysis = null,
        TrulicProjectConfig? config = null,
        DocRunFacts? run = null) =>
        Build(modules, analysis is null ? DocInferredTypes.None : DocInferredTypes.From(analysis), analysis, config, run);

    /// <summary>Builds the model with the types <paramref name="inferred"/> gives each row and example value.
    /// The modules are analyzed for each outcome owner's complexity.</summary>
    internal static DocBuild Build(
        IReadOnlyList<ModuleDecl> modules,
        DocInferredTypes inferred,
        TrulicProjectConfig? config,
        DocRunFacts? run) =>
        Build(modules, inferred, analysis: null, config, run);

    private static DocBuild Build(
        IReadOnlyList<ModuleDecl> modules,
        DocInferredTypes inferred,
        AnalysisResult? analysis,
        TrulicProjectConfig? config,
        DocRunFacts? run)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var context = new Context(modules, inferred,
            DocOutcomeOwners.Complexities(analysis ?? SemanticAnalyzer.Analyze(modules, config)),
            config ?? TrulicProjectConfig.Empty, run ?? new DocRunFacts());
        // ADR-0017, review N20: a row's literal reads its tagged fields as the
        // placeholder, in every section that writes a row.
        using var taggedFields = DocTaggedFields.Use(DocTaggedFields.Of(modules, context.RedactingTagNames));
        using var rejections = DocRejections.Use(inferred.RejectionErrors(modules));

        var diagnostics = new List<DocDiagnostic>();
        var built = new List<DocModule>();
        foreach (var module in modules)
            built.Add(BuildModule(context, module, diagnostics));

        built = Relationships(modules, built);
        var system = new DocSystem(
            DocSystem.ArtifactVersion,
            DocSystem.ExactNumericModel,
            context.Run.Evidence?.Total(),
            built,
            [.. built.SelectMany(m => m.DeclarationLinks).Where(d => d.UsedBy.Count > 0)
                .OrderBy(d => d.Target.Module, StringComparer.Ordinal).ThenBy(d => d.Target.Kind, StringComparer.Ordinal)
                .ThenBy(d => d.Target.Name, StringComparer.Ordinal)
                .Select(d => new DocReferenceEdge(d.Target.Module, d.Target.Name, d.UsedBy, d.Target.Kind))],
            [.. GovernanceViews.BuildRequirements(modules).Select(entry => Requirement(entry, built))],
            [.. GovernanceViews.BuildTagGovernance(modules).Select(TagGovernance)],
            context.Config.Trackers);
        return new DocBuild(system, diagnostics);
    }

    /// <summary>What every module of one build shares.</summary>
    private sealed class Context(
        IReadOnlyList<ModuleDecl> modules, DocInferredTypes inferred, IReadOnlyDictionary<string, int> complexities,
        TrulicProjectConfig config, DocRunFacts run)
    {
        public IReadOnlyList<ModuleDecl> Modules { get; } = modules;

        /// <summary>Each outcome owner's complexity, measured on the rewritten tree (<see cref="DocOutcomeOwners.Complexities"/>).</summary>
        public IReadOnlyDictionary<string, int> Complexities { get; } = complexities;
        public TrulicProjectConfig Config { get; } = config;
        public DocRunFacts Run { get; } = run;
        public DocInferredTypes Inferred { get; } = inferred;

        /// <summary>Cross-module extern reach, computed once (#280).</summary>
        public ExternTaintAnalyzer ExternTaint { get; } = ExternTaintAnalyzer.Analyze(modules);

        /// <summary>The variants code generation adds to an error an extern rejects with (#380).</summary>
        public HashSet<(string Module, string Name)> Injected { get; } = ExternContracts.InjectedErrors(modules);

        /// <summary>Tags whose values never reach a page (#406, ADR-0017), across the whole system.</summary>
        public HashSet<string> RedactingTagNames { get; } = DocRedaction.CollectRedactingTagNames(modules);

        /// <summary>The names of the functions whose return carries a redacting tag, across the whole system.</summary>
        public HashSet<string> RedactingFunctions { get; } = RedactingReturns(modules, DocRedaction.CollectRedactingTagNames(modules));

        /// <summary>A field machine's states resolve through the module's imports, as the generated <c>IsTerminal</c> resolves them.</summary>
        public IReadOnlyDictionary<string, ModuleDecl> ModuleLookup { get; } = CSharpEmitter.BuildModuleLookup(modules);
    }

    /// <summary>What the declarations of one module share.</summary>
    private sealed class ModuleScope(Context context, ModuleDecl module, ModuleAnalysis analysis)
    {
        public Context Context { get; } = context;
        public ModuleDecl Module { get; } = module;
        public ModuleAnalysis Analysis { get; } = analysis;
        public string Name => Module.Name;

        /// <summary>The diagnostics of each declaration, gathered while it is built.</summary>
        public Dictionary<AstNode, List<Diagnostic>> Diagnostics { get; } = new(ByReference.Instance);

        public List<Diagnostic> DiagnosticsOf(AstNode declaration)
        {
            if (!Diagnostics.TryGetValue(declaration, out var list))
                Diagnostics[declaration] = list = [];
            return list;
        }

        public string? TypeOf(AstNode value) => Context.Inferred.TypeOf(Name, value);

        public string? InferredOf(AstNode value) => Context.Inferred.InferredOf(Name, value);

        /// <summary>The status-map key's owner for a claim on a declaration: the
        /// verification driver files those rows under <c>Module.Decl</c>.</summary>
        public string TargetOf(string declaration) => Name.Length == 0 ? declaration : Name + "." + declaration;

        /// <summary>The arguments of <paramref name="call"/> the docs hide
        /// (<see cref="DocRowDisclosure.ProtectedArguments"/>).</summary>
        public List<int>? ProtectedArguments(CallExpr call) =>
            DocRowDisclosure.ProtectedArguments(call, Analysis, Context.RedactingTagNames);
    }

    private static DocModule BuildModule(Context context, ModuleDecl module, List<DocDiagnostic> diagnostics)
    {
        var scope = new ModuleScope(context, module, ModuleAnalysis.Build(module, context.Modules));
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

        var emitNamespace = EmitNamespaceResolver.Resolve(module, context.Config);
        var obligations = DocCallerCredit.ObligationsOf(module, context.Modules, run.CallerCredit);

        var built = new DocModule(
            module.Name,
            module.IsExtern,
            evidence is not null && evidence.Modules.TryGetValue(module.Name, out var total) ? total : null,
            owners,
            string.Equals(emitNamespace, module.Name, StringComparison.Ordinal) ? null : emitNamespace,
            module.ImplPaths.ToList(),
            module.Rationale?.Text.Trim(),
            [.. module.Imports.Select(import => new DocImport(import.ModulePath, import.Alias, import.TypeList.ToList()))],
            [.. declarations.OfType<TagDecl>().Select(Tag)],
            [.. declarations.OfType<TypeAliasDecl>().Select(alias => TypeAlias(scope, alias))],
            [.. declarations.OfType<TraitDecl>().Select(Trait)],
            [.. declarations.OfType<UnionDecl>().Select(union => Union(scope, union))],
            [.. declarations.OfType<EnumDecl>().Select(Enum)],
            [.. declarations.OfType<ErrorDecl>().Select(error => Error(scope, error))],
            [.. declarations.OfType<ShapeDecl>().Select(shape => Shape(scope, shape))],
            [.. declarations.OfType<EntityDecl>().Select(entity => Entity(scope, entity))],
            [.. declarations.OfType<FunctionDecl>().Select(function => Function(
                scope, function, obligations.TryGetValue(function.Name, out var owed) ? owed : null))],
            TrustReport.For(module, context.Modules, context.ExternTaint, run.BuildTrust),
            // #407: a module the rollup leaves out declares no claim.
            run.ModuleBadges is null ? null
                : run.ModuleBadges.TryGetValue(module.Name, out var badge) ? badge : DocModuleBadge.NoClaims);

        // The diagnostics in the order the module's page shows its
        // declarations: the public ones kind by kind, then the private ones.
        foreach (var isPrivate in new[] { false, true })
            foreach (var kind in isPrivate ? PageKinds : PublicPageKinds)
                foreach (var declaration in declarations.Where(d => d.GetType() == kind
                             && (VisibilityRules.Of(d) == Visibility.Private) == isPrivate))
                    if (scope.Diagnostics.TryGetValue(declaration, out var found))
                        diagnostics.AddRange(found.Select(diagnostic => new DocDiagnostic(module.Name, diagnostic)));

        return built;
    }

    /// <summary>Compares declarations by reference: two records that read the
    /// same are still two declarations.</summary>
    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>The declaration kinds in the order a module page lists its private ones.</summary>
    private static readonly Type[] PageKinds =
    [
        typeof(TypeAliasDecl), typeof(TraitDecl), typeof(UnionDecl), typeof(EnumDecl),
        typeof(ErrorDecl), typeof(ShapeDecl), typeof(EntityDecl), typeof(FunctionDecl),
    ];

    /// <summary>The declaration kinds in the order a module page lists its
    /// public ones: the functions first, whose rules the declarations support (#1384).</summary>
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

    /// <summary>A doc comment as the docs show it, or null when there is none or it holds no text.</summary>
    private static string? Docs(DocComment? doc)
    {
        if (doc is null) return null;
        var cleaned = DocCommentNormalizer.Normalize(doc.Text);
        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>A tag as applied, its arguments at tagged fields of the tag
    /// read as the placeholder (ADR-0017).</summary>
    private static DocTagUse TagUse(TagApplication tag) =>
        new(tag.Name, TrulicExpressionFormatter.FormatTag(DocTaggedFields.Current?.Redact(tag) ?? tag));

    private static List<DocTagUse> TagUses(IReadOnlyList<TagApplication> tags) => [.. tags.Select(TagUse)];

    private static DocField Field(FieldDecl field) =>
        new(field.Name, field.Type.Format(), Docs(field.Doc), TagUses(field.Tags));

    private static DocTag Tag(TagDecl tag) =>
        new(tag.Name, tag.Propagates, tag.Blocks.ToList(), [.. tag.Fields.Select(Field)]);

    private static DocTrait Trait(TraitDecl trait) =>
        new(trait.Name, VisibilityOf(trait.Visibility), Docs(trait.Doc), [.. trait.Fields.Select(Field)]);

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
            Checks(alias.Checks, "/types/" + alias.Name, alias.Name),
            [.. alias.VerifyBlocks.Select(block => Verification(
                scope, block, new RowHost(target, alias.Name, VerifyEntryNaming.AliasEntryName, TransitionRows: false), redaction: null, notAllowed: null))]);
    }

    private static DocVariant Variant(UnionVariant variant, bool injected) =>
        new(variant.Name, Docs(variant.Doc), [.. variant.Fields.Select(Field)], injected);

    private static DocUnion Union(ModuleScope scope, UnionDecl union)
    {
        var cases = union.TypeCases
            .Select(typeCase => new DocUnionCase(UnionCases.NameOf(typeCase), DocUnionCaseKind.Type, typeCase.Format(), null, []))
            .Concat(union.Variants.Select(variant => new DocUnionCase(
                variant.Name, DocUnionCaseKind.Inline, null, Docs(variant.Doc), [.. variant.Fields.Select(Field)])))
            .ToList();
        var (graph, coverage) = union.Transitions is { } transitions
            ? Transitions(scope, union, transitions, union, "/unions/" + union.Name, scope.TargetOf(union.Name), owner: null)
            : (null, null);
        return new DocUnion(
            union.Name,
            VisibilityOf(union.Visibility),
            Docs(union.Doc),
            union.TypeParams.ToList(),
            [.. union.Variants.Select(variant => Variant(variant, injected: false))],
            cases,
            graph,
            coverage);
    }

    private static DocEnumeration Enum(EnumDecl en) =>
        new(en.Name, VisibilityOf(en.Visibility), Docs(en.Doc),
            [.. en.EffectiveDiscriminants().Select(pair => new DocEnumMember(pair.Member.Name, Docs(pair.Member.Doc), pair.Value, pair.Member.Alias))]);

    /// <summary>An error with its effective variants (#380): the declared ones
    /// and those code generation adds, marked, so the docs match the emitted type.</summary>
    private static DocError Error(ModuleScope scope, ErrorDecl error)
    {
        var declared = new HashSet<string>(error.Variants.Select(v => v.Name), StringComparer.Ordinal);
        var effective = ExternContracts.GetEffectiveErrorVariants(scope.Name, error.Name, error.Variants, scope.Context.Injected);
        return new DocError(
            error.Name,
            VisibilityOf(error.Visibility),
            Docs(error.Doc),
            [.. effective.Select(variant => Variant(variant, injected: !declared.Contains(variant.Name)))]);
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
            TagUses(shape.Tags),
            [.. shape.Fields.Select(Field)],
            Checks(shape.Checks, "/shapes/" + shape.Name, shape.Name),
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
            TagUses(entity.Tags),
            EntityIdentityAnalyzer.ResolveForCodeGen(entity).ToList(),
            [.. entity.Fields.Select(Field)],
            Checks(entity.Checks, "/entities/" + entity.Name, entity.Name),
            ImplementBlocks(entity.ImplementBlocks),
            [.. entity.Examples.Select(example => Example(scope, example, entity.Fields))],
            graph,
            coverage);
    }

    /// <summary>A shape's or an entity's block, over the union its field
    /// names, resolved through the module's imports.</summary>
    private static (DocTransitionGraph?, DocTransitionCoverage?) HostTransitions(
        ModuleScope scope, AstNode host, TransitionsBlock transitions, IReadOnlyList<FieldDecl> fields, string anchorBase, string name)
    {
        var lookup = scope.Context.ModuleLookup;
        var statusUnion = TransitionEmitter.GovernedUnion(fields, transitions, scope.Module, lookup)
            // The union is out of reach (an unreferenced module): a block with
            // no states, which validates nothing.
            ?? new UnionDecl("__unknown__", Array.Empty<string>(), Array.Empty<UnionVariant>(), null, transitions.Location);
        return Transitions(scope, host, transitions, statusUnion, anchorBase, scope.TargetOf(name),
            TransitionCoverage.UnionOwner(statusUnion, scope.Module, lookup));
    }

    private static List<DocImplementBlock> ImplementBlocks(IReadOnlyList<ImplementBlock> blocks) =>
        [.. blocks.Select(block => new DocImplementBlock(
            block.TraitName,
            [.. block.Mappings.Select(m => new DocTraitMapping(m.TraitField, string.Join(".", m.SourcePath)))]))];

    /// <summary>An example with its assignments. A value at a field that
    /// carries a redacting tag is left out and marked (#406, ADR-0017).</summary>
    private static DocExample Example(ModuleScope scope, ExampleBlock example, IReadOnlyList<FieldDecl> fields)
    {
        var redacting = scope.Context.RedactingTagNames;
        var assignments = example.Assignments.Select(assignment =>
        {
            var field = assignment.Path.Count > 0 ? fields.FirstOrDefault(f => f.Name == assignment.Path[0]) : null;
            var path = string.Join(".", assignment.Path);
            return field is not null && DocRedaction.ShouldRedact(field.Tags, redacting)
                ? new DocExampleAssignment(path, new DocValue.Redacted(), null)
                // A record the value builds reads its own tagged fields as
                // the placeholder (review N20), as a row's literal does.
                : new DocExampleAssignment(path,
                    Value(scope, DocTaggedFields.Current?.Redact(assignment.Value) ?? assignment.Value),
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
            assertion => DocRowDisclosure.RedactedInputs(function, scope.Context.RedactingTagNames, assertion, scope.Analysis.Typed.RowSlotOf),
            DocRowDisclosure.RedactsResult(function, scope.Context.RedactingTagNames));

        // #751: `rejects A | B` is a set of channels. An extern's effective
        // clause holds the one channel it injects too.
        var effectiveRejects = ExternContracts.GetEffectiveRejects(function);
        var channels = effectiveRejects is null ? []
            : function.Kind == FunctionKind.Extern ? [effectiveRejects.Format()]
            : function.RejectsChannels.Select(c => c.Format()).ToList();

        // Every reference the function and its claims fulfil, so one sweep
        // finds every claim it owns; each block keeps its own too.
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
            TagUses(function.ReturnTags),
            [.. function.Params.Select(p => new DocParam(p.Name, p.Type.Format(), TagUses(p.Tags)))],
            effectiveRejects is null ? null : string.Join(" | ", channels),
            channels,
            function.Capabilities.ToList(),
            Checks(function.Checks, "/functions/" + function.Name, aliasName: null),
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

    /// <summary>The result of the verify block a verification anchor names,
    /// read from the block the module already built; null for any other
    /// anchor.</summary>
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

    /// <summary>
    /// Reports each reference of <paramref name="ids"/> that looks like a
    /// tracker identifier (<c>PREFIX-digits</c>) whose prefix no tracker of
    /// <c>trulic.json</c> names (<see cref="DiagnosticCodes.FulfillsUnknownTracker"/>). A reference a template
    /// substitutes, and one that names no tracker, needs nothing.
    /// </summary>
    private static void CheckTrackers(Context context, IEnumerable<string> ids, SourceLocation location, List<Diagnostic> diagnostics)
    {
        var trackers = context.Config.Trackers;
        foreach (var id in ids)
        {
            // Compare by content: Regex.Replace returns a fresh string whenever
            // its evaluator runs, matched or not.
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
