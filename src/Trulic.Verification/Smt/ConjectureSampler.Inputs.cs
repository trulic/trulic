using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Runtime;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    private static string? Binder(BoundExpr expression) =>
        HirBinder.Unwrap(expression) is BoundReference { Symbol: BoundForallBinderSymbol or BoundParameterSymbol } binder
            ? binder.Name : null;

    internal static Dictionary<string, string> ParameterSlots(BoundForall claim, BoundVerifyRow assertion, bool includeNamed)
    {
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var input in assertion.Inputs)
        {
            var value = includeNamed && HirBinder.Unwrap(input.Value) is BoundFieldInit { IsMapEntry: false } named
                ? named.Value : input.Value;
            if (input.Slot is { Type: { } type } slot
                && (slot.Kind == BoundRowSlotKind.Parameter || includeNamed && slot.Kind == BoundRowSlotKind.Capability)
                && Binder(value) is { } name
                && claim.Bindings.FirstOrDefault(b => b.Name == name)?.Type is { } range
                && ModuleAnalysis.SameType(type, range))
                slots.Add(slot.Name, name);
        }
        return slots;
    }

    private static IEnumerable<Dictionary<string, object>> Examples(
        BoundForall claim, EvaluatedForall judge, int limit)
    {
        if (limit == 0 || claim.Bindings.IsEmpty) yield break;
        foreach (var assertion in claim.Rows)
        {
            // Keep the ordinary sampler's candidate order stable for a given seed.
            var slots = ParameterSlots(claim, assertion, includeNamed: false);
            if (slots.Values.Distinct(StringComparer.Ordinal).Count() != claim.Bindings.Length)
                continue;

            foreach (var example in judge.ExampleInputs(slots, limit))
            {
                yield return example;
                if (--limit == 0) yield break;
            }
        }
    }

    private static List<object>[] ComparisonInputs(BoundForall claim, List<DrawnBinding> bindings, int limit)
    {
        var inputs = bindings.Select(_ => new List<object>()).ToArray();
        foreach (var node in HirWalk.DescendantsAndSelf(claim))
        {
            if (node is not BoundBinary { Operator: "<" or "<=" or ">" or ">=" or "==" or "!=" } comparison)
                continue;
            Add(comparison.Left, comparison.Right);
            Add(comparison.Right, comparison.Left);
        }
        return inputs;

        void Add(BoundExpr operand, BoundExpr literal)
        {
            if (Binder(operand) is not { } name || SignedNumeral(literal) is not { } value) return;
            var index = bindings.FindIndex(b => b.Name == name);
            if (index < 0 || inputs[index].Count >= limit) return;
            var values = inputs[index];
            switch (bindings[index].TypeName)
            {
                case "Integer" when value >= long.MinValue && value <= long.MaxValue && value == decimal.Truncate(value):
                    foreach (var n in new[] { value, value - 1, value + 1 })
                        if (n >= long.MinValue && n <= long.MaxValue) Include((BigInteger)n);
                    break;
                case "Decimal":
                    Include(value);
                    if (MatchArmSubsumption.NextDecimal(-value) is { } below) Include(-below);
                    if (MatchArmSubsumption.NextDecimal(value) is { } above) Include(above);
                    break;
                case "Rational":
                    Include(Rational.FromDecimal(value));
                    break;
            }

            void Include(object candidate)
            {
                if (values.Count < limit && !values.Contains(candidate)) values.Add(candidate);
            }
        }
    }
}
