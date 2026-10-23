using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Policy = Trulic.Compiler.Analysis.ConversionLatticePolicy;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The C# adapter of <c>ConversionLatticePolicy.trulic</c>: it relates a
/// value's bound type to a slot's bound type in the policy's vocabulary and
/// maps the policy's step to the <see cref="Conversion"/> the typed table
/// records. The rule itself lives in the policy module.
/// </summary>
internal static class ConversionLattice
{
    /// <summary>The conversion a value of <paramref name="value"/> takes to
    /// fill a slot of <paramref name="slot"/>, or null where the lattice
    /// refuses it.</summary>
    public static Conversion? Between(BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        var (relation, hops) = Relate(value, slot, analysis);
        var step = Policy.ConversionLatticePolicyFunctions.StepOf(relation);
        return step switch
        {
            Policy.Step.Variants.Identity => Conversion.None.Instance,
            Policy.Step.Variants.Widen => new Conversion.Widen(BaseName(value, analysis), BaseName(slot, analysis)),
            Policy.Step.Variants.ToBase => new Conversion.ToBase(hops),
            Policy.Step.Variants.ToAlias => new Conversion.ToAlias(hops),
            Policy.Step.Variants.ToTrait => new Conversion.ToTrait(slot),
            _ => null,
        };
    }

    /// <summary>The numeric scalar two operands of an arithmetic or ordering
    /// operator meet at (#1120): the higher rank of the two, in either
    /// order. Null where either is not a built-in number.</summary>
    public static string? NumericJoin(string left, string right) =>
        Policy.ConversionLatticePolicyFunctions.NumericJoin(left, right) is { Length: > 0 } join ? join : null;

    private static (Policy.Relation Relation, int Hops) Relate(
        BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (ModuleAnalysis.SameType(value, slot))
            return (Policy.Relation.SameType, 0);
        if (TraitConformance.TraitOf(slot, analysis) is { } trait
            && analysis.ResolvedDeclarationOf(value)?.Declaration is ShapeDecl or EntityDecl
            && TraitConformance.UndeclaredBy(value, trait, analysis) is null)
            return (Policy.Relation.DeclaredTrait, 0);
        if (value.TypeArguments.Count > 0 || slot.TypeArguments.Count > 0)
            return (Policy.Relation.Unrelated, 0);
        var valueResolution = analysis.ResolveBaseType(value);
        var slotResolution = analysis.ResolveBaseType(slot);
        if (valueResolution is null || slotResolution is null)
            return (Policy.Relation.Unrelated, 0);
        for (var hop = 1; hop < valueResolution.AliasPath.Count; hop++)
            if (ModuleAnalysis.SameType(valueResolution.AliasPath[hop], slot))
                return (Policy.Relation.AlongAliasChain, hop);
        for (var hop = 1; hop < slotResolution.AliasPath.Count; hop++)
            if (ModuleAnalysis.SameType(slotResolution.AliasPath[hop], value))
                return (Policy.Relation.IntoAliasChain, hop);
        if (value.Identity is not BoundTypeIdentity.BuiltIn { Name: var valueName }
            || slot.Identity is not BoundTypeIdentity.BuiltIn { Name: var slotName })
            return (Policy.Relation.Unrelated, 0);
        return (Policy.Relation.Scalars(valueName, slotName), 0);
    }

    private static string BaseName(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Type.Name ?? type.Type.Name;

    /// <summary>
    /// The built-in scalars whose fit at a slot this lattice decides: the
    /// names the scalar ABI maps to a different host type, read from the
    /// emitter's own table. A name with no ABI row lowers to itself and is
    /// no scalar here; a shape, a union, a type parameter and a collection
    /// are not here at all (#835).
    /// </summary>
    private static readonly HashSet<string> Scalars =
        new(CodeGen.CommonEmitter.HostMappedScalarNames, StringComparer.Ordinal);

    /// <summary>The scalar names above, for a gate that needs the whole set.</summary>
    public static IReadOnlyCollection<string> ScalarNames => Scalars;

    /// <summary>
    /// Whether the pair is two scalars of the lattice. Both sides must
    /// positively resolve to one; an unresolved type declines, because
    /// over-fire is the expensive failure for a refusal no configuration can
    /// suppress.
    /// </summary>
    public static bool Governs(string? valueBase, string? slotBase) =>
        valueBase is not null && slotBase is not null
        && Scalars.Contains(valueBase) && Scalars.Contains(slotBase);

    /// <summary>
    /// Whether a value of scalar <paramref name="valueBase"/> fills a slot of
    /// scalar <paramref name="slotBase"/>: the policy's scalar step is not
    /// refused (identity, or an <c>Integer</c> widened to a <c>Decimal</c>).
    /// Ask <see cref="Governs"/> first; false for a pair it does not govern is
    /// no refusal.
    /// </summary>
    public static bool Accepts(string valueBase, string slotBase) =>
        Policy.ConversionLatticePolicyFunctions.Fills(Policy.ConversionLatticePolicyFunctions.ScalarStep(valueBase, slotBase));

    /// <summary>
    /// Whether two scalars may meet at <c>==</c> / <c>!=</c> (#789): one name
    /// only, after the aliases. The widening applies at a slot, not at an
    /// equality, so <c>Integer</c> beside <c>Decimal</c> is refused. Ask
    /// <see cref="Governs"/> first.
    /// </summary>
    public static bool EqualityAccepts(string leftBase, string rightBase) =>
        string.Equals(leftBase, rightBase, StringComparison.Ordinal);

    /// <summary>Whether the name is one of the numeric scalars, as
    /// <c>ScalarArithmeticPolicy.IsNumeric</c> decides.</summary>
    public static bool IsNumeric(string baseType) =>
        ScalarArithmeticPolicy.ScalarArithmeticPolicyFunctions.IsNumeric(baseType);

    /// <summary>Every scalar pair <see cref="Accepts"/> admits, for a gate
    /// that needs the whole relation.</summary>
    public static IEnumerable<(string Value, string Slot)> AcceptedPairs() =>
        from value in Scalars
        from slot in Scalars
        where Accepts(value, slot)
        select (value, slot);

    /// <summary>Every pair <see cref="EqualityAccepts"/> admits.</summary>
    public static IEnumerable<(string Left, string Right)> EqualityAcceptedPairs() =>
        from left in Scalars
        from right in Scalars
        where EqualityAccepts(left, right)
        select (left, right);

    // Declarations. Whether a value of a declared type positively cannot
    // stand where another declared type is required (#1198, #1205): a
    // declared type converts to no other declaration, and a generic shape or
    // entity to no other instantiation of itself. The slot check of the
    // typing pass and the equality rule ask here, so a slot and an operand
    // of `==` are judged alike.

    internal enum Misfit
    {
        /// <summary>One generic declaration, other type arguments (<c>TRULIC2146</c>).</summary>
        TypeArguments,

        /// <summary>Two declarations (<c>TRULIC2147</c>).</summary>
        Declaration,
    }

    /// <summary>The layer where the two types disagree: the declaration on
    /// each side, read through its aliases.</summary>
    internal sealed record Mismatch(Misfit Kind, BoundTypeDeclaration Value, BoundTypeDeclaration Slot)
    {
        public bool ValueIsATrait => Value.Declaration is TraitDecl;

        /// <summary>Whether the value's declaration is a union, an enum or an
        /// error, whose variants are written by a qualified name.</summary>
        public bool ValueHasVariants => Value.Declaration is UnionDecl or EnumDecl or ErrorDecl;

        /// <summary>Whether the slot's declaration is a union, an enum or an
        /// error.</summary>
        public bool SlotHasVariants => Slot.Declaration is UnionDecl or EnumDecl or ErrorDecl;

        /// <summary>The two declaration names, each qualified by its module
        /// when both share one name.</summary>
        public (string Value, string Slot) Names()
        {
            var value = NameOf(Value.Declaration);
            var slot = NameOf(Slot.Declaration);
            return string.Equals(value, slot, System.StringComparison.Ordinal)
                ? ($"{Value.Module.Name}.{value}", $"{Slot.Module.Name}.{slot}")
                : (value, slot);
        }
    }

    /// <summary>
    /// The disagreement of <paramref name="value"/> at
    /// <paramref name="slot"/>, or null when they agree or either side is not
    /// positively a declaration. A type parameter, a built-in and an
    /// unresolved alias decline. A trait slot is
    /// <see cref="TraitConformance"/>'s, so only a trait VALUE is judged here:
    /// it converts to no type that declares it.
    /// </summary>
    public static Mismatch? Judge(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        Judge(value, slot, analysis, new HashSet<string>(System.StringComparer.Ordinal));

    // A recursive alias such as `type A: List<A>` reaches the same pair again
    // one layer down; a pair seen before has nothing new to disagree about.
    private static Mismatch? Judge(BoundType value, BoundType slot, ModuleAnalysis analysis, HashSet<string> seen)
    {
        if (analysis.ResolveBaseType(value)?.Base is not { } valueBase
            || analysis.ResolveBaseType(slot)?.Base is not { } slotBase
            || !seen.Add(Key(valueBase) + " at " + Key(slotBase)))
        {
            return null;
        }
        if (valueBase is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" or "List" } container, TypeArguments: [var valueArgument] }
            && slotBase is { Identity: BoundTypeIdentity.BuiltIn { Name: var slotContainer }, TypeArguments: [var slotArgument] }
            && string.Equals(container.Name, slotContainer, System.StringComparison.Ordinal))
        {
            return Judge(valueArgument, slotArgument, analysis, seen);
        }
        if (analysis.DeclarationOf(valueBase) is not { Declaration: ShapeDecl or EntityDecl or UnionDecl or EnumDecl or ErrorDecl or TraitDecl } valueDeclaration
            || analysis.DeclarationOf(slotBase) is not { Declaration: ShapeDecl or EntityDecl or UnionDecl or EnumDecl or ErrorDecl } slotDeclaration)
        {
            return null;
        }
        if (!ReferenceEquals(valueDeclaration.Declaration, slotDeclaration.Declaration))
            return new Mismatch(Misfit.Declaration, valueDeclaration, slotDeclaration);
        return GenericTypeArgumentSpellingAnalyzer.InstantiationsDisagree(valueBase, slotBase, analysis)
            ? new Mismatch(Misfit.TypeArguments, valueDeclaration, slotDeclaration)
            : null;
    }

    /// <summary>How a value and a slot of different kinds disagree
    /// (#1241).</summary>
    internal enum Clash
    {
        /// <summary>One is a declared type and the other built in.</summary>
        DeclaredBesideBuiltIn,

        /// <summary>A value that is not an option, at an <c>Option</c> slot
        /// whose payload it would fill.</summary>
        NotAnOption,
    }

    /// <summary>
    /// The disagreement of a value and a slot of different kinds: a declared
    /// type (a shape, an entity, a union, an enum, an error or a trait)
    /// beside a built-in scalar or container, or a value that is not an
    /// option at an <c>Option</c> slot. Null when the kinds agree, or a side
    /// is a type parameter or no type this rule reads.
    /// </summary>
    public static Clash? KindClash(BoundType value, BoundType slot, ModuleAnalysis analysis)
    {
        if (analysis.ResolveBaseType(value)?.Base is not { } valueBase
            || analysis.ResolveBaseType(slot)?.Base is not { } slotBase)
        {
            return null;
        }
        var valueDeclared = IsDeclaredKind(valueBase, analysis);
        var slotDeclared = IsDeclaredKind(slotBase, analysis);
        var valueBuiltIn = IsJudgedBuiltIn(valueBase);
        var slotBuiltIn = IsJudgedBuiltIn(slotBase);
        if (slotBase is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] }
            && (valueDeclared || valueBuiltIn)
            && valueBase.Identity is not BoundTypeIdentity.BuiltIn { Name: "Option" }
            && analysis.ValueFitsSlot(value, payload))
        {
            return Clash.NotAnOption;
        }
        return valueDeclared && slotBuiltIn || valueBuiltIn && slotDeclared
            ? Clash.DeclaredBesideBuiltIn
            : null;
    }

    /// <summary>Whether a resolved type is a shape, entity, union, enum,
    /// error or trait. A declaration under a built-in's name is refused where
    /// it is declared (TRULIC2003), so it judges no value here.</summary>
    public static bool IsDeclaredKind(BoundType type, ModuleAnalysis analysis) =>
        type.Identity is BoundTypeIdentity.Declared { Name: var name }
        && !SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true)
        && analysis.DeclarationOf(type)?.Declaration is ShapeDecl or EntityDecl or UnionDecl or EnumDecl or ErrorDecl or TraitDecl;

    /// <summary>A built-in scalar the ABI maps, or a built-in container.</summary>
    public static bool IsJudgedBuiltIn(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
        && (Governs(name, name) || name is "List" or "Option" or "Map" or "Set");

    /// <summary>A type's identity with its arguments, the whole bound type
    /// without its source location.</summary>
    private static string Key(BoundType type) =>
        type.TypeArguments.Count == 0
            ? type.Identity.ToString()
            : $"{type.Identity}<{string.Join(", ", type.TypeArguments.Select(Key))}>";

    private static string NameOf(AstNode declaration) => declaration switch
    {
        ShapeDecl shape => shape.Name,
        EntityDecl entity => entity.Name,
        UnionDecl union => union.Name,
        EnumDecl e => e.Name,
        ErrorDecl error => error.Name,
        TraitDecl trait => trait.Name,
        _ => string.Empty,
    };
}
