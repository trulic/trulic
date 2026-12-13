using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Verification.Smt;

internal static class PayloadCaseConstruction
{
    /// <summary>A payload case a value builds: the union, the case, and the value of each payload field in the
    /// case's field order.</summary>
    internal sealed record BuiltCase(string Union, EffectiveVariant Case, IReadOnlyList<BoundExpr> Values);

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
        }
        if (arguments!.Count != found.PayloadFields.Count || arguments.Any(a => HirBinder.Unwrap(a) is BoundFieldInit))
        {
            return null;
        }
        return new BuiltCase(union, found, arguments);
    }

    /// <summary>The base type the typed IR gives a value with no type arguments, the union a bare case name such as
    /// <c>Rejected(reason)</c> builds.</summary>
    internal static Func<BoundExpr, string?> TableUnionOf(BoundModule hir) => node =>
        hir.TypeAt(node) is { TypeArguments.Count: 0 } type ? hir.Analysis.BaseTypeName(type) : null;

    /// <summary>Whether a call calls a function rather than building a case.</summary>
    internal static Func<BoundExpr, bool> CallsOf(ModuleAnalysis analysis)
    {
        var calls = TransitionTargets.CallsBy(analysis);
        return node => calls(node.Syntax);
    }

    internal sealed record Built(string Union, EffectiveVariant Case, IReadOnlyList<AstNode> Values);

    internal static Built? Of(
        AstNode node,
        Func<string, IReadOnlyList<EffectiveVariant>?> variantsOf,
        Func<AstNode, string?> bareUnion,
        Func<AstNode, bool> callsFunction,
        Func<string, bool>? isLocal = null)
    {
        if (node is CallExpr && callsFunction(node)) return null;
        var (spelled, arguments, literal) = node switch
        {
            CallExpr { Target: IdentifierExpr id } call => ((IReadOnlyList<string>)[id.Name], call.Arguments, (ConstructExpr?)null),
            CallExpr { Target: QualifiedIdentifierExpr q } call => (q.Parts, call.Arguments, null),
            ConstructExpr { Type.TypeArgs.Count: 0 } construct => (construct.Type.Name.Split('.'), null, construct),
            _ => ((IReadOnlyList<string>?)null, (IReadOnlyList<AstNode>?)null, (ConstructExpr?)null),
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

        if (literal is not null)
        {
            if (literal.Assignments.Count != found.PayloadFields.Count
                || literal.Assignments.Any(a => a.Path.Count != 1 || a.IsMapEntry)
                || literal.Assignments.Select(a => a.Path[0]).Distinct(StringComparer.Ordinal).Count() != literal.Assignments.Count)
            {
                return null;
            }
            var byField = literal.Assignments.ToDictionary(a => a.Path[0], a => a.Value, StringComparer.Ordinal);
            if (!found.PayloadFields.All(byField.ContainsKey)) return null;
            arguments = [.. found.PayloadFields.Select(field => byField[field])];
        }
        if (arguments!.Count != found.PayloadFields.Count || arguments.Any(a => a is FieldAssignment))
        {
            return null;
        }
        return new Built(union, found, arguments);
    }

    internal static Func<AstNode, string?> SyntaxTableUnionOf(BoundModule hir) => node =>
        hir.TypeOf(node) is { TypeArguments.Count: 0 } type ? hir.Analysis.BaseTypeName(type) : null;

    internal static Func<AstNode, bool> SyntaxCallsOf(ModuleAnalysis analysis) => TransitionTargets.CallsBy(analysis);
}
