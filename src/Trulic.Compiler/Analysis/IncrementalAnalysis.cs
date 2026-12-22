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
                if (TransitionOwnership.BlockOf(declaration) is not null)
                    return $"{module.Name} declares transitions";
                if (ContainsKind(declaration.Node.Green, SyntaxKind.EmitStatement))
                    return $"{module.Name} emits events";
            }
        }
        return null;
    }

    /// <summary>The change <see cref="SemanticAnalyzer"/> analyzes in place of the whole program: the module at
    /// <see cref="ModuleIndex"/> of the program it is given, whose declaration at <see cref="DeclarationIndex"/>
    /// is the changed function.</summary>
    internal sealed record Change(IncrementalAnalysis Scope, int ModuleIndex, int DeclarationIndex);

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

        var skeletonTree = BuildSkeletonTree(changed.SyntaxTree, declarationIndex);
        var skeleton = changed with { SyntaxTree = skeletonTree };
        var program = _baseline.Modules.ToArray();
        program[moduleIndex] = skeleton;
        var analysis = SemanticAnalyzer.AnalyzeChange(program, _config, new Change(this, moduleIndex, declarationIndex), preconditionAdvice);

        var writtenFn = writtenSyntax.Declarations[declarationIndex];
        IReadOnlyList<(SourceLocation Start, SourceLocation End)> span = [(changedStart, changedEnd)];
        IReadOnlyList<(SourceLocation Start, SourceLocation End)> writtenSpan = [(writtenFn.Location, writtenFn.End)];
        bool InChange(ModuleDiagnostic report) =>
            string.Equals(report.ModuleName, changed.Name, StringComparison.Ordinal)
            && TransitionDecoration.Within(report.Diagnostic.Location, span);
        // The baseline reports of the changed function sit inside its written span, which a shorter body leaves behind.
        bool InWritten(ModuleDiagnostic report) =>
            string.Equals(report.ModuleName, changed.Name, StringComparison.Ordinal)
            && TransitionDecoration.Within(report.Diagnostic.Location, writtenSpan);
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
        return new Result(diagnostics, modules, typed)
        {
            ChangedDeclarationIndex = declarationIndex,
            PreconditionRewrites = mergedRewrites,
        };
    }

    /// <summary>The baseline symbol tables, with the table of <paramref name="skeleton"/>'s module reading its
    /// functions from <paramref name="skeleton"/>.</summary>
    internal Dictionary<string, SymbolTable> TablesWith(ParsedModule skeleton)
    {
        var tables = new Dictionary<string, SymbolTable>(_program.Tables.Count, StringComparer.Ordinal);
        foreach (var pair in _program.Tables)
            tables[pair.Key] = pair.Value;
        tables[skeleton.Name] = _program.Tables[skeleton.Name].CloneWithReplacedModuleFunctions(skeleton);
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
            && string.Equals(left.Node.ToString(), right.Node.ToString(), StringComparison.Ordinal));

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
    internal static SyntaxTree BuildSkeletonTree(SyntaxTree source, int keptDeclarationIndex)
    {
        var rootChildren = source.Green.Children;
        var newRootChildren = new GreenElement[rootChildren.Length];
        for (var i = 0; i < rootChildren.Length; i++)
        {
            if (rootChildren[i] is GreenNode { Kind: SyntaxKind.Module } moduleNode)
                newRootChildren[i] = StripModuleGreen(moduleNode, keptDeclarationIndex);
            else
                newRootChildren[i] = rootChildren[i];
        }
        return new SyntaxTree(source.Text, new GreenNode(source.Green.Kind, newRootChildren), source.Diagnostics);
    }

    private static GreenNode StripModuleGreen(GreenNode moduleNode, int keptDeclarationIndex)
    {
        var children = moduleNode.Children;
        var updated = new GreenElement[children.Length];
        var declIndex = 0;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is GreenNode child && IsDeclarationKind(child.Kind))
            {
                updated[i] = declIndex == keptDeclarationIndex ? child : StripDeclarationGreen(child);
                declIndex++;
            }
            else
            {
                updated[i] = children[i];
            }
        }
        return new GreenNode(moduleNode.Kind, updated);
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
