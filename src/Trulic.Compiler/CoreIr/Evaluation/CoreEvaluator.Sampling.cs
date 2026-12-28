using System;
using System.Collections.Generic;
using System.Threading;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>The runs a sampler makes over the evaluator (<see cref="CoreInterpreter.ForallRow"/>): each run starts
/// with <see cref="BeginRun"/>, which resets the budget, and reports failed checks to <see cref="Observer"/>.</summary>
internal sealed partial class CoreEvaluator
{
    /// <summary>A new evaluator of <paramref name="program"/>, whose branch sites <paramref name="sites"/> numbers: a
    /// lowered program and its sites are read-only, so evaluators on several threads share them.</summary>
    public static CoreEvaluator Over(CoreProgram program, CoreBranchSites sites, CoreEvaluationBudget? budget = null) =>
        new(program, budget ?? new CoreEvaluationBudget(), targetHashes: null, sites);

    /// <summary>Whom the runs report failed checks to.</summary>
    public ICoreRunObserver? Observer
    {
        get => _interpreter.Observer;
        set => _interpreter.Observer = value;
    }

    /// <summary>Starts a run bound by the budget and by <paramref name="cancellationToken"/>.</summary>
    public void BeginRun(CancellationToken cancellationToken = default) => _interpreter.BeginRun(cancellationToken);

    /// <summary>The value of the example <paramref name="name"/> that <paramref name="module"/> declares on
    /// <paramref name="owner"/>, whose type is <paramref name="type"/>.</summary>
    public object? Example(CoreProgramModule module, BoundType type, string owner, string name, CancellationToken cancellationToken)
    {
        BeginRun(cancellationToken);
        var at = Program.Declaration(module.Name, owner)?.Decl ?? throw new CoreEvaluationRefusal($"{owner} has no core IR");
        return _interpreter.Example(type, name, module, at);
    }

    /// <summary>The <c>forall</c> block written at <paramref name="at"/> on <c>module.function</c>.</summary>
    public CoreForallScope? Forall(string module, string function, SourceLocation at) =>
        _interpreter.ForallScope(module, function, at);

    /// <summary>The block's binders bound to <paramref name="binders"/>, in the order the block declares them.</summary>
    public CoreForallCase Bind(CoreForallScope scope, IReadOnlyList<object?> binders) =>
        new(_interpreter, scope, CoreInterpreter.ForallFrame(scope, binders));

    /// <summary>Runs <paramref name="function"/>'s checks and body over <paramref name="arguments"/>, with the
    /// capabilities it takes.</summary>
    public object? CallBody(CoreProgramFunction function, object?[] arguments, IReadOnlyDictionary<string, object?>? capabilities = null) =>
        _interpreter.InvokeBody(function, arguments, capabilities);

    /// <summary>The value check <paramref name="clause"/>'s condition of <paramref name="function"/> gives.</summary>
    public object? CheckCondition(CoreProgramFunction function, int clause, object?[] arguments) =>
        _interpreter.CheckCondition(function, clause, arguments);

    /// <summary>The verify row of <paramref name="module"/> written from <paramref name="at"/> to <paramref name="end"/>.</summary>
    public CoreVerifyRow? VerifyRowAt(string module, SourceLocation at, SourceLocation? end) =>
        _interpreter.VerifyRowAt(module, at, end);

    /// <summary>The value of each input <paramref name="row"/> writes, with the slot it fills.</summary>
    public IReadOnlyList<(BoundRowSlot Slot, object? Value)> RowInputs(string module, CoreVerifyRow row) =>
        _interpreter.RowInputs(module, row);

    /// <inheritdoc cref="CoreInterpreter.Land"/>
    public object? Land(BoundType type, object? value, CoreProgramModule module, CoreNode at) =>
        _interpreter.Land(type, value, module, at);

    /// <summary>Attempts to land <paramref name="value"/> into <paramref name="type"/> without throwing on a failed check.</summary>
    public bool TryLand(BoundType type, object? value, CoreProgramModule module, CoreNode at, out object? landed) =>
        _interpreter.TryLand(type, value, module, at, out landed);

    /// <inheritdoc cref="CoreInterpreter.Record"/>
    public EvaluatedRecord Record(
        BoundType type, CoreProgramModule module, Func<string, BoundType?, CoreProgramModule, object?> field, CoreNode at) =>
        _interpreter.Record(type, module, field, at);

    /// <summary>Attempts to build a record of <paramref name="type"/> without throwing on a failed check.</summary>
    public bool TryRecord(
        BoundType type, CoreProgramModule module, Func<string, BoundType?, CoreProgramModule, (bool Ok, object? Value)> field, CoreNode at, out EvaluatedRecord? built) =>
        _interpreter.TryRecord(type, module, field, at, out built);

    /// <inheritdoc cref="CoreInterpreter.IntoTypeUnion"/>
    public object TypeCase(object value, BoundType owner, string name, CoreProgramModule module, CoreNode at) =>
        _interpreter.IntoTypeUnion(value, owner, name, new CoreInterpreter.Frame(module, 1), at);

    public object PayloadCase(BoundType owner, string name, int count,
        Func<int, BoundType, CoreProgramModule, object?> field, CoreProgramModule module, CoreNode at) =>
        _interpreter.PayloadCase(owner, name, count, field, module, at);

    /// <inheritdoc cref="CoreInterpreter.Example"/>
    public object? Example(BoundType owner, string name, CoreProgramModule module, CoreNode at) =>
        _interpreter.Example(owner, name, module, at);

    private Dictionary<(BoundType Owner, string Name), object?>? _memberCache;

    /// <inheritdoc cref="CoreInterpreter.Member"/>
    public object? Member(BoundType owner, string name, CoreProgramModule module, CoreNode at)
    {
        var cache = _memberCache ??= new Dictionary<(BoundType, string), object?>();
        var key = (owner, name);
        if (cache.TryGetValue(key, out var cached))
            return cached;
        var created = _interpreter.Member(owner, name, module, at);
        cache[key] = created;
        return created;
    }

    /// <inheritdoc cref="CoreInterpreter.SettleTo"/>
    public object? Settle(object? value, BoundType? type, CoreProgramModule module) => _interpreter.SettleTo(value, type, module);
}

/// <summary>One binding of a <c>forall</c> block's binders: its <c>where</c> and its rows.</summary>
internal sealed class CoreForallCase
{
    private readonly CoreInterpreter _interpreter;
    private readonly CoreInterpreter.Frame _frame;

    internal CoreForallCase(CoreInterpreter interpreter, CoreForallScope scope, CoreInterpreter.Frame frame)
    {
        _interpreter = interpreter;
        Scope = scope;
        _frame = frame;
    }

    public CoreForallScope Scope { get; }

    /// <summary>Whether the binding passes the block's <c>where</c>.</summary>
    public bool Where() => _interpreter.ForallWhere(Scope, _frame);

    public IReadOnlyList<(BoundRowSlot Slot, object? Value)> Inputs(int index) =>
        _interpreter.RowInputs(Scope.Block.Rows[index], _frame);

    /// <summary>Runs row <paramref name="index"/> for the binding.</summary>
    public CoreForallRowOutcome Row(int index, Func<int, object?[], object?>? subject = null,
        Action<object?[], object?>? observe = null)
    {
        var result = _interpreter.ForallRow(Scope, index, _frame, subject, observe, out var rejected);
        Rejection = rejected;
        return result;
    }

    public object? Rejection { get; private set; }
}
