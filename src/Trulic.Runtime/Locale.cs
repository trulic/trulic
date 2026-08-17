namespace Trulic.Runtime;

/// <summary>
/// The locale a case mapping is taken under (#729, ADR-0026).
/// <para>
/// A built-in union, laid out exactly as an emitted one — nested backing
/// records under <c>Variants</c>, static readonly members under the declared
/// name — so a <c>match</c> over it and a construction of it read the same
/// whether the union is declared or built in.
/// </para>
/// <para>
/// The set is closed by Unicode, not by us. `SpecialCasing.txt` tailors case
/// mapping for Turkic (tr, az) and Lithuanian (lt) and for nothing else, so a
/// fourth variant would have to come from Unicode adding one.
/// </para>
/// </summary>
public abstract record Locale : IBuiltInVariant
{
    private Locale() { }

    /// <summary>
    /// Backing records for each variant. Nested so the public surface — the
    /// members below and <c>match</c> patterns — uses the variant name.
    /// </summary>
    public static class Variants
    {
        public sealed record Invariant() : Locale;
        public sealed record Turkic() : Locale;
        public sealed record Lithuanian() : Locale;
    }

    /// <summary>No locale tailoring. The default for a grouping key.</summary>
    public static readonly Locale Invariant = new Variants.Invariant();

    /// <summary>The Turkish and Azeri tailoring, which maps the dotted and
    /// dotless <c>i</c> apart from every other locale.</summary>
    public static readonly Locale Turkic = new Variants.Turkic();

    /// <summary>The Lithuanian tailoring, which keeps the dot on a lowercased
    /// <c>i</c> under an accent.</summary>
    public static readonly Locale Lithuanian = new Variants.Lithuanian();
}
