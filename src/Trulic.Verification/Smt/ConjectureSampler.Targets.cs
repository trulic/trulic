using System.Globalization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    private sealed partial class EquivalenceSide
    {
        /// <summary>The inputs of the rows of the rule, without the rows whose inputs <paramref name="hidden"/> protects.</summary>
        public IEnumerable<Dictionary<string, object>> Examples(int limit, DocRedaction? hidden = null)
        {
            var written = _function.Verify.SelectMany(block => block.Rows);
            foreach (var (row, source) in _core.Core.Verify.SelectMany(block => block.Rows).Zip(written).Take(limit))
            {
                if (hidden is not null && source.Inputs.Any(input => hidden.ProtectsValue(_hir, input.Value))) continue;
                _run.ResetForNextObservation();
                Dictionary<string, object> values = new(StringComparer.Ordinal);
                try
                {
                    foreach (var (slot, raw) in _run.Run(() => _run.Evaluator.RowInputs(_hir.Name, row)))
                        if (slot.Kind is BoundRowSlotKind.Parameter or BoundRowSlotKind.Capability &&
                            SampleValues.FromEvaluator(raw, _run.Program.Program) is { } value)
                            values.Add(slot.Name, value);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && OperationalReason(ex) is null)
                {
                    continue;
                }
                if (_function.Parameters.All(parameter => values.ContainsKey(parameter.Name))) yield return values;
            }
        }

        public bool Admits(object[] tuple)
        {
            // The capabilities follow the parameters, and no check limits them.
            if (tuple.Length < _paramTypes.Length)
                return false;
            if (_allParamsScalar)
            {
                for (var i = 0; i < _paramTypes.Length; i++)
                {
                    var val = tuple[i];
                    if (val is null) return false;
                    if (_paramKinds[i] == ScalarKind.Integer)
                    {
                        if (val is not System.Numerics.BigInteger bi || bi < long.MinValue || bi > long.MaxValue)
                            return false;
                    }
                }
                return true;
            }
            _run.ResetForNextObservation();
            IVerificationRunContext? previous = null;
            if (_sessionActive)
                _run.Evaluator.BeginRun(_cancellationToken);
            else
                previous = _run.BeginDirectRun();
            try
            {
                for (var i = 0; i < _paramTypes.Length; i++)
                {
                    if (!SampleValues.TryToEvaluator(_run.Evaluator, tuple[i], _paramTypes[i], _core.Module, _core.Core, out _))
                        return false;
                }
                return true;
            }
            catch (Exception ex) when (ex is SampleLandingRejectedException or SampleCheckRejectedException
                or CoreForallRejectionException or AliasValidationException or RecordValidationException
                || _run.LandingOf(ex) is not null)
            {
                return false;
            }
            finally
            {
                if (_sessionActive)
                    _run.ClearCalls();
                else
                    _run.EndDirectRun(previous);
            }
        }

        public bool Admits(Dictionary<string, object> arguments)
        {
            _run.ResetForNextObservation();
            try
            {
                return _run.Run(() =>
                {
                    var parameters = _core.Core.Parameters;
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        var parameter = parameters[i];
                        if (!arguments.TryGetValue(parameter.SourceName, out var value))
                            return false;
                        if (!SampleValues.TryToEvaluator(_run.Evaluator, value, _paramTypes[i], _core.Module, _core.Core, out _))
                            return false;
                    }
                    return true;
                });
            }
            catch (Exception ex) when (ex is SampleLandingRejectedException or SampleCheckRejectedException
                || _run.LandingOf(ex) is not null) { return false; }
        }
    }

    internal static Dictionary<string, object>? ModelArguments(BoundFunctionDecl function, BoundModule hir,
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

    private static IEnumerable<BoundNode> AssertionRoots(BoundForall? claim, int assertion)
    {
        if (claim is not null)
        {
            if (claim.Where is { } filter) yield return filter;
            yield return claim.Rows[assertion];
        }
    }

    private static string? Slot(BoundExpr expression) => HirBinder.Unwrap(expression) switch
    {
        BoundPath { Head: BoundParameterSymbol or BoundForallBinderSymbol } path => string.Join(".", path.Parts),
        BoundMemberAccess member when Slot(member.Object) is { } owner => owner + "." + member.Member,
        BoundCapabilityReference capability => capability.Name,
        _ => Binder(expression),
    };

    private sealed record TargetSet(BoundNode[] Nodes, TaintAnalyzer.ProtectedResults Protected, BoundExpr? Filter, RecordValue? State = null);

    private static object? Threshold(BoundExpr bound, BoundModule hir, TargetSet? targets)
    {
        if (targets?.State is { } state && bound is BoundFieldReference field && state.Fields.TryGetValue(field.Name, out var current))
            return current;
        if (bound is BoundLiteral { Kind: LiteralKind.Boolean } boolean) return boolean.Value == "true";
        if (bound is BoundConstReference { Symbol: BoundDeclarationSymbol symbol }
            && !(targets?.Protected ?? Disclosure(hir).Results).Contains(symbol) && hir.TryConstantValue(symbol, out var held))
            return SampleValues.FromEvaluator(held);
        if (bound is BoundBinary { Operator: "/" } division && SignedNumeral(division.Left) is { } numerator
            && SignedNumeral(division.Right) is { } denominator && denominator != 0)
            return Rational.FromDecimal(numerator) / Rational.FromDecimal(denominator);
        if (SignedNumeral(bound) is not { } number) return null;
        var literal = bound is BoundUnary unary ? HirBinder.Unwrap(unary.Operand) : bound;
        if (literal is BoundLiteral { Kind: LiteralKind.Decimal } digits && decimal.TryParse(
            digits.Value.Replace("_", "", StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var scaled)
            && scaled == Math.Abs(number)) return bound is BoundUnary { Operator: "-" } ? -scaled : scaled;
        return number;
    }

    private static (BoundExpr Bound, bool Reverse)? ComparedWith(BoundBinary test, string slot)
    {
        if (test.Operator is not ("<" or "<=" or ">" or ">=" or "==" or "!=")) return null;
        var reverse = Slot(test.Right) == slot;
        if (!reverse && Slot(test.Left) != slot) return null;
        return (HirBinder.Unwrap(reverse ? test.Left : test.Right), reverse);
    }

    private static object[] Targets(InputSlot input, BoundModule hir, TargetSet? targets, Axis axis) => input.Type is { } type
        ? Targets(input.Name, type, hir, targets, axis)
        : Targets(input.Name, HostScalar.Of(axis.Values[0])?.Name, hir, targets, axis);

    private static object[] Targets(string slot, BoundType type, BoundModule hir, TargetSet? targets, Axis axis) =>
        Targets(slot, hir.Analysis.BaseTypeName(type), hir, targets, axis);

    private static object[] Targets(string slot, string? name, BoundModule hir, TargetSet? targets, Axis axis)
    {
        if (targets is null) return axis.Values;
        var scalar = name is null ? null : HostScalar.Named(name);
        var values = new List<object>();
        foreach (var node in targets.Nodes)
        {
            if (name == "Boolean" && node is BoundUnary { Operator: "!" } negated && Slot(negated.Operand) == slot)
                values.Add(false);
            if (name == "Boolean" && node is BoundExpr read && Slot(read) == slot && values.Count == 0)
                values.Add(true);
            if (node is not BoundBinary test || ComparedWith(test, slot) is not { } comparison) continue;
            var (bound, reverse) = comparison;
            if (BoundModule.SymbolOf(bound) is BoundVariantSymbol member
                && axis.Values.OfType<VariantValue>().FirstOrDefault(v => v.Variant == member.Name && v.Payload is null) is { } choice)
            {
                values.Add(choice);
                continue;
            }
            var lower = reverse ? test.Operator == ">" : test.Operator == "<";
            var upper = reverse ? test.Operator == "<" : test.Operator == ">";
            var constant = scalar is not null && bound is BoundLiteral { Kind: LiteralKind.String } written
                ? scalar.TryRead(written.Value) : Threshold(bound, hir, targets);
            if (constant is null) continue;
            if (scalar is not null && scalar.Holds(constant))
            {
                var near = scalar.Near(constant);
                if (near is [var below, var above] && (lower || upper)) values.Add(lower ? below : above);
                values.AddRange([constant, .. near]);
                continue;
            }
            if (name == "String" && constant is string)
            {
                values.Add(constant);
                continue;
            }
            if (name == "Boolean" && constant is bool flag)
            {
                values.Add(test.Operator == "!=" ? !flag : flag);
                continue;
            }
            if (!IsExactNumber(constant)) continue;
            var number = ToRational(constant);
            if (name == "Rational")
            {
                values.Add(number);
                if (targets.State is not null) values.Add(number - Rational.FromDecimal(0.01m));
            }
            if (name == "Integer" && number.Denominator.IsOne && number >= long.MinValue && number <= long.MaxValue)
            {
                var n = number.Numerator;
                if (lower && n > long.MinValue) values.Add(n - 1);
                if (upper && n < long.MaxValue) values.Add(n + 1);
                values.Add(n);
                if (n > long.MinValue) values.Add(n - 1);
                if (n < long.MaxValue) values.Add(n + 1);
            }
            if (name == "Decimal" && constant is decimal d)
            {
                values.Add(d);
                if (MatchArmSubsumption.NextDecimal(-d) is { } below) values.Add(-below);
                if (MatchArmSubsumption.NextDecimal(d) is { } above) values.Add(above);
            }
        }
        return [.. values.Where(value => axis.Fits(value) && axis.Admits?.Invoke(value) != false), .. axis.Values];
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
