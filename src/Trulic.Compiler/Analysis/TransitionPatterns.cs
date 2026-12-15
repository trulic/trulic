using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class TransitionPatterns
{
    public static string? StateName(SyntaxNode? node) => StateName(SyntaxView.Of(node));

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

    /// <summary>The state named by the written pattern <paramref name="pattern"/>.</summary>
    public static string? StateName(SyntaxView? pattern) => pattern switch
    {
        BoundCasePatternSyntax bound => bound.Case is WildcardPatternSyntax ? null : StateName(bound.Case),
        NamePatternSyntax { Name: { } name } => UppercaseName(name),
        NameExpressionSyntax { Name: { } name } => UppercaseName(name),
        CasePatternSyntax { Parts: { Count: > 0 } parts } => parts.Count == 1 ? UppercaseName(parts[0]) : parts[parts.Count - 1],
        QualifiedNameExpressionSyntax { Parts: { Count: > 0 } parts } => parts[parts.Count - 1],
        TypeCasePatternSyntax { Type: { } type } => UnionCases.NameOf(type),
        CasePayloadPatternSyntax
        {
            Target: NameExpressionSyntax or QualifiedNameExpressionSyntax
                or CasePatternSyntax or TypeCasePatternSyntax,
        } payload => StateName(payload.Target),
        CallExpressionSyntax { Target: NameExpressionSyntax or QualifiedNameExpressionSyntax } call
            => StateName(call.Target),
        RecordPatternSyntax { Type: { } type } => UnionCases.NameOf(type),
        ConstructExpressionSyntax { Type: { } type } => UnionCases.NameOf(type),
        ParenthesizedPatternSyntax parenthesized => StateName(parenthesized.Pattern),
        ParenthesizedExpressionSyntax parenthesized => StateName(parenthesized.Expression),
        _ => null,
    };

    /// <summary>The source state names of the written arrow.</summary>
    public static IReadOnlyList<string> SourceStates(TransitionArrowSyntax arrow) =>
        [.. arrow.Sources.Select(StateName).OfType<string>()];

    private static string? UppercaseName(string name) => name.Length > 0 && char.IsUpper(name[0]) ? name : null;

    public static SyntaxView? FirstTest(SyntaxView? pattern)
    {
        static SyntaxView? Leaf(SyntaxView? leaf) =>
            leaf is null || SyntaxPatternHelpers.IsWildcard(leaf) || SyntaxPatternHelpers.IsBinder(leaf) ? null : leaf;
        return pattern switch
        {
            null => null,
            ParenthesizedPatternSyntax paren => FirstTest(paren.Pattern),
            ParenthesizedExpressionSyntax paren => FirstTest(paren.Expression),
            BoundCasePatternSyntax binding =>
                FirstTest(binding.Case)
                ?? binding.Arguments?.Select(Leaf).FirstOrDefault(test => test is not null)
                ?? binding.Fields?.Select(assignment => assignment.Path.Count == 1 ? Leaf(assignment.Value) : assignment)
                    .FirstOrDefault(test => test is not null),
            NamePatternSyntax or NameExpressionSyntax or WildcardPatternSyntax
                or CasePatternSyntax or QualifiedNameExpressionSyntax or TypeCasePatternSyntax => null,
            CasePayloadPatternSyntax payload => payload.Arguments.Select(Leaf).FirstOrDefault(test => test is not null),
            CallExpressionSyntax call => call.Arguments.Select(Leaf).FirstOrDefault(test => test is not null),
            RecordPatternSyntax record => record.Fields
                .Select(assignment => assignment.Path.Count == 1 ? Leaf(assignment.Value) : assignment)
                .FirstOrDefault(test => test is not null),
            ConstructExpressionSyntax construct => construct.Assignments
                .Select(assignment => assignment.Path.Count == 1 ? Leaf(assignment.Value) : assignment)
                .FirstOrDefault(test => test is not null),
            _ => pattern,
        };
    }

    public static IReadOnlyList<SyntaxToken> Binders(SyntaxView? pattern) =>
        pattern is null ? [] : [.. SyntaxPatternHelpers.BindingTokens(pattern)];

    public static bool Binds(BoundPattern? pattern) => pattern is not null && !pattern.Binders.IsEmpty;

    public static bool Binds(SyntaxView? pattern) => BoundNames(pattern).Count > 0;

    public static IReadOnlyList<string> BoundNames(BoundPattern? pattern) =>
        pattern is null || pattern.Binders.IsEmpty ? [] : [.. pattern.Binders.Select(binder => binder.Name)];

    /// <summary>The names a written pattern binds, nested binders first, in written order.</summary>
    public static IReadOnlyList<string> BoundNames(SyntaxView? pattern) =>
        pattern is null ? [] : [.. SyntaxPatternHelpers.BoundNames(pattern)];

    public static SyntaxView? SourceAt(TransitionArrowSyntax arrow, int index) =>
        index >= 0 && index < arrow.Sources.Count
        && arrow.Sources[index] is not (NameExpressionSyntax or NamePatternSyntax or CasePatternSyntax { Parts.Count: 1 })
            ? arrow.Sources[index]
            : null;

    public static BoundPattern? SourceAt(BoundTransitionArrow arrow, int index) =>
        !arrow.SourcePatterns.IsEmpty && index < arrow.SourcePatterns.Length
        && arrow.SourcePatterns[index].WrittenName is null
            ? arrow.SourcePatterns[index]
            : null;

    public static SyntaxView? SourceFor(TransitionArrowSyntax arrow, string state)
    {
        var variants = arrow.SourceVariants;
        for (var i = 0; i < variants.Count; i++)
            if (variants[i] == state)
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

    public static IReadOnlyList<string> BindersAt(BoundTransitionEntry entry, BoundTransitionArrow arrow) =>
        [
            .. BoundNames(entry.HeadPattern),
            .. arrow.SourcePatterns.Select(BoundNames).FirstOrDefault(names => names.Count > 0) ?? [],
        ];

    /// <summary>The names bound by the entry and the arrow as written: the binders of a fact's head, then those of
    /// the first source that binds.</summary>
    public static IReadOnlyList<string> BindersAt(SyntaxView entry, TransitionArrowSyntax arrow) =>
        [
            .. entry is FactSyntax fact ? BoundNames(fact.HeadPattern) : [],
            .. arrow.Sources.Select(BoundNames).FirstOrDefault(names => names.Count > 0) ?? [],
        ];

    public static IEnumerable<SyntaxToken> AllSourceBinders(TransitionArrowSyntax arrow) =>
        arrow.Sources.SelectMany(Binders);

    public static (string TypeName, WrittenType? Type) HeldBy(
        string unionName, UnionDeclarationSyntax? union, string caseName, WrittenType? unionType = null)
    {
        if (union?.TypeCases.FirstOrDefault(t => string.Equals(UnionCases.NameOf(t), caseName, StringComparison.Ordinal)) is { } typeCase)
            return (typeCase.Name ?? "", WrittenType.Of(typeCase));
        if (union?.Variants.Any(v => string.Equals(v.Name, caseName, StringComparison.Ordinal)) == true)
            return ($"{unionName}.Variants.{caseName}", null);
        return (unionType?.Head ?? unionName, unionType);
    }

    private static string? BinderName(SyntaxView? value) =>
        SyntaxPatternHelpers.IsBinder(value)
            ? value switch
            {
                NamePatternSyntax p => p.Name,
                NameExpressionSyntax e => e.Name,
                ParenthesizedPatternSyntax p => BinderName(p.Pattern),
                ParenthesizedExpressionSyntax e => BinderName(e.Expression),
                _ => null,
            }
            : null;

    private static List<(string Name, string? TypeName, WrittenType? Type)> BinderScope(
        SyntaxView? pattern, string unionName, UnionDeclarationSyntax? union,
        Func<string, IReadOnlyList<VariantField>?>? fieldsOf = null,
        Func<WrittenType, IReadOnlyList<VariantField>?>? instantiatedFieldsOf = null)
    {
        var scope = new List<(string Name, string? TypeName, WrittenType? Type)>();
        if (pattern is null)
            return scope;
        if (pattern is ParenthesizedPatternSyntax parenPat)
            return BinderScope(parenPat.Pattern, unionName, union, fieldsOf, instantiatedFieldsOf);
        if (pattern is ParenthesizedExpressionSyntax parenExpr)
            return BinderScope(parenExpr.Expression, unionName, union, fieldsOf, instantiatedFieldsOf);

        var caseName = StateName(pattern);
        var typeCase = caseName is null || union is null
            ? null
            : union.TypeCases.FirstOrDefault(t => string.Equals(UnionCases.NameOf(t), caseName, StringComparison.Ordinal));
        var inline = caseName is null || union is null
            ? null
            : union.Variants.FirstOrDefault(v => string.Equals(v.Name, caseName, StringComparison.Ordinal));
        IReadOnlyList<VariantField>? fields = inline is not null
            ? [.. inline.Fields.Select(VariantField.Of)]
            : typeCase is not null
                ? instantiatedFieldsOf?.Invoke(WrittenType.Of(typeCase))
                    ?? (typeCase.Name is { } typeCaseName ? fieldsOf?.Invoke(typeCaseName) : null)
                : null;

        void Bind(SyntaxView? value, WrittenType? type)
        {
            if (BinderName(value) is { } name)
                scope.Add((name, type?.Head, type));
        }

        void BindArgs(IReadOnlyList<SyntaxView> arguments)
        {
            if (typeCase is not null)
            {
                if (arguments.Count == 1 && BinderName(arguments[0]) is { } only)
                    scope.Add((only, typeCase.Name, WrittenType.Of(typeCase)));
                else
                    foreach (var argument in arguments)
                        Bind(argument, null);
                return;
            }
            for (var i = 0; i < arguments.Count; i++)
                Bind(arguments[i], fields is not null && i < fields.Count ? fields[i].Type : null);
        }

        void BindFields(IReadOnlyList<FieldAssignmentSyntax> assignments)
        {
            foreach (var assignment in assignments)
                if (assignment.Path.Count == 1)
                    Bind(assignment.Value, fields?.FirstOrDefault(f => string.Equals(f.Name, assignment.Path[0], StringComparison.Ordinal))?.Type);
        }

        switch (pattern)
        {
            case BoundCasePatternSyntax binding:
                scope.AddRange(BinderScope(binding.Case, unionName, union, fieldsOf, instantiatedFieldsOf));
                if (binding.Arguments is { } bArgs)
                    BindArgs(bArgs);
                if (binding.Fields is { } bFields)
                    BindFields(bFields);
                if (binding.Name is { } boundName)
                {
                    if (caseName is null)
                        scope.Add((boundName, null, null));
                    else
                    {
                        var (heldName, held) = HeldBy(unionName, union, caseName);
                        scope.Add((boundName, heldName, held));
                    }
                }
                break;
            case CasePayloadPatternSyntax payload:
                BindArgs(payload.Arguments);
                break;
            case CallExpressionSyntax call:
                BindArgs(call.Arguments);
                break;
            case RecordPatternSyntax record:
                BindFields(record.Fields);
                break;
            case ConstructExpressionSyntax construct:
                BindFields(construct.Assignments);
                break;
        }
        return scope;
    }

    public static List<(string Name, string? Path)> BinderPaths(
        SyntaxView? pattern, string root, UnionDeclarationSyntax? union,
        Func<string, IReadOnlyList<VariantField>?>? fieldsOf = null)
    {
        var paths = new List<(string Name, string? Path)>();
        if (pattern is null)
            return paths;
        if (pattern is ParenthesizedPatternSyntax parenPat)
            return BinderPaths(parenPat.Pattern, root, union, fieldsOf);
        if (pattern is ParenthesizedExpressionSyntax parenExpr)
            return BinderPaths(parenExpr.Expression, root, union, fieldsOf);

        var caseName = StateName(pattern);
        var typeCase = caseName is null || union is null
            ? null
            : union.TypeCases.FirstOrDefault(t => string.Equals(UnionCases.NameOf(t), caseName, StringComparison.Ordinal));
        var inline = caseName is null || union is null
            ? null
            : union.Variants.FirstOrDefault(v => string.Equals(v.Name, caseName, StringComparison.Ordinal));
        IReadOnlyList<VariantField>? fields = inline is not null
            ? [.. inline.Fields.Select(VariantField.Of)]
            : typeCase?.Name is { } typeCaseName && fieldsOf is not null ? fieldsOf(typeCaseName) : null;

        void Bind(SyntaxView? value, string? field)
        {
            if (BinderName(value) is { } name)
                paths.Add((name, field is null ? null : $"{root}.{field}"));
        }

        void BindArgs(IReadOnlyList<SyntaxView> arguments)
        {
            if (typeCase is not null)
            {
                if (arguments.Count == 1 && BinderName(arguments[0]) is { } only)
                    paths.Add((only, root));
                else
                    foreach (var argument in arguments)
                        Bind(argument, null);
                return;
            }
            for (var i = 0; i < arguments.Count; i++)
                Bind(arguments[i], fields is not null && i < fields.Count ? fields[i].Name : null);
        }

        void BindFields(IReadOnlyList<FieldAssignmentSyntax> assignments)
        {
            foreach (var assignment in assignments)
                if (assignment.Path.Count == 1)
                    Bind(assignment.Value, assignment.Path[0]);
        }

        switch (pattern)
        {
            case BoundCasePatternSyntax binding:
                paths.AddRange(BinderPaths(binding.Case, root, union, fieldsOf));
                if (binding.Arguments is { } bArgs)
                    BindArgs(bArgs);
                if (binding.Fields is { } bFields)
                    BindFields(bFields);
                if (binding.Name is { } boundName)
                    paths.Add((boundName, root));
                break;
            case CasePayloadPatternSyntax payload:
                BindArgs(payload.Arguments);
                break;
            case CallExpressionSyntax call:
                BindArgs(call.Arguments);
                break;
            case RecordPatternSyntax record:
                BindFields(record.Fields);
                break;
            case ConstructExpressionSyntax construct:
                BindFields(construct.Assignments);
                break;
        }
        return paths;
    }

    public static List<(string Name, string? TypeName, WrittenType? Type)> ArrowScope(
        SyntaxView? head, FactGroupSyntax? group, IReadOnlyList<SyntaxView>? sources,
        WrittenType? stateUnion, Func<string, UnionDeclarationSyntax?> unionNamed,
        Func<string, IReadOnlyList<VariantField>?>? fieldsOf = null,
        Func<WrittenType, IReadOnlyList<VariantField>?>? instantiatedFieldsOf = null)
    {
        var scope = new List<(string Name, string? TypeName, WrittenType? Type)>();
        if (group?.Union?.Name is { Length: > 0 } groupUnion && head is not null and not BoundCasePatternSyntax)
            scope.AddRange(BinderScope(head, groupUnion, unionNamed(groupUnion), fieldsOf, instantiatedFieldsOf));
        if (stateUnion is not null
            && sources?.FirstOrDefault(Binds) is { } source)
            scope.AddRange(BinderScope(source, stateUnion.Head, unionNamed(stateUnion.Head), fieldsOf, instantiatedFieldsOf));
        return scope;
    }

    public static IEnumerable<(FactGroupSyntax Group, FactSyntax Fact)> Facts(ParsedModule module) =>
        VariantDomains.TryModuleSyntax(module) is { } syntax ? Facts(syntax) : [];

    public static IEnumerable<(BoundHandlesGroup Group, BoundTransitionEntry Fact)> Facts(BoundModule module) =>
        module.Declarations
            .Select(TransitionOwnership.BlockOf)
            .OfType<BoundTransitions>()
            .SelectMany(block => block.Handles)
            .SelectMany(group => group.Facts.Select(fact => (group, fact)));

    public static IEnumerable<(FactGroupSyntax Group, FactSyntax Fact)> Facts(ModuleSyntax module) =>
        module.Declarations
            .Select(TransitionOwnership.BlockOf)
            .OfType<TransitionsBlockSyntax>()
            .SelectMany(block => block.Handles)
            .SelectMany(group => group.Facts.Select(fact => (group, fact)));
}
