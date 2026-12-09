using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class TransitionPatterns
{
    public static string? StateName(AstNode pattern) => pattern switch
    {
        BindingPattern binding => binding.Case is IdentifierExpr { Name: "_" } ? null : StateName(binding.Case),
        IdentifierExpr id => id.Name.Length > 0 && char.IsUpper(id.Name[0]) ? id.Name : null,
        QualifiedIdentifierExpr q => q.Parts[q.Parts.Count - 1],
        TypeCasePattern typeCase => UnionCases.NameOf(typeCase.Type),
        CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr or TypeCasePattern } call => StateName(call.Target),
        ConstructExpr { Bare: false } construct => UnionCases.NameOf(construct.Type),
        _ => null,
    };

    public static AstNode? FirstTest(AstNode pattern)
    {
        static AstNode? Leaf(AstNode leaf) =>
            leaf is IdentifierExpr { Name: "_" } || ExpressionTypes.IsBinder(leaf) ? null : leaf;
        return pattern switch
        {
            BindingPattern binding => FirstTest(binding.Case),
            IdentifierExpr or QualifiedIdentifierExpr or TypeCasePattern => null,
            CallExpr call => call.Arguments.Select(Leaf).FirstOrDefault(test => test is not null),
            ConstructExpr construct => construct.Assignments
                .Select(assignment => assignment.Path.Count == 1 ? Leaf(assignment.Value) : assignment)
                .FirstOrDefault(test => test is not null),
            _ => pattern,
        };
    }

    public static IReadOnlyList<IdentifierExpr> Binders(AstNode? pattern) =>
        pattern is null ? [] : [.. ExpressionTypes.ArmBindingIdentifiers(pattern)];

    public static bool Binds(AstNode? pattern) => Binders(pattern).Count > 0;

    public static AstNode? SourceAt(TransitionArrow arrow, int index) =>
        arrow.SourcePatterns is { } written && index < written.Count && written[index] is not IdentifierExpr
            ? written[index]
            : null;

    public static AstNode? SourceFor(TransitionArrow arrow, string state)
    {
        for (var i = 0; i < arrow.SourceVariants.Count; i++)
            if (arrow.SourceVariants[i] == state)
                return SourceAt(arrow, i);
        return null;
    }

    public static IReadOnlyList<IdentifierExpr> SourceBinders(TransitionArrow arrow) =>
        arrow.SourcePatterns is { } written
            ? written.Select(Binders).FirstOrDefault(binders => binders.Count > 0) ?? []
            : [];

    public static IReadOnlyList<IdentifierExpr> BindersAt(TransitionEntry entry, TransitionArrow arrow) =>
        [.. Binders(entry.HeadPattern), .. SourceBinders(arrow)];

    public static IEnumerable<IdentifierExpr> AllSourceBinders(TransitionArrow arrow) =>
        arrow.SourcePatterns?.SelectMany(Binders) ?? [];
    public static (string TypeName, TypeRef? Type) HeldBy(
        string unionName, UnionDecl? union, string caseName, TypeRef? unionType = null)
    {
        if (union?.TypeCases.FirstOrDefault(t => string.Equals(UnionCases.NameOf(t), caseName, StringComparison.Ordinal)) is { } typeCase)
            return (typeCase.Name, typeCase);
        if (union?.Variants.Any(v => string.Equals(v.Name, caseName, StringComparison.Ordinal)) == true)
            return ($"{unionName}.Variants.{caseName}", null);
        return (unionType?.Name ?? unionName, unionType);
    }

    public static List<(string Name, string? TypeName, TypeRef? Type)> BinderScope(
        AstNode? pattern, string unionName, UnionDecl? union,
        Func<string, IReadOnlyList<FieldDecl>?>? fieldsOf = null,
        Func<TypeRef, IReadOnlyList<FieldDecl>?>? instantiatedFieldsOf = null)
    {
        var scope = new List<(string Name, string? TypeName, TypeRef? Type)>();
        if (pattern is null)
            return scope;
        var caseName = StateName(pattern);
        var typeCase = caseName is null || union is null
            ? null
            : union.TypeCases.FirstOrDefault(t => string.Equals(UnionCases.NameOf(t), caseName, StringComparison.Ordinal));
        var inline = caseName is null || union is null
            ? null
            : union.Variants.FirstOrDefault(v => string.Equals(v.Name, caseName, StringComparison.Ordinal));
        IReadOnlyList<FieldDecl>? fields = inline?.Fields
            ?? (typeCase is not null
                ? instantiatedFieldsOf?.Invoke(typeCase) ?? fieldsOf?.Invoke(typeCase.Name)
                : null);
        void Bind(AstNode value, TypeRef? type)
        {
            if (value is IdentifierExpr id && ExpressionTypes.IsBinder(id))
                scope.Add((id.Name, type?.Name, type));
        }
        switch (pattern)
        {
            case BindingPattern binding:
                scope.AddRange(BinderScope(binding.Case, unionName, union, fieldsOf, instantiatedFieldsOf));
                if (caseName is null)
                    scope.Add((binding.Name.Name, null, null));
                else
                {
                    var (heldName, held) = HeldBy(unionName, union, caseName);
                    scope.Add((binding.Name.Name, heldName, held));
                }
                break;
            case CallExpr call when typeCase is not null:
                if (call.Arguments is [IdentifierExpr only] && ExpressionTypes.IsBinder(only))
                    scope.Add((only.Name, typeCase.Name, typeCase));
                else
                    foreach (var argument in call.Arguments)
                        Bind(argument, null);
                break;
            case CallExpr call:
                for (var i = 0; i < call.Arguments.Count; i++)
                    Bind(call.Arguments[i], fields is not null && i < fields.Count ? fields[i].Type : null);
                break;
            case ConstructExpr construct:
                foreach (var assignment in construct.Assignments)
                    if (assignment.Path.Count == 1)
                        Bind(assignment.Value, fields?.FirstOrDefault(f => string.Equals(f.Name, assignment.Path[0], StringComparison.Ordinal))?.Type);
                break;
        }
        return scope;
    }

    public static List<(string Name, string? Path)> BinderPaths(
        AstNode? pattern, string root, UnionDecl? union,
        Func<string, IReadOnlyList<FieldDecl>?>? fieldsOf = null)
    {
        var paths = new List<(string Name, string? Path)>();
        if (pattern is null)
            return paths;
        var caseName = StateName(pattern);
        var typeCase = caseName is null || union is null
            ? null
            : union.TypeCases.FirstOrDefault(t => string.Equals(UnionCases.NameOf(t), caseName, StringComparison.Ordinal));
        var inline = caseName is null || union is null
            ? null
            : union.Variants.FirstOrDefault(v => string.Equals(v.Name, caseName, StringComparison.Ordinal));
        IReadOnlyList<FieldDecl>? fields = inline?.Fields
            ?? (typeCase is not null && fieldsOf is not null ? fieldsOf(typeCase.Name) : null);
        void Bind(AstNode value, string? field)
        {
            if (value is IdentifierExpr id && ExpressionTypes.IsBinder(id))
                paths.Add((id.Name, field is null ? null : $"{root}.{field}"));
        }
        switch (pattern)
        {
            case BindingPattern binding:
                paths.AddRange(BinderPaths(binding.Case, root, union, fieldsOf));
                paths.Add((binding.Name.Name, root));
                break;
            case CallExpr call when typeCase is not null:
                if (call.Arguments is [IdentifierExpr only] && ExpressionTypes.IsBinder(only))
                    paths.Add((only.Name, root));
                else
                    foreach (var argument in call.Arguments)
                        Bind(argument, null);
                break;
            case CallExpr call:
                for (var i = 0; i < call.Arguments.Count; i++)
                    Bind(call.Arguments[i], fields is not null && i < fields.Count ? fields[i].Name : null);
                break;
            case ConstructExpr construct:
                foreach (var assignment in construct.Assignments)
                    if (assignment.Path.Count == 1)
                        Bind(assignment.Value, assignment.Path[0]);
                break;
        }
        return paths;
    }

    public static List<(string Name, string? TypeName, TypeRef? Type)> ArrowScope(
        AstNode? head, HandlesGroup? group, IReadOnlyList<AstNode>? sources,
        TypeRef? stateUnion, Func<string, UnionDecl?> unionNamed,
        Func<string, IReadOnlyList<FieldDecl>?>? fieldsOf = null,
        Func<TypeRef, IReadOnlyList<FieldDecl>?>? instantiatedFieldsOf = null)
    {
        var scope = new List<(string Name, string? TypeName, TypeRef? Type)>();
        if (group is not null && head is not null and not BindingPattern)
            scope.AddRange(BinderScope(head, group.Union.Name, unionNamed(group.Union.Name), fieldsOf, instantiatedFieldsOf));
        if (stateUnion is not null
            && sources?.FirstOrDefault(Binds) is { } source)
            scope.AddRange(BinderScope(source, stateUnion.Name, unionNamed(stateUnion.Name), fieldsOf, instantiatedFieldsOf));
        return scope;
    }

    public static IEnumerable<AstNode> AllPatterns(AstNode declaration)
    {
        var transitions = declaration switch
        {
            ShapeDecl shape => shape.Transitions,
            EntityDecl entity => entity.Transitions,
            UnionDecl union => union.Transitions,
            _ => null,
        };
        if (transitions is null)
            yield break;
        var entries = transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts));
        foreach (var entry in entries)
        {
            if (entry.HeadPattern is { } head && head is not IdentifierExpr)
                yield return head;
            foreach (var arrow in entry.Arrows)
                if (!arrow.Inherited && arrow.SourcePatterns is { } sources)
                    foreach (var source in sources)
                        if (source is not IdentifierExpr)
                            yield return source;
        }
    }

    public static IEnumerable<(HandlesGroup Group, TransitionEntry Fact)> Facts(ModuleDecl module) =>
        module.Declarations
            .Select(declaration => declaration switch
            {
                ShapeDecl shape => shape.Transitions,
                EntityDecl entity => entity.Transitions,
                UnionDecl union => union.Transitions,
                _ => null,
            })
            .SelectMany(block => block?.Handles ?? [])
            .SelectMany(group => group.Facts.Select(fact => (group, fact)));
}
