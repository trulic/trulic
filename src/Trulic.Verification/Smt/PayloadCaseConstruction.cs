using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Verification.Smt;

internal static class PayloadCaseConstruction
{
    /// <summary>A payload case a value builds: the union, the case, and the value of each payload field in the
    /// case's field order. <see cref="Written"/> lists the field indexes in the order the source writes the values,
    /// the order in which they run (ADR-0072).</summary>
    internal sealed record BuiltCase(string Union, EffectiveVariant Case, IReadOnlyList<BoundExpr> Values)
    {
        public IReadOnlyList<int> Written { get; init; } = [.. Enumerable.Range(0, Values.Count)];
    }

    /// <summary>The payload case <paramref name="node"/> builds, written as a call <c>Rejected(reason)</c> or
    /// <c>Status.Rejected(reason)</c>, or as a construction <c>Status.Rejected { Reason: reason }</c>; null for any other
    /// value, and for a call of a function.</summary>
    internal static BuiltCase? Of(
        BoundExpr node,
        Func<string, IReadOnlyList<EffectiveVariant>?> variantsOf,
        Func<BoundExpr, string?> bareUnion,
        Func<BoundExpr, bool> callsFunction,
        Func<string, bool>? isLocal = null)
    {
        if (node is BoundCall && callsFunction(node)) return null;
        var (spelled, arguments, literal) = node switch
        {
            BoundCall { Callee: var callee } call when HirBinder.Unwrap(callee).WrittenName is { } name =>
                ((IReadOnlyList<string>)[name], (IReadOnlyList<BoundExpr>)call.Arguments, (IReadOnlyList<BoundFieldInit>?)null),
            BoundCall { Callee: var callee } call when HirBinder.Unwrap(callee).WrittenPath is { } parts =>
                (parts, call.Arguments, null),
            BoundRecord { Written.Arity: 0 } record => (record.Written.Head.Split('.'), null, record.Fields),
            BoundMap { Written.Arity: 0 } map => (map.Written.Head.Split('.'), null, map.Entries),
            _ => ((IReadOnlyList<string>?)null, (IReadOnlyList<BoundExpr>?)null, (IReadOnlyList<BoundFieldInit>?)null),
        };
        if (spelled is null || spelled.Count == 0) return null;
        if (spelled.Count >= 2 && isLocal?.Invoke(spelled[0]) == true) return null;

        var caseName = spelled[^1];
        var union = spelled.Count switch
        {
            1 => bareUnion(node),
            >= 3 when spelled[^2] == "Variants" => spelled[^3],
            _ => spelled[^2],
        };
        if (union is null
            || variantsOf(union) is not { } variants
            || variants.FirstOrDefault(v => v.Name == caseName) is not { Holds: null, PayloadFields.Count: > 0 } found)
        {
            return null;
        }

        IReadOnlyList<int>? written = null;
        if (literal is not null)
        {
            if (literal.Count != found.PayloadFields.Count
                || literal.Any(a => a.Path.Length != 1 || a.IsMapEntry)
                || literal.Select(a => a.Path[0]).Distinct(StringComparer.Ordinal).Count() != literal.Count)
            {
                return null;
            }
            var byField = literal.ToDictionary(a => a.Path[0], a => a.Value, StringComparer.Ordinal);
            if (!found.PayloadFields.All(byField.ContainsKey)) return null;
            arguments = [.. found.PayloadFields.Select(field => byField[field])];
            written = [.. literal.Select(a => IndexOf(found.PayloadFields, a.Path[0]))];
        }
        if (arguments!.Count != found.PayloadFields.Count || arguments.Any(a => HirBinder.Unwrap(a) is BoundFieldInit))
        {
            return null;
        }
        var built = new BuiltCase(union, found, arguments);
        return written is null ? built : built with { Written = written };
    }

    private static int IndexOf(IReadOnlyList<string> fields, string field)
    {
        for (var i = 0; i < fields.Count; i++)
        {
            if (string.Equals(fields[i], field, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    /// <summary>The base type the typed IR gives a value with no type arguments, the union a bare case name such as
    /// <c>Rejected(reason)</c> builds.</summary>
    internal static Func<BoundExpr, string?> TableUnionOf(BoundModule hir) => node =>
        (node.Synthesized ? node.Type : hir.TypeAt(node)) is { TypeArguments.Count: 0 } type
            ? hir.Analysis.BaseTypeName(type)
            : null;

    /// <summary>Whether a call calls a function rather than building a case.</summary>
    internal static Func<BoundExpr, bool> CallsOf(ModuleAnalysis analysis)
    {
        var calls = TransitionTargets.CallsBy(analysis);
        return node => !node.Synthesized && SyntaxView.Of(node.Syntax) is { } view && calls(view);
    }
}
