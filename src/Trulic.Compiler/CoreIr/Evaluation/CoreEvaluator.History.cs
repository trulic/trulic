using System.Collections.Generic;
using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.CoreIr.Evaluation;

internal sealed partial class CoreEvaluator
{
    internal CoreInterpreter History => _interpreter;
}

internal sealed partial class CoreInterpreter
{
    /// <summary>An <see cref="OpaqueValue"/> can reach this evaluator, in a step or in the checks of an input. The paths that
    /// compare or compile without a check stay closed.</summary>
    internal bool TakesOpaque { get; set; }

    /// <summary><paramref name="value"/>, for a runtime operation that compares it: a key, a sort key or a list whose elements it
    /// compares. No evaluator comparison runs there, so an opaque part stops here.</summary>
    private object? Inspected(object? value)
    {
        if (TakesOpaque && OpaqueValue.Within(value)) throw OpaqueValue.Read();
        return value;
    }

    internal object? Start(MachineInfo machine, string example)
    {
        _examples?.Clear();
        return example.Length == 0 ? Seed(machine, machine.Core)
            : ExampleValue(machine.OwnerType, example, machine.Core, new Frame(machine.Module, 1));
    }

    internal object? Step(MachineInfo machine, int index, object? state, object?[] arguments, bool fact,
        IReadOnlyDictionary<string, object?> capabilities)
    {
        if (!fact)
            return InvokeTransition(machine, index, state, arguments, capabilities, machine.Core);
        if (machine.EntryChecked)
        {
            if (machine.StateChecked) WalkChecks(machine.OwnerType, state, machine.Module.Analysis, machine.Core);
            WalkChecks(machine.Block.Handles[index].Union.Type!, arguments[0], machine.Module.Analysis, machine.Core);
        }
        return FactBody(machine, index, state, arguments[0], machine.Core, live: true);
    }

    /// <summary><paramref name="value"/> in the alias layers of <paramref name="type"/>. It stands for values that pass their
    /// checks, so none runs.</summary>
    internal object Opaque(BoundType type, OpaqueValue value, CoreProgramModule module, CoreNode at)
    {
        if (Resolve(type, module.Analysis) is not { AliasHops: > 0 }) return value;
        var alias = AliasOf(type, at);
        return NewAlias(alias, Opaque(alias.Core.Base ?? throw Refuse(at, $"the alias {alias.Key} has no base type"), value, alias.Module, at));
    }
}
