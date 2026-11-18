using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The patterns a <c>transitions</c> block writes at a fact's head and at an
/// arrow's source (#744 with #1241, D16): the arm grammar of <c>match</c>,
/// restricted to patterns that name a case and bind. <c>Captured</c> names
/// the case; <c>Captured c</c> binds the whole value; <c>Captured(amount)</c>
/// binds by position and <c>Captured { Amount: a }</c> by field;
/// <c>List&lt;Money&gt; xs</c> names a closed generic type case. A condition
/// on a value is the arrow's <c>when</c> guard, so no sub-pattern tests one.
/// </summary>
internal static class TransitionPatterns
{
    /// <summary>The case a head or source pattern names: a state of the
    /// block's union or a member of a fact group, a type case named by its
    /// type (<see cref="UnionCases.NameOf"/>). Null for a pattern that names
    /// no case (a name alone, a literal).</summary>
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

    /// <summary>The first sub-pattern of <paramref name="pattern"/> that tests
    /// a value rather than binding it (a literal, a comparison, a nested
    /// case), or null when the pattern only names its case and binds.</summary>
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

    /// <summary>The names <paramref name="pattern"/> binds, in source order.</summary>
    public static IReadOnlyList<IdentifierExpr> Binders(AstNode? pattern) =>
        pattern is null ? [] : [.. ExpressionTypes.ArmBindingIdentifiers(pattern)];

    /// <summary>Whether <paramref name="pattern"/> binds any name.</summary>
    public static bool Binds(AstNode? pattern) => Binders(pattern).Count > 0;

    /// <summary>The source pattern an arrow writes for its
    /// <paramref name="index"/>th source, or null where it names the state
    /// alone.</summary>
    public static AstNode? SourceAt(TransitionArrow arrow, int index) =>
        arrow.SourcePatterns is { } written && index < written.Count && written[index] is not IdentifierExpr
            ? written[index]
            : null;

    /// <summary>The source pattern an arrow writes for the state
    /// <paramref name="state"/>, or null where it names it alone.</summary>
    public static AstNode? SourceFor(TransitionArrow arrow, string state)
    {
        for (var i = 0; i < arrow.SourceVariants.Count; i++)
            if (arrow.SourceVariants[i] == state)
                return SourceAt(arrow, i);
        return null;
    }

    /// <summary>The names an arrow's sources bind, from its first source
    /// pattern that binds: a source list's patterns bind the same names
    /// (TRULIC2174), so one of them answers for all.</summary>
    public static IReadOnlyList<IdentifierExpr> SourceBinders(TransitionArrow arrow) =>
        arrow.SourcePatterns is { } written
            ? written.Select(Binders).FirstOrDefault(binders => binders.Count > 0) ?? []
            : [];

    /// <summary>Every name in scope at <paramref name="arrow"/> of
    /// <paramref name="entry"/> that a pattern binds: the fact's head, then
    /// the arrow's source.</summary>
    public static IReadOnlyList<IdentifierExpr> BindersAt(TransitionEntry entry, TransitionArrow arrow) =>
        [.. Binders(entry.HeadPattern), .. SourceBinders(arrow)];

    /// <summary>Every binder an arrow's sources declare, in every source
    /// pattern of a list.</summary>
    public static IEnumerable<IdentifierExpr> AllSourceBinders(TransitionArrow arrow) =>
        arrow.SourcePatterns?.SelectMany(Binders) ?? [];
    /// <summary>
    /// What a whole binding of the case <paramref name="caseName"/> of
    /// <paramref name="union"/> holds, as the declarations state it (#744;
    /// Codex 4403268730, 4405584912): a type case's value, typed by its type
    /// (<c>Positive n</c> over <c>union Ev(Positive)</c> is a
    /// <c>Positive</c>, whose checks hold of it); an inline case, named
    /// <c>Union.Variants.Case</c> (its payload record has no written type);
    /// else, where the union is unknown or declares no such case, the union
    /// itself (<paramref name="unionType"/>). The one reading for a fact's
    /// whole binding and a source's, in every scope built from the
    /// declarations; the typed table's twin is
    /// <see cref="ModuleAnalysis.CaseTypeOf"/>, and
    /// <c>WholeBindingConvergenceTests</c> holds the two to one answer.
    /// </summary>
    public static (string TypeName, TypeRef? Type) HeldBy(
        string unionName, UnionDecl? union, string caseName, TypeRef? unionType = null)
    {
        if (union?.TypeCases.FirstOrDefault(t => string.Equals(UnionCases.NameOf(t), caseName, StringComparison.Ordinal)) is { } typeCase)
            return (typeCase.Name, typeCase);
        if (union?.Variants.Any(v => string.Equals(v.Name, caseName, StringComparison.Ordinal)) == true)
            return ($"{unionName}.Variants.{caseName}", null);
        return (unionType?.Name ?? unionName, unionType);
    }

    /// <summary>
    /// The names <paramref name="pattern"/> binds over a value of the union
    /// <paramref name="unionName"/>, each with the type it holds as the
    /// declarations state it, for a reader with no typed table (a string
    /// scope, a scope of written types). A name that holds a whole inline
    /// case is typed <c>Union.Variants.Case</c>, as a fact's binding always
    /// was; one that holds a type case's value, by the type; a payload binder
    /// by its field. Null where the declarations do not say:
    /// <paramref name="union"/> unknown, or a type case's fields where
    /// <paramref name="fieldsOf"/> does not answer.
    /// </summary>
    public static List<(string Name, string? TypeName, TypeRef? Type)> BinderScope(
        AstNode? pattern, string unionName, UnionDecl? union,
        Func<string, IReadOnlyList<FieldDecl>?>? fieldsOf = null)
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
            ?? (typeCase is not null && fieldsOf is not null ? fieldsOf(typeCase.Name) : null);
        void Bind(AstNode value, TypeRef? type)
        {
            if (value is IdentifierExpr id && ExpressionTypes.IsBinder(id))
                scope.Add((id.Name, type?.Name, type));
        }
        switch (pattern)
        {
            case BindingPattern binding:
                scope.AddRange(BinderScope(binding.Case, unionName, union, fieldsOf));
                if (caseName is null)
                    scope.Add((binding.Name.Name, null, null));
                else
                {
                    var (heldName, held) = HeldBy(unionName, union, caseName);
                    scope.Add((binding.Name.Name, heldName, held));
                }
                break;
            // A type case has no positional pattern (§3.5.3): the typing pass
            // refuses it and reads one name as the value the case holds.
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

    /// <summary>
    /// The path each name <paramref name="pattern"/> binds reads from the
    /// value it matches, spelled from <paramref name="root"/> (#744; Codex
    /// 4397704914): a whole binding is the root, a field binder the root and
    /// its field. A positional binder whose field the declarations do not
    /// name (<paramref name="union"/> unknown, or a type case's fields where
    /// <paramref name="fieldsOf"/> does not answer) has no path. Two patterns
    /// that give one name one path read one value, whatever they call it.
    /// </summary>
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

    /// <summary>
    /// The names in scope on an arrow that its patterns bind, typed as
    /// <see cref="BinderScope"/> types them: the fact's
    /// <paramref name="head"/> over its group's union, then the arrow's
    /// <paramref name="sources"/> over the block's state union. A source
    /// list's patterns bind the same names (TRULIC2174), so its first pattern
    /// that binds answers. A whole-value head (<c>Captured c</c>) is the
    /// fact's binding, which the caller scopes. The caller reads the head and
    /// the sources off the AST, so a walk that owns a binder root names both
    /// edges it scopes.
    /// </summary>
    public static List<(string Name, string? TypeName, TypeRef? Type)> ArrowScope(
        AstNode? head, HandlesGroup? group, IReadOnlyList<AstNode>? sources,
        TypeRef? stateUnion, Func<string, UnionDecl?> unionNamed,
        Func<string, IReadOnlyList<FieldDecl>?>? fieldsOf = null)
    {
        var scope = new List<(string Name, string? TypeName, TypeRef? Type)>();
        if (group is not null && head is not null and not BindingPattern)
            scope.AddRange(BinderScope(head, group.Union.Name, unionNamed(group.Union.Name), fieldsOf));
        if (stateUnion is not null
            && sources?.FirstOrDefault(Binds) is { } source)
            scope.AddRange(BinderScope(source, stateUnion.Name, unionNamed(stateUnion.Name), fieldsOf));
        return scope;
    }

    /// <summary>Every head and source pattern a declaration's block writes
    /// (a source that names its state alone is no pattern), its own arrows
    /// only: an inherited arrow's patterns are its union's.</summary>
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

    /// <summary>Every fact of a module's blocks, with its group.</summary>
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
