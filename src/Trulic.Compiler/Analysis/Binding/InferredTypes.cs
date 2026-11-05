using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The inferred types the editor and the generated docs show (#1241, D5,
/// D10), read from the typed table so they agree with every other reader.
/// </summary>
internal static class InferredTypes
{
    /// <summary>A type as a program writes it.</summary>
    public static string Spell(BoundType type) => type.Type.Format();

    /// <summary>Every <c>let</c> in the module's code, verify rows and
    /// examples, in source order.</summary>
    public static IEnumerable<LetStatement> Lets(ModuleDecl module) =>
        ExpressionRootEnumerator.Enumerate(module)
            .SelectMany(root => Nodes(root.Node))
            .OfType<LetStatement>()
            .OrderBy(let => let.Location.Line)
            .ThenBy(let => let.Location.Column);

    /// <summary>Each <c>let</c> that writes no type, with the type the typing
    /// pass gives it. A <c>let</c> it could not type is left out: its hole
    /// carries the error.</summary>
    public static IEnumerable<(LetStatement Let, BoundType Type)> Unannotated(ModuleDecl module, TypedModule typed) =>
        Lets(module)
            .Where(let => let.TypeAnnotation is null)
            .Select(let => (Let: let, Type: typed.TypeOf(let)))
            .Where(entry => entry.Type is not null)
            .Select(entry => (entry.Let, entry.Type!));

    /// <summary>
    /// Each <c>let</c> whose written type the typing pass would infer: without
    /// it, the <c>let</c> has the same type and the module no new hole. The
    /// annotation stays legal; the editor greys it (#1241, D10).
    /// </summary>
    public static IEnumerable<LetStatement> RedundantAnnotations(ModuleDecl module, ModuleAnalysis analysis)
    {
        var typed = analysis.Typed;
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

    /// <summary>
    /// Whether a value's text names its type, so a page need not repeat it: a
    /// literal, a construction with no type arguments left unwritten, a
    /// qualified variant or example of a type with none, and a list, a
    /// <c>Some</c> or a <c>with</c> over such values whose type is theirs.
    /// <paramref name="written"/> is the value as the source spells it;
    /// <paramref name="value"/> is the node the table types, which a rewrite
    /// may have qualified.
    /// </summary>
    public static bool SpellsItsType(AstNode written, AstNode value, TypedModule typed) => written switch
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
            && typed.TypeOf(value) is { Type.Name: "List", TypeArguments: [var element] }
            && list.Elements.Select((item, i) => (item, typedList.Elements[i]))
                .All(pair => SpellsItsType(pair.item, pair.Item2, typed) && Holds(typed, pair.Item2, element)),
        SomeExpr some => value is SomeExpr typedSome
            && typed.TypeOf(value) is { Type.Name: "Option", TypeArguments: [var payload] }
            && SpellsItsType(some.Value, typedSome.Value, typed) && Holds(typed, typedSome.Value, payload),
        WithExpr with => value is WithExpr typedWith && SpellsItsType(with.Base, typedWith.Base, typed),
        _ => false,
    };

    private static bool Holds(TypedModule typed, AstNode value, BoundType type) =>
        typed.TypeOf(value) is { } own && ModuleAnalysis.SameType(own, type);

    /// <summary>A member of the type the value has, named through it:
    /// <c>Bytes.Empty</c>, <c>Bytes.FromHex("ff")</c>.</summary>
    private static bool QualifiedByItsType(AstNode written, AstNode value, TypedModule typed)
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
            && string.Equals(type.Type.Name, owner, StringComparison.Ordinal);
    }

    private static bool NamesItsOwner(AstNode name, TypedModule typed) =>
        typed.SymbolOf(name) is Symbol.Variant { Owner.TypeArguments.Count: 0 } or Symbol.Example { Owner.TypeArguments.Count: 0 };

    /// <summary>The types of a module's root values, by where each starts:
    /// the docs read a verify row's inputs and expectation and an example's
    /// values through it, on the tree the parser built.</summary>
    public static IReadOnlyDictionary<SourceLocation, (AstNode Node, BoundType Type)> RootValues(
        ModuleDecl module, TypedModule typed)
    {
        var values = new Dictionary<SourceLocation, (AstNode, BoundType)>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            // A row binds a capability by name (`Moment: "…"`): the value
            // carries the type.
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
