using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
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
    private readonly IReadOnlyList<ModuleDecl> _written;
    private readonly Config.TrulicProjectConfig? _config;
    private readonly AnalysisResult _baseline;
    private readonly ProgramFacts _program;
    private readonly Lazy<CallGraph> _calls;
    private readonly Lazy<Naming.EmitContext> _emitContext;
    private readonly Lazy<NumericNarrowingAnalyzer.VisibleAliases>[] _visibleAliases;
    private readonly Lazy<string?>[] _entryRaising;

    private IncrementalAnalysis(
        IReadOnlyList<ModuleDecl> written, Config.TrulicProjectConfig? config, AnalysisResult baseline, string? unavailable)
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

    /// <summary>Analyzes <paramref name="modules"/> in full, as <see cref="SemanticAnalyzer"/>'s mutation analysis
    /// does, and keeps what a change to one function body is analyzed against.</summary>
    public static IncrementalAnalysis Of(
        IReadOnlyList<ModuleDecl> modules,
        Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? modulePaths,
        string? configDirectory)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));
        var baseline = SemanticAnalyzer.AnalyzeForMutation(modules, config, modulePaths, configDirectory);
        return new IncrementalAnalysis(modules, config, baseline, UnavailableFor(modules, baseline, config));
    }

    private static string? UnavailableFor(IReadOnlyList<ModuleDecl> written, AnalysisResult baseline, Config.TrulicProjectConfig? config)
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
            if (TryModuleSyntax(module) is { } syntax)
            {
                foreach (var declaration in syntax.Declarations)
                {
                    if (declaration is ProjectionDeclarationSyntax or TagDeclarationSyntax)
                        return $"{module.Name} declares a projection or a tag";
                    if (TransitionOwnership.BlockOf(declaration) is not null)
                        return $"{module.Name} declares transitions";
                    if (ContainsKind(declaration.Node.Green, SyntaxKind.EmitStatement))
                        return $"{module.Name} emits events";
                }
                continue;
            }
            foreach (var declaration in module.Declarations)
            {
                if (declaration is ProjectionDecl or TagDecl)
                    return $"{module.Name} declares a projection or a tag";
                if (TransitionOwnership.BlockOf(declaration) is not null)
                    return $"{module.Name} declares transitions";
                if (Contains<EmitStatement>(declaration))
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
        IReadOnlyList<ModuleDecl> Modules,
        ModuleAnalysisSet Typed)
    {
        public IReadOnlyList<Diagnostic> Diagnostics { get; } = [.. ModuleDiagnostics.Select(report => report.Diagnostic)];
    }

    /// <summary>Analyzes the program with the module at <paramref name="moduleIndex"/> replaced by
    /// <paramref name="changed"/>. Returns null, with the reason in <paramref name="fullBecause"/>, when the change is
    /// not one function body of that module with its signature and verify blocks unchanged.</summary>
    public Result? Analyze(int moduleIndex, ModuleDecl changed, out string? fullBecause)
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
        var writtenSyntax = TryModuleSyntax(written);
        var changedSyntax = TryModuleSyntax(changed);
        int declarationIndex;
        SourceLocation changedStart;
        SourceLocation changedEnd;
        if (writtenSyntax is not null && changedSyntax is not null)
        {
            declarationIndex = ChangedFunction(written, writtenSyntax, changed, changedSyntax, out fullBecause);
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
            changedStart = changedFn.Location;
            changedEnd = changedFn.End;
        }
        else
        {
            declarationIndex = ChangedFunction(written, changed, out fullBecause);
            if (declarationIndex < 0)
                return null;
            var function = (FunctionDecl)changed.Declarations[declarationIndex];
            if (_entryRaising[moduleIndex].Value is { } raising)
            {
                fullBecause = $"{changed.Name}.{raising} raises a kind at its entry";
                return null;
            }
            if (Contains<EmitStatement>(function))
            {
                // The program's event unions and emitting functions come from the baseline, where no module emits.
                fullBecause = "the change emits events";
                return null;
            }
            if (function.End is null)
            {
                fullBecause = "the changed function has no end position";
                return null;
            }
            if (_calls.Value.IntroducesCycle(changed.Name, function))
            {
                fullBecause = "the change closes a call cycle";
                return null;
            }
            changedStart = function.Location;
            changedEnd = function.End;
        }

        var skeleton = changed with
        {
            Declarations = [.. changed.Declarations.Select((declaration, k) => k == declarationIndex ? declaration : Signature(declaration))],
        };
        var program = _baseline.Modules.ToArray();
        program[moduleIndex] = skeleton;
        var analysis = SemanticAnalyzer.AnalyzeChange(program, _config, new Change(this, moduleIndex, declarationIndex));

        IReadOnlyList<(SourceLocation Start, SourceLocation End)> span = [(changedStart, changedEnd)];
        bool InChange(ModuleDiagnostic report) =>
            string.Equals(report.ModuleName, changed.Name, StringComparison.Ordinal)
            && TransitionDecoration.Within(report.Diagnostic.Location, span);
        // A module with an error below TRULIC3000 reports no complexity ceiling (SemanticAnalyzer.AnalyzeCore).
        var ceilingDropped = _config?.Complexity?.Max is not null
            && analysis.ModuleDiagnostics.Any(report => InChange(report) && report.Diagnostic.Severity == DiagnosticSeverity.Error
                && string.CompareOrdinal(report.Diagnostic.Code, "TRULIC3000") < 0);
        bool Kept(ModuleDiagnostic report) =>
            !InChange(report)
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
        return new Result(diagnostics, modules, typed);
    }

    /// <summary>The baseline symbol tables, with the table of <paramref name="skeleton"/>'s module reading its
    /// functions from <paramref name="skeleton"/>.</summary>
    internal Dictionary<string, SymbolTable> TablesWith(ModuleDecl skeleton)
    {
        var tables = new Dictionary<string, SymbolTable>(_program.Tables.Count, StringComparer.Ordinal);
        foreach (var pair in _program.Tables)
            tables[pair.Key] = pair.Value;
        tables[skeleton.Name] = _program.Tables[skeleton.Name].CloneWithReplacedModuleFunctions(skeleton);
        return tables;
    }

    /// <summary>The baseline typing of every module but the changed one, which is typed again with only its changed
    /// function's body.</summary>
    internal ModuleAnalysisSet AnalysesWith(IReadOnlyList<ModuleDecl> program, Change change)
    {
        var skeleton = program[change.ModuleIndex];
        var function = (FunctionDecl)skeleton.Declarations[change.DeclarationIndex];
        var analysis = _baseline.Analyses!.For(_baseline.Modules[change.ModuleIndex]).WithSingleFunction(skeleton, program, function);
        return ModuleAnalysisSet.Compose(
            program,
            program.Select((module, k) => (module, k == change.ModuleIndex ? analysis : _baseline.Analyses.For(module))));
    }

    private static int ChangedFunction(
        ModuleDecl written, ModuleSyntax writtenSyntax, ModuleDecl changed, ModuleSyntax changedSyntax,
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
            || !SyntaxListEqual(before.ReturnTags, after.ReturnTags)
            || !before.Fulfills.SequenceEqual(after.Fulfills, StringComparer.Ordinal)
            || !string.Equals(before.Because, after.Because, StringComparison.Ordinal)
            || !SyntaxListEqual(before.VerifyBlocks, after.VerifyBlocks)
            || !SyntaxListEqual(before.ForallBlocks, after.ForallBlocks))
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

    private static bool SyntaxListEqual<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : SyntaxView
    {
        if (left.Count != right.Count)
            return false;
        for (var i = 0; i < left.Count; i++)
            if (!SyntaxViewEqual(left[i], right[i]))
                return false;
        return true;
    }

    private static ModuleSyntax? TryModuleSyntax(ModuleDecl module) =>
        module.SyntaxTree is { } tree
        && (tree.Module is null
            || (ReferenceEquals(module.Declarations, tree.Module.Declarations)
                && ReferenceEquals(module.Imports, tree.Module.Imports)))
            ? ModuleSyntax.Of(tree)
            : null;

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

    /// <summary>The index of the one function declaration that differs between <paramref name="written"/> and
    /// <paramref name="changed"/>, or -1 with the reason when the change is anything else.</summary>
    private static int ChangedFunction(ModuleDecl written, ModuleDecl changed, out string? fullBecause)
    {
        fullBecause = null;
        if (!string.Equals(written.Name, changed.Name, StringComparison.Ordinal)
            || written.IsExtern != changed.IsExtern
            || !written.Imports.SequenceEqual(changed.Imports)
            || !written.ImplPaths.SequenceEqual(changed.ImplPaths, StringComparer.Ordinal)
            || written.Declarations.Count != changed.Declarations.Count)
        {
            fullBecause = "the change reaches the module's header or declaration list";
            return -1;
        }
        var index = -1;
        for (var k = 0; k < written.Declarations.Count; k++)
        {
            if (ReferenceEquals(written.Declarations[k], changed.Declarations[k]))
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
        if (written.Declarations[index] is not FunctionDecl before || changed.Declarations[index] is not FunctionDecl after)
        {
            fullBecause = "the change is not to a function";
            return -1;
        }
        if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal)
            || before.Kind != after.Kind
            || before.Visibility != after.Visibility
            || !Equals(before.ReturnType, after.ReturnType)
            || !Equals(before.Rejects, after.Rejects)
            || !before.MoreRejects.SequenceEqual(after.MoreRejects)
            || !before.Params.SequenceEqual(after.Params)
            || !before.Capabilities.SequenceEqual(after.Capabilities, StringComparer.Ordinal)
            || !before.ReturnTags.SequenceEqual(after.ReturnTags)
            || !before.Fulfills.SequenceEqual(after.Fulfills, StringComparer.Ordinal)
            || !string.Equals(before.Because, after.Because, StringComparison.Ordinal)
            || !ReferenceEquals(before.VerifyBlocks, after.VerifyBlocks)
            || !ReferenceEquals(before.ForallBlocks, after.ForallBlocks))
        {
            fullBecause = "the change reaches the function's signature or its verify blocks";
            return -1;
        }
        return index;
    }

    /// <summary>A declaration reduced to what another declaration's analysis reads of it: a function keeps its
    /// signature, and no declaration keeps its verify blocks.</summary>
    private static AstNode Signature(AstNode declaration) => declaration switch
    {
        FunctionDecl function => function with
        {
            Body = null,
            Checks = [],
            VerifyBlocks = [],
            ForallBlocks = [],
        },
        TypeAliasDecl alias => alias with { VerifyBlocks = [] },
        _ => declaration,
    };

    private static bool Contains<T>(AstNode node) where T : AstNode
    {
        if (node is T)
            return true;
        foreach (var child in AstWalk.Children(node))
        {
            if (Contains<T>(child))
                return true;
        }
        return false;
    }
}
