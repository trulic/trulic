using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>One position a destructuring pattern holds: the node written
/// there, the type of the value it matches (null where the typing pass gave
/// none, or the walk declined), and a phrase naming the slot.</summary>
internal readonly record struct PatternPosition(AstNode Node, BoundType? Slot, string? Describes)
{
    /// <summary>The declared field a payload position destructures: a field of
    /// the variant or the record the head names, read from its declaration.
    /// Null at a position that destructures no declared field, and where the
    /// walk declined the head.</summary>
    public FieldDecl? Field { get; init; }
}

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
        foreach (var below in Below(pattern, slot, describes, analysis))
            Collect(below.Node, below.Slot, below.Describes, analysis, isLeaf, positions);
    }

    /// <summary>
    /// The positions directly below <paramref name="pattern"/>, whose own
    /// position matches a value of <paramref name="slot"/>: a binding's case,
    /// a sign's or a comparison's operand at the same slot, and each payload
    /// position with its type and the declared field it destructures. A
    /// pattern with no position below it (a name, a literal) has none.
    /// </summary>
    public static IReadOnlyList<PatternPosition> Below(AstNode pattern, BoundType? slot, string? describes, ModuleAnalysis? analysis)
    {
        switch (pattern)
        {
            // `Case name` (D16): the name binds what the case matches, and the
            // positions are the case's.
            case BindingPattern binding:
                return [new PatternPosition(binding.Case, slot, describes)];

            case UnaryExpr { Operator: "-" or "+" } unary:
                return [new PatternPosition(unary.Operand, slot, describes)];

            // A comparison's operand is compared with the position's value.
            case BinaryExpr { Operator: ">" or ">=" or "<" or "<=" } comparison:
                return [new PatternPosition(comparison.Right, slot, describes)];

            case CallExpr call:
            {
                var head = AgreeingVariant(call, call.Target, slot, analysis);
                var fields = head is null ? null : FieldsOf(head, slot, analysis!);
                var below = new List<PatternPosition>(call.Arguments.Count);
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var argument = call.Arguments[i];
                    var held = head is null ? null : analysis!.Typed.PatternSlotOf(argument);
                    below.Add(new PatternPosition(argument, held, held is null ? null : $"{head}({i + 1})")
                    {
                        Field = fields is not null && i < fields.Count ? fields[i] : null,
                    });
                }
                return below;
            }

            // `ExpressionEmitter.EmitPattern` lowers `Some(p)` to
            // `{ IsSome: true, Value: p }` (#729), so its payload is a real
            // typed position: the Option's type argument. The slot is named
            // `Some(…)`, not `Some(1)`, which reads as a pattern.
            case SomeExpr some:
            {
                var held = analysis is null || slot is null ? null : analysis.Typed.PatternSlotOf(some.Value);
                return [new PatternPosition(some.Value, held, held is null ? null : "Some(…)")];
            }

            case ConstructExpr construct:
            {
                var head = construct.Bare
                    ? slot is null ? null : analysis?.ResolveBaseType(slot)?.Base.Type.Name
                    : AgreeingVariant(construct, null, slot, analysis) ?? AgreeingAggregate(construct, slot, analysis);
                var fields = head is null ? null : FieldsOf(head, slot, analysis!);
                var below = new List<PatternPosition>(construct.Assignments.Count);
                foreach (var assignment in construct.Assignments)
                {
                    // A destructuring field is a single-segment path; a longer
                    // one is not a position this walk can read.
                    if (assignment.Path.Count != 1)
                        continue;
                    var held = head is null ? null : analysis!.Typed.PatternSlotOf(assignment.Value);
                    below.Add(new PatternPosition(assignment.Value, held, held is null ? null : $"{head}.{assignment.Path[0]}")
                    {
                        Field = fields?.FirstOrDefault(field => string.Equals(field.Name, assignment.Path[0], StringComparison.Ordinal)),
                    });
                }
                return below;
            }

            default:
                return [];
        }
    }

    /// <summary>The declared fields a head that agrees with
    /// <paramref name="slot"/> destructures: the payload of the variant it
    /// names, or the fields of the shape or entity the slot holds.</summary>
    private static IReadOnlyList<FieldDecl>? FieldsOf(string head, BoundType? slot, ModuleAnalysis analysis)
    {
        if (slot is null)
            return null;
        if (analysis.VariantDomainOf(slot, analysis.VariantInjectionScope())?.PayloadOf(head) is { } payload)
            return payload;
        return analysis.ResolveBaseType(slot)?.Base is { } resolved
            ? analysis.DeclarationOf(resolved)?.Declaration switch
            {
                ShapeDecl shape => shape.Fields,
                EntityDecl entity => entity.Fields,
                _ => null,
            }
            : null;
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
        return ExpressionTypes.PatternUnionOwner(pattern, analysis) is null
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
