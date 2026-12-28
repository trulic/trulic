using System;
using System.Collections.Generic;
using System.Threading;
using Trulic.Compiler.Config;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>The Core-IR evaluator of a program: it runs pure Trulic over the lowered core IR, with the evidence the
/// emitted C# records. One evaluator runs on one thread at a time; each run is bound by the budget it was built with.
/// <para>A construct the evaluator does not run, or a run past its budget, throws <see cref="CoreEvaluationRefusal"/>;
/// a refused row (<see cref="CoreRowEntry.Refusal"/>) says nothing about the row, and the caller runs the emitted C#
/// instead.</para></summary>
internal sealed partial class CoreEvaluator
{
    private readonly CoreInterpreter _interpreter;
    private IReadOnlyList<CoreRowEntry>? _rows;
    private readonly IReadOnlyDictionary<string, ulong>? _targetHashes;

    private CoreEvaluator(
        CoreProgram program, CoreEvaluationBudget budget, IReadOnlyDictionary<string, ulong>? targetHashes, CoreBranchSites? sites = null)
    {
        Program = program;
        Budget = budget;
        Sites = sites ?? CoreBranchSites.Of(program);
        _interpreter = new CoreInterpreter(program, budget, Sites);
        _targetHashes = targetHashes;
    }

    /// <summary>Lowers <paramref name="modules"/>, each read from the path at the same index of
    /// <paramref name="modulePaths"/>, into an evaluator. <paramref name="targetHashes"/> gives each row's entry the
    /// logic hash of its target, as the emitted manifest does; without it the hash is 0. A module that
    /// <paramref name="typed"/> holds, such as one of the analysis that checked <paramref name="modules"/>, is bound over
    /// that typing instead of typed again.</summary>
    public static CoreEvaluator Build(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        CoreEvaluationBudget? budget = null,
        IReadOnlyDictionary<string, ulong>? targetHashes = null,
        Analysis.ModuleAnalysisSet? typed = null) =>
        new(CoreProgram.Build(modules, modulePaths, config, typed), budget ?? new CoreEvaluationBudget(), targetHashes);

    /// <summary>Lowers pre-bound <paramref name="modules"/> (plus any synthesized <paramref name="extraFunctions"/>)
    /// into an evaluator without re-binding or mutating <see cref="ParsedModule.Declarations"/>.</summary>
    public static CoreEvaluator Build(
        IReadOnlyList<Hir.BoundModule> modules,
        IReadOnlyList<(string ModuleName, Hir.BoundFunctionDecl Function)>? extraFunctions = null,
        IReadOnlyList<string>? modulePaths = null,
        TrulicProjectConfig? config = null,
        CoreEvaluationBudget? budget = null,
        IReadOnlyDictionary<string, ulong>? targetHashes = null) =>
        new(CoreProgram.Build(modules, extraFunctions, modulePaths, config), budget ?? new CoreEvaluationBudget(), targetHashes);

    /// <summary>Builds a lazy evaluator over pre-bound <paramref name="modules"/> that lowers and indexes only the
    /// modules whose rows are requested or called during execution.</summary>
    public static CoreEvaluator BuildLazy(
        IReadOnlyList<Hir.BoundModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config = null,
        CoreEvaluationBudget? budget = null,
        IReadOnlyDictionary<string, ulong>? targetHashes = null)
    {
        var sites = CoreBranchSites.CreateLazy();
        var program = CoreProgram.BuildLazy(modules, modulePaths, config, sites.IndexModule);
        return new(program, budget ?? new CoreEvaluationBudget(), targetHashes, sites);
    }

    /// <summary>The lowered program the evaluator runs.</summary>
    public CoreProgram Program { get; }

    /// <summary>The step and call-depth budget each run is bound by.</summary>
    public CoreEvaluationBudget Budget { get; }

    /// <summary>The branch sites of the program, numbered as the evaluator records them.</summary>
    public CoreBranchSites Sites { get; }

    /// <summary>Each branch site table keyed by its target, as <c>EmittedBranchSite</c> tables of the emitted C# are:
    /// the branch ids a run's evidence records index these.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables => Sites.Tables;

    /// <summary>One entry per verify row and value judgement of the program, named and placed as the emitted manifest
    /// names and places it. Run them with the verification executor; read each entry's refusal after its run.</summary>
    public IReadOnlyList<CoreRowEntry> Rows => _rows ??= _interpreter.RowEntries(_targetHashes);

    /// <summary>Only the entries matching <paramref name="selectEntry"/>, avoiding building unselected entries
    /// and (when <paramref name="moduleFilter"/> is given) avoiding lowering untouched modules.</summary>
    public IReadOnlyList<CoreRowEntry> RowsFor(
        Func<string, string, bool> selectEntry, ISet<string>? targetFilter = null, ISet<string>? moduleFilter = null) =>
        _interpreter.RowEntries(_targetHashes, selectEntry, targetFilter, moduleFilter);

    /// <summary>Calls <c>module.function</c> through its public entry with <paramref name="arguments"/>, as values of
    /// the evaluator's value model (runtime scalars and containers, and evaluated declared values). The call records
    /// its evidence on the active run, if any.</summary>
    /// <exception cref="CoreEvaluationRefusal">The call runs a construct the evaluator does not run, or exceeds the
    /// budget.</exception>
    public object? Call(string module, string function, object?[] arguments, CancellationToken cancellationToken = default) =>
        Call(module, function, arguments, capabilities: null, cancellationToken);

    /// <summary>Calls a <c>contextual</c> function with the <paramref name="capabilities"/> it takes, by name.</summary>
    public object? Call(string module, string function, object?[] arguments, IReadOnlyDictionary<string, object?>? capabilities,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var target = Program.Function(module, function)
            ?? throw new CoreEvaluationRefusal($"the function {module}.{function} has no core IR");
        BeginRun(cancellationToken);
        return _interpreter.InvokeEntry(target, arguments, caller: null, capabilities);
    }
}
