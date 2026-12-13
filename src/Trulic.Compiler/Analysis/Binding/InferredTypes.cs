using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis.Binding;

internal static class InferredTypes
{
    public static string Spell(BoundType type) => type.Name.Format();

    public static IEnumerable<LetStatement> Lets(ModuleDecl module) =>
        ExpressionRootEnumerator.Enumerate(module)
            .SelectMany(root => Nodes(root.Node))
            .OfType<LetStatement>()
            .OrderBy(let => let.Location.Line)
            .ThenBy(let => let.Location.Column);

    public static IEnumerable<(LetStatement Let, BoundType Type)> Unannotated(ModuleDecl module, BoundFacts typed) =>
        Lets(module)
            .Where(let => let.TypeAnnotation is null)
            .Select(let => (Let: let, Type: typed.TypeOf(let)))
            .Where(entry => entry.Type is not null)
            .Select(entry => (entry.Let, entry.Type!));

    public static IEnumerable<LetStatement> RedundantAnnotations(ModuleDecl module, ModuleAnalysis analysis)
    {
        var typed = analysis.Facts;
        var holes = typed.Diagnostics.Count();
        foreach (var let in Lets(module))
        {
            if (let.TypeAnnotation is null || typed.TypeOf(let) is not { } written) continue;
            var without = analysis.TypedWithout(let);
            if (without.TypeOf(let) is { } inferred && ModuleAnalysis.SameType(inferred, written)
                && without.Diagnostics.Count() <= holes)
                yield return let;
        }
    }

    public static bool SpellsItsType(AstNode written, AstNode value, BoundFacts typed) => written switch
    {
        LiteralExpr => true,
        UnaryExpr { Operand: LiteralExpr } => true,
        ConstructExpr { Bare: false } construct =>
            typed.TypeOf(value) is { } type && type.TypeArguments.Count == construct.Type.TypeArgs.Count,
        QualifiedIdentifierExpr or MemberAccessExpr => NamesItsOwner(value, typed) || QualifiedByItsType(written, value, typed),
        CallExpr { Target: QualifiedIdentifierExpr or MemberAccessExpr } =>
            (value is CallExpr call && NamesItsOwner(call.Target, typed)) || QualifiedByItsType(written, value, typed),
        ListExpr { Elements.Count: > 0 } list => value is ListExpr typedList
            && typedList.Elements.Count == list.Elements.Count
            && typed.TypeOf(value) is { Name.Head: "List", TypeArguments: [var element] }
            && list.Elements.Select((item, i) => (item, typedList.Elements[i]))
                .All(pair => SpellsItsType(pair.item, pair.Item2, typed) && Holds(typed, pair.Item2, element)),
        SomeExpr some => value is SomeExpr typedSome
            && typed.TypeOf(value) is { Name.Head: "Option", TypeArguments: [var payload] }
            && SpellsItsType(some.Value, typedSome.Value, typed) && Holds(typed, typedSome.Value, payload),
        WithExpr with => value is WithExpr typedWith && SpellsItsType(with.Base, typedWith.Base, typed),
        _ => false,
    };

    private static bool Holds(BoundFacts typed, AstNode value, BoundType type) =>
        typed.TypeOf(value) is { } own && ModuleAnalysis.SameType(own, type);

    private static bool QualifiedByItsType(AstNode written, AstNode value, BoundFacts typed)
    {
        var head = written switch
        {
            CallExpr { Target: var target } => target,
            _ => written,
        };
        var owner = head switch
        {
            QualifiedIdentifierExpr qualified when qualified.Parts.Count == 2 => qualified.Parts[0],
            MemberAccessExpr { Object: IdentifierExpr { Name: var name } } => name,
            _ => null,
        };
        return owner is not null && typed.TypeOf(value) is { TypeArguments.Count: 0 } type
            && string.Equals(type.Name.Head, owner, StringComparison.Ordinal);
    }

    private static bool NamesItsOwner(AstNode name, BoundFacts typed) =>
        typed.SymbolOf(name) is Symbol.Variant { Owner.TypeArguments.Count: 0 } or Symbol.Example { Owner.TypeArguments.Count: 0 };

    public static IReadOnlyDictionary<SourceLocation, (AstNode Node, BoundType Type)> RootValues(
        ModuleDecl module, BoundFacts typed)
    {
        var values = new Dictionary<SourceLocation, (AstNode, BoundType)>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            var value = root.Node is FieldAssignment named ? named.Value : root.Node;
            if (!values.ContainsKey(value.Location) && typed.TypeOf(value) is { } type)
                values[value.Location] = (value, type);
        }
        return values;
    }

    private static IEnumerable<AstNode> Nodes(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var nested in Nodes(child))
                yield return nested;
    }
}
