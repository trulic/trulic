using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Whether a value of a declared type positively cannot stand where another
/// declared type is required (#1198, #1205): a declared type converts to no
/// other declaration, and a generic shape or entity to no other instantiation
/// of itself. Each side is read through its aliases, and an <c>Option</c> or a
/// <c>List</c> on both sides is judged at its argument, layer by layer. The
/// slot owner and the equality rule ask here, so a slot and an operand of
/// <c>==</c> are judged alike.
/// </summary>
internal static class DeclaredTypeFit
{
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
        && (ScalarSlotFit.Governs(name, name) || name is "List" or "Option" or "Map" or "Set");

    /// <summary>A type's identity with its arguments, the whole bound type
    /// without its source location.</summary>
    private static string Key(BoundType type) =>
        type.TypeArguments.Count == 0
            ? type.Identity.ToString()
            : $"{type.Identity}<{string.Join(", ", type.TypeArguments.Select(Key))}>";

    /// <summary>Why the two declarations disagree, as one clause;
    /// <paramref name="owner"/> names whose type arguments differ.</summary>
    public static string Reason(Mismatch mismatch, string owner)
    {
        if (mismatch.Kind == Misfit.TypeArguments)
            return $"{owner} type arguments differ, and a generic type converts to no other instantiation of itself";
        var (value, slot) = mismatch.Names();
        return mismatch.ValueIsATrait
            ? $"`{value}` is a trait, and a trait value converts to no type that declares it"
            : $"`{value}` and `{slot}` are different declarations, and a declared type converts to no other";
    }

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
