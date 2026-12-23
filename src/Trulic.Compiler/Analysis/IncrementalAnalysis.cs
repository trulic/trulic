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
    private readonly AnalysisResult _baseline;
    private readonly ProgramFacts _program;
    private readonly Lazy<CallGraph> _calls;
    private readonly Lazy<Naming.EmitContext> _emitContext;
    private readonly Lazy<NumericNarrowingAnalyzer.VisibleAliases>[] _visibleAliases;
    private readonly Lazy<string?>[] _entryRaising;
    private readonly Lazy<StrippedModuleCache?>[] _strippedModules;
    private readonly Lazy<System.Collections.Immutable.ImmutableArray<Hir.BoundDecl>>[] _strippedBaselineDecls;
    private readonly Lazy<ScopeFeatureFlags> _scopeFeatures;
    private readonly Lazy<HashSet<string>> _governedSymbolNames;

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
        if ((ScopeFeatures & ScopeFeatureFlags.HasTransitions) == 0) return true;
        if ((uint)moduleIndex >= (uint)_written.Count) return false;
        var syntax = VariantDomains.TryModuleSyntax(_written[moduleIndex]);
        if (syntax is null) return false;
        var governed = _governedSymbolNames.Value;
        foreach (var decl in syntax.Declarations)
        {
            if (decl is FunctionDeclarationSyntax fn && string.Equals(fn.Name, fnName, StringComparison.Ordinal))
                return !GreenTouchesGoverned(fn.Node.Green, governed);
        }
        return false;
    }

    private sealed record StrippedModuleCache(GreenElement[] StrippedChildren, int[] DeclarationChildSlots);

    private IncrementalAnalysis(
        IReadOnlyList<ParsedModule> written, Config.TrulicProjectConfig? config, AnalysisResult baseline, string? unavailable)
    {
        _written = written;
        _config = config;
        _baseline = baseline;
        _program = baseline.Program ?? new ProgramFacts(new Dictionary<string, SymbolTable>(), [], [], true);
        Unavailable = unavailable;
        _calls = new Lazy<CallGraph>(() => CallGraph.Build(baseline.Modules));
        _emitContext = new Lazy<Naming.EmitContext>(() => Naming.EmitContext.Build(baseline.Modules));
        _visibleAliases = [.. baseline.Modules.Select(module => new Lazy<NumericNarrowingAnalyzer.VisibleAliases>(
            () => NumericNarrowingAnalyzer.VisibleAliases.For(module, baseline.Modules)))];
        _entryRaising = [.. baseline.Modules.Select((_, i) => new Lazy<string?>(() => EntryRaising(i, baseline)))];
        _strippedModules = [.. baseline.Modules.Select(module => new Lazy<StrippedModuleCache?>(() => BuildStrippedCache(module)))];
        _strippedBaselineDecls = [.. baseline.Modules.Select((_, i) => new Lazy<System.Collections.Immutable.ImmutableArray<Hir.BoundDecl>>(
            () => BuildStrippedBaselineDecls(i, baseline)))];
        _scopeFeatures = new Lazy<ScopeFeatureFlags>(() => ComputeScopeFeatures(baseline.Modules));
        _governedSymbolNames = new Lazy<HashSet<string>>(() => ComputeGovernedSymbolNames(baseline.Modules));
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

    /// <summary>The aliases visible in the module at <paramref name="moduleIndex"/>, which a change to a function
    /// body does not change.</summary>
    internal NumericNarrowingAnalyzer.VisibleAliases VisibleAliasesOf(int moduleIndex) => _visibleAliases[moduleIndex].Value;

    internal static IncrementalAnalysis FromBaseline(
        IReadOnlyList<ParsedModule> modules,
        Config.TrulicProjectConfig? config,
        AnalysisResult baseline) =>
        new(modules, config, baseline, UnavailableFor(modules, baseline, config));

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
                if (declaration is ProjectionDeclarationSyntax or TagDeclarationSyntax)
                    return $"{module.Name} declares a projection or a tag";
                if (ContainsKind(declaration.Node.Green, SyntaxKind.EmitStatement))
                    return $"{module.Name} emits events";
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
        var written = _written[moduleIndex];
        var writtenSyntax = VariantDomains.TryModuleSyntax(written);
        var changedSyntax = VariantDomains.TryModuleSyntax(changed);
        if (writtenSyntax is null || changedSyntax is null || changed.SyntaxTree is null)
        {
            fullBecause = "the changed module has no syntax tree";
            return null;
        }

        var declarationIndex = ChangedFunction(written, writtenSyntax, changed, changedSyntax, out fullBecause);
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
        if (_entryRaising[moduleIndex].Value is { } raising)
        {
            fullBecause = $"{changed.Name}.{raising} raises a kind at its entry";
            return null;
        }
        if (ContainsKind(changedFn.Node.Green, SyntaxKind.EmitStatement))
        {
            // The program's event unions and emitting functions come from the baseline, where no module emits.
            fullBecause = "the change emits events";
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
        // Strip the kept function's unchanged verify/forall blocks when the baseline had no diagnostics in that
        // function and the unstripped function keeps its verification blocks after the body.
        var stripKeptVerify = !_baseline.ModuleDiagnostics.Any(InWritten)
            && changedFn.VerificationBeforeBody.Count == 0;

        var skeletonTree = BuildSkeletonTreeCached(moduleIndex, changed.SyntaxTree, declarationIndex, stripKeptVerify);
        var skeleton = changed with { SyntaxTree = skeletonTree };
        var program = _baseline.Modules.ToArray();
        program[moduleIndex] = skeleton;
        var analysis = SemanticAnalyzer.AnalyzeChange(program, _config, new Change(this, moduleIndex, declarationIndex, stripKeptVerify), preconditionAdvice);

        bool InChange(ModuleDiagnostic report) =>
            string.Equals(report.ModuleName, changed.Name, StringComparison.Ordinal)
            && TransitionDecoration.Within(report.Diagnostic.Location, span);
        // A module with an error below TRULIC3000 reports no complexity ceiling (SemanticAnalyzer.AnalyzeCore).
        var ceilingDropped = _config?.Complexity?.Max is not null
            && analysis.ModuleDiagnostics.Any(report => InChange(report) && report.Diagnostic.Severity == DiagnosticSeverity.Error
                && string.CompareOrdinal(report.Diagnostic.Code, "TRULIC3000") < 0);
        bool Kept(ModuleDiagnostic report) =>
            !InWritten(report)
            && !(ceilingDropped && report.Diagnostic.Code == DiagnosticCodes.ComplexityCeilingExceeded
                && string.Equals(report.ModuleName, changed.Name, StringComparison.Ordinal));
        var diagnostics = _baseline.ModuleDiagnostics.Where(Kept)
            .Concat(analysis.ModuleDiagnostics.Where(InChange))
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
        return new Result(diagnostics, modules, typed)
        {
            ChangedDeclarationIndex = declarationIndex,
            PreconditionRewrites = mergedRewrites,
            SkeletonHir = skeletonHir,
            ChangedBoundFunction = changedBoundFn,
        };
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

    private static int ChangedFunction(
        ParsedModule written, ModuleSyntax writtenSyntax, ParsedModule changed, ModuleSyntax changedSyntax,
        out string? fullBecause)
    {
        fullBecause = null;
        if (!string.Equals(written.Name, changed.Name, StringComparison.Ordinal)
            || writtenSyntax.IsExtern != changedSyntax.IsExtern
            || !ImportsEqual(writtenSyntax.Imports, changedSyntax.Imports)
            || !written.ImplPaths.SequenceEqual(changed.ImplPaths, StringComparer.Ordinal)
            || writtenSyntax.Declarations.Count != changedSyntax.Declarations.Count)
        {
            fullBecause = "the change reaches the module's header or declaration list";
            return -1;
        }
        var index = -1;
        for (var k = 0; k < writtenSyntax.Declarations.Count; k++)
        {
            if (SyntaxViewEqual(writtenSyntax.Declarations[k], changedSyntax.Declarations[k]))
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
            fullBecause = "the change leaves every declaration as it was";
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
            || !SyntaxViewEqual(before.ReturnType, after.ReturnType)
            || !SyntaxListEqual(before.RejectsChannels, after.RejectsChannels)
            || !SyntaxListEqual(before.Params, after.Params)
            || !before.Capabilities.SequenceEqual(after.Capabilities, StringComparer.Ordinal)
            || !SyntaxListEqual(before.Tags, after.Tags)
            || !SyntaxListEqual(before.ReturnTags, after.ReturnTags)
            || !before.Fulfills.SequenceEqual(after.Fulfills, StringComparer.Ordinal)
            || !string.Equals(before.Because, after.Because, StringComparison.Ordinal)
            || !SyntaxTextEqual(before.VerifyBlocks, after.VerifyBlocks)
            || !SyntaxTextEqual(before.ForallBlocks, after.ForallBlocks))
        {
            fullBecause = "the change reaches the function's signature or its verify blocks";
            return -1;
        }
        return index;
    }

    private static bool ImportsEqual(IReadOnlyList<ImportSyntax> left, IReadOnlyList<ImportSyntax> right)
    {
        if (left.Count != right.Count)
            return false;
        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (!string.Equals(a.ModulePath, b.ModulePath, StringComparison.Ordinal)
                || !string.Equals(a.Alias, b.Alias, StringComparison.Ordinal)
                || !a.TypeList.SequenceEqual(b.TypeList, StringComparer.Ordinal)
                || !Equals(a.Location, b.Location))
                return false;
        }
        return true;
    }

    private static bool SyntaxViewEqual(SyntaxView? left, SyntaxView? right) =>
        (left is null && right is null)
        || (left is not null && right is not null
            && Equals(left.Location, right.Location)
            && Equals(left.End, right.End)
            && (ReferenceEquals(left.Node.Green, right.Node.Green)
                || string.Equals(left.Node.ToString(), right.Node.ToString(), StringComparison.Ordinal)));

    /// <summary>Whether the views read alike wherever they sit. A function's verification follows its statements, so a
    /// body change that adds a line moves it; the new run reports everything inside the changed function.</summary>
    private static bool SyntaxTextEqual<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : SyntaxView =>
        left.Count == right.Count
        && left.Select((view, i) => string.Equals(view.Node.ToString(), right[i].Node.ToString(), StringComparison.Ordinal)).All(same => same);

    private static bool SyntaxListEqual<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : SyntaxView
    {
        if (left.Count != right.Count)
            return false;
        for (var i = 0; i < left.Count; i++)
            if (!SyntaxViewEqual(left[i], right[i]))
                return false;
        return true;
    }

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
