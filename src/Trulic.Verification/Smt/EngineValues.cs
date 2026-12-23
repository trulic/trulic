using System.Collections;
using System.Numerics;
using System.Reflection;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

/// <summary>Crosses the emitted signature independently of the evaluator's argument conversion.</summary>
internal static class EngineValues
{
    internal static object Argument(Type type, object sample)
    {
        if (sample is BigInteger integer) sample = (long)integer;
        if (type.IsInstanceOfType(sample)) return sample;
        if (sample is IReadOnlyList<object> list && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(TrulicList<>))
        {
            var element = type.GenericTypeArguments[0];
            var items = Array.CreateInstance(element, list.Count);
            for (var i = 0; i < list.Count; i++) items.SetValue(Argument(element, list[i]), i);
            return typeof(TrulicList).GetMethod(nameof(TrulicList.Of))!.MakeGenericMethod(element).Invoke(null, [items])!;
        }
        if (sample is VariantValue variant)
        {
            if (type.IsEnum) return Enum.Parse(type, variant.Variant);
            if (type.GetField(variant.Variant)?.GetValue(null) is { } member) return member;
            if (type.GetMethod(variant.Variant, BindingFlags.Public | BindingFlags.Static) is { } factory
                && variant.Payload is { } payload && factory.GetParameters().Length == payload.Count)
                return factory.Invoke(null, factory.GetParameters().Select((p, i) => Argument(p.ParameterType, payload[i])).ToArray())!;
        }
        if (type.GetConstructors() is [var constructor])
        {
            var parameters = constructor.GetParameters();
            if (sample is RecordValue record && record.TypeName == type.Name && parameters.Length == record.Fields.Count)
                return constructor.Invoke(parameters.Select(p => Argument(p.ParameterType, record.Fields[p.Name!])).ToArray());
            if (parameters is [var parameter] && parameter.ParameterType != type)
                return constructor.Invoke([Argument(parameter.ParameterType, sample)]);
        }
        throw new CoreEvaluationRefusal("unsupported emitted parameter");
    }

    private static object? Read(object value, string name) =>
        (value.GetType().GetProperty(name) ?? throw new CoreEvaluationRefusal("unsupported emitted value")).GetValue(value);

    // Entity equality can ignore fields. Rendered numbers can lose scale, and a call can return a nested result.
    internal static bool Equal(object? evaluated, object? emitted)
    {
        if (evaluated is null || emitted is null) return evaluated is null && emitted is null;
        switch (evaluated)
        {
            case decimal number:
                return emitted is decimal other && decimal.GetBits(number).SequenceEqual(decimal.GetBits(other));
            case Result<object?, object?> result:
                return Equals(Read(emitted, "IsOk"), result.IsOk) && (result.IsOk
                    ? Equal(result.Value, Read(emitted, "Value")) : Equal(result.Error, Read(emitted, "Error")));
            case Option<object?> option:
                return Equals(Read(emitted, "IsSome"), option.IsSome)
                    && (!option.IsSome || Equal(option.Value, Read(emitted, "Value")));
            case EvaluatedRejectionUnion rejection:
                return emitted is IRejectionUnion union && Equal(rejection.Kind, union.Kind);
            case EvaluatedTypeUnion unionValue:
                return Equals(unionValue.CaseTag, Read(emitted, "Case")) && Equal(unionValue.Value, Read(emitted, "Value"));
            case EvaluatedAlias alias:
                return alias.HostTypeName == emitted.GetType().Name && Equal(alias.Value, Read(emitted, "Value"));
            case EvaluatedRecord record:
                return record.HostTypeName == emitted.GetType().Name
                    && record.FieldNames.Select((name, i) => Equal(record.Values[i], Read(emitted, name))).All(same => same);
            case EvaluatedEnum member:
                return emitted is Enum e && e.ToString() == member.Member && Convert.ToInt64(e, System.Globalization.CultureInfo.InvariantCulture) == member.Value;
            case EvaluatedCase variant:
                return emitted is IDeclaredVariant otherCase && variant.HostTypeFullName == emitted.GetType().FullName
                    && variant.FieldNames.SequenceEqual(otherCase.Payload.Select(pair => pair.Key))
                    && Sequence(variant.Values, otherCase.Payload.Select(pair => pair.Value));
            case EvaluatedInlineRejection inline:
                return inline.HostTypeFullName == emitted.GetType().FullName;
            case Exception fault:
                return emitted is Exception otherFault && DefectOf(fault) is { } kind && DefectOf(otherFault) == kind;
            case string or long or bool or Rational:
                return evaluated.Equals(emitted);
            case IEnumerable items when emitted is IEnumerable others:
                return Sequence(items.Cast<object?>(), others.Cast<object?>());
            default:
                throw new CoreEvaluationRefusal("unsupported comparison value");
        }
    }

    internal static bool Sequence(IEnumerable<object?> evaluated, IEnumerable<object?> emitted)
    {
        using var right = emitted.GetEnumerator();
        foreach (var item in evaluated)
            if (!right.MoveNext() || !Equal(item, right.Current)) return false;
        return !right.MoveNext();
    }
}
