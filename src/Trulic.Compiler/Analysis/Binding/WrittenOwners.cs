using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>The union a case name or a case pattern spells as written, such as <c>Status</c> in <c>Status.Active</c>
/// or <c>Billing.Status.Active</c>, and the module prefix before it.</summary>
internal static class WrittenOwners
{
    public static string? PatternUnionOwner(AstNode pattern, ModuleAnalysis? analysis) => pattern switch
    {
        BindingPattern binding => PatternUnionOwner(binding.Case, analysis),
        CallExpr { Target: { } target } => PatternUnionOwner(target, analysis),
        ConstructExpr ctor => QualifiedOwner(ctor.Type.Name.Split('.'), ctor.HolderWrittenByTheRewrite ? null : analysis),
        QualifiedIdentifierExpr q => QualifiedOwner(q.Parts, q.ReRootedOnTheSubjectUnion ? null : analysis),
        _ => null,
    };

    public static string? PatternOwnerPrefix(AstNode pattern, ModuleAnalysis? analysis) => pattern switch
    {
        BindingPattern binding => PatternOwnerPrefix(binding.Case, analysis),
        CallExpr { Target: { } target } => PatternOwnerPrefix(target, analysis),
        ConstructExpr ctor => QualifiedPrefix(ctor.Type.Name.Split('.'), ctor.HolderWrittenByTheRewrite ? null : analysis),
        QualifiedIdentifierExpr q => QualifiedPrefix(q.Parts, q.ReRootedOnTheSubjectUnion ? null : analysis),
        _ => null,
    };

    public static string? PatternOwnerSpelling(AstNode pattern, ModuleAnalysis? analysis) =>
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
