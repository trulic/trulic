using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

// Declarations. Whether a value of a declared type positively cannot stand
// where another declared type is required (#1198, #1205): a declared type
// converts to no other declaration, and a generic shape, entity or union to
// another instance of itself only where each type argument lands as a type
// argument (§3.9, `StoredLands`). The slot check of the typing pass and the
// equality rule ask here, so a slot and an operand of `==` are judged alike.
internal static partial class ConversionLattice
{
    internal enum Misfit
    {
        /// <summary>One generic declaration, other type arguments (<c>TRULIC2146</c>).</summary>
        TypeArguments,

        /// <summary>Two declarations (<c>TRULIC2147</c>).</summary>
        Declaration,

        /// <summary>Aliases on different chains, including stored elements.</summary>
        SiblingAliases,
    }

    /// <summary>The layer where the two types disagree: the declaration on
    /// each side, read through its aliases.</summary>
    internal sealed record Mismatch(Misfit Kind, BoundTypeDeclaration Value, BoundTypeDeclaration Slot)
    {
        public bool ValueIsATrait => Value.Declaration is TraitDecl;

        /// <summary>Whether the value is a trait and the slot a shape.</summary>
        public bool IsTraitBesideAShape => ValueIsATrait && Slot.Declaration is ShapeDecl;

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
    /// it converts to no type that declares it. <paramref name="resultArms"/>
    /// also reads the arms of a <c>Result</c> on both sides, success first,
    /// and gives a trait beside a shape in a later part of a map or a result
    /// over another disagreement in an earlier one: only the equality of a
    /// stored shape beside its trait asks for this
    /// (<see cref="IsStoredTraitBesideItsShape"/>).
    /// </summary>
    public static Mismatch? Judge(BoundType value, BoundType slot, ModuleAnalysis analysis, bool resultArms = false) =>
        Siblings(value, slot, analysis) is { } siblings
            ? new Mismatch(Misfit.SiblingAliases, analysis.DeclarationOf(siblings.Value)!, analysis.DeclarationOf(siblings.Slot)!)
            : FillsATypeCase(value, slot, analysis)
            ? null
            : Judge(value, slot, analysis, new HashSet<string>(System.StringComparer.Ordinal), resultArms);

    /// <summary>
    /// Whether <paramref name="value"/> stands at a union slot that lists
    /// types as its cases as one of them, or as two the typing pass refuses
    /// at the use (TRULIC2168), so no rule refuses it as another
    /// declaration (#1241, D8b). Inside a stored container an element fills
    /// only the case it enters (<see cref="ElementCase"/>).
    /// </summary>
    private static bool FillsATypeCase(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        !ModuleAnalysis.SameType(value, slot)
        && TypeCaseFit(value, slot, analysis) is { Fit: not ConversionLatticePolicy.CaseFit.Variants.NoCase };

    // A recursive alias such as `type A: List<A>` reaches the same pair again
    // one layer down; a pair seen before has nothing new to disagree about.
    private static Mismatch? Judge(BoundType value, BoundType slot, ModuleAnalysis analysis, HashSet<string> seen, bool resultArms)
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
            return Judge(valueArgument, slotArgument, analysis, seen, resultArms);
        }
        // A map converts to no map of other keys or values, and where the
        // caller reads arms, a result to no result of other arms: each part
        // is judged, the key or the success arm first.
        if (valueBase is { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" or "Result" } pair, TypeArguments: [var valueFirst, var valueSecond] }
            && slotBase is { Identity: BoundTypeIdentity.BuiltIn { Name: var slotPair }, TypeArguments: [var slotFirst, var slotSecond] }
            && string.Equals(pair.Name, slotPair, System.StringComparison.Ordinal)
            && (resultArms || pair.Name == "Map"))
        {
            var first = Judge(valueFirst, slotFirst, analysis, seen, resultArms);
            if (first is not null && (!resultArms || first.IsTraitBesideAShape))
                return first;
            var second = Judge(valueSecond, slotSecond, analysis, seen, resultArms);
            return first is null || second is { IsTraitBesideAShape: true } ? second : first;
        }
        if (analysis.DeclarationOf(valueBase) is not { Declaration: ShapeDecl or EntityDecl or UnionDecl or EnumDecl or ErrorDecl or TraitDecl } valueDeclaration
            || analysis.DeclarationOf(slotBase) is not { Declaration: ShapeDecl or EntityDecl or UnionDecl or EnumDecl or ErrorDecl } slotDeclaration)
        {
            return null;
        }
        if (!ReferenceEquals(valueDeclaration.Declaration, slotDeclaration.Declaration))
            return ElementCase(value, slot, analysis) is null
                ? new Mismatch(Misfit.Declaration, valueDeclaration, slotDeclaration)
                : null;
        return GenericTypeArgumentSpellingAnalyzer.InstantiationsDisagree(valueBase, slotBase, analysis)
            ? new Mismatch(Misfit.TypeArguments, valueDeclaration, slotDeclaration)
            : null;
    }

    /// <summary>
    /// The innermost instance of a generic declaration inside
    /// <paramref name="value"/> whose type argument does not land at the
    /// argument <paramref name="slot"/> holds at that place
    /// (<see cref="ArgumentLands"/>), with the two arguments: through the
    /// stored containers around the instance, and into an argument that is
    /// itself an instance. Null where every argument lands, or no instance
    /// of one declaration meets another.
    /// </summary>
    internal static (BoundType Instance, BoundType Argument, BoundType SlotArgument)? ArgumentMisfit(
        BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        ArgumentMisfit(value, slot, analysis, 0, instancesOnly: false);

    private static (BoundType Instance, BoundType Argument, BoundType SlotArgument)? ArgumentMisfit(
        BoundType value, BoundType slot, ModuleAnalysis analysis, int depth, bool instancesOnly)
    {
        if (depth > 16
            || analysis.ResolveBaseType(value)?.Base is not { } valueBase
            || analysis.ResolveBaseType(slot)?.Base is not { } slotBase)
        {
            return null;
        }
        if (IsGenericInstancePair(valueBase, slotBase, analysis))
        {
            for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            {
                var (argument, slotArgument) = (valueBase.TypeArguments[i], slotBase.TypeArguments[i]);
                if (!ArgumentLands(argument, slotArgument, analysis))
                    return ArgumentMisfit(argument, slotArgument, analysis, depth + 1, instancesOnly: true)
                        ?? (valueBase, argument, slotArgument);
            }
            return null;
        }
        if (instancesOnly || !IsStoredContainer(valueBase) || !IsStoredContainer(slotBase)
            || valueBase.Identity != slotBase.Identity || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count)
        {
            return null;
        }
        for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            if (ArgumentMisfit(valueBase.TypeArguments[i], slotBase.TypeArguments[i], analysis, depth + 1, instancesOnly: false)
                is { } found)
                return found;
        return null;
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
        if (FillsATypeCase(value, slot, analysis)
            || analysis.ResolveBaseType(value)?.Base is not { } valueBase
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

    /// <summary>
    /// The first pair inside two stored containers of one kind where the
    /// value's element is a declared type and the slot's built in, or the
    /// reverse, and enters no case of the slot's union (<see cref="ElementCase"/>):
    /// <c>List&lt;Integer&gt;</c> at <c>List&lt;Item&gt;</c>,
    /// <c>List&lt;String&gt;</c> at <c>List&lt;Choice&gt;</c>,
    /// <c>Option&lt;Choice&gt;</c> at <c>Option&lt;UserId&gt;</c>. The
    /// pair's <c>Union</c> says the slot's element is a union with type
    /// cases. Null where no layer clashes so, or the containers themselves
    /// differ (<see cref="KindClash"/>'s).
    /// </summary>
    internal static (BoundType Value, BoundType Slot, bool Union)? ElementClash(
        BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        ElementClash(value, slot, analysis, 0, new HashSet<string>(System.StringComparer.Ordinal));

    private static (BoundType Value, BoundType Slot, bool Union)? ElementClash(
        BoundType value, BoundType slot, ModuleAnalysis analysis, int depth, HashSet<string> seen)
    {
        if (ModuleAnalysis.SameType(value, slot) || depth > 16
            || !seen.Add(Key(value) + " at " + Key(slot))
            || analysis.ResolveBaseType(value)?.Base is not { } valueBase
            || analysis.ResolveBaseType(slot)?.Base is not { } slotBase)
        {
            return null;
        }
        if (IsStoredContainer(valueBase) && IsStoredContainer(slotBase))
        {
            if (valueBase.Identity != slotBase.Identity || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count)
                return null;
            for (var i = 0; i < valueBase.TypeArguments.Count; i++)
                if (ElementClash(valueBase.TypeArguments[i], slotBase.TypeArguments[i], analysis, depth + 1, seen) is { } clash)
                    return clash;
            return null;
        }
        // A container with no type arguments is no type a value has
        // (ExpressionTypes.OpenContainer): the typing pass
        // refused what it holds, and that refusal is the error.
        if (depth == 0 || ElementCase(value, slot, analysis) is not null
            || ExpressionTypes.OpenContainer(valueBase))
            return null;
        return IsDeclaredKind(valueBase, analysis) && IsJudgedBuiltIn(slotBase)
            || IsJudgedBuiltIn(valueBase) && IsDeclaredKind(slotBase, analysis)
            ? (value, slot, TypeCaseFit(value, slot, analysis) is not null)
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
    internal static string Key(BoundType type) =>
        type.TypeArguments.Count == 0
            ? type.Identity.ToString()
            : $"{type.Identity}<{string.Join(", ", type.TypeArguments.Select(Key))}>";

    private static string NameOf(AstNode declaration) => declaration switch
    {
        TypeAliasDecl alias => alias.Name,
        ShapeDecl shape => shape.Name,
        EntityDecl entity => entity.Name,
        UnionDecl union => union.Name,
        EnumDecl e => e.Name,
        ErrorDecl error => error.Name,
        TraitDecl trait => trait.Name,
        _ => string.Empty,
    };
}
