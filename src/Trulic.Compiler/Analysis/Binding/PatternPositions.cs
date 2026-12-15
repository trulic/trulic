using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal readonly record struct PatternPosition(SyntaxView Node, BoundType? Slot, string? Describes)
{
    public VariantField? Field { get; init; }
}

internal static class PatternPositions
{
    public static void Collect(
        SyntaxView pattern,
        BoundType? slot,
        string? describes,
        ModuleAnalysis? analysis,
        Func<SyntaxView, bool> isLeaf,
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

    public static IReadOnlyList<PatternPosition> Below(SyntaxView pattern, BoundType? slot, string? describes, ModuleAnalysis? analysis)
    {
        switch (pattern)
        {
            case ParenthesizedPatternSyntax { Pattern: { } inner }:
                return Below(inner, slot, describes, analysis);

            case ParenthesizedExpressionSyntax { Expression: { } inner }:
                return Below(inner, slot, describes, analysis);

            case BoundCasePatternSyntax binding:
                if (binding.Arguments is { } boundArgs)
                    return PayloadPositions(binding, binding.Case, boundArgs, slot, analysis);
                if (binding.Fields is { } boundFields)
                    return RecordFieldPositions(binding, CaseTypeName(binding.Case), bare: false, boundFields, slot, analysis);
                return binding.Case is { } innerCase ? [new PatternPosition(innerCase, slot, describes)] : [];

            case UnaryPatternSyntax { Operator: "-" or "+", Operand: { } operand }:
                return [new PatternPosition(operand, slot, describes)];

            case UnaryExpressionSyntax { Operator: "-" or "+", Operand: { } operand }:
                return [new PatternPosition(operand, slot, describes)];

            // A comparison's operand is compared with the position's value.
            case ComparisonPatternSyntax { Operator: ">" or ">=" or "<" or "<=", Right: { } right }:
                return [new PatternPosition(right, slot, describes)];

            case BinaryPatternSyntax { Operator: ">" or ">=" or "<" or "<=", Right: { } right }:
                return [new PatternPosition(right, slot, describes)];

            case BinaryExpressionSyntax { Operator: ">" or ">=" or "<" or "<=", Right: { } right }:
                return [new PatternPosition(right, slot, describes)];

            case CasePayloadPatternSyntax payload:
                return PayloadPositions(payload, payload.Target, payload.Arguments, slot, analysis);

            case CallExpressionSyntax call:
                return PayloadPositions(call, call.Target, call.Arguments, slot, analysis);

            case SomePatternSyntax { Value: { } value }:
            {
                var held = analysis is null || slot is null ? null : analysis.Facts.PatternSlotOf(value);
                return [new PatternPosition(value, held, held is null ? null : "Some(…)")];
            }

            case SomeExpressionSyntax { Value: { } value }:
            {
                var held = analysis is null || slot is null ? null : analysis.Facts.PatternSlotOf(value);
                return [new PatternPosition(value, held, held is null ? null : "Some(…)")];
            }

            case RecordPatternSyntax record:
                return RecordFieldPositions(record, record.Type?.Name, record.Bare, record.Fields, slot, analysis);

            case ConstructExpressionSyntax construct:
                return RecordFieldPositions(construct, construct.Type?.Name, construct.Bare, construct.Assignments, slot, analysis);

            default:
                return [];
        }
    }

    private static List<PatternPosition> PayloadPositions(
        SyntaxView pattern,
        SyntaxView? target,
        IReadOnlyList<SyntaxView> arguments,
        BoundType? slot,
        ModuleAnalysis? analysis)
    {
        var head = AgreeingVariant(pattern, target, slot, analysis);
        var fields = head is null ? null : FieldsOf(head, slot, analysis!);
        var below = new List<PatternPosition>(arguments.Count);
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            var held = head is null ? null : analysis!.Facts.PatternSlotOf(argument);
            below.Add(new PatternPosition(argument, held, held is null ? null : $"{head}({i + 1})")
            {
                Field = fields is not null && i < fields.Count ? fields[i] : null,
            });
        }
        return below;
    }

    private static List<PatternPosition> RecordFieldPositions(
        SyntaxView pattern,
        string? typeName,
        bool bare,
        IReadOnlyList<FieldAssignmentSyntax> assignments,
        BoundType? slot,
        ModuleAnalysis? analysis)
    {
        var head = bare
            ? slot is null ? null : analysis?.ResolveBaseType(slot)?.Base.Name.Head
            : AgreeingVariant(pattern, null, slot, analysis) ?? AgreeingAggregate(typeName, slot, analysis);
        var fields = head is null ? null : FieldsOf(head, slot, analysis!);
        var below = new List<PatternPosition>(assignments.Count);
        foreach (var assignment in assignments)
        {
            if (assignment.Path.Count == 0 || assignment.Value is not { } value)
                continue;
            var currentHead = head;
            var currentSlot = slot;
            var currentFields = fields;
            for (var i = 0; i < assignment.Path.Count - 1; i++)
            {
                if (currentSlot is null || analysis is null)
                {
                    currentHead = null;
                    currentFields = null;
                    break;
                }
                currentSlot = analysis.MemberTypeOf(currentSlot, assignment.Path[i]);
                currentHead = currentSlot is null ? null : analysis.ResolveBaseType(currentSlot)?.Base.Name.Head;
                currentFields = currentHead is null ? null : FieldsOf(currentHead, currentSlot, analysis);
            }
            var leafName = assignment.Path[assignment.Path.Count - 1];
            var held = currentHead is null ? null : analysis!.Facts.PatternSlotOf(value);
            below.Add(new PatternPosition(value, held, held is null ? null : $"{currentHead}.{leafName}")
            {
                Field = currentFields?.FirstOrDefault(field => string.Equals(field.Name, leafName, StringComparison.Ordinal)),
            });
        }
        return below;
    }

    private static string? CaseTypeName(SyntaxView? caseView) => caseView switch
    {
        CasePatternSyntax { Name: var name } => name,
        TypeCasePatternSyntax { Type.Name: var name } => name,
        NameExpressionSyntax { Name: var name } => name,
        QualifiedNameExpressionSyntax { Parts.Count: > 0 } qualified => string.Join(".", qualified.Parts),
        _ => null,
    };

    private static IReadOnlyList<VariantField>? FieldsOf(string head, BoundType? slot, ModuleAnalysis analysis)
    {
        if (slot is null)
            return null;
        if (analysis.VariantDomainOf(slot, analysis.VariantInjectionScope())?.PayloadOf(head) is { } payload)
            return payload;
        return analysis.ResolveBaseType(slot)?.Base is { } resolved
            ? analysis.DeclarationOf(resolved)?.Declaration switch
            {
                RecordDeclarationSyntax record => [.. record.Fields.Select(VariantField.Of)],
                _ => null,
            }
            : null;
    }

    private static string? AgreeingVariant(SyntaxView pattern, SyntaxView? target, BoundType? slot, ModuleAnalysis? analysis)
    {
        if (analysis is null || slot is null
            || MatchArmSubsumption.VariantName(pattern) is not { } variant
            || analysis.VariantDomainOf(slot, analysis.VariantInjectionScope()) is not { } union
            || !union.Declares(variant))
            return null;
        if (target is not null && analysis.Facts.SymbolOf(target) is { } and not Symbol.Variant)
            return null;
        return WrittenOwners.PatternUnionOwner(pattern, analysis) is null
               || analysis.PatternQualifierNames(pattern, union.Name, union.DeclaringModule)
            ? variant
            : null;
    }

    private static string? AgreeingAggregate(string? typeName, BoundType? slot, ModuleAnalysis? analysis)
    {
        if (analysis is null || slot is null || typeName is null || typeName.IndexOf('.') >= 0
            || analysis.ResolveBaseType(slot)?.Base is not { } resolved
            || analysis.DeclarationOf(resolved) is not { IsRecord: true }
            || !string.Equals(resolved.Name.Head, typeName, StringComparison.Ordinal))
            return null;
        return typeName;
    }
}
