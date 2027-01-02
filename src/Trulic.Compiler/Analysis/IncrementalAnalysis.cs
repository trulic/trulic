using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>The analysis of a change to one function body over a program a full analysis already checked (ADR-0049).
/// It runs the steps of <see cref="SemanticAnalyzer"/>, in their order, over the changed module only, with the other
/// declarations of that module reduced to their signatures; every other module keeps its baseline tables, typing and
/// diagnostics. A change it does not take is analyzed in full by the caller, and <see cref="Analyze"/> says why.</summary>
internal sealed class IncrementalAnalysis
{
    private readonly IReadOnlyList<ParsedModule> _written;
    private readonly Config.TrulicProjectConfig? _config;
    private readonly IReadOnlyList<string>? _modulePaths;
    private readonly ProjectBoundaries? _projects;
    private readonly AnalysisResult _baseline;
    private readonly ProgramFacts _program;
    private readonly Lazy<CallGraph> _calls;
    private readonly Lazy<Naming.EmitContext> _emitContext;
    private readonly Lazy<CoreIr.Evaluation.CoreJudge> _judge;
    private readonly Lazy<NumericNarrowingAnalyzer.VisibleAliases>[] _visibleAliases;
    private readonly Lazy<string?>[] _entryRaising;
    private readonly Lazy<StrippedModuleCache?>[] _strippedModules;
    private readonly Lazy<System.Collections.Immutable.ImmutableArray<Hir.BoundDecl>>[] _strippedBaselineDecls;
    private readonly Lazy<ScopeFeatureFlags> _scopeFeatures;
    private readonly Lazy<HashSet<string>> _governedSymbolNames;
    private readonly Lazy<IReadOnlyDictionary<string, ParsedModule>> _modulesByName;
    private readonly Lazy<HashSet<string>> _tagAffectedModules;
    private readonly Lazy<HashSet<string>> _tagCalledFunctions;
    private readonly Lazy<HashSet<string>> _checkCalledFunctions;
    private readonly Lazy<HashSet<string>> _constantCalledFunctions;
    private readonly Lazy<HashSet<string>> _emitAffectedModules;
    private readonly Lazy<IReadOnlyDictionary<string, ProjectBoundaries.Project>?> _projectOf;
    private readonly Lazy<Config.TrulicProjectConfig?> _effectiveConfig;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int ModuleIndex, int DeclarationIndex), (bool Fails, bool Escapes)> _baselineCanFail = new();

    [Flags]
    internal enum ScopeFeatureFlags
    {
        None = 0,
        HasCheckedType = 1 << 0,
        HasAlias = 1 << 1,
        HasPrivateDecl = 1 << 2,
        HasTag = 1 << 3,
        HasTransitions = 1 << 4,
    }

    internal ScopeFeatureFlags ScopeFeatures => _scopeFeatures.Value;

    private static ScopeFeatureFlags ComputeScopeFeatures(IReadOnlyList<ParsedModule> modules)
    {
        var flags = ScopeFeatureFlags.None;
        foreach (var module in modules)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
                continue;
            foreach (var decl in syntax.Declarations)
            {
                if (decl.Visibility == Visibility.Private)
                    flags |= ScopeFeatureFlags.HasPrivateDecl;
                if (TransitionOwnership.BlockOf(decl) is not null)
                    flags |= ScopeFeatureFlags.HasTransitions;
                switch (decl)
                {
                    case TypeAliasDeclarationSyntax alias:
                        flags |= ScopeFeatureFlags.HasAlias;
                        if (alias.Checks.Count > 0) flags |= ScopeFeatureFlags.HasCheckedType;
                        break;
                    case RecordDeclarationSyntax record when record.Checks.Count > 0:
                        flags |= ScopeFeatureFlags.HasCheckedType;
                        break;
                    case TagDeclarationSyntax:
                        flags |= ScopeFeatureFlags.HasTag;
                        break;
                }
            }
        }
        return flags;
    }

    private static HashSet<string> ComputeGovernedSymbolNames(IReadOnlyList<ParsedModule> modules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var unionByName = new Dictionary<string, UnionDeclarationSyntax>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax) continue;
            foreach (var decl in syntax.Declarations)
                if (decl is UnionDeclarationSyntax { Name: { } uName } u)
                    unionByName[uName] = u;
        }
        void AddUnion(string unionName)
        {
            names.Add(unionName);
            if (unionByName.TryGetValue(unionName, out var u))
                foreach (var v in u.Variants)
                    if (v.Name is { } vName)
                        names.Add(vName);
        }
        foreach (var module in modules)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax) continue;
            foreach (var decl in syntax.Declarations)
            {
                if (TransitionOwnership.BlockOf(decl) is not { } block) continue;
                if (decl.Name is { } declName)
                    names.Add(declName);
                if (decl is UnionDeclarationSyntax { Name: { } uName })
                {
                    AddUnion(uName);
                }
                else if (decl is RecordDeclarationSyntax r && block.TargetField is { } tf)
                {
                    names.Add(tf);
                    foreach (var f in r.Fields)
                    {
                        if (string.Equals(f.Name, tf, StringComparison.Ordinal) && f.Type?.Name is { } typeName)
                        {
                            var dot = typeName.LastIndexOf('.');
                            AddUnion(dot >= 0 ? typeName.Substring(dot + 1) : typeName);
                        }
                    }
                }
            }
        }
        return names;
    }

    private static bool GreenTouchesGoverned(GreenElement element, HashSet<string> governedNames)
    {
        if (element is GreenToken token)
        {
            return token.Text.Length > 0 && governedNames.Contains(token.Text);
        }
        if (element is GreenNode node)
        {
            if (node.Kind == SyntaxKind.WithExpression)
                return true;
            foreach (var child in node.Children)
                if (GreenTouchesGoverned(child, governedNames))
                    return true;
        }
        return false;
    }

    /// <summary>Whether the baseline function at <paramref name="moduleIndex"/>/<paramref name="fnName"/> can be
    /// patched directly in CoreIR/HIR without risking transition-graph or governed-field diagnostics.</summary>
    internal bool CanPatchFunction(int moduleIndex, string fnName)
    {
        if (Unavailable is not null) return false;
        if ((uint)moduleIndex >= (uint)_written.Count) return false;
        var module = _written[moduleIndex];
        if ((ScopeFeatures & ScopeFeatureFlags.HasTag) != 0
            && (_tagAffectedModules.Value.Contains(module.Name)
                || _tagCalledFunctions.Value.Contains($"{module.Name}.{fnName}")))
            return false;
        if (_emitAffectedModules.Value.Contains(module.Name))
            return false;
        var syntax = VariantDomains.TryModuleSyntax(module);
        if (syntax is null) return false;
        var checkGoverned = (ScopeFeatures & ScopeFeatureFlags.HasTransitions) != 0;
        var governed = checkGoverned ? _governedSymbolNames.Value : null;
        foreach (var decl in syntax.Declarations)
        {
            if (decl is FunctionDeclarationSyntax fn && string.Equals(fn.Name, fnName, StringComparison.Ordinal))
            {
                if (ContainsKind(fn.Node.Green, SyntaxKind.EmitStatement))
                    return false;
                if (governed is not null && GreenTouchesGoverned(fn.Node.Green, governed))
                    return false;
                return true;
            }
        }
        return false;
    }

    private static HashSet<string> ComputeTagAffectedModules(IReadOnlyList<ParsedModule> modules)
    {
        var affected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
                continue;
            if (syntax.Declarations.Any(d => d is TagDeclarationSyntax)
                || ContainsKind(syntax.Node.Green, SyntaxKind.TagApplication))
                affected.Add(module.Name);
        }
        if (affected.Count == 0)
            return affected;
        return CloseOverImporters(modules, affected);
    }

    private static HashSet<string> ReachableFrom(CallGraph calls, IEnumerable<string> start)
    {
        var reachable = new HashSet<string>(start, StringComparer.Ordinal);
        var queue = new Queue<string>(reachable);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!calls.Edges.TryGetValue(current, out var callees))
                continue;
            foreach (var callee in callees)
                if (reachable.Add(callee))
                    queue.Enqueue(callee);
        }
        return reachable;
    }

    /// <summary>The functions whose bodies the value of a constant can read: those it calls, and those the check of its
    /// type calls.</summary>
    private HashSet<string> ComputeConstantCalledFunctions()
    {
        var entered = new HashSet<string>(StringComparer.Ordinal);
        var any = false;
        foreach (var module in _baseline.Modules)
            foreach (var constant in VariantDomains.TryModuleSyntax(module)?.Declarations.OfType<ConstDeclarationSyntax>() ?? [])
            {
                any = true;
                if (constant.Value is { } value)
                    entered.UnionWith(_calls.Value.Entered(module.Name, [value]));
            }
        if (any)
            entered.UnionWith(_checkCalledFunctions.Value);
        return ReachableFrom(_calls.Value, entered);
    }

    private static HashSet<string> ComputeEmitAffectedModules(IReadOnlyList<ParsedModule> modules)
    {
        var affected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (IntentInferrer.HasDirectFunctionEmits(module))
                affected.Add(module.Name);
        }
        if (affected.Count == 0)
            return affected;
        return CloseOverImporters(modules, affected);
    }

    private static HashSet<string> CloseOverImporters(IReadOnlyList<ParsedModule> modules, HashSet<string> seed)
    {
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var module in modules)
            {
                if (seed.Contains(module.Name) || VariantDomains.TryModuleSyntax(module) is not { } syntax)
                    continue;
                foreach (var import in syntax.Imports)
                {
                    if (import.ModulePath is { } path && seed.Contains(path))
                    {
                        seed.Add(module.Name);
                        changed = true;
                        break;
                    }
                }
            }
        }
        return seed;
    }

    private sealed record StrippedModuleCache(GreenElement[] StrippedChildren, int[] DeclarationChildSlots);

    private IncrementalAnalysis(
        IReadOnlyList<ParsedModule> written, Config.TrulicProjectConfig? config, AnalysisResult baseline, string? unavailable,
        IReadOnlyList<string>? modulePaths = null, ProjectBoundaries? projects = null)
    {
        _written = written;
        _config = config;
        _modulePaths = modulePaths;
        _projects = projects;
        _baseline = baseline;
        _program = baseline.Program ?? new ProgramFacts(new Dictionary<string, SymbolTable>(), [], [], true);
        Unavailable = unavailable;
        _calls = new Lazy<CallGraph>(() => CallGraph.Build(baseline.Modules));
        _emitContext = new Lazy<Naming.EmitContext>(() => Naming.EmitContext.Build(baseline.Modules));
        _judge = new Lazy<CoreIr.Evaluation.CoreJudge>(() => CoreIr.Evaluation.CoreJudge.Over(baseline.Analyses!));
        _visibleAliases = [.. baseline.Modules.Select(module => new Lazy<NumericNarrowingAnalyzer.VisibleAliases>(
            () => NumericNarrowingAnalyzer.VisibleAliases.For(module, baseline.Modules)))];
        _entryRaising = [.. baseline.Modules.Select((_, i) => new Lazy<string?>(() => EntryRaising(i, baseline)))];
        _strippedModules = [.. baseline.Modules.Select(module => new Lazy<StrippedModuleCache?>(() => BuildStrippedCache(module)))];
        _strippedBaselineDecls = [.. baseline.Modules.Select((_, i) => new Lazy<System.Collections.Immutable.ImmutableArray<Hir.BoundDecl>>(
            () => BuildStrippedBaselineDecls(i, baseline)))];
        _scopeFeatures = new Lazy<ScopeFeatureFlags>(() => ComputeScopeFeatures(baseline.Modules));
        _governedSymbolNames = new Lazy<HashSet<string>>(() => ComputeGovernedSymbolNames(baseline.Modules));
        _modulesByName = new Lazy<IReadOnlyDictionary<string, ParsedModule>>(() => ModuleVisibility.BuildModuleLookup(baseline.Modules));
        _tagAffectedModules = new Lazy<HashSet<string>>(() => ComputeTagAffectedModules(baseline.Modules));
        _tagCalledFunctions = new Lazy<HashSet<string>>(() => ReachableFrom(
            _calls.Value, _calls.Value.Modules.Where(node => _tagAffectedModules.Value.Contains(node.Value)).Select(node => node.Key)));
        _checkCalledFunctions = new Lazy<HashSet<string>>(() => ReachableFrom(
            _calls.Value, _calls.Value.Edges.Keys.Where(key => key.StartsWith(CallGraph.CheckNodePrefix, StringComparison.Ordinal))));
        _constantCalledFunctions = new Lazy<HashSet<string>>(ComputeConstantCalledFunctions);
        _emitAffectedModules = new Lazy<HashSet<string>>(() => ComputeEmitAffectedModules(baseline.Modules));
        _projectOf = new Lazy<IReadOnlyDictionary<string, ProjectBoundaries.Project>?>(() => projects?.ByModule(baseline.Modules, modulePaths));
        _effectiveConfig = new Lazy<Config.TrulicProjectConfig?>(() => projects is not null ? projects.WithReferencePrefixes(config, baseline.Modules, modulePaths) : config);
    }

    internal IReadOnlyDictionary<string, ProjectBoundaries.Project>? ProjectOf => _projectOf.Value;

    internal Config.TrulicProjectConfig? EffectiveConfig => _effectiveConfig.Value;

    /// <summary>Whether a body-only edit to <paramref name="changedFn"/> in the referenced module at
    /// <paramref name="moduleIndex"/> (already validated incrementally by its own project with no errors)
    /// cannot affect any semantic diagnostic of this project's own modules.</summary>
    internal bool CanSkipReferencedFunctionEdit(int moduleIndex, FunctionDeclarationSyntax changedFn)
    {
        if (Unavailable is not null || (uint)moduleIndex >= (uint)_written.Count)
            return false;
        if (_baseline.Decisions != DecisionIndex.Empty)
            return false;
        if (changedFn.Name is not { } fnName)
            return false;
        var module = _written[moduleIndex];
        var qualified = $"{module.Name}.{fnName}";
        if ((ScopeFeatures & ScopeFeatureFlags.HasTag) != 0
            && (_tagAffectedModules.Value.Contains(module.Name)
                || _tagCalledFunctions.Value.Contains(qualified)))
            return false;
        if (ContainsKind(changedFn.Node.Green, SyntaxKind.TagApplication))
            return false;
        if (ContainsKind(changedFn.Node.Green, SyntaxKind.EmitStatement)
            || _emitAffectedModules.Value.Contains(module.Name))
            return false;
        if (_checkCalledFunctions.Value.Contains(qualified)
            || _constantCalledFunctions.Value.Contains(qualified))
            return false;
        if ((ScopeFeatures & ScopeFeatureFlags.HasTransitions) != 0)
        {
            var governed = _governedSymbolNames.Value;
            if (GreenTouchesGoverned(changedFn.Node.Green, governed))
                return false;
            if (VariantDomains.TryModuleSyntax(module) is { } syntax)
            {
                foreach (var decl in syntax.Declarations)
                {
                    if (decl is FunctionDeclarationSyntax writtenFn
                        && string.Equals(writtenFn.Name, fnName, StringComparison.Ordinal))
                    {
                        if (GreenTouchesGoverned(writtenFn.Node.Green, governed))
                            return false;
                        break;
                    }
                }
            }
        }
        return true;
    }

    internal System.Collections.Immutable.ImmutableArray<Hir.BoundDecl> StrippedBaselineDeclarationsOf(int moduleIndex) =>
        _strippedBaselineDecls[moduleIndex].Value;

    private static System.Collections.Immutable.ImmutableArray<Hir.BoundDecl> BuildStrippedBaselineDecls(int moduleIndex, AnalysisResult baseline)
    {
        if (baseline.Bound is not { Count: > 0 } bound || moduleIndex >= bound.Count)
            return System.Collections.Immutable.ImmutableArray<Hir.BoundDecl>.Empty;
        var decls = bound[moduleIndex].Declarations;
        var builder = System.Collections.Immutable.ImmutableArray.CreateBuilder<Hir.BoundDecl>(decls.Length);
        foreach (var d in decls)
        {
            builder.Add(d switch
            {
                Hir.BoundFunctionDecl fn => fn with { Body = null, Checks = [], Verify = [], Forall = [] },
                Hir.BoundTypeAliasDecl alias => alias with { Verify = [] },
                _ => d,
            });
        }
        return builder.MoveToImmutable();
    }

    private static StrippedModuleCache? BuildStrippedCache(ParsedModule module)
    {
        if (module.SyntaxTree is not { } tree)
            return null;
        foreach (var rootChild in tree.Green.Children)
        {
            if (rootChild is GreenNode { Kind: SyntaxKind.Module } moduleNode)
            {
                var children = moduleNode.Children;
                var stripped = new GreenElement[children.Length];
                var slots = new List<int>();
                for (var i = 0; i < children.Length; i++)
                {
                    if (children[i] is GreenNode child && IsDeclarationKind(child.Kind))
                    {
                        stripped[i] = StripDeclarationGreen(child);
                        slots.Add(i);
                    }
                    else
                    {
                        stripped[i] = children[i];
                    }
                }
                return new StrippedModuleCache(stripped, [.. slots]);
            }
        }
        return null;
    }

    /// <summary>The first function of the module at <paramref name="moduleIndex"/> whose parameters' alias checks raise
    /// a kind it declares, or null. Whether such a function hands that kind on to its callers depends on its body
    /// (ContractValidator's alias-entry rule), so a change to it, or to a function of its module whose analysis reads
    /// its body, changes what another function reports.</summary>
    private static string? EntryRaising(int moduleIndex, AnalysisResult baseline)
    {
        if (baseline.Analyses is null || moduleIndex >= baseline.Hir.Count)
            return null;
        var bound = baseline.Hir[moduleIndex];
        var analysis = baseline.Analyses.For(baseline.Modules[moduleIndex]);
        foreach (var function in bound.DeclarationsOf<Hir.BoundFunctionDecl>())
        {
            if (function.Body is null || function.Parameters.Length == 0 || function.EffectiveRejects is null)
                continue;
            var channels = function.ChannelsIn(analysis.RejectionDomains);
            if (Lowering.CheckCarriers.EntryRejections(function, channels, analysis, includeRecordChecks: false).Count > 0)
                return function.Name;
        }
        return null;
    }

    /// <summary>The full analysis of the program as written, which every change is analyzed against.</summary>
    public AnalysisResult Baseline => _baseline;

    /// <summary>Why no change to this program is analyzed incrementally, or null when a change can be.</summary>
    public string? Unavailable { get; }

    internal IReadOnlyList<string> GovernedUnions => _program.GovernedUnions;

    internal HashSet<string> EventUnions => _program.EventUnions;

    internal bool EventUnionsKnown => _program.EventUnionsKnown;

    /// <summary>The emitted names of the program, which a change to a function body does not change.</summary>
    internal Naming.EmitContext EmitContext => _emitContext.Value;

    /// <summary>The judge of the declared types, whose checks a change to a function body does not change. The changed
    /// module holds no typing of them.</summary>
    internal CoreIr.Evaluation.CoreJudge Judge => _judge.Value;

    /// <summary>The aliases visible in the module at <paramref name="moduleIndex"/>, which a change to a function
    /// body does not change.</summary>
    internal NumericNarrowingAnalyzer.VisibleAliases VisibleAliasesOf(int moduleIndex) => _visibleAliases[moduleIndex].Value;

    internal static IncrementalAnalysis FromBaseline(
        IReadOnlyList<ParsedModule> modules,
        Config.TrulicProjectConfig? config,
        AnalysisResult baseline,
        IReadOnlyList<string>? modulePaths = null,
        ProjectBoundaries? projects = null) =>
        new(modules, config, baseline, UnavailableFor(modules, baseline, config), modulePaths, projects);

    /// <summary>Analyzes <paramref name="modules"/> in full, as <see cref="SemanticAnalyzer"/>'s mutation analysis
    /// does, and keeps what a change to one function body is analyzed against.</summary>
    public static IncrementalAnalysis Of(
        IReadOnlyList<ParsedModule> modules,
        Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? modulePaths,
        string? configDirectory)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var baseline = SemanticAnalyzer.AnalyzeForMutation(modules, config, modulePaths, configDirectory);
        return new IncrementalAnalysis(modules, config, baseline, UnavailableFor(modules, baseline, config));
    }

    private static string? UnavailableFor(IReadOnlyList<ParsedModule> written, AnalysisResult baseline, Config.TrulicProjectConfig? config)
    {
        if (SemanticAnalyzer.PreconditionAdviceCanReject(config))
            return "the configuration makes precondition advice an error";
        if (baseline.Program is null || baseline.Analyses is null)
            return "the baseline analysis keeps no program facts";
        if (baseline.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return "the baseline program has errors";
        if (baseline.Modules.Count != written.Count || baseline.Modules.Where((module, i) => !ReferenceEquals(module, written[i])).Any())
            return "the analysis rewrites a module of the program";
        foreach (var module in written)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
                return $"{module.Name} has no syntax tree";
            foreach (var declaration in syntax.Declarations)
            {
                if (declaration is ProjectionDeclarationSyntax)
                    return $"{module.Name} declares a projection";
            }
        }
        return null;
    }

    /// <summary>The change <see cref="SemanticAnalyzer"/> analyzes in place of the whole program: the module at
    /// <see cref="ModuleIndex"/> of the program it is given, whose declaration at <see cref="DeclarationIndex"/>
    /// is the changed function.</summary>
    internal sealed record Change(IncrementalAnalysis Scope, int ModuleIndex, int DeclarationIndex, bool StripKeptVerify = false);

    /// <summary>What the analysis of a changed program reports.</summary>
    /// <param name="ModuleDiagnostics">The diagnostics a full analysis of the changed program reports, each with
    /// its module, in no set order.</param>
    /// <param name="Modules">The changed program, as the analysis leaves it.</param>
    /// <param name="Typed">The typing of each module the change does not touch.</param>
    internal sealed record Result(
        IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics,
        IReadOnlyList<ParsedModule> Modules,
        ModuleAnalysisSet Typed)
    {
        public IReadOnlyList<Diagnostic> Diagnostics { get; } = [.. ModuleDiagnostics.Select(report => report.Diagnostic)];
        internal int ChangedDeclarationIndex { get; init; } = -1;
        internal bool LocationsShifted { get; init; }
        internal IReadOnlyList<IReadOnlyList<PreconditionRewrite>>? PreconditionRewrites { get; init; }
        internal Hir.BoundModule? SkeletonHir { get; init; }
        internal Hir.BoundFunctionDecl? ChangedBoundFunction { get; init; }
    }

    /// <summary>Analyzes the program with the module at <paramref name="moduleIndex"/> replaced by
    /// <paramref name="changed"/>. Returns null, with the reason in <paramref name="fullBecause"/>, when the change is
    /// not one function body of that module with its signature and verify blocks unchanged.</summary>
    public Result? Analyze(int moduleIndex, ParsedModule changed, out string? fullBecause, bool preconditionAdvice = false)
    {
        if (changed is null) throw new ArgumentNullException(nameof(changed));
        fullBecause = Unavailable;
        if (fullBecause is not null)
            return null;
        if ((uint)moduleIndex >= (uint)_written.Count)
        {
            fullBecause = "the change names no module of the program";
            return null;
        }
        if (_baseline.Decisions != DecisionIndex.Empty || DecisionIndex.MayHaveDecisions(changed))
        {
            fullBecause = "decision targets and references can cross module boundaries";
            return null;
        }
        var written = _written[moduleIndex];
        var writtenSyntax = VariantDomains.TryModuleSyntax(written);
        var changedSyntax = VariantDomains.TryModuleSyntax(changed);
        if (writtenSyntax is null || changedSyntax is null || changed.SyntaxTree is null)
        {
            fullBecause = "the changed module has no syntax tree";
            return null;
        }

        var declarationIndex = ChangedFunction(
            written, writtenSyntax, changed, changedSyntax,
            out var verifyChanged, out var locationsShifted, out var triviaOnly, out fullBecause);
        if (triviaOnly)
        {
            if (locationsShifted && HasBaselineDiagnosticsOrRewrites(changed.Name, moduleIndex))
            {
                fullBecause = "trivia edit shifted diagnostics or precondition rewrites";
                return null;
            }
            var triviaModules = _baseline.Modules.ToArray();
            triviaModules[moduleIndex] = changed;
            var triviaTyped = ModuleAnalysisSet.Compose(
                triviaModules,
                triviaModules.Where((_, k) => k != moduleIndex).Select(module => (module, _baseline.Analyses!.For(module))));
            return new Result(_baseline.ModuleDiagnostics, triviaModules, triviaTyped)
            {
                ChangedDeclarationIndex = -1,
                PreconditionRewrites = _baseline.PreconditionRewrites,
                LocationsShifted = locationsShifted,
            };
        }
        if (declarationIndex < 0)
            return null;
        var changedFn = (FunctionDeclarationSyntax)changedSyntax.Declarations[declarationIndex];
        var writtenFn = writtenSyntax.Declarations[declarationIndex];
        if ((ScopeFeatures & ScopeFeatureFlags.HasTransitions) != 0)
        {
            var governed = _governedSymbolNames.Value;
            if (GreenTouchesGoverned(writtenFn.Node.Green, governed) || GreenTouchesGoverned(changedFn.Node.Green, governed))
            {
                fullBecause = $"{changed.Name}.{changedFn.Name} may touch a governed type";
                return null;
            }
        }
        if ((ScopeFeatures & ScopeFeatureFlags.HasTag) != 0)
        {
            if (_tagAffectedModules.Value.Contains(changed.Name))
            {
                fullBecause = $"{changed.Name} uses tags";
                return null;
            }
            if (_tagCalledFunctions.Value.Contains($"{changed.Name}.{changedFn.Name}"))
            {
                fullBecause = $"{changed.Name}.{changedFn.Name} is called by a tagged module";
                return null;
            }
        }
        if (ContainsKind(changedFn.Node.Green, SyntaxKind.TagApplication))
        {
            fullBecause = "the change applies a tag";
            return null;
        }
        if (_entryRaising[moduleIndex].Value is { } raising)
        {
            fullBecause = $"{changed.Name}.{raising} raises a kind at its entry";
            return null;
        }
        if (ContainsKind(writtenFn.Node.Green, SyntaxKind.EmitStatement)
            || ContainsKind(changedFn.Node.Green, SyntaxKind.EmitStatement))
        {
            fullBecause = "the change emits events";
            return null;
        }
        if (_emitAffectedModules.Value.Contains(changed.Name))
        {
            fullBecause = $"{changed.Name} can call an emitting function";
            return null;
        }
        if (_constantCalledFunctions.Value.Contains($"{changed.Name}.{changedFn.Name}"))
        {
            fullBecause = $"the value of a constant reads {changed.Name}.{changedFn.Name}";
            return null;
        }
        if (_calls.Value.IntroducesCycle(changed.Name, changedFn))
        {
            fullBecause = "the change closes a call cycle";
            return null;
        }
        var changedStart = changedFn.Location;
        var changedEnd = changedFn.End;
        IReadOnlyList<(SourceLocation Start, SourceLocation End)> span = [(changedStart, changedEnd)];
        IReadOnlyList<(SourceLocation Start, SourceLocation End)> writtenSpan = [(writtenFn.Location, writtenFn.End)];
        bool InWritten(ModuleDiagnostic report) =>
            string.Equals(report.ModuleName, changed.Name, StringComparison.Ordinal)
            && TransitionDecoration.Within(report.Diagnostic.Location, writtenSpan);
        if (locationsShifted && HasBaselineDiagnosticsOrRewritesOutside(changed.Name, moduleIndex, writtenSpan))
        {
            fullBecause = "the edit shifted diagnostics or precondition rewrites in other declarations";
            return null;
        }
        if (verifyChanged)
        {
            // Cross-declaration duplicate verify labels are reported on both declarations; fall back if one sits outside the edited function.
            foreach (var labelDiag in VerifyLabelAnalyzer.Analyze(changedSyntax))
            {
                if (!TransitionDecoration.Within(labelDiag.Location, span))
                {
                    fullBecause = "the verify edit collides with a verify label on another declaration";
                    return null;
                }
            }
        }
        // Strip the kept function's unchanged verify/forall blocks when the baseline had no diagnostics in that
        // function and the unstripped function keeps its verification blocks after the body.
        var stripKeptVerify = !verifyChanged
            && !_baseline.ModuleDiagnostics.Any(InWritten)
            && changedFn.VerificationBeforeBody.Count == 0;

        var skeletonTree = BuildSkeletonTreeCached(moduleIndex, changed.SyntaxTree, declarationIndex, stripKeptVerify);
        var skeleton = changed with { SyntaxTree = skeletonTree };
        var program = _baseline.Modules.ToArray();
        program[moduleIndex] = skeleton;
        var analysis = SemanticAnalyzer.AnalyzeChange(
            program, _config, new Change(this, moduleIndex, declarationIndex, stripKeptVerify),
            preconditionAdvice, _modulePaths, _projects);

        bool InChange(ModuleDiagnostic report) =>
            string.Equals(report.ModuleName, changed.Name, StringComparison.Ordinal)
            && TransitionDecoration.Within(report.Diagnostic.Location, span);
        // A module with an error below TRULIC3000 reports no complexity ceiling (SemanticAnalyzer.AnalyzeCore).
        var ceilingDropped = _config?.Complexity?.Max is not null
            && analysis.ModuleDiagnostics.Any(report => InChange(report) && report.Diagnostic.Severity == DiagnosticSeverity.Error
                && string.CompareOrdinal(report.Diagnostic.Code, "TRULIC3000") < 0);
        bool Kept(ModuleDiagnostic report) =>
            !InWritten(report)
            && !(report.Diagnostic.Code == DiagnosticCodes.UnusedImport
                && string.Equals(report.ModuleName, changed.Name, StringComparison.Ordinal))
            && !(ceilingDropped && report.Diagnostic.Code == DiagnosticCodes.ComplexityCeilingExceeded
                && string.Equals(report.ModuleName, changed.Name, StringComparison.Ordinal));
        var diagnostics = _baseline.ModuleDiagnostics.Where(Kept)
            .Concat(analysis.ModuleDiagnostics.Where(InChange))
            .Concat(UnusedImportAnalyzer.Analyze(changed, _modulesByName.Value).Select(report => new ModuleDiagnostic(changed.Name, report)))
            .ToList();

        var modules = _baseline.Modules.ToArray();
        modules[moduleIndex] = changed;
        var typed = ModuleAnalysisSet.Compose(
            modules,
            modules.Where((_, k) => k != moduleIndex).Select(module => (module, _baseline.Analyses!.For(module))));
        IReadOnlyList<IReadOnlyList<PreconditionRewrite>>? mergedRewrites = null;
        if (_baseline.PreconditionRewrites is not null || analysis.PreconditionRewrites is not null)
        {
            var rewrites = new IReadOnlyList<PreconditionRewrite>[modules.Length];
            for (var k = 0; k < modules.Length; k++)
            {
                if (k == moduleIndex)
                    rewrites[k] = analysis.PreconditionRewrites is { } changedRewrites && moduleIndex < changedRewrites.Count
                        ? changedRewrites[moduleIndex]
                        : Array.Empty<PreconditionRewrite>();
                else
                    rewrites[k] = _baseline.PreconditionRewrites is { } baseRewrites && k < baseRewrites.Count
                        ? baseRewrites[k]
                        : Array.Empty<PreconditionRewrite>();
            }
            mergedRewrites = rewrites;
        }
        var skeletonHir = analysis.Bound is { Count: > 0 } boundList && moduleIndex < boundList.Count
            ? boundList[moduleIndex]
            : null;
        var changedBoundFn = skeletonHir is not null && declarationIndex < skeletonHir.Declarations.Length
            ? skeletonHir.Declarations[declarationIndex] as Hir.BoundFunctionDecl
            : null;
        if (changedBoundFn is not null && _checkCalledFunctions.Value.Contains($"{changed.Name}.{changedFn.Name}")
            && RecursionAnalyzer.TypesEntered(changedBoundFn)
                .Any(type => !_calls.Value.Edges.ContainsKey(type.Substring(CallGraph.CheckNodePrefix.Length))))
        {
            fullBecause = $"a check calls {changed.Name}.{changedFn.Name}, which can now run a check";
            return null;
        }
        if (preconditionAdvice && UnreadBindingsReadABody() is { } unread)
        {
            fullBecause = unread;
            return null;
        }
        return new Result(diagnostics, modules, typed)
        {
            ChangedDeclarationIndex = declarationIndex,
            LocationsShifted = locationsShifted,
            PreconditionRewrites = mergedRewrites,
            SkeletonHir = skeletonHir,
            ChangedBoundFunction = changedBoundFn,
        };

        // The report on an unread binding says whether its value can fail, which the bodies of the functions it calls decide.
        string? UnreadBindingsReadABody()
        {
            if (changedBoundFn is not null
                && analysis.ModuleDiagnostics.Any(report => InChange(report)
                    && report.Diagnostic.Code is DiagnosticCodes.UnusedBinding or DiagnosticCodes.UnusedParameter)
                && Hir.HirWalk.DescendantsAndSelf(changedBoundFn).OfType<Hir.BoundCall>().Any(call =>
                    call.Target is Hir.BoundDeclarationSymbol callee && string.Equals(callee.Module, changed.Name, StringComparison.Ordinal)))
                return $"{changed.Name}.{changedFn.Name} has an unread binding and calls a function of its module";
            (bool, bool) CanFail(FunctionDeclarationSyntax function, ModuleAnalysis home, IReadOnlyList<ModuleDiagnostic> reports) =>
                BindingUseAnalyzer.CallCanFail(function, home, _baseline.Analyses!.TryFor, name => SemanticAnalyzer.UnreachableArms(
                    [.. reports.Where(report => string.Equals(report.ModuleName, name, StringComparison.Ordinal)).Select(report => report.Diagnostic)]));
            var before = _baseline.Analyses!.For(written);
            var key = (moduleIndex, declarationIndex);
            var beforeCanFail = _baselineCanFail.GetOrAdd(
                key,
                _ => CanFail((FunctionDeclarationSyntax)writtenFn, before, _baseline.ModuleDiagnostics));
            var afterAnalysis = analysis.Analyses?.TryFor(skeleton);
            var afterFn = afterAnalysis is not null && VariantDomains.TryModuleSyntax(skeleton)?.Declarations[declarationIndex] is FunctionDeclarationSyntax skelFn
                ? skelFn
                : changedFn;
            var afterCanFail = CanFail(afterFn, afterAnalysis ?? before.WithSingleFunction(changed, modules, changedFn), diagnostics);
            return beforeCanFail == afterCanFail
                ? null : $"the change decides whether a call to {changed.Name}.{changedFn.Name} can fail";
        }
    }

    /// <summary>The baseline symbol tables, with the table of <paramref name="skeleton"/>'s module reading its
    /// functions from <paramref name="skeleton"/>.</summary>
    internal Dictionary<string, SymbolTable> TablesWith(ParsedModule skeleton, int declarationIndex = -1)
    {
        var tables = new Dictionary<string, SymbolTable>(_program.Tables.Count, StringComparer.Ordinal);
        foreach (var pair in _program.Tables)
            tables[pair.Key] = pair.Value;
        if (declarationIndex >= 0
            && VariantDomains.TryModuleSyntax(skeleton) is { } skelSyntax
            && (uint)declarationIndex < (uint)skelSyntax.Declarations.Count
            && skelSyntax.Declarations[declarationIndex] is FunctionDeclarationSyntax singleFn)
        {
            tables[skeleton.Name] = _program.Tables[skeleton.Name].CloneWithReplacedSingleFunction(skeleton, singleFn);
        }
        else
        {
            tables[skeleton.Name] = _program.Tables[skeleton.Name].CloneWithReplacedModuleFunctions(skeleton);
        }
        return tables;
    }

    /// <summary>The baseline typing of every module but the changed one, which is typed again with only its changed
    /// function's body.</summary>
    internal ModuleAnalysisSet AnalysesWith(IReadOnlyList<ParsedModule> program, Change change)
    {
        var skeleton = program[change.ModuleIndex];
        var skeletonSyntax = VariantDomains.TryModuleSyntax(skeleton)
            ?? throw new InvalidOperationException("The skeleton module has no syntax tree.");
        var function = (FunctionDeclarationSyntax)skeletonSyntax.Declarations[change.DeclarationIndex];
        var analysis = _baseline.Analyses!.For(_baseline.Modules[change.ModuleIndex]).WithSingleFunction(skeleton, program, function);
        return ModuleAnalysisSet.Compose(
            program,
            program.Select((module, k) => (module, k == change.ModuleIndex ? analysis : _baseline.Analyses.For(module))));
    }

    private bool HasBaselineDiagnosticsOrRewrites(string moduleName, int moduleIndex)
    {
        foreach (var d in _baseline.ModuleDiagnostics)
            if (string.Equals(d.ModuleName, moduleName, StringComparison.Ordinal))
                return true;
        return _baseline.PreconditionRewrites is { } rewrites
            && moduleIndex < rewrites.Count
            && rewrites[moduleIndex].Count > 0;
    }

    private bool HasBaselineDiagnosticsOrRewritesOutside(
        string moduleName, int moduleIndex, IReadOnlyList<(SourceLocation Start, SourceLocation End)> writtenSpan)
    {
        foreach (var d in _baseline.ModuleDiagnostics)
            if (string.Equals(d.ModuleName, moduleName, StringComparison.Ordinal)
                && !TransitionDecoration.Within(d.Diagnostic.Location, writtenSpan))
                return true;
        if (_baseline.PreconditionRewrites is { } rewrites && moduleIndex < rewrites.Count)
        {
            foreach (var r in rewrites[moduleIndex])
                if (!TransitionDecoration.Within(r.Guard.Location, writtenSpan))
                    return true;
        }
        return false;
    }

    private static int ChangedFunction(
        ParsedModule written, ModuleSyntax writtenSyntax, ParsedModule changed, ModuleSyntax changedSyntax,
        out bool verifyChanged, out bool locationsShifted, out bool triviaOnly, out string? fullBecause)
    {
        verifyChanged = false;
        locationsShifted = false;
        triviaOnly = false;
        fullBecause = null;
        if (!string.Equals(written.Name, changed.Name, StringComparison.Ordinal)
            || writtenSyntax.IsExtern != changedSyntax.IsExtern
            || !ImportsTextEqual(writtenSyntax.Imports, changedSyntax.Imports, out var importsShifted)
            || !written.ImplPaths.SequenceEqual(changed.ImplPaths, StringComparer.Ordinal)
            || writtenSyntax.Declarations.Count != changedSyntax.Declarations.Count)
        {
            fullBecause = "the change reaches the module's header or declaration list";
            return -1;
        }
        locationsShifted = importsShifted || !Equals(writtenSyntax.Location, changedSyntax.Location);
        var index = -1;
        for (var k = 0; k < writtenSyntax.Declarations.Count; k++)
        {
            var left = writtenSyntax.Declarations[k];
            var right = changedSyntax.Declarations[k];
            if (!Equals(left.Location, right.Location) || !Equals(left.End, right.End))
                locationsShifted = true;
            if (SyntaxTextOnlyEqual(left, right))
                continue;
            if (index >= 0)
            {
                fullBecause = "the change reaches more than one declaration";
                return -1;
            }
            index = k;
        }
        if (index < 0)
        {
            triviaOnly = true;
            return -1;
        }
        if (writtenSyntax.Declarations[index] is not FunctionDeclarationSyntax before
            || changedSyntax.Declarations[index] is not FunctionDeclarationSyntax after)
        {
            fullBecause = "the change is not to a function";
            return -1;
        }
        if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal)
            || before.FunctionKind != after.FunctionKind
            || before.Visibility != after.Visibility
            || !SyntaxTextOnlyEqual(before.ReturnType, after.ReturnType)
            || !SyntaxTextListEqual(before.RejectsChannels, after.RejectsChannels)
            || !SyntaxTextListEqual(before.Params, after.Params)
            || !before.Capabilities.SequenceEqual(after.Capabilities, StringComparer.Ordinal)
            || !SyntaxTextListEqual(before.Tags, after.Tags)
            || !SyntaxTextListEqual(before.ReturnTags, after.ReturnTags)
            || !before.Fulfills.SequenceEqual(after.Fulfills, StringComparer.Ordinal)
            || !string.Equals(before.Because, after.Because, StringComparison.Ordinal))
        {
            fullBecause = "the change reaches the function's signature";
            return -1;
        }
        verifyChanged = !SyntaxTextEqual(before.VerifyBlocks, after.VerifyBlocks)
            || !SyntaxTextEqual(before.ForallBlocks, after.ForallBlocks);
        return index;
    }

    private static bool ImportsTextEqual(IReadOnlyList<ImportSyntax> left, IReadOnlyList<ImportSyntax> right, out bool shifted)
    {
        shifted = false;
        if (left.Count != right.Count)
            return false;
        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (!string.Equals(a.ModulePath, b.ModulePath, StringComparison.Ordinal)
                || !string.Equals(a.Alias, b.Alias, StringComparison.Ordinal)
                || !a.TypeList.SequenceEqual(b.TypeList, StringComparer.Ordinal))
                return false;
            if (!Equals(a.Location, b.Location))
                shifted = true;
        }
        return true;
    }

    private static bool SyntaxTextOnlyEqual(SyntaxView? left, SyntaxView? right) =>
        (left is null && right is null)
        || (left is not null && right is not null
            && (ReferenceEquals(left.Node.Green, right.Node.Green)
                || string.Equals(left.Node.ToString(), right.Node.ToString(), StringComparison.Ordinal)));

    private static bool SyntaxTextListEqual<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : SyntaxView
    {
        if (left.Count != right.Count)
            return false;
        for (var i = 0; i < left.Count; i++)
            if (!SyntaxTextOnlyEqual(left[i], right[i]))
                return false;
        return true;
    }

    /// <summary>Whether the views read alike wherever they sit. A function's verification follows its statements, so a
    /// body change that adds a line moves it; the new run reports everything inside the changed function.</summary>
    private static bool SyntaxTextEqual<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : SyntaxView =>
        left.Count == right.Count
        && left.Select((view, i) => string.Equals(view.Node.ToString(), right[i].Node.ToString(), StringComparison.Ordinal)).All(same => same);

    /// <summary>Builds a skeleton syntax tree that keeps only the declaration at <paramref name="keptDeclarationIndex"/>
    /// intact and strips sibling function bodies/checks/verify blocks and sibling alias verify blocks while preserving
    /// every token offset and full text.</summary>
    private SyntaxTree BuildSkeletonTreeCached(int moduleIndex, SyntaxTree source, int keptDeclarationIndex, bool stripKeptVerify)
    {
        if (_strippedModules[moduleIndex].Value is not { } cache
            || (uint)keptDeclarationIndex >= (uint)cache.DeclarationChildSlots.Length)
            return BuildSkeletonTree(source, keptDeclarationIndex, stripKeptVerify);
        var rootChildren = source.Green.Children;
        var newRootChildren = new GreenElement[rootChildren.Length];
        var used = false;
        for (var i = 0; i < rootChildren.Length; i++)
        {
            if (!used && rootChildren[i] is GreenNode { Kind: SyntaxKind.Module } moduleNode
                && moduleNode.Children.Length == cache.StrippedChildren.Length)
            {
                var slot = cache.DeclarationChildSlots[keptDeclarationIndex];
                if (moduleNode.Children[slot] is GreenNode keptChild)
                {
                    var updated = (GreenElement[])cache.StrippedChildren.Clone();
                    updated[slot] = stripKeptVerify ? StripKeptVerificationBlocks(keptChild) : keptChild;
                    newRootChildren[i] = new GreenNode(moduleNode.Kind, updated);
                    used = true;
                    continue;
                }
            }
            newRootChildren[i] = rootChildren[i];
        }
        if (!used)
            return BuildSkeletonTree(source, keptDeclarationIndex, stripKeptVerify);
        var newRoot = new GreenNode(source.Green.Kind, newRootChildren);
        return newRoot.FullWidth == source.Text.Length
            ? new SyntaxTree(source.Text, newRoot, source.Diagnostics)
            : BuildSkeletonTree(source, keptDeclarationIndex, stripKeptVerify);
    }

    internal static SyntaxTree BuildSkeletonTree(SyntaxTree source, int keptDeclarationIndex, bool stripKeptVerify = false)
    {
        var rootChildren = source.Green.Children;
        var newRootChildren = new GreenElement[rootChildren.Length];
        for (var i = 0; i < rootChildren.Length; i++)
        {
            if (rootChildren[i] is GreenNode { Kind: SyntaxKind.Module } moduleNode)
                newRootChildren[i] = StripModuleGreen(moduleNode, keptDeclarationIndex, stripKeptVerify);
            else
                newRootChildren[i] = rootChildren[i];
        }
        return new SyntaxTree(source.Text, new GreenNode(source.Green.Kind, newRootChildren), source.Diagnostics);
    }

    private static GreenNode StripModuleGreen(GreenNode moduleNode, int keptDeclarationIndex, bool stripKeptVerify)
    {
        var children = moduleNode.Children;
        var updated = new GreenElement[children.Length];
        var declIndex = 0;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is GreenNode child && IsDeclarationKind(child.Kind))
            {
                updated[i] = declIndex == keptDeclarationIndex
                    ? (stripKeptVerify ? StripKeptVerificationBlocks(child) : child)
                    : StripDeclarationGreen(child);
                declIndex++;
            }
            else
            {
                updated[i] = children[i];
            }
        }
        return new GreenNode(moduleNode.Kind, updated);
    }

    private static GreenNode StripKeptVerificationBlocks(GreenNode declaration)
    {
        if (declaration.Kind != SyntaxKind.FunctionDeclaration)
            return declaration;
        return StripVerificationChildren(declaration, recurseIntoBlock: true);
    }

    private static GreenNode StripVerificationChildren(GreenNode node, bool recurseIntoBlock)
    {
        var anyChange = false;
        foreach (var child in node.Children)
        {
            if (child is GreenNode g && (g.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock
                || (recurseIntoBlock && g.Kind == SyntaxKind.Block)))
            {
                anyChange = true;
                break;
            }
        }
        if (!anyChange)
            return node;

        var kept = new List<GreenElement>(node.Children.Length);
        StringBuilder? pending = null;
        foreach (var child in node.Children)
        {
            if (child is GreenNode { Kind: SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock })
            {
                pending ??= new StringBuilder();
                child.WriteTo(pending, leading: true, trailing: true);
                continue;
            }
            var next = recurseIntoBlock && child is GreenNode { Kind: SyntaxKind.Block } block
                ? StripVerificationChildren(block, recurseIntoBlock: false)
                : child;
            if (pending is { Length: > 0 })
            {
                var trivia = new GreenTrivia(SyntaxTriviaKind.Whitespace, pending.ToString());
                pending.Clear();
                if (!TryAttachTrailing(kept, trivia))
                    kept.Add(AttachLeading(next, trivia));
                else
                    kept.Add(next);
            }
            else
            {
                kept.Add(next);
            }
        }
        if (pending is { Length: > 0 })
            TryAttachTrailing(kept, new GreenTrivia(SyntaxTriviaKind.Whitespace, pending.ToString()));
        return new GreenNode(node.Kind, [.. kept]);
    }

    private static bool IsDeclarationKind(SyntaxKind kind) => kind is
        SyntaxKind.TypeAliasDeclaration or SyntaxKind.TraitDeclaration or SyntaxKind.UnionDeclaration
        or SyntaxKind.EnumDeclaration or SyntaxKind.ErrorDeclaration or SyntaxKind.ShapeDeclaration
        or SyntaxKind.EntityDeclaration or SyntaxKind.FunctionDeclaration or SyntaxKind.TagDeclaration
        or SyntaxKind.ProjectionDeclaration or SyntaxKind.ConstDeclaration;

    private static GreenNode StripDeclarationGreen(GreenNode declaration)
    {
        if (declaration.Kind is not (SyntaxKind.FunctionDeclaration or SyntaxKind.TypeAliasDeclaration))
            return declaration;

        var kept = new List<GreenElement>(declaration.Children.Length);
        StringBuilder? pending = null;
        foreach (var child in declaration.Children)
        {
            var strip = child is GreenNode node && (declaration.Kind == SyntaxKind.FunctionDeclaration
                ? node.Kind is SyntaxKind.Block or SyntaxKind.CheckClause or SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock
                : node.Kind == SyntaxKind.VerifyBlock);
            if (strip)
            {
                pending ??= new StringBuilder();
                child.WriteTo(pending, leading: true, trailing: true);
                continue;
            }

            if (pending is { Length: > 0 })
            {
                var trivia = new GreenTrivia(SyntaxTriviaKind.Whitespace, pending.ToString());
                pending.Clear();
                if (!TryAttachTrailing(kept, trivia))
                    kept.Add(AttachLeading(child, trivia));
                else
                    kept.Add(child);
            }
            else
            {
                kept.Add(child);
            }
        }

        if (pending is { Length: > 0 })
            TryAttachTrailing(kept, new GreenTrivia(SyntaxTriviaKind.Whitespace, pending.ToString()));

        return new GreenNode(declaration.Kind, [.. kept]);
    }

    private static bool TryAttachTrailing(List<GreenElement> kept, GreenTrivia trivia)
    {
        for (var i = kept.Count - 1; i >= 0; i--)
        {
            if (kept[i].HasToken)
            {
                kept[i] = AttachTrailing(kept[i], trivia);
                return true;
            }
        }
        return false;
    }

    private static GreenElement AttachTrailing(GreenElement element, GreenTrivia trivia)
    {
        if (element is GreenToken token)
            return new GreenToken(token.Kind, token.Text, token.Value, token.Leading, [.. token.Trailing, trivia]);
        var node = (GreenNode)element;
        var children = (GreenElement[])node.Children.Clone();
        for (var i = children.Length - 1; i >= 0; i--)
        {
            if (children[i].HasToken)
            {
                children[i] = AttachTrailing(children[i], trivia);
                break;
            }
        }
        return new GreenNode(node.Kind, children);
    }

    private static GreenElement AttachLeading(GreenElement element, GreenTrivia trivia)
    {
        if (element is GreenToken token)
            return new GreenToken(token.Kind, token.Text, token.Value, [trivia, .. token.Leading], token.Trailing);
        var node = (GreenNode)element;
        var children = (GreenElement[])node.Children.Clone();
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i].HasToken)
            {
                children[i] = AttachLeading(children[i], trivia);
                break;
            }
        }
        return new GreenNode(node.Kind, children);
    }

    private static bool ContainsKind(GreenNode node, SyntaxKind kind)
    {
        if (node.Kind == kind)
            return true;
        var children = node.Children;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is GreenNode child && ContainsKind(child, kind))
                return true;
        }
        return false;
    }
}
