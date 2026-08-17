namespace Trulic.Runtime;

/// <summary>
/// The day of the week a <c>Date</c> falls on (#795, ADR-0029).
/// <para>
/// A built-in union, laid out exactly as <see cref="Locale"/> is — nested
/// backing records under <c>Variants</c>, static readonly members under the
/// declared name — so a <c>match</c> over it and a construction of it read the
/// same whether the union is declared or built in.
/// </para>
/// <para>
/// The set is closed by the calendar. Seven days, and no eighth can arrive.
/// </para>
/// <para>
/// Emitted code names this type in full, because <c>System.DayOfWeek</c>
/// carries the same short name and every emitted file uses both namespaces.
/// <c>TypeMappingPolicy.CsType</c> holds that mapping.
/// </para>
/// </summary>
public abstract record DayOfWeek : IBuiltInVariant
{
    private DayOfWeek() { }

    /// <summary>
    /// Backing records for each variant. Nested so the public surface — the
    /// members below and <c>match</c> patterns — uses the variant name.
    /// </summary>
    public static class Variants
    {
        public sealed record Monday() : DayOfWeek;
        public sealed record Tuesday() : DayOfWeek;
        public sealed record Wednesday() : DayOfWeek;
        public sealed record Thursday() : DayOfWeek;
        public sealed record Friday() : DayOfWeek;
        public sealed record Saturday() : DayOfWeek;
        public sealed record Sunday() : DayOfWeek;
    }

    /// <summary>Monday.</summary>
    public static readonly DayOfWeek Monday = new Variants.Monday();

    /// <summary>Tuesday.</summary>
    public static readonly DayOfWeek Tuesday = new Variants.Tuesday();

    /// <summary>Wednesday.</summary>
    public static readonly DayOfWeek Wednesday = new Variants.Wednesday();

    /// <summary>Thursday.</summary>
    public static readonly DayOfWeek Thursday = new Variants.Thursday();

    /// <summary>Friday.</summary>
    public static readonly DayOfWeek Friday = new Variants.Friday();

    /// <summary>Saturday.</summary>
    public static readonly DayOfWeek Saturday = new Variants.Saturday();

    /// <summary>Sunday.</summary>
    public static readonly DayOfWeek Sunday = new Variants.Sunday();
}
