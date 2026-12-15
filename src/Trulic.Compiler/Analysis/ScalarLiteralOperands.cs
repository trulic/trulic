using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class ScalarLiteralOperands
{
    private static readonly HashSet<string> Operators =
        new(System.StringComparer.Ordinal) { "==", "!=", "<", "<=", ">", ">=" };

    public readonly record struct TargetTypedLiteral(LiteralExpressionSyntax Literal, string TypeName);

    internal static IReadOnlyList<TargetTypedLiteral> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        if (roots.Count == 0) return [];

        var found = new List<TargetTypedLiteral>();
        var seen = new HashSet<SourceLocation>();
        foreach (var root in roots)
        {
            foreach (var site in HirReader.After.Collect(root, analysis, IsCandidate))
            {
                if (site.Node is not BinaryExpressionSyntax binary) continue;
                if (HirReader.After.TargetTypedLiteralOperand(
                        binary, site.Scope, site.Types, site.BoundTypes, analysis,
                        site.Binders) is not { } hit)
                {
                    continue;
                }
                if (seen.Add(hit.Literal.Location))
                    found.Add(hit);
            }
        }
        return found;
    }

    internal static (IReadOnlyDictionary<SourceLocation, string> Spellings,
                   IReadOnlyDictionary<SourceLocation, string> Operands,
                   IReadOnlyDictionary<TemporalMembers.Site, string> TimeComponents,
                   IReadOnlyDictionary<TemporalMembers.Site, string> TimeRejections,
                   IReadOnlyDictionary<BytesMembers.Site, string> BytesMemberShapes,
                   IReadOnlyDictionary<IntrinsicOperations.Site, IntrinsicOperations.Found> IntrinsicOperations) EmitMaps(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        return EmitMaps(module, ModuleAnalysis.Build(module, allModules));
    }

    internal static (IReadOnlyDictionary<SourceLocation, string> Spellings,
                   IReadOnlyDictionary<SourceLocation, string> Operands,
                   IReadOnlyDictionary<TemporalMembers.Site, string> TimeComponents,
                   IReadOnlyDictionary<TemporalMembers.Site, string> TimeRejections,
                   IReadOnlyDictionary<BytesMembers.Site, string> BytesMemberShapes,
                   IReadOnlyDictionary<IntrinsicOperations.Site, IntrinsicOperations.Found> IntrinsicOperations) EmitMaps(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var spellings = new Dictionary<SourceLocation, string>();
        foreach (var hit in ScalarLiteralConstructors.Collect(module, analysis))
            spellings[hit.Call.Location] = hit.TypeName;
        var operands = new Dictionary<SourceLocation, string>();
        foreach (var hit in Collect(module, analysis))
            operands[hit.Literal.Location] = hit.TypeName;
        foreach (var (literal, typeName) in IntrinsicCallAnalyzer.TargetTypedArgumentLiterals(module, analysis))
            operands[literal.Location] = typeName;
        var temporal = new Dictionary<TemporalMembers.Site, string>();
        foreach (var member in TemporalMembers.Collect(module, analysis))
            temporal[member.Key] = member.Value.Shape;
        foreach (var scaling in TemporalScaling.Collect(module, analysis))
            temporal[scaling.Key] = scaling.Value;
        foreach (var ordering in StringOrdering.Collect(module, analysis))
            temporal[ordering.Key] = ordering.Value;
        var conversions = TemporalRejectionSites.Collect(module, analysis);
        foreach (var pair in conversions.Decisions)
        {
            if (pair.Value.NarrowedBy is not null)
                temporal[TemporalRejectionSites.LocationOf(pair.Key)] = pair.Value.Shape;
        }
        var bytesMembers = new Dictionary<BytesMembers.Site, string>();
        foreach (var entry in BytesMembers.Collect(module, analysis))
        {
            if (entry.Value.Shape is { } shape) bytesMembers[entry.Key] = shape;
        }
        return (spellings, operands, temporal, conversions.ByLocation, bytesMembers,
            IntrinsicOperations.Collect(module, analysis));
    }

    private static bool IsCandidate(SyntaxView node) =>
        node is BinaryExpressionSyntax { Operator: { } op } && Operators.Contains(op);

    internal static bool IsTargetTypingOperator(string op) => Operators.Contains(op);
}
