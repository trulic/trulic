using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Analysis;

/// <summary>Refuses each value that does not convert to its slot, and each equality between two types that do not
/// convert to each other, that no other rule refused, because the generated C# would not compile. It runs only on a
/// module with no other error, so one mistake gets one report.</summary>
internal static class UnreportedMisfitAnalyzer
{
    internal static IEnumerable<Diagnostic> Analyze(BoundModule hir) =>
        Values(hir.Analysis).Concat(Texts(hir)).Concat(Equalities(hir)).OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column);

    /// <summary>A text literal that names no value of the scalar its slot takes, as <c>"2026-13-45"</c> at a
    /// <c>Date</c>.</summary>
    private static IEnumerable<Diagnostic> Texts(BoundModule hir) =>
        from literal in hir.TargetNodes().OfType<BoundLiteral>()
        where literal is { Kind: LiteralKind.String, Synthesized: false, Type: not null }
        let refusal = ScalarLiteralTextRules.Check(literal.Type!.Name.Head, literal.Value,
            $"the slot is `{literal.Type.Name.Format()}`", literal.Location)
        where refusal is not null
        select refusal;

    private static IEnumerable<Diagnostic> Equalities(BoundModule hir) =>
        from node in hir.TargetNodes().OfType<BoundBinary>()
        where node is { Operator: "==" or "!=", Synthesized: false }
        let left = node.Left.Type
        let right = node.Right.Type
        where left is not null && right is not null
            && IsMisfit(node.Left.Syntax, left, right, hir.Analysis)
            && IsMisfit(node.Right.Syntax, right, left, hir.Analysis)
        select new Diagnostic(DiagnosticCodes.DeclaredTypeMismatch,
            $"`{left.Name.Format()} {node.Operator} {right.Name.Format()}` is not an equality this language defines: "
            + "neither type converts to the other. Compare two values of one type.",
            DiagnosticSeverity.Error, node.Location);

    private static IEnumerable<Diagnostic> Values(ModuleAnalysis analysis)
    {
        var misfits = analysis.Facts.Misfits
            .Where(entry => analysis.Facts.TypeOf(entry.Key) is { } type && IsMisfit(entry.Key, type, entry.Value, analysis))
            .ToList();
        // A list whose element does not fit does not fit either, so the innermost value is the mistake.
        foreach (var (node, slot) in misfits.Select(entry => (entry.Key, entry.Value))
                     .Where(outer => !misfits.Any(inner => inner.Key.Span != outer.Key.Span
                         && outer.Key.Span.Start <= inner.Key.Span.Start && inner.Key.Span.End <= outer.Key.Span.End))
                     .GroupBy(entry => entry.Key.Span).Select(group => group.First())
                     .OrderBy(entry => entry.Key.Span.Start))
        {
            var (valueName, slotName) = TypeProse.Spellings(analysis.Facts.TypeOf(node)!, slot);
            yield return new Diagnostic(DiagnosticCodes.DeclaredTypeMismatch,
                $"A value of type `{valueName}` cannot fill the `{slotName}` slot required here, and it does not convert to it. "
                + $"Pass a value of type `{slotName}`.",
                DiagnosticSeverity.Error, node.Location);
        }
    }

    private static bool IsMisfit(SyntaxNode node, BoundType type, BoundType slot, ModuleAnalysis analysis) =>
        !ConversionLattice.StoredLands(analysis.AtItsUnion(type), analysis.AtItsUnion(slot), analysis)
        && analysis.ResolveBaseType(type)?.Base is { } typeBase
        && analysis.ResolveBaseType(slot)?.Base is { } slotBase
        && !IsOpen(typeBase, analysis) && !IsOpen(slotBase, analysis)
        && !(IsComparedByARow(node) && ConversionLattice.StoredLands(analysis.AtItsUnion(slot), analysis.AtItsUnion(type), analysis))
        && !NumericNarrowingAnalyzer.ConstantSpellsSlot(node, slotBase.Name.Head)
        // The rule for a capability judges the text that names one.
        && !Capabilities.IsCapabilityOnlyType(slotBase.Name.Head)
        // A `rejects` clause can name more than one error, and its slot is the first.
        && !(analysis.DeclarationOf(typeBase)?.Kind is TypeDeclarationKind.Error
            && analysis.DeclarationOf(slotBase)?.Kind is TypeDeclarationKind.Error);

    /// <summary>A row compares its value with the result at exact numbers, so the result may be the one that widens.</summary>
    private static bool IsComparedByARow(SyntaxNode node)
    {
        for (var holder = node.Parent; holder is not null; holder = holder.Parent)
        {
            if (holder.Kind is SyntaxKind.EqualsExpectation or SyntaxKind.ComparisonExpectation or SyntaxKind.FieldExpectation
                or SyntaxKind.FieldComparisonExpectation)
                return true;
            if (holder.Kind is not (SyntaxKind.ListExpression or SyntaxKind.SomeExpression or SyntaxKind.ParenthesizedExpression))
                return false;
        }
        return false;
    }

    private static bool IsOpen(BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.TypeParameter
        || type.TypeArguments.Any(argument => IsOpen(argument, analysis))
        || type.TypeArguments.Count == 0 && analysis.DeclarationOf(type) is { Arity: > 0 };
}
