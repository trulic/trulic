using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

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
            if (let.WrittenSyntax is not { } written) continue;
            var without = analysis.TypedWithout(written);
            if (without.TypeOf(written) is { } inferred && ModuleAnalysis.SameType(inferred, let.Type!)
                && without.Diagnostics.Count() <= holes)
                yield return new RedundantLetAnnotation(let.Location, let.Annotation!.TypeName.Format());
        }
    }

    /// <summary>True when <paramref name="written"/> names its own type: a literal, a construction with all its type
    /// arguments, a case or example under a non-generic owner, or a list or <c>Some</c> of such values.</summary>
    public static bool SpellsItsType(BoundExpr written, BoundExpr value) => SpellsItsType(written.Syntax, value);

    public static bool SpellsItsType(SyntaxNode written, BoundExpr value) =>
        SyntaxView.Of(written) is { } view && SpellsItsType(view, value);

    public static bool SpellsItsType(SyntaxView written, BoundExpr value)
    {
        while (written is ParenthesizedExpressionSyntax { Expression: { } inner })
            written = inner;
        value = HirBinder.Unwrap(value);
        return written switch
        {
            LiteralExpressionSyntax => true,
            UnaryExpressionSyntax { Operand: LiteralExpressionSyntax } => true,
            ConstructExpressionSyntax { Bare: false, Type: { } writtenType } =>
                value.Type is { } type && type.TypeArguments.Count == writtenType.TypeArgs.Count,
            QualifiedNameExpressionSyntax or MemberAccessExpressionSyntax => NamesItsOwner(value) || QualifiedByItsType(written, value),
            CallExpressionSyntax { Target: QualifiedNameExpressionSyntax or MemberAccessExpressionSyntax } =>
                (value is BoundCall call && NamesItsOwner(HirBinder.Unwrap(call.Callee))) || QualifiedByItsType(written, value),
            ListExpressionSyntax { Elements.Count: > 0 } list => value is BoundList typedList
                && typedList.Elements.Length == list.Elements.Count
                && value.Type is { Name.Head: "List", TypeArguments: [var element] }
                && list.Elements.Select((item, i) => (item, HirBinder.Unwrap(typedList.Elements[i])))
                    .All(pair => SpellsItsType(pair.item, pair.Item2) && Holds(pair.Item2, element)),
            VerifyFactSequenceSyntax { Elements.Count: > 0 } sequence => value is BoundList typedFacts
                && typedFacts.Elements.Length == sequence.Elements.Count
                && value.Type is { Name.Head: "List", TypeArguments: [var element] }
                && sequence.Elements.Select((item, i) => (item, HirBinder.Unwrap(typedFacts.Elements[i])))
                    .All(pair => SpellsItsType(pair.item, pair.Item2) && Holds(pair.Item2, element)),
            SomeExpressionSyntax { Value: { } someValue } => value is BoundSome typedSome
                && value.Type is { Name.Head: "Option", TypeArguments: [var payload] }
                && SpellsItsType(someValue, typedSome.Value) && Holds(HirBinder.Unwrap(typedSome.Value), payload),
            WithExpressionSyntax { Base: { } withBase } => value is BoundWith typedWith && SpellsItsType(withBase, typedWith.Base),
            _ => false,
        };
    }

    private static bool Holds(BoundExpr value, BoundType type) =>
        value.Type is { } own && ModuleAnalysis.SameType(own, type);

    private static bool QualifiedByItsType(SyntaxView written, BoundExpr value)
    {
        var head = written is CallExpressionSyntax { Target: { } target } ? target : written;
        var owner = head switch
        {
            QualifiedNameExpressionSyntax qualified when qualified.Parts.Count == 2 => qualified.Parts[0],
            MemberAccessExpressionSyntax { Object: NameExpressionSyntax { Name: { } name } } => name,
            _ => null,
        };
        return owner is not null && value.Type is { TypeArguments.Count: 0 } type
            && string.Equals(type.Name.Head, owner, StringComparison.Ordinal);
    }

    private static bool NamesItsOwner(BoundExpr name) =>
        BoundModule.SymbolOf(name) is BoundVariantSymbol { Owner.TypeArguments.Count: 0 } or BoundExampleSymbol { Owner.TypeArguments.Count: 0 };
}
