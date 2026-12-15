using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Docs;

public sealed record DocRunFacts
{
    public DocClaimRun? Claims { get; init; }

    public IReadOnlyDictionary<string, DocModuleBadge>? ModuleBadges { get; init; }

    public IReadOnlyList<ModuleTrustEntry>? BuildTrust { get; init; }

    public IReadOnlyDictionary<string, DocCallerCredit>? CallerCredit { get; init; }

    public IReadOnlyDictionary<string, DocOwnerFigures>? OwnerFigures { get; init; }

    public DocEvidenceReport? Evidence { get; init; }

    public DocBuildStatus? BuildStatus { get; init; }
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
        ISet<string>? linkable = null,
        IReadOnlyDictionary<ModuleDecl, SyntaxTree>? syntaxTrees = null) =>
        Build(modules, analysis is null ? DocInferredTypes.None : DocInferredTypes.From(analysis), analysis, config, run, documented, linkable, syntaxTrees);

    internal static DocBuild Build(
        IReadOnlyList<ModuleDecl> modules,
        DocInferredTypes inferred,
        TrulicProjectConfig? config,
        DocRunFacts? run) =>
        Build(modules, inferred, analysis: null, config, run, documented: null, linkable: null, syntaxTrees: null);

    private static DocBuild Build(
        IReadOnlyList<ModuleDecl> modules,
        DocInferredTypes inferred,
        AnalysisResult? analysis,
        TrulicProjectConfig? config,
        DocRunFacts? run,
        ISet<string>? documented,
        ISet<string>? linkable,
        IReadOnlyDictionary<ModuleDecl, SyntaxTree>? syntaxTrees)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var analysed = analysis ?? SemanticAnalyzer.Analyze(modules, config);
        var context = new Context(modules, inferred, DocOutcomeOwners.Complexities(analysed),
            HirOver(analysed, modules), config ?? TrulicProjectConfig.Empty, run ?? new DocRunFacts(), syntaxTrees);

        var diagnostics = new List<DocDiagnostic>();
        var built = new List<DocModule>();
        foreach (var module in context.Hir)
            built.Add(BuildModule(context, module, diagnostics));

        built = Relationships(context.Hir, built, context.HirOfDeclaring);
        var compiled = context.Hir;
        var pages = context.Hir;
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
            pages = [.. pages.Where(m => documented.Contains(m.Name))];
        }
        var system = new DocSystem(
            DocSystem.ArtifactVersion,
            DocSystem.ExactNumericModel,
            context.Run.Evidence?.Total(),
            built,
            ReferenceIndex(built),
            [.. GovernanceViews.BuildRequirements(pages, module => TransitionTargets.EnteredCasesOf(module.Analysis)).Select(entry => Requirement(entry, built))],
            // A tag a referenced project declares still propagates through this project's functions.
            [.. GovernanceViews.BuildTagGovernance(pages, compiled).Select(TagGovernance)],
            context.Config.Trackers)
        {
            Build = context.Run.BuildStatus,
        };
        return new DocBuild(system, diagnostics) { Linked = linked };
    }

    /// <summary>A documentation model for a failed build that produced no analyzable modules: diagnostics and
    /// unavailable modules alone.</summary>
    public static DocSystem FailedWithoutModel(DocBuildStatus status, TrulicProjectConfig? config = null)
    {
        if (status is null) throw new ArgumentNullException(nameof(status));
        return new DocSystem(
            DocSystem.ArtifactVersion,
            DocSystem.ExactNumericModel,
            Evidence: null,
            Modules: [],
            ReferenceIndex: [],
            Requirements: [],
            TagGovernance: [],
            Trackers: (config ?? TrulicProjectConfig.Empty).Trackers)
        {
            Build = status,
        };
    }

    private static List<DocReferenceEdge> ReferenceIndex(IEnumerable<DocModule> built) =>
    [
        .. built.SelectMany(m => m.DeclarationLinks).Where(d => d.UsedBy.Count > 0)
            .OrderBy(d => d.Target.Module, StringComparer.Ordinal).ThenBy(d => d.Target.Kind, StringComparer.Ordinal)
            .ThenBy(d => d.Target.Name, StringComparer.Ordinal)
            .Select(d => new DocReferenceEdge(d.Target.Module, d.Target.Name, d.UsedBy, d.Target.Kind)),
    ];

    /// <summary>The typed IR the pages read for <paramref name="modules"/>.</summary>
    private static IReadOnlyList<BoundModule> HirOver(AnalysisResult analysis, IReadOnlyList<ModuleDecl> modules)
    {
        var inputs = analysis.Inputs ?? analysis.Modules;
        var analysed = inputs.Count == modules.Count && inputs.Select((module, i) => ReferenceEquals(module, modules[i])).All(same => same);
        return analysed ? analysis.Hir : HirBinder.Bind(modules);
    }

    private sealed class Context
    {
        private readonly IReadOnlyList<ModuleDecl> _modules;
        private readonly Dictionary<ModuleDecl, BoundModule> _hirOf;
        private readonly IReadOnlyDictionary<ModuleDecl, SyntaxTree>? _syntaxTrees;

        public Context(
            IReadOnlyList<ModuleDecl> modules, DocInferredTypes inferred, IReadOnlyDictionary<string, int> complexities,
            IReadOnlyList<BoundModule> hir, TrulicProjectConfig config, DocRunFacts run,
            IReadOnlyDictionary<ModuleDecl, SyntaxTree>? syntaxTrees)
        {
            _modules = modules;
            _syntaxTrees = syntaxTrees;
            _hirOf = new Dictionary<ModuleDecl, BoundModule>(ModuleIdentity.Instance);
            for (var i = 0; i < modules.Count; i++)
                if (!_hirOf.ContainsKey(modules[i]))
                    _hirOf[modules[i]] = hir[i];
            Hir = [.. modules.Select(module => _hirOf[module])];
            Complexities = complexities;
            Config = config;
            Run = run;
            Inferred = inferred;
            ExternTaint = ExternTaintAnalyzer.Analyze(modules);
            RedactingTagNames = DocRedaction.CollectRedactingTagNames(Hir);
            TaggedFields = DocTaggedFields.Of(Hir, RedactingTagNames);
            RejectionErrors = inferred.RejectionErrors(Hir);
            RedactingFunctions = RedactingReturns(Hir, RedactingTagNames);
            ModuleLookup = ModuleVisibility.BuildModuleLookup(modules);
        }

        /// <summary>The typed IR of each module of the build, in its order, which every page, trust entry and
        /// relationship of the build reads.</summary>
        public IReadOnlyList<BoundModule> Hir { get; }

        public IReadOnlyDictionary<string, int> Complexities { get; }
        public TrulicProjectConfig Config { get; }
        public DocRunFacts Run { get; }
        public DocInferredTypes Inferred { get; }

        public ExternTaintAnalyzer ExternTaint { get; }

        public HashSet<string> RedactingTagNames { get; }

        public DocTaggedFields TaggedFields { get; }

        public Func<BoundExpr, string?> RejectionErrors { get; }

        public HashSet<string> RedactingFunctions { get; }

        public IReadOnlyDictionary<string, ModuleDecl> ModuleLookup { get; }

        /// <summary>The typed IR of the module that declares <paramref name="declaration"/>, bound over this build's
        /// modules when the build holds no such module.</summary>
        public BoundModule HirOfDeclaring(BoundTypeDeclaration declaration) => HirOf(declaration.Module);

        /// <summary>The lossless syntax map for <paramref name="module"/>, or null when the module carries no syntax
        /// tree.</summary>
        public AstSyntaxMap? SyntaxMapOf(ModuleDecl module) =>
            (_syntaxTrees is not null && _syntaxTrees.TryGetValue(module, out var tree) ? tree : module.SyntaxTree)?.AstMap;

        private BoundModule HirOf(ModuleDecl module) =>
            _hirOf.TryGetValue(module, out var known) ? known : _hirOf[module] = HirBinder.Bind(module, _modules);

        /// <summary>The union a <c>transitions</c> block over a field of <paramref name="owner"/> moves, as the module
        /// that declares it binds it.</summary>
        public (BoundTypeDeclaration Declaration, BoundUnionDecl Union)? GovernedUnion(BoundRecordDecl owner, BoundModule module) =>
            TransitionSurface.GovernedUnion(owner, module.Syntax, ModuleLookup) is { } governed
            && HirOfDeclaring(governed).Node(governed.Declaration) is BoundUnionDecl union
                ? (governed, union)
                : null;

        private sealed class ModuleIdentity : IEqualityComparer<ModuleDecl>
        {
            public static readonly ModuleIdentity Instance = new();
            public bool Equals(ModuleDecl? x, ModuleDecl? y) => ReferenceEquals(x, y);
            public int GetHashCode(ModuleDecl obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }

    private sealed class ModuleScope(Context context, BoundModule hir)
    {
        private AstSyntaxMap? _syntaxMap;
        private bool _syntaxMapResolved;

        public Context Context { get; } = context;
        public BoundModule Hir { get; } = hir;
        public ModuleAnalysis Analysis => Hir.Analysis;
        public string Name => Hir.Name;

        public AstSyntaxMap? SyntaxMap
        {
            get
            {
                if (!_syntaxMapResolved)
                {
                    _syntaxMap = Context.SyntaxMapOf(Hir.Syntax);
                    _syntaxMapResolved = true;
                }
                return _syntaxMap;
            }
        }

        public string FormatExpression(BoundNode node, ISet<AstNode>? redacted) =>
            TryFormatSyntaxNode(node, FragmentKind.Expression, redacted)
            ?? Formatter.FormatExpression(BoundFragmentText.Expression(node, redacted, SyntaxMap));

        public string FormatPattern(BoundNode node, ISet<AstNode>? redacted) =>
            TryFormatSyntaxNode(node, FragmentKind.Pattern, redacted)
            ?? Formatter.FormatPattern(BoundFragmentText.Pattern(node, redacted, SyntaxMap));

        public string FormatBlock(BoundNode node, ISet<AstNode>? redacted) =>
            TryFormatSyntaxNode(node, FragmentKind.Block, redacted)
            ?? Formatter.FormatBlock(BoundFragmentText.Block(node, redacted, SyntaxMap));

        public string FormatArmBody(BoundNode node, ISet<AstNode>? redacted) =>
            TryFormatSyntaxNode(node, FragmentKind.ArmBody, redacted)
            ?? Formatter.FormatArmBody(BoundFragmentText.ArmBody(node, redacted, SyntaxMap));

        private string? TryFormatSyntaxNode(BoundNode node, FragmentKind kind, ISet<AstNode>? redacted)
        {
            if (SyntaxMap is not { } map || node.Synthesized)
                return null;
            var core = node is BoundExpr boundExpr ? HirBinder.Unwrap(boundExpr) : node;
            var target = kind == FragmentKind.ArmBody
                && core is BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } expr }
                && (map.NodeOf(node.Syntax) is null || map.IsDesugared(node.Syntax))
                    ? expr.Syntax
                    : node.Syntax;
            if (map.NodeOf(target) is not { } syntax || (map.IsDesugared(target) && !IsWholeSyntaxDesugaring(target, syntax)))
                return null;
            HashSet<SyntaxNode>? redactedSyntax = null;
            if (redacted is { Count: > 0 })
            {
                redactedSyntax = new HashSet<SyntaxNode>();
                foreach (var item in redacted)
                {
                    if (map.NodeOf(item) is not { } itemSyntax || (map.IsDesugared(item) && !IsWholeSyntaxDesugaring(item, itemSyntax)))
                        return null;
                    redactedSyntax.Add(itemSyntax);
                }
            }
            return Formatter.FormatNode(syntax, kind, redacted: redactedSyntax);
        }

        private static bool IsWholeSyntaxDesugaring(AstNode ast, SyntaxNode syntax) =>
            ast is BindingPattern && syntax.Kind == SyntaxKind.NamePattern;

        public Dictionary<BoundDecl, List<Diagnostic>> Diagnostics { get; } = new(SameSyntax.Instance);

        public List<Diagnostic> DiagnosticsOf(BoundDecl declaration)
        {
            if (!Diagnostics.TryGetValue(declaration, out var list))
                Diagnostics[declaration] = list = [];
            return list;
        }

        public string? TypeOf(BoundExpr value) => Context.Inferred.TypeOf(Name, value);

        public string? InferredOf(BoundExpr value) => Context.Inferred.InferredOf(Name, value);

        public string TargetOf(string declaration) => Name.Length == 0 ? declaration : Name + "." + declaration;
    }

    private static DocModule BuildModule(Context context, BoundModule module, List<DocDiagnostic> diagnostics)
    {
        var scope = new ModuleScope(context, module);
        var run = context.Run;
        var evidence = run.Evidence;
        var declarations = module.Declarations;

        // What the page calls each transition and fact owner on its declaration (#1382).
        var transitionNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            if (((declaration as BoundRecordDecl)?.Transitions ?? (declaration as BoundUnionDecl)?.Transitions) is not { } block)
                continue;
            var host = module.Name + "." + declaration.Name;
            foreach (var command in block.Entries)
                transitionNames.Add(block.CommandTarget(host, command), block.Entries.Count(entry => entry.Name == command.Name) > 1
                    ? $"{command.Name}({string.Join(", ", command.Parameters.Select(p => $"{p.Name}: {p.Type.Spelling}"))})"
                    : command.Name);
            foreach (var group in block.Handles)
                transitionNames.Add(BoundTransitions.FactTarget(host, group), group.Union.Spelling);
        }
        // Outcome owners and obligations are still read from the written module (#1651).
        var owners = DocOutcomeOwners.Of(module.Syntax, scope.Analysis).Select(owner =>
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
        var obligations = DocCallerCredit.ObligationsOf(module, run.CallerCredit);

        var built = new DocModule(
            module.Name,
            module.IsExtern,
            evidence is not null && evidence.Modules.TryGetValue(module.Name, out var total) ? total : null,
            owners,
            string.Equals(emitNamespace, module.Name, StringComparison.Ordinal) ? null : emitNamespace,
            module.ImplPaths.ToList(),
            module.Rationale?.Trim(),
            [.. module.Imports.Select(import => new DocImport(import.Module, import.Alias, import.Types.ToList()))],
            [.. module.DeclarationsOf<BoundTagDecl>().Select(tag => Tag(scope, tag))],
            [.. module.DeclarationsOf<BoundTypeAliasDecl>().Select(alias => TypeAlias(scope, alias))],
            [.. module.DeclarationsOf<BoundTraitDecl>().Select(trait => Trait(scope, trait))],
            [.. module.DeclarationsOf<BoundUnionDecl>().Select(union => Union(scope, union))],
            [.. module.DeclarationsOf<BoundEnumDecl>().Select(Enum)],
            [.. module.DeclarationsOf<BoundErrorDecl>().Select(error => Error(scope, error))],
            [.. module.DeclarationsOf<BoundShapeDecl>().Select(shape => Shape(scope, shape))],
            [.. module.DeclarationsOf<BoundEntityDecl>().Select(entity => Entity(scope, entity))],
            [.. module.DeclarationsOf<BoundFunctionDecl>().Select(function => Function(
                scope, function, obligations.TryGetValue(function.Name, out var owed) ? owed : null))],
            TrustReport.For(scope.Hir, context.ExternTaint, run.BuildTrust),
            // #407: a module the rollup leaves out declares no claim.
            run.ModuleBadges is null ? null
                : run.ModuleBadges.TryGetValue(module.Name, out var badge) ? badge : DocModuleBadge.NoClaims);

        foreach (var isPrivate in new[] { false, true })
            foreach (var kind in isPrivate ? PageKinds : PublicPageKinds)
                foreach (var declaration in declarations.Where(d => d.GetType() == kind
                             && (d.Visibility == Visibility.Private) == isPrivate))
                    if (scope.Diagnostics.TryGetValue(declaration, out var found))
                        diagnostics.AddRange(found.Select(diagnostic => new DocDiagnostic(module.Name, diagnostic)));

        return built;
    }

    private static readonly Type[] PageKinds =
    [
        typeof(BoundTypeAliasDecl), typeof(BoundTraitDecl), typeof(BoundUnionDecl), typeof(BoundEnumDecl),
        typeof(BoundErrorDecl), typeof(BoundShapeDecl), typeof(BoundEntityDecl), typeof(BoundFunctionDecl),
    ];

    private static readonly Type[] PublicPageKinds = [typeof(BoundFunctionDecl), .. PageKinds.Where(kind => kind != typeof(BoundFunctionDecl))];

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

    private static string? Docs(string? doc)
    {
        if (doc is null) return null;
        var cleaned = DocCommentNormalizer.Normalize(doc);
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static DocTagUse TagUse(ModuleScope scope, BoundTag tag) => new(tag.Name, scope.Context.TaggedFields.Spelled(tag, scope.SyntaxMap));

    private static List<DocTagUse> TagUses(ModuleScope scope, IReadOnlyList<BoundTag> tags) =>
        [.. tags.Select(tag => TagUse(scope, tag))];

    private static DocField Field(ModuleScope scope, BoundField field) =>
        new(field.Name, field.Type.Spelling, Docs(field.Doc), TagUses(scope, field.Tags));

    private static DocTag Tag(ModuleScope scope, BoundTagDecl tag) =>
        new(tag.Name, tag.Propagates, tag.Blocks.ToList(), [.. tag.Fields.Select(field => Field(scope, field))]);

    private static DocTrait Trait(ModuleScope scope, BoundTraitDecl trait) =>
        new(trait.Name, VisibilityOf(trait.Visibility), Docs(trait.Doc), [.. trait.Fields.Select(field => Field(scope, field))]);

    private static DocTypeAlias TypeAlias(ModuleScope scope, BoundTypeAliasDecl alias)
    {
        var target = CheckOwners.CheckTarget(scope.Name, alias.Name);
        var diagnostics = scope.DiagnosticsOf(alias);
        foreach (var block in alias.Verify)
            CheckTrackers(scope.Context, block.Fulfills, block.Location, diagnostics);
        return new DocTypeAlias(
            alias.Name,
            VisibilityOf(alias.Visibility),
            Docs(alias.Doc),
            alias.Base.Spelling,
            Checks(scope.Context, alias.Checks, "/types/" + alias.Name, alias.Name),
            [.. alias.Verify.Select(block => Verification(
                scope, block, new RowHost(target, alias.Name, VerifyEntryNaming.AliasEntryName, TransitionRows: false), redaction: null, notAllowed: null))]);
    }

    private static DocVariant Variant(ModuleScope scope, BoundVariant variant, bool injected) =>
        new(variant.Name, Docs(variant.Doc), [.. variant.Fields.Select(field => Field(scope, field))], injected);

    private static DocUnion Union(ModuleScope scope, BoundUnionDecl union)
    {
        var cases = union.TypeCases
            .Select(typeCase => new DocUnionCase(typeCase.CaseName, DocUnionCaseKind.Type, typeCase.Spelling, null, []))
            .Concat(union.Variants.Select(variant => new DocUnionCase(
                variant.Name, DocUnionCaseKind.Inline, null, Docs(variant.Doc), [.. variant.Fields.Select(field => Field(scope, field))])))
            .ToList();
        var (graph, coverage) = union.Transitions is { } transitions
            ? Transitions(scope, union, transitions, union, scope.Hir.TypeDeclarationOf(union), "/unions/" + union.Name, scope.TargetOf(union.Name), owner: null)
            : (null, null);
        return new DocUnion(
            union.Name,
            VisibilityOf(union.Visibility),
            Docs(union.Doc),
            union.TypeParameters.ToList(),
            [.. union.Variants.Select(variant => Variant(scope, variant, injected: false))],
            cases,
            graph,
            coverage);
    }

    private static DocEnumeration Enum(BoundEnumDecl en) =>
        new(en.Name, VisibilityOf(en.Visibility), Docs(en.Doc),
            [.. en.Members.Select(member => new DocEnumMember(member.Name, Docs(member.Doc), member.Value, member.Alias))]);

    private static DocError Error(ModuleScope scope, BoundErrorDecl error)
    {
        var declared = new HashSet<string>(error.Variants.Select(v => v.Name), StringComparer.Ordinal);
        return new DocError(
            error.Name,
            VisibilityOf(error.Visibility),
            Docs(error.Doc),
            [.. scope.Hir.EffectiveVariantsOf(error).Select(variant => Variant(scope, variant, injected: !declared.Contains(variant.Name)))]);
    }

    private static DocShape Shape(ModuleScope scope, BoundShapeDecl shape)
    {
        var (graph, coverage) = shape.Transitions is { } transitions
            ? HostTransitions(scope, shape, transitions, "/shapes/" + shape.Name)
            : (null, null);
        return new DocShape(
            shape.Name,
            VisibilityOf(shape.Visibility),
            Docs(shape.Doc),
            shape.TypeParameters.ToList(),
            [.. shape.Traits.Select(t => t.Spelling)],
            TagUses(scope, shape.Tags),
            [.. shape.Fields.Select(field => Field(scope, field))],
            Checks(scope.Context, shape.Checks, "/shapes/" + shape.Name, shape.Name),
            ImplementBlocks(shape.Implementations),
            [.. shape.Examples.Select(example => Example(scope, example, shape.Fields))],
            graph,
            coverage);
    }

    private static DocEntity Entity(ModuleScope scope, BoundEntityDecl entity)
    {
        var (graph, coverage) = entity.Transitions is { } transitions
            ? HostTransitions(scope, entity, transitions, "/entities/" + entity.Name)
            : (null, null);
        return new DocEntity(
            entity.Name,
            VisibilityOf(entity.Visibility),
            Docs(entity.Doc),
            entity.TypeParameters.ToList(),
            [.. entity.Traits.Select(t => t.Spelling)],
            TagUses(scope, entity.Tags),
            entity.Identity.ToList(),
            [.. entity.Fields.Select(field => Field(scope, field))],
            Checks(scope.Context, entity.Checks, "/entities/" + entity.Name, entity.Name),
            ImplementBlocks(entity.Implementations),
            [.. entity.Examples.Select(example => Example(scope, example, entity.Fields))],
            graph,
            coverage);
    }

    private static (DocTransitionGraph?, DocTransitionCoverage?) HostTransitions(
        ModuleScope scope, BoundRecordDecl host, BoundTransitions transitions, string anchorBase)
    {
        var governed = scope.Context.GovernedUnion(host, scope.Hir);
        return Transitions(scope, host, transitions, governed?.Union, governed?.Declaration, anchorBase, scope.TargetOf(host.Name),
            TransitionCoverage.UnionOwner(governed?.Declaration, governed?.Union));
    }

    private static List<DocImplementBlock> ImplementBlocks(IReadOnlyList<BoundImplementation> blocks) =>
        [.. blocks.Select(block => new DocImplementBlock(
            block.Trait,
            [.. block.Mappings.Select(m => new DocTraitMapping(m.TraitField, string.Join(".", m.Source)))]))];

    private static DocExample Example(ModuleScope scope, BoundExample example, IReadOnlyList<BoundField> fields)
    {
        var redacting = scope.Context.RedactingTagNames;
        var assignments = example.Fields.Select(assignment =>
        {
            var field = assignment.Path.Length > 0 ? fields.FirstOrDefault(f => f.Name == assignment.Path[0]) : null;
            var path = string.Join(".", assignment.Path);
            return field is not null && DocRedaction.ShouldRedact(field.Tags, redacting)
                ? new DocExampleAssignment(path, new DocValue.Redacted(), null)
                : new DocExampleAssignment(path,
                    scope.Context.TaggedFields.Disclosed(assignment.Value, syntaxMap: scope.SyntaxMap) is { } shown
                        ? new DocValue.Shown(shown, scope.TypeOf(assignment.Value))
                        : new DocValue.Redacted(),
                    scope.InferredOf(assignment.Value));
        }).ToList();
        return new DocExample(example.Name, example.Type?.Spelling, Docs(example.Doc), assignments);
    }

    private static DocFunction Function(ModuleScope scope, BoundFunctionDecl function, FunctionObligations? obligations)
    {
        var target = scope.TargetOf(function.Name);
        var diagnostics = scope.DiagnosticsOf(function);
        var run = scope.Context.Run;
        var redaction = new RowRedaction(
            row => DocRowDisclosure.RedactedInputs(function, scope.Context.RedactingTagNames, row),
            DocRowDisclosure.RedactsResult(function, scope.Context.RedactingTagNames));

        var effectiveRejects = function.EffectiveRejectsType;
        var channels = effectiveRejects is null ? []
            : function.IsExtern ? [effectiveRejects.Spelling]
            : function.Rejects.Select(c => c.Spelling).ToList();

        var fulfills = function.Fulfills
            .Concat(function.Verify.SelectMany(v => v.Fulfills))
            .Concat(function.Forall.SelectMany(p => p.Fulfills))
            .Distinct()
            .ToList();
        CheckTrackers(scope.Context, fulfills, function.Location, diagnostics);

        var verifications = function.Verify.Select(block =>
        {
            CheckTrackers(scope.Context, block.Fulfills, block.Location, diagnostics);
            return Verification(scope, block, new RowHost(target, function.Name, VerifyEntryNaming.EntryName, TransitionRows: false), redaction, notAllowed: null);
        }).ToList();
        var foralls = function.Forall.Select(block =>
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
            function.ReturnType.Spelling,
            obligations is null ? null : new DocObligations(
                obligations.DocumentationSummary,
                obligations.HappyPathsMet,
                obligations.RequiredHappyPaths,
                obligations.Rejections.ToList(),
                obligations.Missing.ToList()),
            TagUses(scope, function.ReturnTags),
            [.. function.Parameters.Select(p => new DocParam(p.Name, p.Type.Spelling, TagUses(scope, p.Tags)))],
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

    /// <summary>HIR-based fallback spelling when a module carries no lossless syntax map or holds a synthesized
    /// or desugared node that <see cref="ModuleScope"/> declines.</summary>
    private static class BoundFragmentText
    {
        private const int PostfixLevel = 100;

        public static string Expression(BoundNode node, ISet<AstNode>? redacted, AstSyntaxMap? map) => Expr(node, redacted, map);

        public static string Pattern(BoundNode node, ISet<AstNode>? redacted, AstSyntaxMap? map) => PatternText(node, redacted, map);

        public static string Block(BoundNode node, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            var core = node is BoundExpr expr ? HirBinder.Unwrap(expr) : node;
            return core is BoundBlock block ? BlockText(block, redacted, map) : Expr(core, redacted, map);
        }

        public static string ArmBody(BoundNode node, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            var core = node is BoundExpr expr ? HirBinder.Unwrap(expr) : node;
            return core switch
            {
                BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } result } => Expr(result, redacted, map),
                BoundBlock { Form: BoundBlockForm.Statement, Statements.Length: 1 } single =>
                    Statement(single.Statements[0], semicolon: false, redacted, map),
                BoundBlock block => BlockText(block, redacted, map),
                BoundStmt stmt => Statement(stmt, semicolon: false, redacted, map),
                _ => Expr(core, redacted, map),
            };
        }

        private static bool IsRedacted(BoundNode node, ISet<AstNode>? redacted) =>
            redacted is not null
            && !node.Synthesized
            && (redacted.Contains(node.Syntax)
                || node is BoundExpr expr && redacted.Contains(HirBinder.Unwrap(expr).Syntax));

        private static string BlockText(BoundBlock block, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            if (IsRedacted(block, redacted))
                return DocRedaction.Placeholder;
            var lines = new List<string>(block.Statements.Length + (block.Result is null ? 0 : 1));
            foreach (var stmt in block.Statements)
                lines.Add(Statement(stmt, semicolon: true, redacted, map));
            if (block.Result is not null)
                lines.Add(Expr(block.Result, redacted, map) + ";");
            return lines.Count == 0 ? "{ }" : "{\n" + string.Join("\n", lines) + "\n}";
        }

        private static string Statement(BoundStmt stmt, bool semicolon, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            var semi = semicolon ? ";" : "";
            if (IsRedacted(stmt, redacted))
                return DocRedaction.Placeholder + semi;
            return stmt switch
            {
                BoundLet let => "let " + let.Name + (let.Annotation is null ? "" : ": " + let.Annotation.Spelling)
                    + " = " + Expr(let.Value, redacted, map) + semi,
                BoundReturn ret => "return " + Expr(ret.Value, redacted, map) + semi,
                BoundReject rej => "reject " + Expr(rej.Error, redacted, map) + semi,
                BoundEmit emit => "emit " + Expr(emit.Event, redacted, map) + semi,
                BoundIf ifs => IfStatement(ifs, redacted, map),
                BoundExpressionStatement es => Expr(es.Expression, redacted, map) + semi,
                _ => DocBoundSpelling.Format(stmt, redacted, map) + semi,
            };
        }

        private static string IfStatement(BoundIf ifs, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            var text = "if (" + Expr(ifs.Condition, redacted, map) + ") " + BlockText(ifs.Then, redacted, map);
            if (ifs.Else is { } otherwise)
            {
                text += " else " + (otherwise.Statements.Length == 1 && otherwise.Result is null
                    && otherwise.Statements[0] is BoundIf elseIf && ViewOf(ifs, map) is IfStatementSyntax { IsElseIf: true }
                        ? IfStatement(elseIf, redacted, map)
                        : BlockText(otherwise, redacted, map));
            }
            return text;
        }

        private static string PatternText(BoundNode node, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            return node switch
            {
                BoundWildcardPattern => "_",
                BoundBinderPattern binder => binder.Name,
                BoundNonePattern => "None",
                BoundSomePattern some => ViewOf(some, map) is SomePatternSyntax { NoPayload: true }
                    ? "Some"
                    : "Some(" + PatternText(some.Value, redacted, map) + ")",
                BoundLiteralPattern literal => Expr(literal.Value, redacted, map),
                BoundComparisonPattern cmp => cmp.Operator + " " + ComparisonOperand(cmp.Operand, redacted, map),
                BoundEnumPattern en => QualifiedSpelling(en, map)
                    ?? (en.WrittenPath is { Count: > 0 } parts ? string.Join(".", parts) : en.Member),
                BoundVariantPattern variant => variant.Head is null
                    ? QualifiedSpelling(variant, map)
                        ?? (variant.WrittenPath is { Count: > 0 } parts ? string.Join(".", parts) : variant.Variant)
                    : Expr(variant.Head, redacted, map) + "(" + string.Join(", ", variant.Payload.Select(p => PatternText(p, redacted, map))) + ")",
                BoundRecordPattern record =>
                    (record.Head is null ? "" : record.Head.Spelling + " ") + RecordPatternFields(record, redacted, map),
                BoundAsPattern asPattern => asPattern.Inner switch
                {
                    BoundVariantPattern { Head: { } head } v =>
                        Expr(head, redacted, map) + " " + asPattern.Name + "(" + string.Join(", ", v.Payload.Select(p => PatternText(p, redacted, map))) + ")",
                    BoundRecordPattern { Head: { } head } r =>
                        head.Spelling + " " + asPattern.Name + " " + RecordPatternFields(r, redacted, map),
                    _ => PatternText(asPattern.Inner, redacted, map) + " " + asPattern.Name,
                },
                BoundTypeCasePattern typeCase => typeCase.CaseType.Spelling,
                BoundValuePattern value => Expr(value.Value, redacted, map),
                _ => Expr(node, redacted, map),
            };
        }

        private static string RecordPatternFields(BoundRecordPattern record, ISet<AstNode>? redacted, AstSyntaxMap? map) =>
            Delimited("{ ", " }", record.Fields.Select(f =>
                string.Join(".", f.Path) + ": " + PatternText(f.Pattern, redacted, map)),
                HasTrailingComma(record, map));

        private static string Expr(BoundNode node, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            var core = node is BoundExpr boundExpr ? HirBinder.Unwrap(boundExpr) : node;
            if (IsRedacted(core, redacted))
                return DocRedaction.Placeholder;
            return core switch
            {
                BoundLiteral lit => lit.Kind switch
                {
                    LiteralKind.String => TreeDocBuilder.Quote(lit.Value),
                    LiteralKind.None => "None",
                    _ => lit.Value,
                },
                BoundIt => "it",
                BoundFieldReference { SelfObject: { } self } field =>
                    (IsRedacted(self, redacted) ? DocRedaction.Placeholder : "self") + "." + field.Name,
                BoundFieldReference { WrittenWithSelf: true, Name: "self" } => "self",
                BoundFieldReference { WrittenWithSelf: true } field => "self." + field.Name,
                BoundReference reference => reference.Name,
                BoundPath path => QualifiedSpelling(path, map) ?? string.Join(".", path.Parts),
                BoundBinary binary => Binary(binary, redacted, map),
                BoundUnary unary => unary.Operator + Operand(unary.Operand, redacted, map),
                BoundRounded rounded => Operand(rounded.Operand, redacted, map) + " rounded " + rounded.Mode
                    + (rounded.Increment is not null
                        ? " by " + Expr(rounded.Increment, redacted, map)
                        : " to " + rounded.DecimalPlaces.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                BoundCall call => Operand(call.Callee, redacted, map)
                    + "(" + string.Join(", ", call.Arguments.Select(a => Expr(a, redacted, map))) + ")",
                BoundMemberAccess member => MemberAccess(member, redacted, map),
                BoundIndex index => Operand(index.Collection, redacted, map) + "[" + Expr(index.Index, redacted, map) + "]",
                BoundWith with => Operand(with.Base, redacted, map) + " with "
                    + Delimited("{ ", " }", with.Updates.Select(u => Expr(u, redacted, map)), HasTrailingComma(with, map)),
                BoundRecord record => (record.Bare || record.Written.Spelling.Length == 0 ? "" : record.Written.Spelling + " ")
                    + Delimited("{ ", " }", record.Fields.Select(f => Expr(f, redacted, map)), HasTrailingComma(record, map)),
                BoundMap mapExpr => (mapExpr.Written.Spelling.Length == 0 ? "" : mapExpr.Written.Spelling + " ")
                    + Delimited("{ ", " }", mapExpr.Entries.Select(e => Expr(e, redacted, map)), HasTrailingComma(mapExpr, map)),
                BoundSome some => "Some(" + Expr(some.Value, redacted, map) + ")",
                BoundNone => "None",
                BoundConditional ife => "if (" + Expr(ife.Condition, redacted, map) + ") { " + Expr(ife.Then, redacted, map)
                    + (ViewOf(ife, map) is IfExpressionSyntax { IsElseIf: true }
                        ? " } else " + Expr(ife.Else, redacted, map)
                        : " } else { " + Expr(ife.Else, redacted, map) + " }"),
                BoundList list => Delimited("[", "]", list.Elements.Select(e => Expr(e, redacted, map)), HasTrailingComma(list, map)),
                BoundLambda lambda => lambda.Parameter + " => " + Expr(lambda.Body, redacted, map),
                BoundMatch match => "match " + Expr(match.Subject, redacted, map) + " {\n"
                    + string.Join("\n", match.Arms.Select(a => MatchArm(a, redacted, map))) + "\n}",
                BoundTable table => "table (" + string.Join(", ", table.Inputs.Select(i => Expr(i, redacted, map))) + ") {\n"
                    + string.Join("\n", table.Rows.Select(r => TableRow(r, redacted, map))) + "\n}",
                BoundFieldInit fa => (fa.Key is { } key ? Expr(key, redacted, map) : string.Join(".", fa.Path)) + ": " + Expr(fa.Value, redacted, map),
                BoundIndexedFieldUpdate ifa => string.Join(".", ifa.Segments.Select(s =>
                    s.Index is null ? s.Field : s.Field + "[" + Expr(s.Index, redacted, map) + "]")) + ": " + Expr(ifa.Value, redacted, map),
                BoundBlock block => BlockText(block, redacted, map),
                BoundPattern pattern => PatternText(pattern, redacted, map),
                _ => DocBoundSpelling.Format(core, redacted, map),
            };
        }

        private static string MatchArm(BoundMatchArm arm, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            var guard = arm.Guard is null ? "" : " when " + Expr(arm.Guard, redacted, map);
            return PatternText(arm.Pattern, redacted, map) + guard + " => " + ArmBody(arm.Body, redacted, map);
        }

        private static string TableRow(BoundTableRow row, ISet<AstNode>? redacted, AstSyntaxMap? map) =>
            "(" + string.Join(", ", row.Patterns.Select(p => PatternText(p, redacted, map))) + ") => " + Expr(row.Result, redacted, map);

        private static string MemberAccess(BoundMemberAccess m, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            var obj = HirBinder.Unwrap(m.Object);
            var objText = !IsRedacted(m.Object, redacted)
                && ViewOf(m, map) is MemberAccessExpressionSyntax or MemberAccessPatternSyntax
                && (obj is BoundReference { SelfObject: null, Name: var objName } && Syntax.Parsing.Parser.StartsAQualifiedName(objName)
                    || obj is BoundPath)
                ? "(" + Expr(m.Object, redacted, map) + ")"
                : Operand(m.Object, redacted, map);
            return objText + "." + m.Member;
        }

        private static SyntaxView? ViewOf(BoundNode node, AstSyntaxMap? map) =>
            map is not null && !node.Synthesized && map.NodeOf(node.Syntax) is { } syntax
                ? SyntaxView.Of(syntax)
                : null;

        private static string? QualifiedSpelling(BoundNode node, AstSyntaxMap? map) => ViewOf(node, map) switch
        {
            QualifiedNameExpressionSyntax q => q.Spelling(),
            CasePatternSyntax c => c.Spelling(),
            _ => null,
        };

        private static bool HasTrailingComma(BoundNode node, AstSyntaxMap? map) => ViewOf(node, map) switch
        {
            ConstructExpressionSyntax c => c.TrailingComma,
            RecordPatternSyntax r => r.TrailingComma,
            BoundCasePatternSyntax b => b.TrailingComma,
            WithExpressionSyntax w => w.TrailingComma,
            ListExpressionSyntax l => l.TrailingComma,
            ListPatternSyntax l => l.TrailingComma,
            _ => false,
        };

        private static string Binary(BoundBinary b, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            var p = Precedence(b.Operator);
            var leftNode = HirBinder.Unwrap(b.Left);
            var rightNode = HirBinder.Unwrap(b.Right);
            var leftRedacted = IsRedacted(b.Left, redacted);
            var rightRedacted = IsRedacted(b.Right, redacted);
            var left = !leftRedacted && (Prec(leftNode) < p || IsBlockBodied(leftNode) || leftNode is BoundRounded && b.Operator is "+" or "-");
            var right = !rightRedacted && (Prec(rightNode) <= p || IsBlockBodied(rightNode) || rightNode is BoundRounded && b.Operator is "+" or "-");
            return Parenthesized(b.Left, left, redacted, map) + " " + b.Operator + " " + Parenthesized(b.Right, right, redacted, map);
        }

        private static string Operand(BoundExpr node, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            var unwrapped = HirBinder.Unwrap(node);
            return Parenthesized(node, Prec(unwrapped) < PostfixLevel || IsBlockBodied(unwrapped), redacted, map);
        }

        private static string ComparisonOperand(BoundExpr node, ISet<AstNode>? redacted, AstSyntaxMap? map)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            var unwrapped = HirBinder.Unwrap(node);
            var isAtom = unwrapped is BoundReference or BoundPath or BoundRecord or BoundIt
                or BoundLiteral { Kind: not LiteralKind.None };
            return isAtom ? Expr(node, redacted, map) : "(" + Expr(node, redacted, map) + ")";
        }

        private static string Parenthesized(BoundNode node, bool parenthesize, ISet<AstNode>? redacted, AstSyntaxMap? map) =>
            parenthesize ? "(" + Expr(node, redacted, map) + ")" : Expr(node, redacted, map);

        private static string Delimited(string open, string close, IEnumerable<string> items, bool trailingComma) =>
            open + string.Join(", ", items) + (trailingComma ? "," : "") + close;

        private static bool IsBlockBodied(BoundNode node) => node is BoundConditional or BoundMatch or BoundTable;

        private static int Prec(BoundNode node) => node switch
        {
            BoundBinary b => Precedence(b.Operator),
            BoundUnary => 7,
            BoundRounded => 5,
            BoundWith or BoundLambda => 0,
            _ => PostfixLevel,
        };

        private static int Precedence(string op) => op switch
        {
            "||" => 1,
            "&&" => 2,
            "==" or "!=" => 3,
            "<" or "<=" or ">" or ">=" => 4,
            "+" or "-" => 5,
            _ => 6,
        };
    }
}
