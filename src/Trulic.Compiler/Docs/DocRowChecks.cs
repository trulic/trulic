using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Docs;

/// <summary>What a verify row compares (<see cref="DocAssertion.Checks"/>), read from its expectation and the declared
/// equality of each compared type. A record compared whole is compared field by field, and an entity by its identity
/// fields (ADR-0021). The paths name fields, never values, so a protected value stays hidden.</summary>
internal static class DocRowChecks
{
    /// <summary>A shape nests at most this deep before the page names it whole.</summary>
    private const int MaxDepth = 4;

    public static IReadOnlyList<DocRowCheck> Of(BoundVerifyRow row, BoundFunctionDecl? function, BoundModule hir)
    {
        var expected = row.Expectation;
        if (expected.Law is not null)
            return [];
        var analysis = hir.Analysis;
        var checks = new List<DocRowCheck>();
        if (expected.Rejects is { } rejects)
        {
            checks.Add(new DocRowCheck("rejection", DocRowCheckKind.Member));
            Payload(rejects, "rejection", analysis, checks);
            return checks;
        }
        if (expected.Equality is { } equality)
        {
            if (expected.Comparison == "==" || expected.Comparison == "!=")
                Expand("result", equality.Type, analysis, checks, 0);
            else
                checks.Add(new DocRowCheck("result", DocRowCheckKind.Value));
        }
        foreach (var item in expected.PatternItems ?? [])
            Item(item, "result", analysis, checks);
        if (expected.Emits is { } emits)
        {
            checks.Add(new DocRowCheck("events", DocRowCheckKind.Events));
            for (var i = 0; i < emits.Length; i++)
                Payload(emits[i], $"events[{i}]", analysis, checks);
        }
        else if (function is not null && analysis.FunctionEmits(hir.Name, function.Name))
        {
            checks.Add(new DocRowCheck("events", DocRowCheckKind.NotChecked));
        }
        return checks;
    }

    private static string Path(string root, IEnumerable<string> path) => string.Join(".", path.Prepend(root));

    /// <summary>The checks of one <c>is { … }</c> item on the value <paramref name="root"/> names.</summary>
    private static void Item(BoundExpectationItem item, string root, ModuleAnalysis analysis, List<DocRowCheck> checks)
    {
        if (item.Field is { } field)
            Expand(Path(root, field.Path), field.Value.Type, analysis, checks, 0);
        else if (item.BoundPath is { } bound)
            checks.Add(new DocRowCheck(Path(root, bound), DocRowCheckKind.Predicate));
        else if (item.WrittenSyntax?.Nested is not null && item.Predicate is { } nested)
            Nested(nested, root, analysis, checks);
        else
            checks.Add(new DocRowCheck(root, DocRowCheckKind.Predicate));
    }

    /// <summary>The checks of a nested item <c>F: { G: v, H: &gt; 0 }</c>, which the binder writes as a conjunction of
    /// comparisons.</summary>
    private static void Nested(BoundExpr conjunction, string root, ModuleAnalysis analysis, List<DocRowCheck> checks)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(conjunction).OfType<BoundExpr>())
        {
            if (node.Synthesized || SyntaxView.Of(node.Syntax) is not FieldExpectationSyntax { Path: { } own } item || item.Nested is not null)
                continue;
            var path = new List<string>(own);
            for (var parent = item.Node.Parent; parent is not null; parent = parent.Parent)
                if (SyntaxView.Of(parent) is FieldExpectationSyntax { Path: { } outer })
                    path.InsertRange(0, outer);
            if (item.Value is not null && node is BoundBinary { Operator: "==" } binary)
                Expand(Path(root, path), binary.Right.Type, analysis, checks, 0);
            else if (item.Value is null)
                checks.Add(new DocRowCheck(Path(root, path), DocRowCheckKind.Predicate));
        }
    }

    /// <summary>The payload fields an event or a rejection names, each compared under its declared equality, then its
    /// <c>is { … }</c> items.</summary>
    private static void Payload(BoundExpr head, string root, ModuleAnalysis analysis, List<DocRowCheck> checks)
    {
        switch (HirBinder.Unwrap(head))
        {
            case BoundRecord record:
                foreach (var stated in record.Fields)
                    Expand(Path(root, stated.Path), stated.Value.Type, analysis, checks, 0);
                foreach (var item in record.Items)
                    Item(item, root, analysis, checks);
                break;
            case BoundCall { Target: BoundVariantSymbol variant, Arguments: [var only] }:
                var fields = analysis.VariantDomainOf(variant.Owner, analysis.VariantInjectionScope())?.PayloadOf(variant.Name);
                Expand(fields is [var field] ? $"{root}.{field.Name}" : root, only.Type, analysis, checks, 0);
                break;
        }
    }

    private static void Expand(string path, BoundType? type, ModuleAnalysis analysis, List<DocRowCheck> checks, int depth)
    {
        var declaration = type is null ? null : analysis.ResolvedDeclarationOf(type)?.Declaration;
        switch (declaration)
        {
            case EntityDeclarationSyntax entity:
                foreach (var identity in EntityIdentityAnalyzer.IdentityFieldsOf(entity))
                    checks.Add(new DocRowCheck($"{path}.{identity}", DocRowCheckKind.Identity));
                return;
            case ShapeDeclarationSyntax shape when depth < MaxDepth && shape.Fields.Count > 0:
                foreach (var field in shape.Fields)
                    if (field.Name is { } name)
                        Expand($"{path}.{name}", analysis.MemberTypeOf(type!, name), analysis, checks, depth + 1);
                return;
            default:
                checks.Add(new DocRowCheck(path, DocRowCheckKind.Value));
                return;
        }
    }
}
