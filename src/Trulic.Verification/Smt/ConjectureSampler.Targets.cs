using System.Globalization;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    private sealed partial class EquivalenceSide
    {
        public IEnumerable<Dictionary<string, object>> Examples(int limit)
        {
            foreach (var row in _core.Core.Verify.SelectMany(block => block.Rows).Take(limit))
            {
                var run = NewRun();
                Dictionary<string, object> values = new(StringComparer.Ordinal);
                try
                {
                    foreach (var (slot, raw) in run.Run(() => run.Evaluator.RowInputs(_hir.Name, row)))
                        if (slot.Kind == BoundRowSlotKind.Parameter &&
                            SampleValues.FromEvaluator(raw, run.Program.Program) is { } value)
                            values.Add(slot.Name, value);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && OperationalReason(ex) is null)
                {
                    continue;
                }
                if (values.Count == _function.Parameters.Length) yield return values;
            }
        }

        public bool Admits(IReadOnlyDictionary<string, object> arguments)
        {
            var run = NewRun();
            try { run.Run(() => Arguments(run, arguments)); }
            catch (Exception ex) when (ex is SampleLandingRejectedException or SampleCheckRejectedException
                || run.LandingOf(ex) is not null) { return false; }
            return true;
        }
    }

    private static Dictionary<string, object>? ModelArguments(BoundFunctionDecl function, BoundModule hir,
        IReadOnlyDictionary<string, OutcomeReachability.ModelInput> model)
    {
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var parameter in function.Parameters)
        {
            if (!model.TryGetValue(parameter.Name, out var input) || parameter.Type.Type is not { } type) return null;
            var name = hir.Analysis.BaseTypeName(type);
            object? value = input.Variant is { } variant ? new VariantValue(name, variant)
                : input.Text.StartsWith(SmtTypeMapping.OpaqueSortPrefix, StringComparison.Ordinal)
                    ? null : EquivalenceWitness.Read(input.Text, name);
            if (value is null) return null;
            result.Add(parameter.Name, value);
        }
        return result;
    }

    private static object[] Targets(BoundParameter parameter, BoundFunctionDecl function, BoundModule hir)
    {
        if (parameter.Type.Type is not { } type) return [];
        var name = hir.Analysis.BaseTypeName(type);
        var values = new List<object>();
        var roots = function.Checks.Select(c => (BoundNode)c.Condition).Append(function.Body!);
        foreach (var node in roots.SelectMany(HirWalk.DescendantsAndSelf))
        {
            if (node is BoundParameterReference boolean && boolean.Name == parameter.Name && name == "Boolean")
                values.Add(true);
            if (node is not BoundBinary { Operator: "<" or "<=" or ">" or ">=" or "==" or "!=" } test)
                continue;
            var reverse = HirBinder.Unwrap(test.Right) is BoundParameterReference right && right.Name == parameter.Name;
            if (!reverse && !(HirBinder.Unwrap(test.Left) is BoundParameterReference left && left.Name == parameter.Name))
                continue;
            var bound = HirBinder.Unwrap(reverse ? test.Left : test.Right);
            var lower = reverse ? test.Operator == ">" : test.Operator == "<";
            var upper = reverse ? test.Operator == "<" : test.Operator == ">";
            var constant = bound is BoundConstReference { Symbol: BoundDeclarationSymbol symbol }
                && hir.TryConstantValue(symbol, out var held) ? held : SignedNumeral(bound);
            if (constant is null) continue;
            if (name == "Boolean" && constant is bool flag) { values.Add(flag); continue; }
            if (!IsExactNumber(constant)) continue;
            var number = ToRational(constant);
            if (name == "Rational") values.Add(number);
            if (name == "Integer" && number.Denominator.IsOne && number >= long.MinValue && number <= long.MaxValue)
            {
                var n = new BigInteger(number.ToIntegerExact());
                if (lower && n > long.MinValue) values.Add(n - 1);
                if (upper && n < long.MaxValue) values.Add(n + 1);
                values.Add(n);
                if (n > long.MinValue) values.Add(n - 1);
                if (n < long.MaxValue) values.Add(n + 1);
            }
            if (name == "Decimal" && constant is decimal d)
            {
                if (bound is BoundLiteral literal && decimal.TryParse(literal.Value, NumberStyles.Number,
                    CultureInfo.InvariantCulture, out var scaled) && scaled == d) d = scaled;
                values.Add(d);
                if (MatchArmSubsumption.NextDecimal(-d) is { } below) values.Add(-below);
                if (MatchArmSubsumption.NextDecimal(d) is { } above) values.Add(above);
            }
        }
        return [.. values];
    }

    private static IEnumerable<object[]> Neighbours(object[][] axes)
    {
        var start = axes.Select(axis => axis[0]).ToArray();
        yield return start;
        if (axes.Length == 0) yield break;
        for (var index = 1; index < axes.Max(axis => axis.Length); index++)
        for (var slot = 0; slot < axes.Length; slot++)
        {
            if (index >= axes[slot].Length) continue;
            var tuple = (object[])start.Clone();
            tuple[slot] = axes[slot][index];
            yield return tuple;
        }
    }
}
