using System;
using System.Collections;
using System.Collections.Generic;
using Trulic.Runtime;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>Stands for every value of one type. The evaluator moves and stores it, and refuses to read it. So a run that
/// gives a result gives the same result for each of those values.</summary>
/// <remarks>A host comparison can answer without a call to <see cref="Equals"/>: <c>"x".Equals(opaque)</c> is false.
/// So each comparison of the evaluator goes through <see cref="EvaluatedObject.ValuesEqual"/>, and each one that the runtime
/// makes itself through <c>CoreInterpreter.Inspected</c>.</remarks>
internal sealed class OpaqueValue(object source)
{
    /// <summary>What the value came from. The owner of the run gives it a meaning.</summary>
    public object Source { get; } = source;

    public override bool Equals(object? obj) => throw Read();

    public override int GetHashCode() => throw Read();

    public override string ToString() => throw Read();

    internal static CoreEvaluationRefusal Read() => new("a rule reads a value that stands for every value of its type");

    /// <summary>Whether <paramref name="value"/> or a part of it is opaque.</summary>
    internal static bool Within(object? value) => value switch
    {
        OpaqueValue => true,
        null or string => false,
        EvaluatedAlias alias => Within(alias.Value),
        EvaluatedRecord record => Array.Exists(record.Values, Within),
        EvaluatedCase @case => Array.Exists(@case.Values, Within),
        EvaluatedTypeUnion union => Within(union.Value),
        Option<object?> option => option.IsSome && Within(option.Value),
        Result<object?, object?> result => Within(result.IsError ? result.Error : result.Value),
        DomainOutcome<object?> outcome => Within(outcome.Result),
        KeyValuePair<object, object?> entry => Within(entry.Key) || Within(entry.Value),
        IEnumerable items => AnyWithin(items),
        _ => false,
    };

    private static bool AnyWithin(IEnumerable items)
    {
        foreach (var item in items)
            if (Within(item)) return true;
        return false;
    }

    /// <summary>Whether <paramref name="value"/> is opaque below its alias layers. Such a value already passed the checks of
    /// each layer: the owner of the run chose it from the values of the alias, or a landing took it without a read.</summary>
    internal static bool Beneath(object? value)
    {
        while (value is EvaluatedAlias alias) value = alias.Value;
        return value is OpaqueValue;
    }
}
