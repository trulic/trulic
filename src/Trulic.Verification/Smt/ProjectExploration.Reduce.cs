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
        var pending = new Queue<Action>();
        while (attempts < limit)
        {
            var prior = best;
            Fields(best.Values, fields =>
            {
                var candidate = new SearchInput(original.Source, fields);
                attempts++;
                if (Check(candidate) != Reproduction.Confirmed) return false;
                best = candidate;
                return true;
            });
            while (attempts < limit && pending.TryDequeue(out var next)) next();
            if (ReferenceEquals(prior, best)) break;
        }
        return new(status, best, attempts);

        // Try siblings before smaller cuts and individual items can spend the rest of the budget.
        void Visit(object value, Func<object, bool> accept)
        {
            if (value is IReadOnlyList<object> list)
            {
                if (list.Count > 0 && !accept(Array.Empty<object>()))
                    pending.Enqueue(() => Shorten(list, accept));
                return;
            }
            foreach (var simpler in Smaller(value, module))
            {
                if (attempts == limit || accept(simpler)) return;
            }
            switch (value)
            {
                case RecordValue record:
                    pending.Enqueue(() => Fields(record.Fields, fields => accept(record with { Fields = fields })));
                    break;
                case VariantValue { Payload: { } items } variant:
                    pending.Enqueue(() => Elements(items, payload => accept(variant with { Payload = payload })));
                    break;
                case Option<object?> { IsSome: true } option:
                    pending.Enqueue(() => Visit(option.Value!, held => accept(Option.Some<object?>(held))));
                    break;
                case MapValue { Entries: [_, ..] entries }:
                    pending.Enqueue(() => Elements([.. entries.Select(pair => pair.Value!)], held =>
                        accept(new MapValue([.. entries.Zip(held, (pair, value) => new KeyValuePair<object, object?>(pair.Key, value))]))));
                    break;
            }
        }

        void Shorten(IReadOnlyList<object> list, Func<object, bool> accept)
        {
            foreach (var (start, length) in Cuts(list.Count).Skip(1))
            {
                if (attempts == limit || accept(list.Take(start).Concat(list.Skip(start + length)).ToArray())) return;
            }
            pending.Enqueue(() => Elements(list, accept));
        }

        void Fields(IReadOnlyDictionary<string, object> values, Func<Dictionary<string, object>, bool> accept)
        {
            foreach (var (name, value) in values)
            {
                if (attempts == limit) return;
                Visit(value, simpler =>
                {
                    var changed = new Dictionary<string, object>(values, StringComparer.Ordinal) { [name] = simpler };
                    if (!accept(changed)) return false;
                    values = changed;
                    return true;
                });
            }
        }

        void Elements(IReadOnlyList<object> values, Func<object[], bool> accept)
        {
            for (var i = 0; i < values.Count && attempts < limit; i++)
            {
                var index = i;
                Visit(values[index], simpler =>
                {
                    var changed = values.ToArray();
                    changed[index] = simpler;
                    if (!accept(changed)) return false;
                    values = changed;
                    return true;
                });
            }
        }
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
            case Option<object?> { IsSome: true }:
                yield return Option.None<object?>();
                break;
            case MapValue { Entries: [_, ..] entries }:
                foreach (var (start, length) in Cuts(entries.Count))
                    yield return new MapValue([.. entries.Take(start), .. entries.Skip(start + length)]);
                break;
            case var scalar when HostScalar.Of(scalar) is { } host:
                foreach (var smaller in host.Smaller(scalar)) yield return smaller;
                break;
            case VariantValue variant:
                if (module?.Declaration<BoundUnionDecl>(variant.Union) is { } union)
                    foreach (var member in union.Variants.Where(m => m.Fields.Length == 0))
                        if (variant.Payload is { Count: > 0 } || string.CompareOrdinal(member.Name, variant.Variant) < 0)
                            yield return new VariantValue(variant.Union, member.Name);
                break;
        }
    }

    private static IEnumerable<(int Start, int Length)> Cuts(int count)
    {
        for (var size = count; size > 0; size /= 2)
            for (var i = 0; i < count; i += size)
                yield return (i, Math.Min(size, count - i));
    }
}
