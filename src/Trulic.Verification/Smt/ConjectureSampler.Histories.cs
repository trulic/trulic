using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    internal static bool ProtectedHistory(BoundModule module)
    {
        var tags = Disclosure(module).Tags;
        var modules = SampleProgram.ModulesFor(module).ToArray();
        var index = Array.FindIndex(modules, m => m.Name == module.Name);
        return ModuleLinks.Of(modules).WithImports([index]).Select(i => module.Declaring(modules[i]))
            .SelectMany(m => m.Declarations).SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundTag>()
            .Any(tag => tags.Contains(tag.Name));
    }

    // A reached state can contain options and maps that no input generator constructs.
    private sealed record ReachedState(string Binder, object Value);

    internal static CaseVerdict? CheckHistoryClaim(BoundModule module, TransitionClaimFunctions.Claim claim,
        int row, object? state, IReadOnlyList<object> arguments, CancellationToken token)
    {
        if (claim.Function is not { } function || claim.Block is not { } block) return null;
        var slots = ParameterSlots(block, block.Rows[row], includeNamed: true);
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        var offset = state is null ? 0 : 1;
        ReachedState? reached = null;
        if (arguments.Count + offset != function.Parameters.Length) return null;
        for (var i = 0; i < function.Parameters.Length; i++)
        {
            var value = i < offset ? SampleValues.FromEvaluator(state)! : arguments[i - offset];
            if (slots.TryGetValue(function.Parameters[i].Name, out var name))
            {
                if (i < offset) reached = new(name, state!);
                if (!values.TryAdd(name, value) && !ValueEquals(values[name], value))
                    return new(CaseKind.Excluded, false);
                continue;
            }
            var input = HirBinder.Unwrap(block.Rows[row].Inputs[i].Value);
            if (BoundModule.SymbolOf(input) is BoundVariantSymbol member)
            {
                if (value is not VariantValue variant || variant.Variant != member.Name)
                    return new(CaseKind.Excluded, false);
                continue;
            }
            if (Threshold(input, module, null) is not { } expected) return null;
            if (!ValueEquals(expected, value)) return new(CaseKind.Excluded, false);
        }
        if (values.Count != block.Bindings.Length) return null;
        return EvaluatedForall.Of(block, function, module, cancellationToken: token).Judge(values, row, reached);
    }

    internal static bool FitsHistory(BoundModule module, BoundType type, object value) =>
        HistoryDomain(type, module, "", null)?.Fits(value) == true;

    private static Axis? HistoryDomain(BoundType type, BoundModule module, string slot, TargetSet? targets) =>
        Domain(type, module, 0, EquivalenceSeeds.None, slot, targets)
            ?? (module.Analysis.BaseTypeName(type) == "String" ? TextDomain([], EquivalenceSeeds.None) : null);

    internal static IEnumerable<object[]> HistoryArguments(BoundModule module, EngineBatch.Move move, BoundTransitions block, object? state)
    {
        var command = move.Fact ? null : block.Entries[move.Index];
        var targets = command is null ? null : new TargetSet([.. HirWalk.DescendantsAndSelf(command)], Disclosure(module).Results,
            null, state as RecordValue);
        var axes = new object[move.Types.Length][];
        for (var i = 0; i < axes.Length; i++)
        {
            var name = command?.Parameters[i].Name ?? "";
            var type = move.Types[i];
            if (HistoryDomain(type, module, name, targets) is not { Values.Length: > 0 } axis) yield break;
            axes[i] = Targets(name, type, module, targets, axis).Where(axis.Fits).Distinct().Take(12).ToArray();
            if (axes[i].Length == 0) yield break;
        }
        foreach (var tuple in Neighbours(axes)) yield return tuple;
    }
}
