using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    internal static bool ProtectedHistory(BoundModule module)
    {
        var tags = Disclosure(module).Tags;
        return SampleProgram.ModulesFor(module).Select(m => module.Declaring(m))
            .SelectMany(m => m.Declarations).SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundTag>()
            .Any(tag => tags.Contains(tag.Name));
    }

    internal static CaseVerdict? CheckHistoryClaim(BoundModule module, TransitionClaimFunctions.Claim claim,
        int row, object? state, IReadOnlyList<object> arguments, CancellationToken token)
    {
        if (claim.Function is not { } function || claim.Block is not { } block) return null;
        var slots = ParameterSlots(block, block.Rows[row], includeNamed: true);
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        var offset = state is null ? 0 : 1;
        if (arguments.Count + offset != function.Parameters.Length) return null;
        for (var i = 0; i < function.Parameters.Length; i++)
        {
            if (!slots.TryGetValue(function.Parameters[i].Name, out var name)) return null;
            var value = i < offset ? state! : arguments[i - offset];
            if (!values.TryAdd(name, value)) return null;
        }
        if (values.Count != block.Bindings.Length) return null;
        return EvaluatedForall.Of(block, function, module, cancellationToken: token).Judge(values, row);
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
