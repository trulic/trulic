using System.Numerics;
using Trulic.Compiler.Hir;
using Trulic.Runtime;
using Trulic.Verification.ExplorationPolicy;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

internal static partial class ProjectExploration
{
    internal static ReplayedCase Reduce(SearchInput original, ReplayObservation expected, Func<SearchInput, Trial?> execute,
        BoundModule? module = null, int limit = 128)
    {
        Reproduction Check(SearchInput input)
        {
            var trial = execute(input);
            return ExplorationPolicyFunctions.Replay(true, trial is { Lost: false }, ReplayObservation.Of(trial) == expected);
        }

        var status = Check(original);
        if (status != Reproduction.Confirmed) return new(status);
        var best = original;
        var attempts = 0;
        while (attempts < limit)
        {
            var prior = best;
            // Give each argument a chance before a large number takes a second step.
            foreach (var (name, value) in prior.Values)
            {
                foreach (var simpler in Smaller(value, module))
                {
                    if (attempts == limit) return new(status, best, attempts);
                    var fields = new Dictionary<string, object>(best.Values, StringComparer.Ordinal) { [name] = simpler };
                    var candidate = new SearchInput(original.Source, fields);
                    attempts++;
                    if (Check(candidate) != Reproduction.Confirmed) continue;
                    best = candidate;
                    break;
                }
            }
            if (ReferenceEquals(prior, best)) break;
        }
        return new(status, best, attempts);
    }

    private static IEnumerable<Dictionary<string, object>> Edits(IReadOnlyDictionary<string, object> values, BoundModule? module)
    {
        foreach (var (name, value) in values)
            foreach (var simpler in Smaller(value, module))
                yield return new Dictionary<string, object>(values, StringComparer.Ordinal) { [name] = simpler };
    }

    private static IEnumerable<object> Smaller(object value, BoundModule? module)
    {
        switch (value)
        {
            case true:
                yield return false;
                break;
            case BigInteger integer when !integer.IsZero:
                yield return BigInteger.Zero;
                for (var step = integer / 2; !step.IsZero; step /= 2)
                    yield return integer - step;
                break;
            case decimal number when number != 0:
                yield return 0m;
                if (decimal.Truncate(number) != number) yield return decimal.Truncate(number);
                if (Math.Abs(number) >= 2) yield return decimal.Truncate(number / 2);
                break;
            case Rational fraction when !fraction.Numerator.IsZero:
                yield return new Rational(BigInteger.Zero);
                if (!fraction.Denominator.IsOne) yield return new Rational(fraction.Numerator / fraction.Denominator);
                if (BigInteger.Abs(fraction.Numerator) >= 2)
                    yield return new Rational(fraction.Numerator / 2, fraction.Denominator);
                break;
            case string text:
                foreach (var (start, length) in Cuts(text.Length))
                    if ((start == 0 || !char.IsLowSurrogate(text[start]))
                        && (start + length == text.Length || !char.IsLowSurrogate(text[start + length])))
                        yield return text.Remove(start, length);
                break;
            case RecordValue record:
                foreach (var fields in Edits(record.Fields, module)) yield return record with { Fields = fields };
                break;
            case VariantValue variant:
                if (module?.Declaration<BoundUnionDecl>(variant.Union) is { } union)
                    foreach (var member in union.Variants.Where(m => m.Fields.Length == 0))
                        if (variant.Payload is { Count: > 0 } || string.CompareOrdinal(member.Name, variant.Variant) < 0)
                            yield return new VariantValue(variant.Union, member.Name);
                if (variant.Payload is { } payload)
                    foreach (var changed in Elements(payload, module)) yield return variant with { Payload = changed };
                break;
            case IReadOnlyList<object> list:
                foreach (var (start, length) in Cuts(list.Count))
                    yield return list.Take(start).Concat(list.Skip(start + length)).ToArray();
                foreach (var changed in Elements(list, module)) yield return changed;
                break;
        }
    }

    private static IEnumerable<(int Start, int Length)> Cuts(int count)
    {
        for (var size = count; size > 0; size /= 2)
            for (var i = 0; i < count; i += size)
                yield return (i, Math.Min(size, count - i));
    }

    private static IEnumerable<object[]> Elements(IReadOnlyList<object> values, BoundModule? module)
    {
        for (var i = 0; i < values.Count; i++)
            foreach (var simpler in Smaller(values[i], module))
            {
                var changed = values.ToArray();
                changed[i] = simpler;
                yield return changed;
            }
    }
}
