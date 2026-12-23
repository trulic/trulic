using System.Collections.Generic;

namespace Trulic.Compiler.CoreIr.Evaluation;

internal sealed partial class CoreEvaluator
{
    internal CoreInterpreter History => _interpreter;
}

internal sealed partial class CoreInterpreter
{
    internal object? Start(MachineInfo machine, string example)
    {
        _examples?.Clear();
        return example.Length == 0 ? Seed(machine, machine.Core)
            : ExampleValue(machine.OwnerType, example, machine.Core, new Frame(machine.Module, 1));
    }

    internal object? Step(MachineInfo machine, int index, object? state, object?[] arguments, bool fact)
    {
        if (!fact)
            return InvokeTransition(machine, index, state, arguments, new Dictionary<string, object?>(), machine.Core);
        if (machine.EntryChecked)
        {
            if (machine.StateChecked) WalkChecks(machine.OwnerType, state, machine.Module.Analysis, machine.Core);
            WalkChecks(machine.Block.Handles[index].Union.Type!, arguments[0], machine.Module.Analysis, machine.Core);
        }
        return FactBody(machine, index, state, arguments[0], machine.Core, live: true);
    }
}
