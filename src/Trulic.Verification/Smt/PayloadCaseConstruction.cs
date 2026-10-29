using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// A value of an inline case with a payload, built by either spelling the
/// language has for it (#744): the call form <c>Hold(n)</c> and the record
/// form <c>Checking { Rid: 1, Nights: n }</c>, each bare, owner-qualified
/// (<c>Room.Checking</c>) or in the <c>Room.Variants.Checking</c> spelling a
/// lowered body takes. One reading for the encoder, the refusal gate, the
/// sampler and the transition claim functions, so the two spellings of one
/// value never get two answers.
/// </summary>
internal static class PayloadCaseConstruction
{
    /// <summary>The case a node builds: its union, the case, and the value of
    /// each payload field in the case's field order.</summary>
    internal sealed record Built(string Union, EffectiveVariant Case, IReadOnlyList<AstNode> Values);

    /// <summary>
    /// The case <paramref name="node"/> builds, or null when it builds none:
    /// a call or record literal that names an inline case with a payload, with
    /// one value per field (a record literal naming each field once, by a
    /// one-segment path). A bare name reads its union from
    /// <paramref name="bareUnion"/> (the typed table's type of the node, or
    /// the slot the caller knows). A spelling whose first segment names a
    /// local (<paramref name="isLocal"/>) is a member access, never a case.
    /// A call the typed table resolved to a function
    /// (<paramref name="callsFunction"/>, <see cref="CallsOf"/>) is that
    /// function's call, never a case, whatever case its name spells (#744;
    /// Codex 4408706838): in a value position a function of the name wins
    /// (probe 763), and the emitter calls it.
    /// </summary>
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

    /// <summary>The typed table's union for a bare spelling: the base name of
    /// the type the table records for the node or at its place, or null
    /// where it records none.</summary>
    internal static Func<AstNode, string?> TableUnionOf(ModuleAnalysis analysis) => node =>
        analysis.Typed.TypeOf(node) is { TypeArguments.Count: 0 } type ? analysis.BaseTypeName(type.Type) : null;

    /// <summary>The typed table's answer to whether a call is a function's
    /// (#744; Codex 4408706838): the one reading the transition rules share
    /// (<see cref="TransitionTargets.CallsBy"/>), a head resolved to a
    /// declaration. A call the table does not type (a spelling a lowering
    /// built, <c>Room.Variants.Hold(…)</c>) is read by its spelling.</summary>
    internal static Func<AstNode, bool> CallsOf(ModuleAnalysis analysis) => TransitionTargets.CallsBy(analysis);
}
