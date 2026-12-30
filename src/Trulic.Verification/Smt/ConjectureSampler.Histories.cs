using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    private static readonly ConditionalWeakTable<BoundModule, StrongBox<bool>> TaggedCache = new();

    /// <summary>Whether the module or its imports use a redacting tag.</summary>
    internal static bool UsesRedactingTag(BoundModule module) => TaggedCache.GetValue(module, static m => new(FindRedactingTag(m))).Value;

    private static bool FindRedactingTag(BoundModule module)
    {
        var tags = Disclosure(module).Tags;
        if (tags.Count == 0) return false;
        var modules = SampleProgram.ModulesFor(module).ToArray();
        var index = Array.FindIndex(modules, m => m.Name == module.Name);
        return ModuleLinks.Of(modules).WithImports([index]).Select(i => module.Declaring(modules[i]))
            .SelectMany(m => m.Declarations).SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundTag>()
            .Any(tag => tags.Contains(tag.Name));
    }

    // A reached state can contain a value that no input generator constructs.
    private sealed record ReachedCall(string? Binder, object? State, Dictionary<string, object> FixedInputs)
    {
        internal CaseVerdict? CheckInputs(CoreForallCase bound, int index)
        {
            if (FixedInputs.Count == 0) return null;
            try
            {
                var inputs = bound.Inputs(index);
                foreach (var (name, actual) in FixedInputs)
                {
                    var raw = inputs.FirstOrDefault(pair => pair.Slot.Name == name).Value;
                    if (SampleValues.FromEvaluator(raw) is not { } expected)
                        return new(CaseKind.BindingUnevaluated, false);
                    if (!ValueEquals(expected, actual)) return new(CaseKind.Excluded, false);
                }
                return null;
            }
            catch (Exception error) when (DefectOf(error) is not null)
            {
                return new(CaseKind.BindingUnevaluated, false);
            }
        }
    }

    internal sealed class HistoryClaimChecker
    {
        private readonly TransitionClaimFunctions.Claim _claim;
        private readonly EvaluatedForall? _evaluated;
        private readonly Dictionary<string, string>[]? _slotsByRow;

        internal HistoryClaimChecker(BoundModule module, TransitionClaimFunctions.Claim claim, CancellationToken token)
        {
            _claim = claim;
            if (claim.Function is { } function && claim.Block is { } block)
            {
                _evaluated = EvaluatedForall.Of(block, function, module, cancellationToken: token);
                _slotsByRow = new Dictionary<string, string>[block.Rows.Length];
                for (var r = 0; r < block.Rows.Length; r++)
                    _slotsByRow[r] = ParameterSlots(block, block.Rows[r], includeNamed: true);
            }
        }

        internal CaseVerdict? Check(int row, object? state, IReadOnlyList<object> arguments)
        {
            if (_evaluated is null || _slotsByRow is null
                || _claim.Function is not { } function || _claim.Block is not { } block)
                return null;
            var slots = _slotsByRow[row];
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            var offset = state is null ? 0 : 1;
            var fixedInputs = new Dictionary<string, object>(StringComparer.Ordinal);
            string? stateBinder = null;
            if (arguments.Count + offset != function.Parameters.Length) return null;
            for (var i = 0; i < function.Parameters.Length; i++)
            {
                var value = i < offset ? SampleValues.FromEvaluator(state)! : arguments[i - offset];
                if (slots.TryGetValue(function.Parameters[i].Name, out var name))
                {
                    if (i < offset) stateBinder = name;
                    if (!values.TryAdd(name, value) && !ValueEquals(values[name], value))
                        return new(CaseKind.Excluded, false);
                    continue;
                }
                fixedInputs.Add(function.Parameters[i].Name, value);
            }
            if (values.Count != block.Bindings.Length) return null;
            return _evaluated.Judge(values, row, new(stateBinder, state, fixedInputs));
        }
    }

    internal static bool FitsHistory(BoundModule module, BoundType type, object value) =>
        Domain(type, module, 0, EquivalenceSeeds.None, "", null)?.Fits(value) == true;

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
            if (Domain(type, module, 0, EquivalenceSeeds.None, name, targets) is not { Values.Length: > 0 } axis) yield break;
            axes[i] = Targets(name, type, module, targets, axis).Where(axis.Fits).Distinct().Take(12).ToArray();
            if (axes[i].Length == 0) yield break;
        }
        foreach (var tuple in Neighbours(axes)) yield return tuple;
    }
}
