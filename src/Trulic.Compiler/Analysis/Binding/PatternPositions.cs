using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>One position a destructuring pattern holds: the node written
/// there, the type of the value it matches (null where the typing pass gave
/// none, or the walk declined), and a phrase naming the slot.</summary>
internal readonly record struct PatternPosition(AstNode Node, BoundType? Slot, string? Describes);

/// <summary>
/// The positions of a destructuring pattern, each with the type the typing
/// pass checked it against (<see cref="TypedModule.PatternSlotOf"/>, #1241).
/// <para>
/// A pattern is syntactically an expression and semantically a binder, so a
/// consumer reasoning about EVALUATED code skips patterns entirely
/// (<c>AstWalk.EvaluatedChildren</c>). A rule that judges a position —
/// TRULIC2101 (literal typing), TRULIC2076 (numeric narrowing), TRULIC2131
/// (a value path at a position with no variants) — walks the positions here
/// and reads each type from the table, so no rule types a position again.
/// This replaced the pattern slot walk, whose four conditions (owner, head,
/// key, scope) re-derived per consumer what the typing pass now answers once.
/// </para>
/// <para>
/// The walk descends a payload only below a head the table says agrees with
/// the position: a variant the position's union declares, under the
/// spelling's own qualifier; <c>Some</c> over an <c>Option</c>; a destructure
/// of the position's own shape. Below any other head (another union's
/// variant, which TRULIC2098 reports) the payload positions carry no type, so
/// a rule judges them against nothing rather than against the wrong
/// declaration. Without a module analysis the walk is structural: every
/// position is entered and none is typed, which is what a pre-scan wants.
/// </para>
/// </summary>
internal static class PatternPositions
{
    /// <summary>
    /// Walks <paramref name="pattern"/>, whose own position matches a value of
    /// <paramref name="slot"/>, and records every position where the walk can
    /// descend no further. <paramref name="isLeaf"/> is the consumer's stopping
    /// rule, asked before any descent.
    /// </summary>
    public static void Collect(
        AstNode pattern,
        BoundType? slot,
        string? describes,
        ModuleAnalysis? analysis,
        Func<AstNode, bool> isLeaf,
        List<PatternPosition> positions)
    {
        if (isLeaf(pattern))
        {
            positions.Add(new PatternPosition(pattern, slot, describes));
            return;
        }

        switch (pattern)
        {
            // `Case name` (D16): the name binds what the case matches, and the
            // positions are the case's.
            case BindingPattern binding:
                Collect(binding.Case, slot, describes, analysis, isLeaf, positions);
                return;

            case UnaryExpr { Operator: "-" or "+" } unary:
                Collect(unary.Operand, slot, describes, analysis, isLeaf, positions);
                return;

            // A comparison's operand is compared with the position's value.
            case BinaryExpr { Operator: ">" or ">=" or "<" or "<=" } comparison:
                Collect(comparison.Right, slot, describes, analysis, isLeaf, positions);
                return;

            case CallExpr call:
            {
                var head = AgreeingVariant(call, call.Target, slot, analysis);
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var argument = call.Arguments[i];
                    var held = head is null ? null : analysis!.Typed.PatternSlotOf(argument);
                    Collect(
                        argument, held, held is null ? null : $"{head}({i + 1})",
                        analysis, isLeaf, positions);
                }
                return;
            }

            // `ExpressionEmitter.EmitPattern` lowers `Some(p)` to
            // `{ IsSome: true, Value: p }` (#729), so its payload is a real
            // typed position: the Option's type argument. The slot is named
            // `Some(…)`, not `Some(1)`, which reads as a pattern.
            case SomeExpr some:
            {
                var held = analysis is null || slot is null ? null : analysis.Typed.PatternSlotOf(some.Value);
                Collect(some.Value, held, held is null ? null : "Some(…)", analysis, isLeaf, positions);
                return;
            }

            case ConstructExpr construct:
            {
                var head = construct.Bare
                    ? slot is null ? null : analysis?.ResolveBaseType(slot)?.Base.Type.Name
                    : AgreeingVariant(construct, null, slot, analysis) ?? AgreeingAggregate(construct, slot, analysis);
                foreach (var assignment in construct.Assignments)
                {
                    // A destructuring field is a single-segment path; a longer
                    // one is not a position this walk can read.
                    if (assignment.Path.Count != 1)
                        continue;
                    var held = head is null ? null : analysis!.Typed.PatternSlotOf(assignment.Value);
                    Collect(
                        assignment.Value, held, held is null ? null : $"{head}.{assignment.Path[0]}",
                        analysis, isLeaf, positions);
                }
                return;
            }
        }
    }

    /// <summary>
    /// The variant a call or brace head names, when it is a variant of the
    /// union <paramref name="slot"/> denotes and its qualifier, if any, names
    /// that union (<see cref="ModuleAnalysis.PatternQualifierNames"/>); null
    /// otherwise.
    /// </summary>
    private static string? AgreeingVariant(AstNode pattern, AstNode? target, BoundType? slot, ModuleAnalysis? analysis)
    {
        if (analysis is null || slot is null
            || MatchArmSubsumption.VariantName(pattern) is not { } variant
            || analysis.VariantDomainOf(slot, analysis.VariantInjectionScope()) is not { } union
            || !union.Declares(variant))
            return null;
        if (target is not null && analysis.Typed.SymbolOf(target) is { } and not Symbol.Variant)
            return null;
        return ExpressionTypes.PatternUnionOwner(pattern) is null
               || analysis.PatternQualifierNames(pattern, union.Name, union.DeclaringModule)
            ? variant
            : null;
    }

    /// <summary>The shape or entity a brace head names, when it is the
    /// position's own type, spelled bare; null otherwise. A qualified
    /// aggregate head declines: it is a host error about the head, never about
    /// a position under it.</summary>
    private static string? AgreeingAggregate(ConstructExpr construct, BoundType? slot, ModuleAnalysis? analysis)
    {
        if (analysis is null || slot is null || construct.Type.Name.Contains('.')
            || analysis.ResolveBaseType(slot)?.Base is not { } resolved
            || analysis.DeclarationOf(resolved)?.Declaration is not (ShapeDecl or EntityDecl)
            || !string.Equals(resolved.Type.Name, construct.Type.Name, StringComparison.Ordinal))
            return null;
        return construct.Type.Name;
    }
}
