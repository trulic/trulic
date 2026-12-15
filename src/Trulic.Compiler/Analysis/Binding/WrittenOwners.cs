using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>The union a case name or a case pattern spells as written, such as <c>Status</c> in <c>Status.Active</c>
/// or <c>Billing.Status.Active</c>, and the module prefix before it.</summary>
internal static class WrittenOwners
{
    public static string? PatternUnionOwner(SyntaxView pattern, ModuleAnalysis? analysis) => pattern switch
    {
        ParenthesizedPatternSyntax { Pattern: { } inner } => PatternUnionOwner(inner, analysis),
        ParenthesizedExpressionSyntax { Expression: { } inner } => PatternUnionOwner(inner, analysis),
        BoundCasePatternSyntax { Case: { } inner } => PatternUnionOwner(inner, analysis),
        CasePayloadPatternSyntax { Target: { } target } => PatternUnionOwner(target, analysis),
        CallExpressionSyntax { Target: { } target } => PatternUnionOwner(target, analysis),
        RecordPatternSyntax { Type.Name: { } typeName } => QualifiedOwner(typeName.Split('.'), analysis),
        ConstructExpressionSyntax { Type.Name: { } typeName } => QualifiedOwner(typeName.Split('.'), analysis),
        CasePatternSyntax c => QualifiedOwner(c.Parts, analysis),
        QualifiedNameExpressionSyntax q => QualifiedOwner(q.Parts, analysis),
        _ => null,
    };

    public static string? PatternOwnerPrefix(SyntaxView pattern, ModuleAnalysis? analysis) => pattern switch
    {
        ParenthesizedPatternSyntax { Pattern: { } inner } => PatternOwnerPrefix(inner, analysis),
        ParenthesizedExpressionSyntax { Expression: { } inner } => PatternOwnerPrefix(inner, analysis),
        BoundCasePatternSyntax { Case: { } inner } => PatternOwnerPrefix(inner, analysis),
        CasePayloadPatternSyntax { Target: { } target } => PatternOwnerPrefix(target, analysis),
        CallExpressionSyntax { Target: { } target } => PatternOwnerPrefix(target, analysis),
        RecordPatternSyntax { Type.Name: { } typeName } => QualifiedPrefix(typeName.Split('.'), analysis),
        ConstructExpressionSyntax { Type.Name: { } typeName } => QualifiedPrefix(typeName.Split('.'), analysis),
        CasePatternSyntax c => QualifiedPrefix(c.Parts, analysis),
        QualifiedNameExpressionSyntax q => QualifiedPrefix(q.Parts, analysis),
        _ => null,
    };

    public static string? PatternOwnerSpelling(SyntaxView pattern, ModuleAnalysis? analysis) =>
        PatternUnionOwner(pattern, analysis) is not { } owner
            ? null
            : PatternOwnerPrefix(pattern, analysis) is { } prefix ? prefix + "." + owner : owner;

    internal static string? QualifiedOwner(IReadOnlyList<string> parts, ModuleAnalysis? analysis)
    {
        var index = OwnerIndex(parts, analysis);
        return index < 0 ? null : parts[index];
    }

    private static string? QualifiedPrefix(IReadOnlyList<string> parts, ModuleAnalysis? analysis)
    {
        var index = OwnerIndex(parts, analysis);
        return index <= 0 ? null : string.Join(".", parts.Take(index));
    }

    private static int OwnerIndex(IReadOnlyList<string> parts, ModuleAnalysis? analysis)
    {
        if (parts.Count < 2) return -1;
        if (parts[parts.Count - 2] == "Variants" && analysis?.ReadsTheHolder(parts) != false)
            return parts.Count >= 3 ? parts.Count - 3 : -1;
        return parts.Count - 2;
    }
}
