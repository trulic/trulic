using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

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

    public static string? StateName(BoundPattern? pattern) => pattern switch
    {
        null => null,
        BoundAsPattern @as => @as.Inner is BoundWildcardPattern ? null : StateName(@as.Inner),
        BoundVariantPattern { Variant.Length: > 0 } variant => variant.Variant,
        BoundEnumPattern { Member.Length: > 0 } @enum => @enum.Member,
        BoundTypeCasePattern typeCase => typeCase.CaseType.CaseName,
        BoundRecordPattern { Head: { } head } => head.CaseName,
        _ => StateName(pattern.Syntax),
    };

    /// <summary>The state <see cref="StateName(AstNode)"/> gives for the written pattern <paramref name="pattern"/>.</summary>
    public static string? StateName(Syntax.Views.SyntaxView? pattern) => pattern switch
    {
        Syntax.Views.BoundCasePatternSyntax bound => bound.Case is Syntax.Views.WildcardPatternSyntax ? null : StateName(bound.Case),
        Syntax.Views.NamePatternSyntax { Name: { } name } => UppercaseName(name),
        Syntax.Views.NameExpressionSyntax { Name: { } name } => UppercaseName(name),
        Syntax.Views.CasePatternSyntax { Parts: { Count: > 0 } parts } => parts.Count == 1 ? UppercaseName(parts[0]) : parts[parts.Count - 1],
        Syntax.Views.QualifiedNameExpressionSyntax { Parts: { Count: > 0 } parts } => parts[parts.Count - 1],
        Syntax.Views.TypeCasePatternSyntax { Type: { } type } => UnionCases.NameOf(TypeName.Of(type)),
        Syntax.Views.CasePayloadPatternSyntax
        {
            Target: Syntax.Views.NameExpressionSyntax or Syntax.Views.QualifiedNameExpressionSyntax
                or Syntax.Views.CasePatternSyntax or Syntax.Views.TypeCasePatternSyntax,
        } payload => StateName(payload.Target),
        Syntax.Views.CallExpressionSyntax { Target: Syntax.Views.NameExpressionSyntax or Syntax.Views.QualifiedNameExpressionSyntax } call
            => StateName(call.Target),
        Syntax.Views.RecordPatternSyntax { Type: { } type } => UnionCases.NameOf(TypeName.Of(type)),
        Syntax.Views.ConstructExpressionSyntax { Type: { } type } => UnionCases.NameOf(TypeName.Of(type)),
        Syntax.Views.ParenthesizedPatternSyntax parenthesized => StateName(parenthesized.Pattern),
        _ => null,
    };

    /// <summary>The states that <see cref="TransitionArrow.SourceVariants"/> holds for the written arrow.</summary>
    public static IReadOnlyList<string> SourceStates(Syntax.Views.TransitionArrowSyntax arrow) =>
        [.. arrow.Sources.Select(StateName).OfType<string>()];

    private static string? UppercaseName(string name) => name.Length > 0 && char.IsUpper(name[0]) ? name : null;

    public static AstNode? FirstTest(AstNode pattern)
    {
        static AstNode? Leaf(AstNode leaf) =>
            leaf is IdentifierExpr { Name: "_" } || HirReader.IsBinder(leaf) ? null : leaf;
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
        pattern is null ? [] : [.. HirReader.ArmBindingIdentifiers(pattern)];

    public static bool Binds(AstNode? pattern) => Binders(pattern).Count > 0;

    public static bool Binds(BoundPattern? pattern) => pattern is not null && !pattern.Binders.IsEmpty;

    public static bool Binds(Syntax.Views.SyntaxView? pattern) => BoundNames(pattern).Count > 0;

    public static IReadOnlyList<string> BoundNames(BoundPattern? pattern) =>
        pattern is null || pattern.Binders.IsEmpty ? [] : [.. pattern.Binders.Select(binder => binder.Name)];

    public static AstNode? SourceAt(TransitionArrow arrow, int index) =>
        arrow.SourcePatterns is { } written && index < written.Count && written[index] is not IdentifierExpr
            ? written[index]
            : null;

    public static BoundPattern? SourceAt(BoundTransitionArrow arrow, int index) =>
        !arrow.SourcePatterns.IsEmpty && index < arrow.SourcePatterns.Length
        && arrow.SourcePatterns[index].WrittenName is null
            ? arrow.SourcePatterns[index]
            : null;

    public static AstNode? SourceFor(TransitionArrow arrow, string state)
    {
        for (var i = 0; i < arrow.SourceVariants.Count; i++)
            if (arrow.SourceVariants[i] == state)
                return SourceAt(arrow, i);
        return null;
    }

    public static BoundPattern? SourceFor(BoundTransitionArrow arrow, string state)
    {
        for (var i = 0; i < arrow.Sources.Length; i++)
            if (arrow.Sources[i] == state)
                return SourceAt(arrow, i);
        return null;
    }

    private static IReadOnlyList<IdentifierExpr> SourceBinders(TransitionArrow arrow) =>
        arrow.SourcePatterns is { } written
            ? written.Select(Binders).FirstOrDefault(binders => binders.Count > 0) ?? []
            : [];

    public static IReadOnlyList<IdentifierExpr> BindersAt(TransitionEntry entry, TransitionArrow arrow) =>
        [.. Binders(entry.HeadPattern), .. SourceBinders(arrow)];

    public static IReadOnlyList<string> BindersAt(BoundTransitionEntry entry, BoundTransitionArrow arrow) =>
        [
            .. BoundNames(entry.HeadPattern),
            .. arrow.SourcePatterns.Select(BoundNames).FirstOrDefault(names => names.Count > 0) ?? [],
        ];

    /// <summary>The names <see cref="BindersAt(TransitionEntry, TransitionArrow)"/> gives for the entry and the arrow
    /// as written: the binders of a fact's head, then those of the first source that binds.</summary>
    public static IReadOnlyList<string> BindersAt(Syntax.Views.SyntaxView entry, Syntax.Views.TransitionArrowSyntax arrow) =>
        [
            .. entry is Syntax.Views.FactSyntax fact ? BoundNames(fact.HeadPattern) : [],
            .. arrow.Sources.Select(BoundNames).FirstOrDefault(names => names.Count > 0) ?? [],
        ];

    /// <summary>The names a written pattern binds, nested binders first, as <see cref="HirReader.ArmBindingIdentifiers(AstNode)"/>
    /// gives them for the Ast record.</summary>
    public static IReadOnlyList<string> BoundNames(Syntax.Views.SyntaxView? pattern)
    {
        var names = new List<string>();
        void Walk(Syntax.Views.SyntaxView? node)
        {
            switch (node)
            {
                case Syntax.Views.NamePatternSyntax { Name: { } name } when name != "_" && HirReader.IsValueName(name):
                    names.Add(name);
                    break;
                case Syntax.Views.NameExpressionSyntax { Name: { } name } when name != "_" && HirReader.IsValueName(name):
                    names.Add(name);
                    break;
                case Syntax.Views.ParenthesizedPatternSyntax parenthesized:
                    Walk(parenthesized.Pattern);
                    break;
                case Syntax.Views.ParenthesizedExpressionSyntax parenthesized:
                    Walk(parenthesized.Expression);
                    break;
                case Syntax.Views.BoundCasePatternSyntax bound:
                    Walk(bound.Case);
                    foreach (var argument in bound.Arguments ?? [])
                        Walk(argument);
                    foreach (var field in bound.Fields ?? [])
                        Walk(field.Value);
                    if (bound.Name is { } binder)
                        names.Add(binder);
                    break;
                case Syntax.Views.SomePatternSyntax some:
                    Walk(some.Value);
                    break;
                case Syntax.Views.SomeExpressionSyntax some:
                    Walk(some.Value);
                    break;
                case Syntax.Views.CasePayloadPatternSyntax payload:
                    foreach (var argument in payload.Arguments)
                        Walk(argument);
                    break;
                case Syntax.Views.CallExpressionSyntax call:
                    foreach (var argument in call.Arguments)
                        Walk(argument);
                    break;
                case Syntax.Views.RecordPatternSyntax record:
                    foreach (var field in record.Fields)
                        Walk(field.Value);
                    break;
                case Syntax.Views.ConstructExpressionSyntax construct:
                    foreach (var field in construct.Assignments)
                        Walk(field.Value);
                    break;
            }
        }
        Walk(pattern);
        return names;
    }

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

    private static List<(string Name, string? TypeName, TypeRef? Type)> BinderScope(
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
            if (value is IdentifierExpr id && HirReader.IsBinder(id))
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
                if (call.Arguments is [IdentifierExpr only] && HirReader.IsBinder(only))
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
            if (value is IdentifierExpr id && HirReader.IsBinder(id))
                paths.Add((id.Name, field is null ? null : $"{root}.{field}"));
        }
        switch (pattern)
        {
            case BindingPattern binding:
                paths.AddRange(BinderPaths(binding.Case, root, union, fieldsOf));
                paths.Add((binding.Name.Name, root));
                break;
            case CallExpr call when typeCase is not null:
                if (call.Arguments is [IdentifierExpr only] && HirReader.IsBinder(only))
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

    public static IEnumerable<(BoundHandlesGroup Group, BoundTransitionEntry Fact)> Facts(BoundModule module) =>
        module.Declarations
            .Select(TransitionOwnership.BlockOf)
            .OfType<BoundTransitions>()
            .SelectMany(block => block.Handles)
            .SelectMany(group => group.Facts.Select(fact => (group, fact)));

    public static IEnumerable<(Syntax.Views.FactGroupSyntax Group, Syntax.Views.FactSyntax Fact)> Facts(Syntax.Views.ModuleSyntax module) =>
        module.Declarations
            .Select(TransitionOwnership.BlockOf)
            .OfType<Syntax.Views.TransitionsBlockSyntax>()
            .SelectMany(block => block.Handles)
            .SelectMany(group => group.Facts.Select(fact => (group, fact)));
}
