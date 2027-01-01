using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr.Evaluation;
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
    public IReadOnlyDictionary<string, string>? SourceFiles { get; init; }

    internal IReadOnlyDictionary<string, string>? VerificationDefaults { get; init; }

    internal Func<BoundModule, DocModule, DocRedaction, IReadOnlyList<DocPolicyQuestion>>? PolicyQuestions { get; init; }

    public DocClaimRun? Claims { get; init; }

    public IReadOnlyDictionary<string, DocModuleBadge>? ModuleBadges { get; init; }

    public IReadOnlyList<ModuleTrustEntry>? BuildTrust { get; init; }

    public IReadOnlyDictionary<string, DocCallerCredit>? CallerCredit { get; init; }

    public IReadOnlyDictionary<string, DocOwnerFigures>? OwnerFigures { get; init; }

    /// <summary>The limits that the build found, by the full name of the rule.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<DocDiscoveredLimit>> Limits { get; init; } = new Dictionary<string, IReadOnlyList<DocDiscoveredLimit>>();

    public IReadOnlyDictionary<string, DocVerificationWork>? Work { get; init; }
    public DocEvidenceReport? Evidence { get; init; }

    internal IReadOnlyDictionary<string, DocWeakEvidence> WeakRules { get; init; } = new Dictionary<string, DocWeakEvidence>();

    public DocBuildStatus? BuildStatus { get; init; }

    internal bool HasEvidence => Claims is not null || ModuleBadges is not null || BuildTrust is not null
        || CallerCredit is not null || OwnerFigures is not null || Evidence is not null || Work is not null;

    /// <summary>The <see cref="DocSystemBuilder.SourceDigest"/> of the inputs to verification.</summary>
    public string? EvidenceRevision { get; init; }

    /// <summary>The settings of the build, or null for the settings of its <c>trulic.json</c>.</summary>
    public IReadOnlyList<EffectiveSetting>? Settings { get; init; }

    /// <summary>The <see cref="DocRevision.ImplDigest"/> of the build.</summary>
    public string? ImplDigest { get; init; }
    public string? ReviewDigest { get; init; }

    /// <summary>The <see cref="DocRevision.Toolchain"/> of the build.</summary>
    public string Toolchain { get; init; } = DocRevision.DevelopmentBuild;
}

public sealed record DocClaimRun(
    IReadOnlyDictionary<string, ClaimResult> Results,
    IReadOnlyCollection<string> UncertifiedArrows,
    IReadOnlyDictionary<(DocEvidenceReference Reference, int Line, int Column), DocRowRun> Rows);

public sealed record DocRowRun(ClaimResult Result, DocExecution Execution, string? Returned)
{
    internal DocStepObservation? Observation { get; init; }
    public IReadOnlyList<DocDelivery> Deliveries { get; init; } = [];
    public string? FlowTrace { get; init; }
}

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
        IReadOnlyList<ParsedModule> modules,
        AnalysisResult? analysis = null,
        TrulicProjectConfig? config = null,
        DocRunFacts? run = null,
        ISet<string>? documented = null,
        ISet<string>? linkable = null,
        IReadOnlyDictionary<ParsedModule, SyntaxTree>? syntaxTrees = null) =>
        Build(modules, analysis is null ? DocInferredTypes.None : DocInferredTypes.From(analysis), analysis, config, run, documented, linkable);

    internal static DocBuild Build(
        IReadOnlyList<ParsedModule> modules,
        DocInferredTypes inferred,
        TrulicProjectConfig? config,
        DocRunFacts? run) =>
        Build(modules, inferred, analysis: null, config, run, documented: null, linkable: null);

    private static DocBuild Build(
        IReadOnlyList<ParsedModule> modules,
        DocInferredTypes inferred,
        AnalysisResult? analysis,
        TrulicProjectConfig? config,
        DocRunFacts? run,
        ISet<string>? documented,
        ISet<string>? linkable)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var analysed = analysis ?? SemanticAnalyzer.Analyze(modules, config);
        var rawRun = run ?? new DocRunFacts();
        var revision = ComputeRevision(modules, rawRun.EvidenceRevision, rawRun.HasEvidence, rawRun.Toolchain, analysed.Analyses) with
        {
            ImplDigest = rawRun.ImplDigest,
            ReviewDigest = rawRun.ReviewDigest,
            Settings = [.. (rawRun.Settings ?? EffectiveSetting.Of(config ?? TrulicProjectConfig.Empty)).Select(setting => new DocSetting(null, setting.Name, setting.Value))],
        };
        var effectiveRun = revision.StaleEvidence
            ? new DocRunFacts { BuildStatus = rawRun.BuildStatus, EvidenceRevision = rawRun.EvidenceRevision, SourceFiles = rawRun.SourceFiles }
            : rawRun;
        var context = new Context(modules, inferred, DocOutcomeOwners.Complexities(analysed),
            HirOver(analysed, modules), config ?? TrulicProjectConfig.Empty, effectiveRun, analysed.Decisions, documented);

        var diagnostics = new List<DocDiagnostic>();
        var built = new List<DocModule>();
        foreach (var module in context.Hir)
            built.Add(BuildModule(context, module, diagnostics));

        built = Relationships(context, built, documented);
        if (effectiveRun is { Claims: not null, PolicyQuestions: { } questions })
        {
            for (var i = 0; i < built.Count; i++)
            {
                var page = built[i];
                if (documented?.Contains(page.Name) != false && !context.Withheld.Contains(page.Name))
                    built[i] = page with { PolicyQuestions = questions(context.Hir[i], page, context.Redaction) };
            }
        }
        var events = EventCases(context.Hir, built, documented);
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
            [.. GovernanceViews.BuildRequirements(pages, context.Redaction).Select(entry => Requirement(entry, built))],
            // A tag a referenced project declares still propagates through this project's functions.
            [.. GovernanceViews.BuildTagGovernance(pages).Select(TagGovernance)],
            context.Config.Trackers)
        {
            Build = context.Run.BuildStatus,
            Decisions = context.DecisionLog,
            Events = events,
            Revision = revision,
            Explanations = DocExplanations.English(built),
            Code = context.Code.All,
        };
        return new DocBuild(system, diagnostics) { Linked = linked };
    }

    /// <summary>The digest of the text of <paramref name="modules"/>. A checkout that writes its line ends as CRLF has
    /// the same digest.</summary>
    public static string SourceDigest(IReadOnlyList<ParsedModule> modules) =>
        Digest.OfParts(modules
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .Select(m => $"{m.Name}\n{(m.SyntaxTree?.Text ?? "").Replace("\r\n", "\n")}"));

    internal static DocRevision ComputeRevision(IReadOnlyList<ParsedModule> modules, string? evidenceRevision = null, bool hasEvidence = false,
        string toolchain = DocRevision.DevelopmentBuild, ModuleAnalysisSet? analyses = null)
    {
        var sourceDigest = SourceDigest(modules);
        var hashes = analyses is not null && analyses.Modules.Count == modules.Count
            && modules.All(m => analyses.TryFor(m) is not null)
            ? LogicHasher.ComputeTargetHashes(modules, analyses)
            : LogicHasher.ComputeTargetHashes(modules);
        var logicDigest = Digest.OfParts(hashes
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key}={kv.Value:x16}"));
        // Row coordinates and expectations can change without a change to the Logic Hash.
        var stale = (hasEvidence || evidenceRevision is not null)
            && !string.Equals(evidenceRevision, sourceDigest, StringComparison.OrdinalIgnoreCase);
        return new DocRevision(sourceDigest, logicDigest, toolchain, evidenceRevision, stale);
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
    private static IReadOnlyList<BoundModule> HirOver(AnalysisResult analysis, IReadOnlyList<ParsedModule> modules)
    {
        var inputs = analysis.Inputs ?? analysis.Modules;
        var analysed = inputs.Count == modules.Count && inputs.Select((module, i) => ReferenceEquals(module, modules[i])).All(same => same);
        return analysed ? analysis.Hir : HirBinder.Bind(modules);
    }

    private sealed class Context
    {
        private readonly IReadOnlyList<ParsedModule> _modules;
        private readonly Dictionary<ParsedModule, BoundModule> _hirOf;

        public Context(
            IReadOnlyList<ParsedModule> modules, DocInferredTypes inferred, IReadOnlyDictionary<string, int> complexities,
            IReadOnlyList<BoundModule> hir, TrulicProjectConfig config, DocRunFacts run, DecisionIndex decisions, ISet<string>? documented)
        {
            DecisionLog = Decisions(decisions, documented);
            if (DecisionLog.Count > 0)
                DecisionTargets = new HashSet<DocDecisionLocation>(DecisionLog.SelectMany(d => d.Targets).Select(t => t.Location));
            _modules = modules;
            _hirOf = new Dictionary<ParsedModule, BoundModule>(ModuleIdentity.Instance);
            for (var i = 0; i < modules.Count; i++)
                if (!_hirOf.ContainsKey(modules[i]))
                    _hirOf[modules[i]] = hir[i];
            Hir = [.. modules.Select(module => _hirOf[module])];
            Complexities = complexities;
            Config = config;
            Inferred = inferred;
            ExternTaint = ExternTaintAnalyzer.Analyze(modules);
            Redaction = DocRedaction.ForBoundModules(Hir);
            Withheld = DocListing.Withheld(Hir, Redaction, decisions);
            Run = ProtectImplementations(run, Redaction.Implementations);
            RejectionErrors = inferred.RejectionErrors(Hir);
            ModuleLookup = ModuleVisibility.BuildModuleLookup(modules);
            ParseErrors = config.Docs.Renders(DocsConfig.OpenApi) ? new ParseErrorSurface(Hir, config) : null;
            Code = new DeclarationCode(Hir, Redaction);
            Decorators = (from module in Hir
                          where documented?.Contains(module.Name) != false
                          from record in module.Declarations.OfType<BoundRecordDecl>()
                          where record.Transitions is { Decorating: true }
                          let governed = GovernedUnion(record, module)
                          where governed.HasValue
                          select (Union: (governed.Value.Declaration.ModuleName, governed.Value.Union.Name),
                              Record: module.Name + "." + record.Name))
                .ToLookup(pair => pair.Union, pair => pair.Record);
        }

        /// <summary>The typed IR of each module of the build, in its order, which every page, trust entry and
        /// relationship of the build reads.</summary>
        public IReadOnlyList<BoundModule> Hir { get; }

        /// <summary>Computes an example whose text does not show its state.</summary>
        public CoreEvaluator Evaluator => _evaluator ??= CoreEvaluator.Build(Hir, config: Config);

        private CoreEvaluator? _evaluator;

        public IReadOnlyDictionary<string, int> Complexities { get; }
        public List<DocDecision> DecisionLog { get; }
        public HashSet<DocDecisionLocation>? DecisionTargets { get; }
        public HashSet<string> Withheld { get; }
        public bool Embeds(string module) => Config.Docs.Source == DocsConfig.Embedded && !Withheld.Contains(module);
        public TrulicProjectConfig Config { get; }
        public DocRunFacts Run { get; }
        public DocInferredTypes Inferred { get; }

        public ExternTaintAnalyzer ExternTaint { get; }

        public DocRedaction Redaction { get; }

        public Func<BoundExpr, string?> RejectionErrors { get; }

        public IReadOnlyDictionary<string, ParsedModule> ModuleLookup { get; }

        public ParseErrorSurface? ParseErrors { get; }

        public DeclarationCode Code { get; }
        public ILookup<(string Module, string Union), string> Decorators { get; }

        /// <summary>The typed IR of the module that declares <paramref name="declaration"/>, bound over this build's
        /// modules when the build holds no such module.</summary>
        public BoundModule HirOfDeclaring(BoundTypeDeclaration declaration) => HirOf(declaration.Module);

        public BoundModule HirOf(ParsedModule module) =>
            _hirOf.TryGetValue(module, out var known) ? known : _hirOf[module] = HirBinder.Bind(module, _modules);

        /// <summary>The union a <c>transitions</c> block over a field of <paramref name="owner"/> moves, as the module
        /// that declares it binds it.</summary>
        public (BoundTypeDeclaration Declaration, BoundUnionDecl Union)? GovernedUnion(BoundRecordDecl owner, BoundModule module) =>
            TransitionSurface.GovernedUnion(owner, module.Syntax, ModuleLookup) is { } governed
            && HirOfDeclaring(governed).Node(governed.Declaration) is BoundUnionDecl union
                ? (governed, union)
                : null;

        private sealed class ModuleIdentity : IEqualityComparer<ParsedModule>
        {
            public static readonly ModuleIdentity Instance = new();
            public bool Equals(ParsedModule? x, ParsedModule? y) => ReferenceEquals(x, y);
            public int GetHashCode(ParsedModule obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }

    private sealed class ModuleScope(Context context, BoundModule hir)
    {
        public Context Context { get; } = context;
        public BoundModule Hir { get; } = hir;
        public ModuleAnalysis Analysis => Hir.Analysis;
        public string Name => Hir.Name;

        private Func<BoundLet, bool>? _hasEffect;

        public bool HasEffect(BoundLet step) =>
            (_hasEffect ??= BindingUseAnalyzer.LetEffects(Hir, module => Context.HirOf(module).Analysis, [], _ => []))(step);

        public List<int>? ProtectedArguments(BoundCall call) =>
            DocRowDisclosure.ProtectedArguments(call, Hir, Context.Redaction.Tags);

        public string Disclose(BoundExpr expression) =>
            Context.Redaction.Disclose(Hir, expression);

        public string Rejection(BoundExpr payload) =>
            Context.RejectionErrors(payload) is { } error ? $"{Disclose(payload)}: {error}" : Disclose(payload);

        public static string FormatExpression(BoundNode node, ISet<SyntaxNode>? redacted) =>
            TryFormatSyntaxNode(node, FragmentKind.Expression, redacted)
            ?? Formatter.FormatExpression(BoundFragmentText.Expression(node, redacted));

        public static string FormatPattern(BoundNode node, ISet<SyntaxNode>? redacted) =>
            TryFormatSyntaxNode(node, FragmentKind.Pattern, redacted)
            ?? Formatter.FormatPattern(BoundFragmentText.Pattern(node, redacted));

        public static string FormatBlock(BoundNode node, ISet<SyntaxNode>? redacted) =>
            TryFormatSyntaxNode(node, FragmentKind.Block, redacted)
            ?? Formatter.FormatBlock(BoundFragmentText.Block(node, redacted));

        public static string FormatArmBody(BoundNode node, ISet<SyntaxNode>? redacted) =>
            TryFormatSyntaxNode(node, FragmentKind.ArmBody, redacted)
            ?? Formatter.FormatArmBody(BoundFragmentText.ArmBody(node, redacted));

        private static string? TryFormatSyntaxNode(BoundNode node, FragmentKind kind, ISet<SyntaxNode>? redacted)
        {
            var core = node is BoundExpr boundExpr ? HirBinder.Unwrap(boundExpr) : node;
            var target = kind == FragmentKind.ArmBody
                && core is BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } expr }
                && (node.Synthesized || ReferenceEquals(node.Syntax, Synthesis.NoSyntax) || node.Syntax.Kind == SyntaxKind.ExpressionStatement)
                    ? expr
                    : node;
            if (target.Synthesized || ReferenceEquals(target.Syntax, Synthesis.NoSyntax))
                return null;
            if (redacted is { Count: > 0 } && redacted.Contains(Synthesis.NoSyntax))
                return null;
            return Formatter.FormatQuote(target.Syntax, kind, redacted: redacted);
        }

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
            [.. module.DeclarationsOf<BoundConstDecl>().Select(constant => Constant(scope, constant))],
            [.. TrustReport.For(scope.Hir, context.ExternTaint, run.BuildTrust).Select(entry =>
                context.Redaction.Implementations.Contains(scope.TargetOf(entry.Declaration))
                    ? new TrustEntry(entry.Kind, entry.Declaration, DocRedaction.Placeholder, null)
                    : entry.Kind is TrustKind.Refused or TrustKind.Sampled
                        && module.Declarations.Any(d => d.Name == entry.Declaration && context.Redaction.ProtectsGeneratedInputs(module, d))
                        ? entry with { Reason = null } : entry)],
            // #407: a module the rollup leaves out declares no claim.
            run.ModuleBadges is null ? null
                : run.ModuleBadges.TryGetValue(module.Name, out var badge) ? badge : DocModuleBadge.NoClaims)
        {
            Work = run.Work?.TryGetValue(module.Name, out var work) == true ? work : null,
            WeakRules = run.WeakRules.TryGetValue(module.Name, out var weak) ? weak : DocWeakEvidence.None,
            ParseErrors = context.ParseErrors?.Of(module) ?? [],
            SourceFile = context.Config.Docs.Source is DocsConfig.Links or DocsConfig.Embedded
                && !context.Withheld.Contains(module.Name) && run.SourceFiles is { } files && files.TryGetValue(module.Name, out var file) && DocModule.IsSourceFile(file) ? file : null,
        };
        if (run.Claims is not null)
            built = built with { Summary = Summary(built) };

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

    private static DocTagUse TagUse(ModuleScope scope, BoundTag tag) => new(tag.Name, scope.Context.Redaction.Fields.Spelled(scope.Hir, tag, scope.ProtectedArguments));

    private static List<DocTagUse> TagUses(ModuleScope scope, IReadOnlyList<BoundTag> tags) =>
        [.. tags.Select(tag => TagUse(scope, tag))];

    private static DocField Field(ModuleScope scope, BoundField field) =>
        new(field.Name, field.Type.Spelling, Docs(field.Doc), TagUses(scope, field.Tags));

    private static DocTag Tag(ModuleScope scope, BoundTagDecl tag) =>
        new(tag.Name, tag.Propagates, tag.Redacts, tag.Blocks, [.. tag.Fields.Select(field => Field(scope, field))]);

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
            Checks(scope, alias.Checks, "/types/" + alias.Name, alias.Name),
            [.. alias.Verify.Select(block => Verification(
                scope, block, new RowHost(target, alias.Name, VerifyEntryNaming.AliasEntryName, TransitionRows: false), function: null, notAllowed: null))]);
    }

    private static DocConstant Constant(ModuleScope scope, BoundConstDecl constant)
    {
        var symbol = new BoundDeclarationSymbol(scope.Name, constant.Name);
        var hidden = scope.Context.Redaction.HidesDefinition(scope.Hir, constant);
        var fields = scope.Context.Redaction.Fields;
        var definition = hidden ? null : fields.Disclosed(scope.Hir, constant.Value, scope.ProtectedArguments);
        // A value computed from a hidden part of the definition would disclose it.
        DocValue? value = hidden || definition is null || fields.Redacts(scope.Hir, constant.Value, scope.ProtectedArguments)
            ? new DocValue.Redacted()
            : scope.Hir.TryConstantValue(symbol, out var established) && ConstantText(established) is { } text
                ? new DocValue.Shown(text, constant.Type.Spelling)
                : null;
        return new DocConstant(
            constant.Name,
            VisibilityOf(constant.Visibility),
            Docs(constant.Doc),
            constant.Type.Spelling,
            definition is null ? new DocValue.Redacted() : new DocValue.Shown(definition, constant.Type.Spelling),
            value,
            TagUses(scope, constant.Tags));
    }

    /// <summary>An established value as Trulic source: a text quoted as a literal, any other scalar as the evaluator
    /// renders it; null for a value with no literal spelling.</summary>
    private static string? ConstantText(object? value)
    {
        while (value is CoreIr.Evaluation.EvaluatedAlias alias)
            value = alias.Value;
        return value switch
        {
            null => null,
            string text => TreeDocBuilder.Quote(text),
            bool truth => truth ? "true" : "false",
            long or int or decimal or System.Numerics.BigInteger or Trulic.Runtime.Rational
                or CoreIr.Evaluation.EvaluatedEnum or CoreIr.Evaluation.EvaluatedCase { Values.Length: 0 } =>
                CoreIr.Evaluation.EvaluatedObject.Describe(value),
            _ => null,
        };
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
            coverage)
        {
            Lifecycle = union.Transitions is { } ut ? BuildUnionLifecycle(union.Name, ut, graph) : null,
        };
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
            Checks(scope, shape.Checks, "/shapes/" + shape.Name, shape.Name),
            ImplementBlocks(shape.Implementations),
            [.. shape.Examples.Select(example => Example(scope, example, shape))],
            graph,
            coverage)
        {
            Lifecycle = BuildRecordLifecycle(shape, graph),
        };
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
            Checks(scope, entity.Checks, "/entities/" + entity.Name, entity.Name),
            ImplementBlocks(entity.Implementations),
            [.. entity.Examples.Select(example => Example(scope, example, entity))],
            graph,
            coverage)
        {
            Lifecycle = BuildRecordLifecycle(entity, graph),
        };
    }

    private const string HostChoiceText =
        "Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.";

    private static DocLifecycle? BuildRecordLifecycle(BoundRecordDecl record, DocTransitionGraph? graph)
    {
        if (record.Transitions is null && record.Checks.Length == 0)
            return null;

        if (record.Transitions is null)
        {
            return new DocLifecycle(
                CreationMode: "checked",
                InitState: null,
                CreationInputs: [$"`{record.Name}.Create(...)`", $"`{record.Name}.With(...)`", $"`{record.Name}.Parse(...)` / `Input<{record.Name}>` / ordinary JSON"],
                RestorationInputs: [$"`DomainRestorer.Restore<{record.Name}>(...)` (complete saved state passing all current checks)"],
                HostChoicePoint: HostChoiceText,
                ReachableStates: [],
                RestorableOnlyStates: [],
                FieldEffects: []);
        }

        var trans = record.Transitions;
        string mode;
        string? initState = null;
        var creationInputs = new List<string>();
        if (!trans.WholeRecord && trans.InitRecord is null && trans.InitState is { } declaredInit && trans.TargetField is { } targetField)
        {
            mode = "init-state";
            initState = declaredInit;
            creationInputs.Add($"`{record.Name}.Create(...)` (supplies `{targetField} = {declaredInit}`)");
            creationInputs.Add($"`{record.Name}.Parse(...)`, `Input<{record.Name}>`, and ordinary JSON accept omitted or explicit `{targetField}: {declaredInit}` and reject other states or `null`");
        }
        else if (trans.InitRecord is not null)
        {
            mode = "seed";
            initState = graph?.InitState;
            creationInputs.Add(trans.GeneratesInitial(record.TypeParameters)
                ? $"`{record.Name}Transitions.Initial` (complete declared `init` seed; direct `Parse` / JSON creation returns `CreationNotAllowed`)"
                : "A generic record has no `Initial` property. Direct `Parse` and JSON creation return `CreationNotAllowed`.");
        }
        else
        {
            mode = "none";
            creationInputs.Add($"No public creation (`init` is absent; direct `Parse` / JSON creation returns `CreationNotAllowed`)");
        }

        var restorationInputs = new List<string>
        {
            $"`DomainRestorer.Restore<{record.Name}>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`",
            "Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)",
        };

        var (reachable, restorableOnly) = ComputeReachability(graph);
        var fieldEffects = ComputeFieldEffects(record, trans);
        return new DocLifecycle(mode, initState, creationInputs, restorationInputs, HostChoiceText, reachable, restorableOnly, fieldEffects);
    }

    private static DocLifecycle BuildUnionLifecycle(string name, BoundTransitions trans, DocTransitionGraph? graph)
    {
        string mode;
        string? initState = trans.InitState;
        var creationInputs = new List<string>();
        var creationEntries = trans.Entries.Where(e => e.IsCreation).Select(e => e.Name).Distinct(StringComparer.Ordinal).ToList();
        if (initState is not null)
        {
            mode = "init-state";
            creationInputs.Add($"`{name}.{initState}` (declared `init` state)");
            creationInputs.Add($"`{name}.Parse(...)`, `Input<{name}>`, and ordinary JSON accept `{initState}` only and reject non-initial cases with `InvalidInitialState`");
        }
        else if (creationEntries.Count > 0)
        {
            mode = "creation-arrows";
            creationInputs.Add("Guarded creation transitions: " + string.Join(", ", creationEntries.Select(e => $"`{name}Transitions.{e}(...)`")));
            creationInputs.Add("Direct case construction and ordinary boundary creation return `CreationNotAllowed`");
        }
        else
        {
            mode = "none";
            creationInputs.Add("No public creation (`init` is absent; direct `Parse` / JSON creation returns `CreationNotAllowed`)");
        }

        var restorationInputs = new List<string>
        {
            $"`DomainRestorer.Restore<{name}>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`",
            "Requires a complete saved state; accepts any declared case passing current checks (including unreachable cases and unions without `init`)",
        };

        var (reachable, restorableOnly) = ComputeReachability(graph);
        return new DocLifecycle(mode, initState, creationInputs, restorationInputs, HostChoiceText, reachable, restorableOnly, []);
    }

    private static (IReadOnlyList<string> Reachable, IReadOnlyList<string> RestorableOnly) ComputeReachability(DocTransitionGraph? graph)
    {
        if (graph is null || graph.States.Count == 0)
            return ([], []);
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var start in graph.StartStates)
        {
            if (reachable.Add(start))
                queue.Enqueue(start);
        }
        foreach (var edge in graph.Transitions.Where(e => string.Equals(e.From, DocTransitionGraph.Entry, StringComparison.Ordinal)))
        {
            if (reachable.Add(edge.To))
                queue.Enqueue(edge.To);
        }
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var edge in graph.Transitions)
            {
                if (string.Equals(edge.From, current, StringComparison.Ordinal) && reachable.Add(edge.To))
                    queue.Enqueue(edge.To);
            }
        }
        // An arrow can have a check that no history passes.
        reachable.RemoveWhere(state => graph.Reach?.Of(state) == DocReachAnswer.CannotOccur);
        var orderedReachable = graph.States.Where(reachable.Contains).ToList();
        var restorableOnly = graph.States.Where(s => !reachable.Contains(s)).ToList();
        return (orderedReachable, restorableOnly);
    }

    private static List<DocActionFieldEffects> ComputeFieldEffects(BoundRecordDecl record, BoundTransitions trans)
    {
        if (record.Fields.Length == 0 || (trans.Entries.Length == 0 && trans.Handles.Length == 0))
            return [];
        var result = new List<DocActionFieldEffects>();
        var targetField = trans.TargetField;
        var nameCounts = trans.Entries
            .GroupBy(e => e.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (var entry in trans.Entries)
        {
            var actionLabel = nameCounts[entry.Name] > 1
                ? $"{entry.Name}({string.Join(", ", entry.Parameters.Select(p => $"{p.Name}: {p.Type.Spelling}"))})"
                : entry.Name;
            AppendFieldEffectsForEntry(result, record, trans, targetField, actionLabel, entry);
        }
        var factNameCounts = trans.Handles
            .SelectMany(g => g.Facts)
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (var group in trans.Handles)
        {
            foreach (var fact in group.Facts)
            {
                var actionLabel = factNameCounts[fact.Name] > 1 || nameCounts.ContainsKey(fact.Name)
                    ? $"{group.Union.Spelling}.{fact.Name}"
                    : fact.Name;
                AppendFieldEffectsForEntry(result, record, trans, targetField, actionLabel, fact);
            }
        }
        return result;
    }

    private static void AppendFieldEffectsForEntry(
        List<DocActionFieldEffects> result,
        BoundRecordDecl record,
        BoundTransitions trans,
        string? targetField,
        string actionLabel,
        BoundTransitionEntry entry)
    {
        var arrows = entry.Arrows;
        var fromStates = new List<string>();
        var fromSeen = new HashSet<string>(StringComparer.Ordinal);
        var changedFields = new HashSet<string>(StringComparer.Ordinal);
        var preservesStatus = false;
        var changesStatus = false;

        foreach (var arrow in arrows)
        {
            if (arrow.FromInit && fromSeen.Add(DocTransitionGraph.Entry))
                fromStates.Add(DocTransitionGraph.Entry);
            foreach (var src in arrow.Sources)
                if (fromSeen.Add(src))
                    fromStates.Add(src);
            if (trans.WholeRecord && fromSeen.Add("_"))
                fromStates.Add("_");

            if (targetField is not null && arrow.IsUnchanged)
                preservesStatus = true;
            else if (targetField is not null && arrow.TargetState is not null)
                changesStatus = true;

            foreach (var update in arrow.Updates)
            {
                if (update.Path.Length > 0)
                    changedFields.Add(update.Path[0]);
            }
        }
        if (entry.Clauses is { } clauses)
        {
            foreach (var update in clauses.Updates)
                if (update.Path.Length > 0)
                    changedFields.Add(update.Path[0]);
        }
        if (targetField is not null && changesStatus)
            changedFields.Add(targetField);

        var fieldEffects = record.Fields
            .Select(f => new DocFieldEffect(f.Name, changedFields.Contains(f.Name) ? "changed" : "preserved"))
            .ToList();
        result.Add(new DocActionFieldEffects(actionLabel, fromStates, preservesStatus && !changesStatus, fieldEffects));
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

    private static DocExample Example(ModuleScope scope, BoundExample example, BoundRecordDecl owner)
    {
        var assignments = example.Fields.Select(assignment =>
        {
            var path = string.Join(".", assignment.Path);
            return scope.Context.Redaction.Disclose(scope.Hir, assignment) is { } shown
                ? new DocExampleAssignment(path, new DocValue.Shown(shown, scope.TypeOf(assignment.Value)), scope.InferredOf(assignment.Value))
                : new DocExampleAssignment(path, new DocValue.Redacted(), null);
        }).ToList();
        return new DocExample(example.Name, example.Type?.Spelling, Docs(example.Doc), assignments)
        {
            StartKind = owner.Transitions is { InitState: { } initial, TargetField: { } governed }
                && !assignments.Any(assignment => assignment.Path == governed && assignment.Value is DocValue.Redacted)
                && StateOf(scope, owner, example, governed, initial) is { } state
                ? state == initial ? "initial" : "assumed"
                : null,
        };
    }

    private static DocFunction Function(ModuleScope scope, BoundFunctionDecl function, FunctionObligations? obligations)
    {
        var target = scope.TargetOf(function.Name);
        var diagnostics = scope.DiagnosticsOf(function);
        var run = scope.Context.Run;
        var effectiveRejects = function.EffectiveRejectsType;
        var channels = effectiveRejects is null ? []
            : function.IsExtern ? [effectiveRejects.Spelling]
            : function.Rejects.Select(c => c.Spelling).ToList();

        var fulfills = GovernanceViews.RequirementsOf(function);
        CheckTrackers(scope.Context, fulfills, function.Location, diagnostics);

        var protect = scope.Context.Redaction.Implementations.Contains(target);
        var rule = protect ? null : Rule(scope, function, target);
        var host = new RowHost(target, function.Name, VerifyEntryNaming.EntryName, TransitionRows: false,
            Capabilities: function.Capabilities,
            Literals: run.Claims is not null && !function.Verify.IsEmpty && function.Kind == FunctionKind.Pure
                && !scope.Context.Redaction.Results.Contains(function) && !scope.Context.ExternTaint.ReachesExtern(target)
                ? DisclosedLiterals(rule, function.ReturnType.Spelling) : null);
        var verifications = function.Verify.Select(block =>
        {
            CheckTrackers(scope.Context, block.Fulfills, block.Location, diagnostics);
            return Verification(scope, block, host, function, notAllowed: null);
        }).ToList();
        var foralls = function.Forall.Select(block =>
        {
            CheckTrackers(scope.Context, block.Fulfills, block.Location, diagnostics);
            return Forall(scope, block, target, function);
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
            protect ? [] : Checks(scope, function.Checks, "/functions/" + function.Name, aliasName: null, function),
            fulfills,
            rule,
            protect ? [] : verifications,
            protect ? [] : foralls,
            protect || credit is null ? null : new DocCallerRows(credit.Summary, credit.Quotes.ToList()))
        {
            Operations = rule is null || scope.Context.Redaction.Restricts(scope.Hir, function)
                ? [] : OperationsOf(scope, function),
            Tags = TagUses(scope, function.Tags),
            DiscoveredLimits = run.Limits.TryGetValue(target, out var limits) && !scope.Context.Redaction.Restricts(scope.Hir, function) ? limits : [],
            Protected = protect ? new DocProtectedImplementation(
                Counts(verifications.SelectMany(v => v.Assertions).Select(a => a.Example!.Result)),
                Counts(foralls.Select(f => f.Result))) : null,
        };

        static List<DocResultCount> Counts(IEnumerable<ClaimResult> results) =>
            [.. results.Select(r => r is ClaimResult.Proven ? new ClaimResult.Proven(null) : r)
                .GroupBy(r => r).Select(g => new DocResultCount(g.Key, g.Count()))];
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
        return blocks.Where(b => b.Name == block).Take(2).ToArray() is [var match]
            ? match.Result : new ClaimResult.NoResult();
    }

    private static DocTagGovernance TagGovernance(GovernanceViews.TagEntry entry) =>
        new(entry.Name,
            [.. entry.DeclaredIn.Select(d => new DocTagDeclaration(d.Module, d.Propagates, d.Redacts, d.Blocks, Docs(d.Doc)))],
            [.. entry.AppliedTo.Select(site => new DocTagApplicationSite(
                site.Module,
                site.Target switch
                {
                    "field" => DocTagTarget.Field,
                    "variantField" => DocTagTarget.VariantField,
                    "param" => DocTagTarget.Param,
                    "return" => DocTagTarget.Return,
                    "function" => DocTagTarget.Function,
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

    /// <summary>HIR-based fallback spelling when a node is synthesized and has no lossless CST syntax that
    /// <see cref="ModuleScope"/> can format directly.</summary>
    private static class BoundFragmentText
    {
        private const int PostfixLevel = 100;

        public static string Expression(BoundNode node, ISet<SyntaxNode>? redacted) => Expr(node, redacted);

        public static string Pattern(BoundNode node, ISet<SyntaxNode>? redacted) => PatternText(node, redacted);

        public static string Block(BoundNode node, ISet<SyntaxNode>? redacted)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            var core = node is BoundExpr expr ? HirBinder.Unwrap(expr) : node;
            return core is BoundBlock block ? BlockText(block, redacted) : Expr(core, redacted);
        }

        public static string ArmBody(BoundNode node, ISet<SyntaxNode>? redacted)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            var core = node is BoundExpr expr ? HirBinder.Unwrap(expr) : node;
            return core switch
            {
                BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } result } => Expr(result, redacted),
                BoundBlock { Form: BoundBlockForm.Statement, Statements.Length: 1 } single =>
                    Statement(single.Statements[0], semicolon: false, redacted),
                BoundBlock block => BlockText(block, redacted),
                BoundStmt stmt => Statement(stmt, semicolon: false, redacted),
                _ => Expr(core, redacted),
            };
        }

        private static bool IsRedacted(BoundNode node, ISet<SyntaxNode>? redacted) =>
            redacted is not null
            && !node.Synthesized
            && (redacted.Contains(node.Syntax)
                || node is BoundExpr expr && redacted.Contains(HirBinder.Unwrap(expr).Syntax));

        private static string BlockText(BoundBlock block, ISet<SyntaxNode>? redacted)
        {
            if (IsRedacted(block, redacted))
                return DocRedaction.Placeholder;
            var lines = new List<string>(block.Statements.Length + (block.Result is null ? 0 : 1));
            foreach (var stmt in block.Statements)
                lines.Add(Statement(stmt, semicolon: true, redacted));
            if (block.Result is not null)
                lines.Add(Expr(block.Result, redacted) + ";");
            return lines.Count == 0 ? "{ }" : "{\n" + string.Join("\n", lines) + "\n}";
        }

        private static string Statement(BoundStmt stmt, bool semicolon, ISet<SyntaxNode>? redacted)
        {
            var semi = semicolon ? ";" : "";
            if (IsRedacted(stmt, redacted))
                return DocRedaction.Placeholder + semi;
            return stmt switch
            {
                BoundLet let => "let " + let.Name + (let.Annotation is null ? "" : ": " + let.Annotation.Spelling)
                    + " = " + Expr(let.Value, redacted) + semi,
                BoundReturn ret => "return " + Expr(ret.Value, redacted) + semi,
                BoundReject rej => "reject " + Expr(rej.Error, redacted) + semi,
                BoundEmit emit => "emit " + Expr(emit.Event, redacted) + semi,
                BoundIf ifs => IfStatement(ifs, redacted),
                BoundExpressionStatement es => Expr(es.Expression, redacted) + semi,
                _ => DocBoundSpelling.Format(stmt, redacted) + semi,
            };
        }

        private static string IfStatement(BoundIf ifs, ISet<SyntaxNode>? redacted)
        {
            var text = "if (" + Expr(ifs.Condition, redacted) + ") " + BlockText(ifs.Then, redacted);
            if (ifs.Else is { } otherwise)
            {
                text += " else " + (otherwise.Statements.Length == 1 && otherwise.Result is null
                    && otherwise.Statements[0] is BoundIf elseIf && ifs.View is IfStatementSyntax { IsElseIf: true }
                        ? IfStatement(elseIf, redacted)
                        : BlockText(otherwise, redacted));
            }
            return text;
        }

        private static string PatternText(BoundNode node, ISet<SyntaxNode>? redacted)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            return node switch
            {
                BoundWildcardPattern => "_",
                BoundBinderPattern binder => binder.Name,
                BoundNonePattern => "None",
                BoundSomePattern some => some.View is SomePatternSyntax { NoPayload: true }
                    ? "Some"
                    : "Some(" + PatternText(some.Value, redacted) + ")",
                BoundLiteralPattern literal => Expr(literal.Value, redacted),
                BoundComparisonPattern cmp => cmp.Operator + " " + ComparisonOperand(cmp.Operand, redacted),
                BoundEnumPattern en => QualifiedSpelling(en)
                    ?? (en.WrittenPath is { Count: > 0 } parts ? string.Join(".", parts) : en.Member),
                BoundVariantPattern variant => variant.Head is null
                    ? QualifiedSpelling(variant)
                        ?? (variant.WrittenPath is { Count: > 0 } parts ? string.Join(".", parts) : variant.Variant)
                    : Expr(variant.Head, redacted) + "(" + string.Join(", ", variant.Payload.Select(p => PatternText(p, redacted))) + ")",
                BoundRecordPattern record =>
                    (record.Head is null ? "" : record.Head.Spelling + " ") + RecordPatternFields(record, redacted),
                BoundAsPattern asPattern => asPattern.Inner switch
                {
                    BoundVariantPattern { Head: { } head } v =>
                        Expr(head, redacted) + " " + asPattern.Name + "(" + string.Join(", ", v.Payload.Select(p => PatternText(p, redacted))) + ")",
                    BoundRecordPattern { Head: { } head } r =>
                        head.Spelling + " " + asPattern.Name + " " + RecordPatternFields(r, redacted),
                    _ => PatternText(asPattern.Inner, redacted) + " " + asPattern.Name,
                },
                BoundTypeCasePattern typeCase => typeCase.CaseType.Spelling,
                BoundValuePattern value => Expr(value.Value, redacted),
                _ => Expr(node, redacted),
            };
        }

        private static string RecordPatternFields(BoundRecordPattern record, ISet<SyntaxNode>? redacted) =>
            Delimited("{ ", " }", record.Fields.Select(f =>
                string.Join(".", f.Path) + ": " + PatternText(f.Pattern, redacted)),
                HasTrailingComma(record));

        private static string Expr(BoundNode node, ISet<SyntaxNode>? redacted)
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
                BoundPath path => QualifiedSpelling(path) ?? string.Join(".", path.Parts),
                BoundBinary binary => Binary(binary, redacted),
                BoundUnary unary => unary.Operator + Operand(unary.Operand, redacted),
                BoundRounded rounded => Operand(rounded.Operand, redacted) + " rounded " + rounded.Mode
                    + (rounded.Increment is not null
                        ? " by " + Expr(rounded.Increment, redacted)
                        : " to " + rounded.DecimalPlaces.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                BoundCall call => Operand(call.Callee, redacted)
                    + "(" + string.Join(", ", call.WrittenArguments.Select(a => Expr(a, redacted))) + ")",
                BoundMemberAccess member => MemberAccess(member, redacted),
                BoundIndex index => Operand(index.Collection, redacted) + "[" + Expr(index.Index, redacted) + "]",
                BoundWith with => Operand(with.Base, redacted) + " with "
                    + Delimited("{ ", " }", with.Updates.Select(u => Expr(u, redacted)), HasTrailingComma(with)),
                BoundRecord record => (record.Bare || record.Written.Spelling.Length == 0 ? "" : record.Written.Spelling + " ")
                    + Delimited("{ ", " }", record.Fields.Select(f => Expr(f, redacted)), HasTrailingComma(record)),
                BoundMap mapExpr => (mapExpr.Written.Spelling.Length == 0 ? "" : mapExpr.Written.Spelling + " ")
                    + Delimited("{ ", " }", mapExpr.Entries.Select(e => Expr(e, redacted)), HasTrailingComma(mapExpr)),
                BoundSome some => "Some(" + Expr(some.Value, redacted) + ")",
                BoundNone => "None",
                BoundConditional ife =>
                    TernaryPart(ife.Condition, redacted) + " ? " + TernaryPart(ife.Then, redacted) + " : " + TernaryPart(ife.Else, redacted),
                BoundSet set => Delimited(set.Written.Spelling + " { ", " }", set.Elements.Select(e => Expr(e, redacted)), HasTrailingComma(set)),
                BoundList list => Delimited("[", "]", list.Elements.Select(e => Expr(e, redacted)), HasTrailingComma(list)),
                BoundLambda lambda => SyntaxSpelling.LambdaHead([.. lambda.ParameterNames]) + " => " + Expr(lambda.Body, redacted),
                BoundMatch match => (match.IsFold ? "fold " : "match ") + Expr(match.Subject, redacted) + " {\n"
                    + string.Join("\n", match.Arms.Select(a => MatchArm(a, redacted))) + "\n}",
                BoundTable table => "match (" + string.Join(", ", table.Inputs.Select(i => Expr(i, redacted))) + ") {\n"
                    + string.Join("\n", table.Rows.Select(r => TableRow(r, redacted))) + "\n}",
                BoundFieldInit fa => (fa.Key is { } key ? Expr(key, redacted) : string.Join(".", fa.Path)) + ": " + Expr(fa.Value, redacted),
                BoundIndexedFieldUpdate ifa => string.Join(".", ifa.Segments.Select(s =>
                    s.Index is null ? s.Field : s.Field + "[" + Expr(s.Index, redacted) + "]")) + ": " + Expr(ifa.Value, redacted),
                BoundBlock block => BlockText(block, redacted),
                BoundPattern pattern => PatternText(pattern, redacted),
                _ => DocBoundSpelling.Format(core, redacted),
            };
        }

        private static string MatchArm(BoundMatchArm arm, ISet<SyntaxNode>? redacted)
        {
            var guard = arm.Guard is null ? "" : " when " + Expr(arm.Guard, redacted);
            return PatternText(arm.Pattern, redacted) + guard + " => " + ArmBody(arm.Body, redacted);
        }

        private static string TableRow(BoundTableRow row, ISet<SyntaxNode>? redacted) =>
            "(" + string.Join(", ", row.Patterns.Select(p => PatternText(p, redacted))) + ") => " + Expr(row.Result, redacted);

        private static string MemberAccess(BoundMemberAccess m, ISet<SyntaxNode>? redacted)
        {
            var obj = HirBinder.Unwrap(m.Object);
            var objText = !IsRedacted(m.Object, redacted)
                && m.View is MemberAccessExpressionSyntax or MemberAccessPatternSyntax
                && (obj is BoundReference { SelfObject: null, Name: var objName } && Syntax.Parsing.Parser.StartsAQualifiedName(objName)
                    || obj is BoundPath)
                ? "(" + Expr(m.Object, redacted) + ")"
                : Operand(m.Object, redacted);
            return objText + "." + m.Member;
        }

        private static string? QualifiedSpelling(BoundNode node) => node.View switch
        {
            QualifiedNameExpressionSyntax q => q.Spelling(),
            CasePatternSyntax c => c.Spelling(),
            _ => null,
        };

        private static bool HasTrailingComma(BoundNode node) => node.View switch
        {
            ConstructExpressionSyntax c => c.TrailingComma,
            RecordPatternSyntax r => r.TrailingComma,
            BoundCasePatternSyntax b => b.TrailingComma,
            WithExpressionSyntax w => w.TrailingComma,
            ListExpressionSyntax l => l.TrailingComma,
            ListPatternSyntax l => l.TrailingComma,
            _ => false,
        };

        private static string Binary(BoundBinary b, ISet<SyntaxNode>? redacted)
        {
            var p = Precedence(b.Operator);
            var leftNode = HirBinder.Unwrap(b.Left);
            var rightNode = HirBinder.Unwrap(b.Right);
            var leftRedacted = IsRedacted(b.Left, redacted);
            var rightRedacted = IsRedacted(b.Right, redacted);
            var left = !leftRedacted && (Prec(leftNode) < p || IsBlockBodied(leftNode) || leftNode is BoundRounded && b.Operator is "+" or "-");
            var right = !rightRedacted && (Prec(rightNode) <= p || IsBlockBodied(rightNode) || rightNode is BoundRounded && b.Operator is "+" or "-");
            return Parenthesized(b.Left, left, redacted) + " " + b.Operator + " " + Parenthesized(b.Right, right, redacted);
        }

        private static string Operand(BoundExpr node, ISet<SyntaxNode>? redacted)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            var unwrapped = HirBinder.Unwrap(node);
            return Parenthesized(node, Prec(unwrapped) < PostfixLevel || IsBlockBodied(unwrapped), redacted);
        }

        private static string ComparisonOperand(BoundExpr node, ISet<SyntaxNode>? redacted)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            var unwrapped = HirBinder.Unwrap(node);
            var isAtom = unwrapped is BoundReference or BoundPath or BoundRecord or BoundIt
                or BoundLiteral { Kind: not LiteralKind.None };
            return isAtom ? Expr(node, redacted) : "(" + Expr(node, redacted) + ")";
        }

        private static string TernaryPart(BoundExpr node, ISet<SyntaxNode>? redacted)
        {
            if (IsRedacted(node, redacted))
                return DocRedaction.Placeholder;
            var unwrapped = HirBinder.Unwrap(node);
            return Parenthesized(node, unwrapped is BoundConditional or BoundRounded or BoundLambda, redacted);
        }

        private static string Parenthesized(BoundNode node, bool parenthesize, ISet<SyntaxNode>? redacted) =>
            parenthesize ? "(" + Expr(node, redacted) + ")" : Expr(node, redacted);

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
