using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal readonly record struct PatternPosition(AstNode Node, BoundType? Slot, string? Describes)
{
    public FieldDecl? Field { get; init; }
}

internal static class PatternPositions
{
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

    public static IReadOnlyList<PatternPosition> Below(AstNode pattern, BoundType? slot, string? describes, ModuleAnalysis? analysis)
    {
        switch (pattern)
        {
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
