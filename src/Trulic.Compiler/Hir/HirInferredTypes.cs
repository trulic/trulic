using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Hir;

/// <summary>Whether a value as written already shows the type the binder gives it, so a reader needs no inferred
/// type beside it.</summary>
internal static class HirInferredTypes
{
    public static string Spell(BoundType type) => type.Name.Format();

    public static IEnumerable<RedundantLetAnnotation> RedundantAnnotations(BoundModule module)
    {
        var analysis = module.Analysis;
        var typed = analysis.Facts;
        var holes = typed.Diagnostics.Count();
        foreach (var let in module.AllNodes().OfType<BoundLet>()
            .Where(l => !l.Synthesized && l.Annotation is not null && l.Type is not null)
            .OrderBy(l => l.Location.Line).ThenBy(l => l.Location.Column))
        {
            var without = analysis.TypedWithout(let.Written);
            if (without.TypeOf(let.Written) is { } inferred && ModuleAnalysis.SameType(inferred, let.Type!)
                && without.Diagnostics.Count() <= holes)
                yield return new RedundantLetAnnotation(let.Location, let.Annotation!.TypeName.Format());
        }
    }

    /// <summary>True when <paramref name="written"/> names its own type: a literal, a construction with all its type
    /// arguments, a case or example under a non-generic owner, or a list or <c>Some</c> of such values.</summary>
    public static bool SpellsItsType(BoundExpr written, BoundExpr value) => SpellsItsType(written.Syntax, value);

    public static bool SpellsItsType(AstNode written, BoundExpr value)
    {
        value = HirBinder.Unwrap(value);
        return written switch
        {
            LiteralExpr => true,
            UnaryExpr { Operand: LiteralExpr } => true,
            ConstructExpr { Bare: false } construct =>
                value.Type is { } type && type.TypeArguments.Count == construct.Type.TypeArgs.Count,
            QualifiedIdentifierExpr or MemberAccessExpr => NamesItsOwner(value) || QualifiedByItsType(written, value),
            CallExpr { Target: QualifiedIdentifierExpr or MemberAccessExpr } =>
                (value is BoundCall call && NamesItsOwner(HirBinder.Unwrap(call.Callee))) || QualifiedByItsType(written, value),
            ListExpr { Elements.Count: > 0 } list => value is BoundList typedList
                && typedList.Elements.Length == list.Elements.Count
                && value.Type is { Name.Head: "List", TypeArguments: [var element] }
                && list.Elements.Select((item, i) => (item, HirBinder.Unwrap(typedList.Elements[i])))
                    .All(pair => SpellsItsType(pair.item, pair.Item2) && Holds(pair.Item2, element)),
            SomeExpr some => value is BoundSome typedSome
                && value.Type is { Name.Head: "Option", TypeArguments: [var payload] }
                && SpellsItsType(some.Value, typedSome.Value) && Holds(HirBinder.Unwrap(typedSome.Value), payload),
            WithExpr with => value is BoundWith typedWith && SpellsItsType(with.Base, typedWith.Base),
            _ => false,
        };
    }

    private static bool Holds(BoundExpr value, BoundType type) =>
        value.Type is { } own && ModuleAnalysis.SameType(own, type);

    private static bool QualifiedByItsType(AstNode written, BoundExpr value)
    {
        var head = written is CallExpr { Target: var target } ? target : written;
        var owner = head switch
        {
            QualifiedIdentifierExpr qualified when qualified.Parts.Count == 2 => qualified.Parts[0],
            MemberAccessExpr { Object: IdentifierExpr { Name: var name } } => name,
            _ => null,
        };
        return owner is not null && value.Type is { TypeArguments.Count: 0 } type
            && string.Equals(type.Name.Head, owner, StringComparison.Ordinal);
    }

    private static bool NamesItsOwner(BoundExpr name) =>
        BoundModule.SymbolOf(name) is BoundVariantSymbol { Owner.TypeArguments.Count: 0 } or BoundExampleSymbol { Owner.TypeArguments.Count: 0 };
}
