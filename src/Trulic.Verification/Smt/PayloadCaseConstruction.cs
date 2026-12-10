using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Verification.Smt;

internal static class PayloadCaseConstruction
{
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

    internal static Func<AstNode, string?> TableUnionOf(BoundModule hir) => node =>
        hir.TypeOf(node) is { TypeArguments.Count: 0 } type ? hir.Analysis.BaseTypeName(type.Type) : null;

    internal static Func<AstNode, bool> CallsOf(ModuleAnalysis analysis) => TransitionTargets.CallsBy(analysis);
}
