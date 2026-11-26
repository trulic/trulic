using System;
using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The prose of a type refusal: how a type is named in a sentence, and the
/// remedy a refusal offers. Whether a value fills a slot is the conversion
/// lattice's answer (<see cref="ConversionLattice"/>), which the typing pass
/// reads; this class only words it.
/// </summary>
public static class TypeProse
{
    /// <summary>The explicit conversion required for a payload uses the scalar rule.</summary>
    public static string PayloadRemedy(string valueBase, string slotBase) => Remedy(valueBase, slotBase);

    /// <summary>
    /// Why the pair is refused, completing "… cannot fill a `T` slot: ". A
    /// remedy that names the conversion the language DOES define beats one that
    /// only restates the mismatch.
    /// </summary>
    public static string Remedy(string valueBase, string slotBase) => (valueBase, slotBase) switch
    {
        ("LocalDateTime", "Instant") =>
            "a `LocalDateTime` carries no zone, so it names no point on the timeline. The host would "
            + "convert it by reading the machine's zone, which moves the value. Write "
            + "`.at(zone)` with a `Zone` the caller supplies and declare "
            + "`rejects DaylightSavingFault`, which carries the two kinds a gap label and an "
            + "overlap label produce. `.atEarlier(zone)` and `.atLater(zone)` state a policy "
            + "instead and are total",
        ("Instant", "LocalDateTime") =>
            "an `Instant` is a point on the timeline and a `LocalDateTime` is a label with no zone. "
            + "Write `.in(zone)` with a `Zone` the caller supplies",
        ("Instant" or "Date" or "Time" or "LocalDateTime" or "Duration", _)
            or (_, "Instant" or "Date" or "Time" or "LocalDateTime" or "Duration") =>
            $"{Describe(valueBase)} and {Describe(slotBase)} denote different "
            + "things, and this language "
            + "defines no conversion between them",
        _ when ConversionLattice.IsNumeric(valueBase) && ConversionLattice.IsNumeric(slotBase) =>
            $"{Describe(valueBase)} holds values {Describe(slotBase)} cannot. "
            + "Narrowing is never implicit here. Write "
            + $"`.{TypeSpellingPolicy.TypeSpellingPolicyFunctions.ExactRepresentationMember(slotBase)}` "
            + "to check exact representability, or widen the slot",
        _ =>
            $"{Describe(valueBase)} is not {Describe(slotBase)}, and this "
            + "language defines no conversion "
            + "between them",
    };

    /// <summary>Refused equalities retain nominal identity; built-in numeric pairs widen exactly.</summary>
    public static string EqualityRemedy(string leftBase, string rightBase) =>
        Remedy(leftBase, rightBase);

    /// <summary>
    /// The article a GOVERNED name takes, written down. English pronunciation
    /// is not derivable from spelling — <c>Uuid</c> begins "you" and
    /// <c>Umbrella</c> does not, and nothing in the letters says which — so
    /// this answers from a table over the closed vocabulary and DECLINES for
    /// anything else. Null is the decline.
    /// <para>
    /// A caller that can receive a USER-DEFINED name must therefore render a
    /// phrase that needs no article — see <see cref="Describe"/>.
    /// </para>
    /// </summary>
    public static string? ArticleFor(string name) =>
        TypeSpellingPolicy.TypeSpellingPolicyFunctions.ArticleOf(name) is { Length: > 0 } article ? article : null;

    /// <summary>
    /// A name in prose: <c>an `Integer`</c> for a name this rule can
    /// pronounce, and <c>a value of type `User`</c> for one it cannot. The
    /// second form takes its article from "value", so nothing has to be
    /// guessed about a name whose sound is unknown, and it reads in every
    /// position the first one does. A name that holds a map's entry is
    /// described in words, because no declaration can write the entry's type
    /// (<see cref="MapEntry.DescribeName"/>).
    /// </summary>
    public static string Describe(string name) =>
        MapEntry.DescribeName(name)
        ?? (ArticleFor(name) is { } article ? $"{article} `{name}`" : $"a value of type `{name}`");

    /// <summary>
    /// The operation an arithmetic refusal names: <c>`L op R`</c> in the type
    /// names, or <c>`op` over</c> the two described in words where one holds a
    /// map's entry (§3.12).
    /// </summary>
    public static string Operation(string op, string left, string right) =>
        MapEntry.DescribeName(left) is null && MapEntry.DescribeName(right) is null
            ? $"`{left} {op} {right}`"
            : $"`{op}` over {Describe(left)} and {Describe(right)}";

    /// <summary>The negation an arithmetic refusal names, as
    /// <see cref="Operation"/> names a pair.</summary>
    public static string Negation(string operand) =>
        MapEntry.DescribeName(operand) is { } entry ? $"`-` over {entry}" : $"`-{operand}`";

    /// <summary>
    /// <see cref="Describe"/> at the start of a sentence.
    /// </summary>
    public static string DescribeCapitalised(string name) => Capitalised(Describe(name));

    /// <summary>
    /// <paramref name="text"/> with its first letter upper-cased, for a
    /// fragment spliced at the start of a sentence. Here so no caller keeps
    /// its own copy.
    /// </summary>
    public static string Capitalised(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

    /// <summary>How a refusal names a value's type and its slot's: as
    /// written, or with each declared layer named by its module when the two
    /// spell alike (<c>Probe.Lib.Point</c> beside <c>Probe.Use.Point</c>).</summary>
    internal static (string Value, string Slot) Spellings(BoundType value, BoundType slot)
    {
        var (valueName, slotName) = (value.Type.Format(), slot.Type.Format());
        return string.Equals(valueName, slotName, StringComparison.Ordinal) && !ModuleAnalysis.SameType(value, slot)
            ? (Qualified(value), Qualified(slot))
            : (valueName, slotName);
    }

    private static string Qualified(BoundType type)
    {
        var name = type.Identity is BoundTypeIdentity.Declared declared
            ? $"{declared.ModuleName}.{declared.Name}"
            : type.Type.Name;
        return type.TypeArguments.Count == 0
            ? name
            : $"{name}<{string.Join(", ", System.Linq.Enumerable.Select(type.TypeArguments, Qualified))}>";
    }

    /// <summary>Why a stored element lands at no slot element
    /// (<see cref="ConversionLattice.ElementClash"/>).</summary>
    internal static string ElementReason((BoundType Value, BoundType Slot, bool Union) clash) =>
        clash.Union
            ? $"`{clash.Value.Type.Format()}` is the type of no case of `{clash.Slot.Type.Format()}`, nor an alias over one"
            : "one is a declared type and the other is built in, and neither converts to the other";

    /// <summary>Why two declarations disagree, as one clause;
    /// <paramref name="owner"/> names whose type arguments differ.</summary>

    internal static string Reason(ConversionLattice.Mismatch mismatch, string owner)
    {
        if (mismatch.Kind == ConversionLattice.Misfit.TypeArguments)
            return $"{owner} type arguments differ, and a generic type converts to no other instantiation of itself";
        var (value, slot) = mismatch.Names();
        return mismatch.ValueIsATrait
            ? $"`{value}` is a trait, and a trait value converts to no type that declares it"
            : $"`{value}` and `{slot}` are different declarations, and a declared type converts to no other";
    }
}
